using System;

namespace LiteLLM.Core.Orchestration;

public sealed class WorkflowCheckpoint
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public string WorkflowId { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string Payload { get; set; } = "";
    public string Digest { get; set; } = "";
}
