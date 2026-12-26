using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using LiteLLM.Core.Orchestration;
using Newtonsoft.Json;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class WorkflowProcessCrashTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    public void TerminatedProcessReleasesLeaseButNeverAutoResumesItsRunningTask(bool afterParentCompletion, bool beforeDependent = false, bool retryBackoff = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "workflow-process-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var eventName = "Local\\workflow-test-" + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        Process? process = null;
        try
        {
            string Quote(string value) => "'" + value.Replace("'", "''") + "'";
            var core = typeof(WorkflowScheduler).Assembly.Location;
            var json = typeof(JsonConvert).Assembly.Location;
            var code = @"
using System;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core.Orchestration;
public sealed class CrashExecutor : IWorkflowTaskExecutor {
 public Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken token) {
  if (Environment.GetEnvironmentVariable(""WORKFLOW_RESUME"") == ""yes"") {
   if (context.TaskId != (Environment.GetEnvironmentVariable(""WORKFLOW_RETRY"") == ""yes"" ? ""a"" : ""b"")) throw new InvalidOperationException(""Unexpected task scheduled"");
   return Task.FromResult(new TaskExecutionResult { Summary = ""Fresh process recovered child"" });
  }
  if (Environment.GetEnvironmentVariable(""WORKFLOW_RETRY"") == ""yes"")
   return Task.FromResult(TaskExecutionResult.Failure(TaskFailureKind.Transient, ""Retryable network failure""));
  if (Environment.GetEnvironmentVariable(""WORKFLOW_AFTER_PARENT"") == ""yes"" && context.TaskId == ""a"")
   return Task.FromResult(new TaskExecutionResult { Summary = ""Durable parent"" });
  EventWaitHandle.OpenExisting(Environment.GetEnvironmentVariable(""WORKFLOW_EVENT"")).Set();
  Thread.Sleep(Timeout.Infinite);
  return Task.FromResult(new TaskExecutionResult { Summary = ""unreachable"" });
 }
 public static void Run() {
  string directory = Environment.GetEnvironmentVariable(""WORKFLOW_DIRECTORY"");
  if (Environment.GetEnvironmentVariable(""WORKFLOW_RESUME"") == ""yes"") {
   var store = new WorkflowStore(directory);
   var prepared = new WorkflowRecovery(store).PrepareResume(""crash"", directory, ""chat"", false);
   using (var resumed = new WorkflowScheduler(prepared, new CrashExecutor(), null, store))
    resumed.RunAsync().GetAwaiter().GetResult();
   return;
  }
  var definition = new WorkflowDefinition { Id = ""crash"", Goal = ""Real termination"" };
  definition.Tasks.Add(new WorkflowTaskDefinition { Id = ""a"", Title = ""Inspect"", Instructions = ""Inspect"", Role = AgentRole.Researcher });
  if (Environment.GetEnvironmentVariable(""WORKFLOW_RETRY"") == ""yes"") definition.Tasks[0].MaxRetries = 1;
  if (Environment.GetEnvironmentVariable(""WORKFLOW_AFTER_PARENT"") == ""yes"") {
   var child = new WorkflowTaskDefinition { Id = ""b"", Title = ""Follow"", Instructions = ""Inspect"", Role = AgentRole.Researcher, MaxRetries = 1 };
   child.Dependencies.Add(""a""); definition.Tasks.Add(child);
  }
  var snapshot = WorkflowSnapshot.Create(definition);
  snapshot.WorkspaceRoot = directory; snapshot.ConversationId = ""chat"";
  using (var scheduler = new WorkflowScheduler(snapshot, new CrashExecutor(), new WorkflowSchedulerOptions { RetryBackoffMilliseconds = 3000 }, new WorkflowStore(directory))) {
   if (Environment.GetEnvironmentVariable(""WORKFLOW_RETRY"") == ""yes"")
    scheduler.RetryIntentCommitted += id => { EventWaitHandle.OpenExisting(Environment.GetEnvironmentVariable(""WORKFLOW_EVENT"")).Set(); Thread.Sleep(Timeout.Infinite); };
   if (Environment.GetEnvironmentVariable(""WORKFLOW_BEFORE_DEPENDENT"") == ""yes"")
    scheduler.TaskCompletionCommitted += id => {
     if (id == ""a"") { EventWaitHandle.OpenExisting(Environment.GetEnvironmentVariable(""WORKFLOW_EVENT"")).Set(); Thread.Sleep(Timeout.Infinite); }
    };
   scheduler.RunAsync().GetAwaiter().GetResult();
  }
 }
}";
            var command = "$ErrorActionPreference='Stop'\n[Reflection.Assembly]::LoadFrom(" + Quote(json) + ") | Out-Null\n" +
                "[Reflection.Assembly]::LoadFrom(" + Quote(core) + ") | Out-Null\n" +
                "Add-Type -TypeDefinition @'\n" + code + "\n'@ -ReferencedAssemblies @(" + Quote(core) + "," + Quote(json) + ",'System.Core.dll')\n[CrashExecutor]::Run()";
            var script = Path.Combine(directory, "child.ps1");
            File.WriteAllText(script, command, Encoding.UTF8);
            var start = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\"") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.EnvironmentVariables["WORKFLOW_DIRECTORY"] = directory;
            start.EnvironmentVariables["WORKFLOW_EVENT"] = eventName;
            start.EnvironmentVariables["WORKFLOW_AFTER_PARENT"] = afterParentCompletion ? "yes" : "no";
            start.EnvironmentVariables["WORKFLOW_BEFORE_DEPENDENT"] = beforeDependent ? "yes" : "no";
            start.EnvironmentVariables["WORKFLOW_RETRY"] = retryBackoff ? "yes" : "no";
            process = Process.Start(start)!;
            Assert.True(ready.WaitOne(TimeSpan.FromSeconds(30)), "Child did not reach persisted execution boundary.");
            var before = new WorkflowStore(directory).LoadLastValid("crash", out _);
            Assert.Equal(afterParentCompletion ? WorkflowTaskState.Succeeded : WorkflowTaskState.Running, before.Tasks[0].State);
            Assert.Single(before.Tasks[0].History);
            process.Kill(); Assert.True(process.WaitForExit(10000));
            if (retryBackoff)
            {
                Assert.NotNull(before.Tasks[0].RetryEligibleUtc);
                Assert.Equal(WorkflowAttemptState.Failed, before.Tasks[0].History[0].State);
                var previousAttempt = JsonConvert.SerializeObject(before.Tasks[0].History[0]);
                start.EnvironmentVariables["WORKFLOW_RESUME"] = "yes";
                using (var fresh = Process.Start(start)!)
                {
                    Assert.True(fresh.WaitForExit(30000)); Assert.Equal(0, fresh.ExitCode);
                }
                var retried = new WorkflowStore(directory).Load("crash")!;
                Assert.Equal(WorkflowState.Unverified, retried.State);
                Assert.Equal(2, retried.Tasks[0].History.Count);
                Assert.Equal(previousAttempt, JsonConvert.SerializeObject(retried.Tasks[0].History[0]));
                Assert.True(retried.Tasks[0].History[1].StartedUtc >= before.Tasks[0].RetryEligibleUtc);
                Assert.NotEqual(retried.Tasks[0].History[0].ExecutionId, retried.Tasks[0].History[1].ExecutionId);
                Assert.Throws<InvalidOperationException>(() => new WorkflowRecovery(new WorkflowStore(directory)).PrepareResume("crash", directory, "chat", false));
                return;
            }
            var recovered = new WorkflowRecovery(new WorkflowStore(directory)).Inspect("crash", directory, "chat");
            Assert.Empty(recovered.Warning);
            Assert.Equal(afterParentCompletion ? TaskRecoveryClassification.AlreadyCompleted : TaskRecoveryClassification.RequiresReconciliation, recovered.Tasks[0].Classification);
            if (afterParentCompletion) Assert.Equal(beforeDependent ? TaskRecoveryClassification.SafeToResume : TaskRecoveryClassification.RequiresReconciliation, recovered.Tasks[1].Classification);
            if (!beforeDependent) Assert.Throws<InvalidOperationException>(() => new WorkflowRecovery(new WorkflowStore(directory)).PrepareResume("crash", directory, "chat", false));
            if (beforeDependent) Assert.Empty(before.Tasks[1].History);
            using (new WorkflowStore(directory).AcquireExecutionLease("crash")) { }
            var interrupted = new WorkflowStore(directory).Load("crash")!;
            Assert.Equal(afterParentCompletion ? WorkflowTaskState.Succeeded : WorkflowTaskState.Interrupted, interrupted.Tasks[0].State);
            Assert.Equal(afterParentCompletion ? WorkflowAttemptState.Succeeded : WorkflowAttemptState.Interrupted, interrupted.Tasks[0].History[0].State);
            if (afterParentCompletion)
            {
                if (beforeDependent)
                {
                    start.EnvironmentVariables["WORKFLOW_RESUME"] = "yes";
                    using (var fresh = Process.Start(start)!)
                    {
                        Assert.True(fresh.WaitForExit(30000), "Fresh recovery process did not finish.");
                        Assert.Equal(0, fresh.ExitCode);
                    }
                    var recoveredFinal = new WorkflowStore(directory).Load("crash")!;
                    Assert.Equal(WorkflowState.Unverified, recoveredFinal.State);
                    Assert.Single(recoveredFinal.Tasks[0].History);
                    Assert.Single(recoveredFinal.Tasks[1].History);
                    Assert.Equal("Fresh process recovered child", recoveredFinal.Tasks[1].Result!.Summary);
                    Assert.Throws<InvalidOperationException>(() => new WorkflowRecovery(new WorkflowStore(directory)).PrepareResume("crash", directory, "chat", false));
                    return;
                }
                var prepared = new WorkflowRecovery(new WorkflowStore(directory)).PrepareResume("crash", directory, "chat", true);
                var executor = new ResumeExecutor();
                using (var scheduler = new WorkflowScheduler(prepared, executor, store: new WorkflowStore(directory)))
                    Assert.Equal(WorkflowState.Unverified, scheduler.RunAsync().GetAwaiter().GetResult().State);
                Assert.Equal("b", executor.OnlyTask);
                var final = new WorkflowStore(directory).Load("crash")!;
                Assert.Single(final.Tasks[0].History);
                Assert.Equal(2, final.Tasks[1].History.Count);
                Assert.Throws<InvalidOperationException>(() => new WorkflowRecovery(new WorkflowStore(directory)).PrepareResume("crash", directory, "chat", false));
            }
        }
        finally
        {
            if (process != null) { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } process.Dispose(); }
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private sealed class ResumeExecutor : IWorkflowTaskExecutor
    {
        public string OnlyTask = "";
        public System.Threading.Tasks.Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken token)
        {
            Assert.Equal("", OnlyTask); OnlyTask = context.TaskId;
            return System.Threading.Tasks.Task.FromResult(new TaskExecutionResult { Summary = "Reconciled child" });
        }
    }
}
