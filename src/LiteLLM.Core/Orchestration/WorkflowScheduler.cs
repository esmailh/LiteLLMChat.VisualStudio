using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LiteLLM.Core.Orchestration;

public sealed class WorkflowScheduler : IDisposable
{
    private readonly object _sync = new object();
    private readonly WorkflowSnapshot _snapshot;
    private readonly IWorkflowTaskExecutor _executor;
    private readonly WorkflowSchedulerOptions _options;
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private TaskCompletionSource<bool> _changed = NewSignal();
    private bool _started;
    private bool _disposed;
    private readonly WorkflowStore? _store;
    private readonly List<Task<TaskExecutionResult>> _invocations = new List<Task<TaskExecutionResult>>();
    private bool _ownsExecution;
    private Exception? _persistenceFailure;
    /// <summary>Raised after durable task completion and before dependency dispatch. Observers cannot authorize work.</summary>
    public event Action<string>? TaskCompletionCommitted;
    public event Action<string>? RetryIntentCommitted;

    public WorkflowScheduler(WorkflowDefinition definition, IWorkflowTaskExecutor executor, WorkflowSchedulerOptions? options = null, WorkflowStore? store = null)
        : this(WorkflowSnapshot.Create(definition), executor, options, store) { }

    /// <summary>Recovered Interrupted snapshots require Resume before RunAsync. No failed/cancelled work is rerun.</summary>
    public WorkflowScheduler(WorkflowSnapshot snapshot, IWorkflowTaskExecutor executor, WorkflowSchedulerOptions? options = null, WorkflowStore? store = null)
    {
        snapshot.Validate();
        if (snapshot.State != WorkflowState.Pending && snapshot.State != WorkflowState.Interrupted)
            throw new ArgumentException("Only pending or explicitly recovered interrupted workflows can be scheduled.");
        _snapshot = WorkflowSnapshot.Copy(snapshot);
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _options = WorkflowSnapshot.Copy(options ?? new WorkflowSchedulerOptions());
        _options.Validate();
        _store = store;
        if (snapshot.CancellationRequested) _stop.Cancel();
    }

    public WorkflowSnapshot Snapshot { get { lock (_sync) return WorkflowSnapshot.Copy(_snapshot); } }

    public void Pause()
    {
        lock (_sync)
        {
            if (_store != null && !_ownsExecution) throw new InvalidOperationException("Pause requires active execution ownership.");
            Move(WorkflowState.Paused);
            Commit();
            Signal();
        }
    }

    /// <summary>Pause stops dispatch, not already running tools. Recovery reruns only interrupted tasks and clears
    /// their interrupted attempt budget; the caller explicitly authorizes that possibly side-effecting rerun.</summary>
    public void Resume()
    {
        lock (_sync)
        {
            if (_snapshot.State == WorkflowState.Interrupted && !_started)
            {
                if (_store != null) throw new InvalidOperationException("Durable recovery requires WorkflowRecovery reconciliation before scheduler creation.");
                foreach (var task in _snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Interrupted))
                {
                    Move(task, WorkflowTaskState.Pending);
                    task.Attempts = 0;
                    task.Result = null;
                }
                Move(WorkflowState.Pending);
            }
            else Move(WorkflowState.Running);
            if (_ownsExecution) Commit();
            Signal();
        }
    }

    public void Cancel()
    {
        lock (_sync)
        {
            if (_ownsExecution && !_snapshot.CancellationRequested)
            {
                _snapshot.CancellationRequested = true;
                try { Commit(); } finally { _stop.Cancel(); Signal(); }
            }
            else { _stop.Cancel(); Signal(); }
        }
    }

    public async Task<WorkflowSnapshot> RunAsync(CancellationToken cancellationToken = default)
    {
        IDisposable? ownership = null;
        bool entered = false;
        try
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(WorkflowScheduler));
                if (_started || _ownsExecution || _snapshot.State != WorkflowState.Pending)
                    throw new InvalidOperationException("Run once; interrupted work requires explicit Resume first.");
                _ownsExecution = true;
                entered = true;
            }
            if (_store != null) ownership = _store.AcquireExecutionLease(_snapshot.Definition.Id);
            lock (_sync)
            {
                Commit(); // Revision validation happens under the execution lease, before any dispatch.
            }
            return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!entered) throw;
            _stop.Cancel();
            Task[] pending;
            lock (_sync) pending = _invocations.Cast<Task>().ToArray();
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { }
            throw;
        }
        finally
        {
            if (entered) lock (_sync) _ownsExecution = false;
            ownership?.Dispose();
        }
    }

    private async Task<WorkflowSnapshot> RunCoreAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WorkflowScheduler));
            if (_started || _snapshot.State != WorkflowState.Pending)
                throw new InvalidOperationException("Run once; interrupted work requires explicit Resume first.");
            _started = true;
            Move(WorkflowState.Running);
            Commit();
        }
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token))
        using (linked.Token.Register(() => { lock (_sync) Signal(); }))
        {
            var active = new Dictionary<string, Task<TaskExecutionResult>>(StringComparer.Ordinal);
            while (true)
            {
                Task wake;
                lock (_sync)
                {
                    if (_persistenceFailure != null) throw new System.IO.IOException("Workflow persistence failed; dispatch stopped.", _persistenceFailure);
                    if (linked.IsCancellationRequested && !_snapshot.CancellationRequested)
                    {
                        _snapshot.CancellationRequested = true;
                        Commit();
                    }
                    foreach (var pair in active.Where(p => p.Value.IsCompleted).ToList())
                    {
                        var task = _snapshot.Tasks.Single(t => t.Id == pair.Key);
                        task.Result = pair.Value.GetAwaiter().GetResult();
                        Move(task, linked.IsCancellationRequested ? WorkflowTaskState.Cancelled :
                            task.Result.Status == TaskResultStatus.Succeeded ? WorkflowTaskState.Succeeded : WorkflowTaskState.Failed);
                        active.Remove(pair.Key);
                        Commit(); // A result is durable before another iteration can release its dependencies.
                        TaskCompletionCommitted?.Invoke(task.Id);
                    }
                    bool blocked;
                    do
                    {
                        blocked = false;
                        foreach (var pending in _snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Pending))
                        {
                            var definition = _snapshot.Definition.Tasks.Single(t => t.Id == pending.Id);
                            if (linked.IsCancellationRequested) { Move(pending, WorkflowTaskState.Cancelled); blocked = true; }
                            else if (definition.Dependencies.Any(id => IsFailed(_snapshot.Tasks.Single(t => t.Id == id).State)))
                            { Move(pending, WorkflowTaskState.Blocked); blocked = true; }
                        }
                    }
                    while (blocked);
                    if (active.Count == 0 && _snapshot.Tasks.All(t => t.State != WorkflowTaskState.Pending))
                    {
                        if (_snapshot.State == WorkflowState.Paused) Move(WorkflowState.Running);
                        Move(linked.IsCancellationRequested ? WorkflowState.Cancelled :
                            _snapshot.Tasks.Any(t => t.State != WorkflowTaskState.Succeeded) ? WorkflowState.Failed :
                            _snapshot.Definition.Tasks.Any(t => t.RequiresVerification) &&
                            _snapshot.Definition.Tasks.Where(t => t.RequiresVerification).All(t => _snapshot.Tasks.Single(s => s.Id == t.Id).Result!.Verified)
                                 ? WorkflowState.Verified : WorkflowState.Unverified);
                        Commit();
                        return WorkflowSnapshot.Copy(_snapshot);
                    }
                    // Capture the gate signal before trying leases, so a release cannot be missed.
                    var gateChanged = SharedWorkspaceGate.Changed;
                    if (_snapshot.State == WorkflowState.Running && !linked.IsCancellationRequested)
                    {
                        foreach (var pending in _snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Pending).ToList())
                        {
                            if (active.Count >= Math.Min(_options.MaxConcurrency, _options.MaxActiveTasks)) break;
                            var definition = _snapshot.Definition.Tasks.Single(t => t.Id == pending.Id);
                            if (!definition.Dependencies.All(id => _snapshot.Tasks.Single(t => t.Id == id).State == WorkflowTaskState.Succeeded)) continue;
                            var role = _snapshot.Definition.Roles.Single(r => r.Role == definition.Role);
                            var lease = SharedWorkspaceGate.TryEnter(role.Access);
                            // Do not let later readers bypass an earlier ready writer and starve it.
                            if (lease == null) break;
                            Move(pending, WorkflowTaskState.Running);
                            pending.Attempts = 1;
                            var dependencies = definition.Dependencies.ToDictionary(id => id,
                                id => _store == null ? WorkflowSnapshot.Copy(_snapshot.Tasks.Single(t => t.Id == id).Result!) :
                                    _store.ReadResult(_snapshot.Definition.Id, _snapshot.Tasks.Single(t => t.Id == id).Result!), StringComparer.Ordinal);
                            // Task.Run prevents a synchronous adapter from blocking pause/cancel and the dispatch loop.
                            try { Commit(); }
                            catch { lease.Dispose(); throw; }
                            var invocation = Task.Run(() => ExecuteAsync(definition, pending, dependencies, lease, linked.Token));
                            active.Add(pending.Id, invocation);
                            _invocations.Add(invocation);
                        }
                    }
                    wake = Task.WhenAny(active.Values.Cast<Task>().Concat(new[] { _changed.Task, gateChanged }));
                }
                await wake.ConfigureAwait(false);
            }
        }
    }

    private async Task<TaskExecutionResult> ExecuteAsync(WorkflowTaskDefinition definition, WorkflowTaskSnapshot task,
        Dictionary<string, TaskExecutionResult> dependencies, IDisposable lease, CancellationToken cancellationToken)
    {
        using (lease)
        {
            for (int attempt = 1; attempt <= definition.MaxRetries + 1; attempt++)
            {
                if (cancellationToken.IsCancellationRequested)
                    return TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Task cancelled before execution.");
                if (task.RetryEligibleUtc.HasValue)
                {
                    var remaining = task.RetryEligibleUtc.Value - DateTime.UtcNow;
                    if (remaining > TimeSpan.Zero)
                    {
                        try { await Task.Delay(remaining, cancellationToken).ConfigureAwait(false); }
                        catch (OperationCanceledException) { return TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Task cancelled during durable retry backoff."); }
                    }
                    if (cancellationToken.IsCancellationRequested)
                        return TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Task cancelled during durable retry backoff.");
                }
                WorkflowAttempt execution;
                lock (_sync)
                {
                    if (cancellationToken.IsCancellationRequested || _snapshot.CancellationRequested)
                        return TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Task cancelled before attempt commit.");
                    if (task.History.Count >= 128) return TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Execution history limit reached; no further invocation was started.");
                    execution = new WorkflowAttempt { Number = task.History.Count + 1,
                        PreviousExecutionId = task.History.LastOrDefault()?.ExecutionId ?? "",
                        AgentId = definition.Role + ":" + definition.Id,
                        WorkflowId = _snapshot.Definition.Id, TaskId = task.Id, Role = definition.Role,
                        CheckpointId = _snapshot.CheckpointId, ParentTaskIds = definition.Dependencies.ToList(),
                        Metadata = _options.ExecutionMetadata.TryGetValue(task.Id, out var metadata) ? WorkflowSnapshot.Copy(metadata) : new WorkflowExecutionMetadata() };
                    task.History.Add(execution);
                    task.RetryEligibleUtc = null;
                    task.RetryAfterExecutionId = "";
                    task.Attempts = attempt; _snapshot.UpdatedUtc = DateTime.UtcNow;
                    Commit(); // Attempt identity must exist on disk before the executor can have side effects.
                }
                TaskExecutionResult result;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(definition.TimeoutSeconds));
                    try
                    {
                        var context = new TaskExecutionContext(_snapshot.Definition, definition, attempt, WorkflowSnapshot.Copy(dependencies), execution.ExecutionId);
                        result = await _executor.ExecuteAsync(context, timeout.Token).ConfigureAwait(false);
                        if (timeout.IsCancellationRequested)
                            result = TaskExecutionResult.Failure(cancellationToken.IsCancellationRequested ? TaskFailureKind.Permanent : TaskFailureKind.Timeout,
                                cancellationToken.IsCancellationRequested ? "Task cancelled." : "Task exceeded its timeout.");
                        else
                        {
                            if (result == null) throw new ArgumentException("Executor returned no result.");
                            result.Validate();
                            result = WorkflowSnapshot.Copy(result);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        result = TaskExecutionResult.Failure(cancellationToken.IsCancellationRequested ? TaskFailureKind.Permanent : TaskFailureKind.Timeout,
                            cancellationToken.IsCancellationRequested ? "Task cancelled." : "Task execution was cancelled or timed out.");
                    }
                    catch (ArgumentException) { result = TaskExecutionResult.Failure(TaskFailureKind.Validation, "Executor returned an invalid result or rejected its context."); }
                    catch (Exception) { result = TaskExecutionResult.Failure(TaskFailureKind.Permanent, "Executor failed; this failure is not automatically retried."); }
                }
                lock (_sync)
                {
                    if (_store != null) result = _store.PersistResult(_snapshot.Definition.Id, result);
                    execution.Result = WorkflowSnapshot.Copy(result);
                    WorkflowTransitions.Finish(execution, cancellationToken.IsCancellationRequested ? WorkflowAttemptState.Cancelled :
                        result.Status == TaskResultStatus.Succeeded ? WorkflowAttemptState.Succeeded : WorkflowAttemptState.Failed);
                    if (result.Status == TaskResultStatus.Failed && result.FailureKind == TaskFailureKind.Transient &&
                        !cancellationToken.IsCancellationRequested && task.History.Count < definition.MaxRetries + 1)
                    {
                        task.RetryEligibleUtc = DateTime.UtcNow.AddMilliseconds(_options.RetryBackoffMilliseconds);
                        task.RetryAfterExecutionId = execution.ExecutionId;
                    }
                    Commit();
                    if (task.RetryEligibleUtc.HasValue) RetryIntentCommitted?.Invoke(task.Id);
                }
                if (result.Status == TaskResultStatus.Succeeded || result.FailureKind != TaskFailureKind.Transient ||
                    task.History.Count >= definition.MaxRetries + 1 || attempt > definition.MaxRetries || cancellationToken.IsCancellationRequested)
                    return result;
            }
            throw new InvalidOperationException("Retry bound was exceeded.");
        }
    }

    private static bool IsFailed(WorkflowTaskState state) => state == WorkflowTaskState.Failed || state == WorkflowTaskState.Blocked || state == WorkflowTaskState.Cancelled;
    private void Commit()
    {
        if (_store == null) return;
        if (_persistenceFailure != null) throw new System.IO.IOException("Workflow persistence is unavailable.", _persistenceFailure);
        try
        {
            var checkpoint = WorkflowSnapshot.Copy(_snapshot);
            checkpoint.Version = 2;
            checkpoint.Revision = checked(_snapshot.Revision + 1);
            _snapshot.CheckpointId = _store.CreateCheckpoint(checkpoint);
            var saved = _store.SaveVersioned(_snapshot);
            _snapshot.Version = saved.Version;
            _snapshot.Revision = saved.Revision;
        }
        catch (Exception ex) { _persistenceFailure = ex; _stop.Cancel(); throw; }
    }
    private static TaskCompletionSource<bool> NewSignal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Signal() { var previous = _changed; _changed = NewSignal(); previous.TrySetResult(true); }
    private void Move(WorkflowState state)
    {
        WorkflowTransitions.Move(_snapshot, state);
    }
    private void Move(WorkflowTaskSnapshot task, WorkflowTaskState state)
    {
        WorkflowTransitions.Move(_snapshot, task, state);
    }
    public void Dispose()
    {
        lock (_sync) { if (_disposed) return; _disposed = true; }
        // Cancellation is not disposal of the workspace lease: it remains held until every adapter has stopped.
        Cancel();
    }
}
