using System;
using System.Threading;
using System.Threading.Tasks;

namespace LiteLLM.Core;

/// <summary>Writes conversation documents away from the thread that produced them, coalescing a burst of saves
/// into the newest snapshot and leaving at least a small interval between writes.
///
/// A turn saves once per round and sometimes once per tool. Serializing the whole document (several megabytes on
/// a long conversation) and replacing the file used to happen synchronously on the UI thread, and with the loop
/// no longer capped by a fixed tool-round budget that work could hold Visual Studio unresponsive for seconds at a
/// time. The caller takes a cheap <see cref="ChatSessionStore.Snapshot"/> on its own thread; normalization,
/// serialization and file I/O happen here.</summary>
public sealed class ChatSessionWriter : IDisposable
{
    private readonly TimeSpan _interval;
    private readonly object _gate = new object();
    private ChatSessionStore? _store;
    private ChatSessionDocument? _pending;
    private Task _worker = Task.CompletedTask;
    private TaskCompletionSource<bool>? _idle;
    private bool _running;
    private bool _disposed;
    private DateTime _lastWriteUtc = DateTime.MinValue;

    public ChatSessionWriter(TimeSpan? interval = null)
    {
        _interval = interval ?? TimeSpan.FromMilliseconds(750);
    }

    /// <summary>Documents written to disk. Exposed so the coalescing and flush behavior can be tested without
    /// guessing at timings.</summary>
    public int Writes { get; private set; }

    /// <summary>The last write failure, if any. A failed write stays a diagnostic and never fails a turn or stops
    /// a later save from being attempted.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>Raised after a write fails, on the writer's background thread. The owner logs it; nothing in the
    /// writer marshals back to the UI.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Queues a snapshot for the newest save. A snapshot already waiting is replaced by this one, because
    /// only the latest state of the document matters; the caller's snapshot is already detached from the live
    /// objects, so no lock is needed around the document itself.</summary>
    public void Enqueue(ChatSessionStore store, ChatSessionDocument snapshot)
    {
        if (store == null) throw new ArgumentNullException(nameof(store));
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
        lock (_gate)
        {
            if (_disposed) return;
            _store = store;
            _pending = snapshot;
            if (_running) return;
            _running = true;
            _worker = Task.Run(WorkerAsync);
        }
    }

    private async Task WorkerAsync()
    {
        while (true)
        {
            TimeSpan wait;
            ChatSessionStore? store = null;
            ChatSessionDocument? snapshot = null;
            lock (_gate)
            {
                if (_pending == null)
                {
                    _running = false;
                    var idle = _idle;
                    _idle = null;
                    idle?.TrySetResult(true);
                    return;
                }
                var now = DateTime.UtcNow;
                var earliest = _lastWriteUtc == DateTime.MinValue ? now : _lastWriteUtc + _interval;
                if (now < earliest)
                {
                    wait = earliest - now;
                }
                else
                {
                    wait = TimeSpan.Zero;
                    store = _store;
                    snapshot = _pending;
                    _pending = null;
                    _lastWriteUtc = now;
                }
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait).ConfigureAwait(false);
                continue;
            }

            try
            {
                store!.Save(snapshot!);
                lock (_gate)
                {
                    Writes++;
                    LastError = null;
                }
            }
            catch (Exception ex)
            {
                lock (_gate) { LastError = ex; }
                try { Failed?.Invoke(this, ex); } catch (Exception) { }
            }
        }
    }

    /// <summary>Completes when no snapshot is waiting and no write is in flight. A snapshot queued while a write
    /// is running is waited for as well, so the task is a real flush rather than only a join.</summary>
    public Task FlushAsync()
    {
        lock (_gate)
        {
            if (!_running && _pending == null) return Task.CompletedTask;
            _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idle.Task;
        }
    }

    /// <summary>Stops accepting new snapshots and waits briefly for the queued one to reach disk. Used when the
    /// package is disposed; waiting is bounded so a slow disk cannot hold Visual Studio open.</summary>
    public void Dispose()
    {
        Task pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _running || _pending != null ? FlushAsyncCore() : Task.CompletedTask;
        }
        try { pending.Wait(TimeSpan.FromSeconds(5)); }
        catch (Exception) { }
    }

    private Task FlushAsyncCore()
    {
        _idle ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _idle.Task;
    }
}
