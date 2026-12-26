namespace LiteLLM.Core.Orchestration;

/// <summary>Non-secret adapter identity captured before invocation; never stores endpoint credentials.</summary>
public sealed class WorkflowExecutionMetadata
{
    public string Backend { get; set; } = "";
    public string Model { get; set; } = "";
    public string Mode { get; set; } = "";
}
