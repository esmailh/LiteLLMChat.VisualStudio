using System;

namespace LiteLLM.Core.Orchestration;

public enum WorkflowAttemptState { Running, Succeeded, Failed, Cancelled, Interrupted }

/// <summary>One invocation, retained across retries and recovery. No provider credentials or tool replay data.</summary>
public sealed class WorkflowAttempt
{
    public string ExecutionId { get; set; } = Guid.NewGuid().ToString("N");
    public string PreviousExecutionId { get; set; } = "";
    public string AgentId { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string CheckpointId { get; set; } = "";
    public System.Collections.Generic.List<string> ParentTaskIds { get; set; } = new System.Collections.Generic.List<string>();
    public AgentRole Role { get; set; }
    public WorkflowExecutionMetadata Metadata { get; set; } = new WorkflowExecutionMetadata();
    public int Number { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EndedUtc { get; set; }
    public WorkflowAttemptState State { get; set; }
    public TaskExecutionResult? Result { get; set; }
}
