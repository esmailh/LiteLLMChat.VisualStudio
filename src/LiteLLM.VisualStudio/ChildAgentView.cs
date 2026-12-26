using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LiteLLM.Core;

namespace LiteLLM.VisualStudio;

/// <summary>Child transcripts never enter the parent's history or mutate its active conversation.</summary>
internal sealed class ChildAgentView : IAgentView
{
    private readonly IAgentView _parent;
    private readonly string? _root;
    private readonly string _label;
    public List<ChatMessage> History { get; } = new List<ChatMessage>();
    public ChatTurnState? ActiveTurn { get; }
    public HttpExchange? LastExchange { get; set; }
    public string Mode => "plan";
    private string _phase = "";
    public string Phase { get => _phase; set { _phase = value; } }
    public int Streamed { get; set; }
    public string Status { get; set; } = "";

    internal ChildAgentView(IAgentView parent, string? root, string label, string prompt, string modelKey)
    {
        _parent = parent; _root = root; _label = label;
        ActiveTurn = new ChatTurnState { ModelKey = modelKey, StartedUtc = DateTime.UtcNow, Status = ChatTurnStatus.Streaming };
        var message = new ChatMessage { Role = "user", Content = prompt };
        History.Add(message);
        ActiveTurn.Messages.Add(ChatStateLimits.CopyMessage(message));
    }

    public void RefreshAgentPlan() { }
    public Bubble AddAssistantBubble(string status) => new Bubble();
    public void SetContent(Bubble bubble, ChatMessage message) { bubble.Message = message; }
    public void FinishStatus(Bubble bubble) { }
    public void AddToolNote(string name, string summary, bool ok, HttpExchange? exchange, string? detail, AppliedEdit? edit) =>
        _parent.AddToolNote(name, _label + " · " + summary, ok, null, null, null);
    public void AddCompactionNote(CompactionReport report) { }
    public void AddUndoAllNote(IReadOnlyList<AppliedEdit> edits) => throw new InvalidOperationException("A read-only child cannot own edits.");
    public Task<bool> AskToContinueAsync(int limit, int raised, CancellationToken token) => Task.FromResult(false);
    public Task InvokeAsync(Action action) => _parent.InvokeAsync(action);
    public Task<string?> SolutionRootAsync() => Task.FromResult(_root);
    public string? ReadAttachedText(string path) => null;
    public void SaveSession() { }
}
