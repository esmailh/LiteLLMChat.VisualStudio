using System.Windows.Controls;
using LiteLLM.Core;

namespace LiteLLM.VisualStudio;

/// <summary>One rendered message: the card, its content panel, and — while the turn runs — the live status line at
/// its foot. It lives beside the view interface rather than inside the chat window because the agent loop holds
/// one between rounds and must be able to name it without knowing what draws it.</summary>
internal sealed class Bubble
{
    internal Border Border = null!;
    internal StackPanel Body = null!;
    internal StackPanel? Live;
    internal TextBlock? Status;
    internal ProgressBar? Bar;
    internal ChatMessage? Message;
    internal HttpExchange? Exchange;
    /// <summary>The cheap plain-text element shown while a reply streams. Replaced by the full markdown
    /// render when the round finishes; kept on the bubble so a chunk updates one TextBlock instead of
    /// rebuilding the whole rich document.</summary>
    internal TextBlock? StreamView;
    /// <summary>True once the bubble was drawn by the streaming path, so <c>FinishStatus</c> knows it
    /// owes the user the full markdown render (links, bold, code blocks, selection) at completion.</summary>
    internal bool NeedsFinalRender;
    /// <summary>The bubble's in-progress incremental render, or null. Clearing it cancels that job without
    /// cancelling another bubble's render, which a shared counter could not tell apart.</summary>
    internal object? RenderJob;
}
