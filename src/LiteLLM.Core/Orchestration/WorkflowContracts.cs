using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LiteLLM.Core.Orchestration;

public enum AgentRole { Planner, Researcher, Implementer, Reviewer, Tester, SecurityReviewer, Documentation }
public enum WorkspaceAccess { ReadOnly, Write }
public enum WorkflowState { Pending, Running, Paused, Interrupted, Verified, Unverified, Failed, Cancelled }
public enum WorkflowTaskState { Pending, Running, Succeeded, Failed, Cancelled, Blocked, Interrupted }
public enum TaskResultStatus { Succeeded, Failed }
public enum TaskFailureKind { None, Transient, Permanent, Validation, Timeout, Interrupted }
public enum FindingSeverity { Information, Warning, Error }

public sealed class AgentRoleDefinition
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Description { get; set; } = "";
    public string PreferredModel { get; set; } = "";
    public List<string> AllowedTools { get; set; } = new List<string>();
    public List<string> Skills { get; set; } = new List<string>();
    public List<string> Capabilities { get; set; } = new List<string>();
    public string OutputContract { get; set; } = "Return a validated task result with summary, evidence and findings.";
    public int MaxToolCalls { get; set; } = 64;
    public int MaxContextTokens { get; set; } = 32000;
    public AgentRole Role { get; set; }
    public string Instructions { get; set; } = "";
    public WorkspaceAccess Access { get; set; }

    public static List<AgentRoleDefinition> Defaults() => new List<AgentRoleDefinition>
    {
        new AgentRoleDefinition { Role = AgentRole.Planner, Instructions = "Plan bounded tasks and dependencies; do not change files." },
        new AgentRoleDefinition { Role = AgentRole.Researcher, Instructions = "Gather source-backed evidence; do not change files." },
        new AgentRoleDefinition { Role = AgentRole.Implementer, Access = WorkspaceAccess.Write, Instructions = "Implement the assigned change only; preserve unrelated work." },
        new AgentRoleDefinition { Role = AgentRole.Reviewer, Instructions = "Review the assigned changes and return actionable findings; do not change files." },
        new AgentRoleDefinition { Role = AgentRole.Tester, Access = WorkspaceAccess.Write, Instructions = "Run the assigned verification and report actual evidence, never assumed success." },
        new AgentRoleDefinition { Role = AgentRole.SecurityReviewer, Instructions = "Review defensive security properties and report actionable findings; do not change files." },
        new AgentRoleDefinition { Role = AgentRole.Documentation, Access = WorkspaceAccess.Write, Instructions = "Document the assigned behavior using verified source evidence; preserve unrelated work." }
    };
}

public sealed class WorkflowTaskDefinition
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Instructions { get; set; } = "";
    public AgentRole Role { get; set; }
    public List<string> Dependencies { get; set; } = new List<string>();
    public bool RequiresVerification { get; set; }
    public int TimeoutSeconds { get; set; } = 300;
    public int MaxRetries { get; set; }
}

public sealed class WorkflowDefinition
{
    public const int MaxTasks = 128;
    public const int MaxTextChars = 32000;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Goal { get; set; } = "";
    public List<AgentRoleDefinition> Roles { get; set; } = AgentRoleDefinition.Defaults();
    public List<WorkflowTaskDefinition> Tasks { get; set; } = new List<WorkflowTaskDefinition>();

    public void Validate()
    {
        CheckText(Id, nameof(Id), 100);
        CheckText(Goal, nameof(Goal), MaxTextChars);
        if (Tasks == null || Tasks.Count < 1 || Tasks.Count > MaxTasks)
            throw new ArgumentException("A workflow must contain between 1 and 128 tasks.");
        if (Roles == null || Roles.Count < 1 || Roles.Count > 7 || Roles.Any(r => r == null) ||
            Roles.Select(r => r.Role).Distinct().Count() != Roles.Count)
            throw new ArgumentException("Role definitions must be nonempty and have unique roles.");
        foreach (var role in Roles)
        {
            if (!Enum.IsDefined(typeof(AgentRole), role.Role) || !Enum.IsDefined(typeof(WorkspaceAccess), role.Access))
                throw new ArgumentException("Unknown role or workspace access.");
            CheckText(role.Instructions, "Role instructions", MaxTextChars);
            if (role.Id == null || role.Id.Length > 100 || role.DisplayName == null || role.DisplayName.Length > 200 ||
                role.Description == null || role.Description.Length > 4000 || role.PreferredModel == null || role.PreferredModel.Length > 200 ||
                role.OutputContract == null || role.OutputContract.Length > 4000 || role.MaxToolCalls < 1 || role.MaxToolCalls > 1000 ||
                role.MaxContextTokens < 1000 || role.MaxContextTokens > 2000000)
                throw new ArgumentException("Invalid role metadata or execution budgets.");
            foreach (var list in new[] { role.AllowedTools, role.Skills, role.Capabilities })
            {
                if (list == null || list.Count > 128) throw new ArgumentException("Role lists are bounded to 128 entries.");
                foreach (var item in list) CheckText(item, "Role list entry", 500);
            }
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in Tasks)
        {
            if (task == null) throw new ArgumentException("A task cannot be null.");
            CheckText(task.Id, "Task id", 100);
            CheckText(task.Title, "Task title", 500);
            CheckText(task.Instructions, "Task instructions", MaxTextChars);
            if (!ids.Add(task.Id)) throw new ArgumentException("Duplicate task id: " + task.Id);
            if (!Enum.IsDefined(typeof(AgentRole), task.Role) || !Roles.Any(r => r.Role == task.Role)) throw new ArgumentException("Unknown or undefined task role.");
            if (task.TimeoutSeconds < 1 || task.TimeoutSeconds > 86400 || task.MaxRetries < 0 || task.MaxRetries > 3)
                throw new ArgumentException("Timeout must be 1..86400 seconds and retries 0..3.");
            if (task.Dependencies == null || task.Dependencies.Count > MaxTasks ||
                task.Dependencies.Distinct(StringComparer.Ordinal).Count() != task.Dependencies.Count)
                throw new ArgumentException("Invalid or duplicate dependencies.");
        }
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in Tasks)
            if (task.Dependencies.Any(d => d == null || !ids.Contains(d) || d == task.Id))
                throw new ArgumentException("A dependency must name another task in this workflow.");
        while (completed.Count < Tasks.Count)
        {
            var ready = Tasks.Where(t => !completed.Contains(t.Id) && t.Dependencies.All(completed.Contains)).ToList();
            if (ready.Count == 0) throw new ArgumentException("Task dependencies contain a cycle.");
            foreach (var task in ready) completed.Add(task.Id);
        }
    }

    internal static void CheckText(string? value, string name, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value) || value!.Length > maximum)
            throw new ArgumentException(name + " is required and must be at most " + maximum + " characters.");
    }
}

public sealed class WorkflowSchedulerOptions
{
    public int MaxConcurrency { get; set; } = 4;
    public int MaxActiveTasks { get; set; } = 8;
    public int RetryBackoffMilliseconds { get; set; } = 1000;
    public Dictionary<string, WorkflowExecutionMetadata> ExecutionMetadata { get; set; } = new Dictionary<string, WorkflowExecutionMetadata>(StringComparer.Ordinal);
    internal void Validate()
    {
        if (MaxConcurrency < 1 || MaxConcurrency > 32 || MaxActiveTasks < MaxConcurrency || MaxActiveTasks > 128)
            throw new ArgumentException("Concurrency must be 1..32 and active tasks must be between concurrency and 128.");
        if (RetryBackoffMilliseconds < 0 || RetryBackoffMilliseconds > 3600000) throw new ArgumentException("Retry backoff must be 0..3600000 milliseconds.");
        if (ExecutionMetadata == null || ExecutionMetadata.Count > 128 || ExecutionMetadata.Any(p => p.Value == null ||
            p.Value.Backend == null || p.Value.Backend.Length > 200 || p.Value.Model == null || p.Value.Model.Length > 500 || p.Value.Mode == null || p.Value.Mode.Length > 100))
            throw new ArgumentException("Invalid non-secret execution metadata.");
    }
}

public sealed class TaskFinding
{
    public FindingSeverity Severity { get; set; }
    public string Message { get; set; } = "";
    public string File { get; set; } = "";
    public int? Line { get; set; }
}

public sealed class TaskExecutionResult
{
    public string ArtifactId { get; set; } = "";
    public string ArtifactDigest { get; set; } = "";
    public TaskResultStatus Status { get; set; }
    public TaskFailureKind FailureKind { get; set; }
    public string Summary { get; set; } = "";
    public bool Verified { get; set; }
    public List<string> Evidence { get; set; } = new List<string>();
    public List<TaskFinding> Findings { get; set; } = new List<TaskFinding>();

    public void Validate()
    {
        if (ArtifactId == null || ArtifactDigest == null || (ArtifactId.Length == 0 ? ArtifactDigest.Length != 0 :
            !Guid.TryParseExact(ArtifactId, "N", out _) || ArtifactDigest.Length != 44)) throw new ArgumentException("Invalid artifact reference.");
        WorkflowDefinition.CheckText(Summary, "Result summary", WorkflowDefinition.MaxTextChars);
        if (!Enum.IsDefined(typeof(TaskResultStatus), Status) || !Enum.IsDefined(typeof(TaskFailureKind), FailureKind) ||
            (Status == TaskResultStatus.Succeeded) != (FailureKind == TaskFailureKind.None))
            throw new ArgumentException("Result status and failure kind disagree.");
        if (Evidence == null || Evidence.Count > 64 || Findings == null || Findings.Count > 128)
            throw new ArgumentException("Result evidence or findings exceed their bounds.");
        foreach (var evidence in Evidence) WorkflowDefinition.CheckText(evidence, "Evidence", 4000);
        foreach (var finding in Findings)
        {
            if (finding == null || !Enum.IsDefined(typeof(FindingSeverity), finding.Severity) ||
                finding.File == null || finding.File.Length > 2000 || finding.Line < 1)
                throw new ArgumentException("Invalid finding.");
            WorkflowDefinition.CheckText(finding.Message, "Finding", 4000);
        }
        if (Verified && (Status != TaskResultStatus.Succeeded || Evidence.Count == 0 || Findings.Any(f => f.Severity == FindingSeverity.Error)))
            throw new ArgumentException("Verification requires success, evidence and no error findings.");
    }

    public static TaskExecutionResult Failure(TaskFailureKind kind, string summary) =>
        new TaskExecutionResult { Status = TaskResultStatus.Failed, FailureKind = kind, Summary = summary };
}

/// <summary>One isolated invocation. Adapters must enforce Access in their actual tool policy, not only in a prompt.
/// Cancellation is cooperative: an adapter must not return before its tools and child work have stopped.</summary>
public interface IWorkflowTaskExecutor
{
    Task<TaskExecutionResult> ExecuteAsync(TaskExecutionContext context, CancellationToken cancellationToken);
}

public sealed class TaskExecutionContext
{
    public string WorkflowId { get; }
    public string TaskId { get; }
    public string Goal { get; }
    public string Instructions { get; }
    public string RoleInstructions { get; }
    public AgentRole Role { get; }
    public WorkspaceAccess Access { get; }
    public int Attempt { get; }
    public string ExecutionId { get; }
    public AgentRoleDefinition RoleDefinition { get; }
    public IReadOnlyDictionary<string, TaskExecutionResult> DependencyResults { get; }

    internal TaskExecutionContext(WorkflowDefinition workflow, WorkflowTaskDefinition task, int attempt,
        IDictionary<string, TaskExecutionResult> results, string executionId = "")
    {
        WorkflowId = workflow.Id;
        TaskId = task.Id;
        Goal = workflow.Goal;
        Instructions = task.Instructions;
        var role = workflow.Roles.Single(r => r.Role == task.Role);
        RoleInstructions = role.Instructions;
        Role = role.Role;
        Access = role.Access;
        Attempt = attempt;
        ExecutionId = executionId;
        RoleDefinition = WorkflowSnapshot.Copy(role);
        DependencyResults = new System.Collections.ObjectModel.ReadOnlyDictionary<string, TaskExecutionResult>(results);
    }
}

public static class WorkflowTransitions
{
    public static bool CanTransition(WorkflowAttemptState from, WorkflowAttemptState to) =>
        from == WorkflowAttemptState.Running && (to == WorkflowAttemptState.Succeeded || to == WorkflowAttemptState.Failed ||
            to == WorkflowAttemptState.Cancelled || to == WorkflowAttemptState.Interrupted);

    public static void Finish(WorkflowAttempt attempt, WorkflowAttemptState to)
    {
        if (!CanTransition(attempt.State, to)) throw new InvalidOperationException("Invalid attempt transition: " + attempt.State + " -> " + to);
        attempt.State = to;
        attempt.EndedUtc = DateTime.UtcNow;
    }

    public static bool CanRecover(WorkflowTaskState from, WorkflowTaskState to, bool explicitRetry) =>
        explicitRetry ? (from == WorkflowTaskState.Failed || from == WorkflowTaskState.Blocked) && to == WorkflowTaskState.Pending :
        CanTransition(from, to) || (from == WorkflowTaskState.Interrupted && to == WorkflowTaskState.Cancelled);

    public static bool CanRecover(WorkflowState from, WorkflowState to, bool explicitRetry) =>
        explicitRetry ? from == WorkflowState.Failed && to == WorkflowState.Pending :
        CanTransition(from, to) || (from == WorkflowState.Pending && to == WorkflowState.Pending);

    public static void Move(WorkflowSnapshot snapshot, WorkflowState to, bool recovery = false, bool explicitRetry = false)
    {
        if (!(recovery ? CanRecover(snapshot.State, to, explicitRetry) : CanTransition(snapshot.State, to)))
            throw new InvalidOperationException("Invalid workflow transition: " + snapshot.State + " -> " + to);
        snapshot.State = to;
        snapshot.UpdatedUtc = DateTime.UtcNow;
    }

    public static void Move(WorkflowSnapshot snapshot, WorkflowTaskSnapshot task, WorkflowTaskState to, bool recovery = false, bool explicitRetry = false)
    {
        if (!snapshot.Tasks.Contains(task)) throw new InvalidOperationException("Task does not belong to this workflow.");
        if (!(recovery ? CanRecover(task.State, to, explicitRetry) : CanTransition(task.State, to)))
            throw new InvalidOperationException("Invalid task transition: " + task.State + " -> " + to);
        task.State = to;
        snapshot.UpdatedUtc = DateTime.UtcNow;
    }

    public static bool CanTransition(WorkflowTaskState from, WorkflowTaskState to) =>
        (from == WorkflowTaskState.Pending && (to == WorkflowTaskState.Running || to == WorkflowTaskState.Cancelled || to == WorkflowTaskState.Blocked)) ||
        (from == WorkflowTaskState.Running && (to == WorkflowTaskState.Succeeded || to == WorkflowTaskState.Failed || to == WorkflowTaskState.Cancelled || to == WorkflowTaskState.Interrupted)) ||
        (from == WorkflowTaskState.Interrupted && to == WorkflowTaskState.Pending);

    public static bool CanTransition(WorkflowState from, WorkflowState to) =>
        (from == WorkflowState.Pending && (to == WorkflowState.Running || to == WorkflowState.Cancelled)) ||
        (from == WorkflowState.Running && (to == WorkflowState.Paused || to == WorkflowState.Interrupted || to == WorkflowState.Verified ||
            to == WorkflowState.Unverified || to == WorkflowState.Failed || to == WorkflowState.Cancelled)) ||
        (from == WorkflowState.Paused && (to == WorkflowState.Running || to == WorkflowState.Cancelled || to == WorkflowState.Interrupted)) ||
        (from == WorkflowState.Interrupted && (to == WorkflowState.Pending || to == WorkflowState.Cancelled));
}
