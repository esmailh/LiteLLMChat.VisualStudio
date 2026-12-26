using System;
using System.Threading.Tasks;

namespace LiteLLM.Core.Orchestration;

/// <summary>Conservative across all schedulers in this process, even different workspace names. No claimed worktree
/// isolation: a write excludes readers as well as writers until the adapter has actually stopped.</summary>
internal static class SharedWorkspaceGate
{
    private static readonly object Sync = new object();
    private static int _readers;
    private static bool _writer;
    private static TaskCompletionSource<bool> _changed = NewSignal();
    private static TaskCompletionSource<bool> NewSignal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task Changed { get { lock (Sync) return _changed.Task; } }

    public static IDisposable? TryEnter(WorkspaceAccess access)
    {
        lock (Sync)
        {
            if (_writer || (access == WorkspaceAccess.Write && _readers != 0)) return null;
            if (access == WorkspaceAccess.Write) _writer = true;
            else _readers++;
            return new Lease(access);
        }
    }

    private sealed class Lease : IDisposable
    {
        private readonly WorkspaceAccess _access;
        private bool _disposed;
        public Lease(WorkspaceAccess access) { _access = access; }
        public void Dispose()
        {
            lock (Sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_access == WorkspaceAccess.Write) _writer = false;
                else _readers--;
                var previous = _changed;
                _changed = NewSignal();
                previous.TrySetResult(true);
            }
        }
    }
}
