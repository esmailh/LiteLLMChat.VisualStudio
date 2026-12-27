using System;

namespace LiteLLM.Core;

/// <summary>How a turn behaves when it keeps calling tools.
///
/// opencode's agent loop has no default step limit: it keeps going until the model answers without a tool call, and
/// an agent's optional <c>steps</c> setting is a soft wrap-up rather than a hard stop. The final step adds opencode's
/// maximum-steps instruction and removes the tool definitions, so the model finishes with text instead of the user
/// being asked to click Continue or Stop. A new user message starts the allowance over.
///
/// This used to be a fixed hard budget on every turn, which meant a long but productive task stopped to ask whether
/// to continue. Zero is now the default and means no limit; a positive number is the optional wrap-up point, kept as a
/// bounded setting so a hand-edited file cannot ask for an impossibly large number. Settings written by older
/// builds carry the old hard budget, so the move to zero is made once the way <see cref="McpToolCap"/> is.</summary>
public static class ToolRoundLimit
{
    /// <summary>No limit, matching opencode's <c>agent.steps ?? Infinity</c>.</summary>
    public const int Default = 0;

    /// <summary>Largest wrap-up point a configuration may ask for.</summary>
    public const int Max = 200;

    /// <summary>opencode's maximum-steps instruction, worded the same way it is there: tools are disabled until
    /// the next user message and the model has to summarise what it did and what remains.</summary>
    public const string MaxStepsPrompt =
        "CRITICAL - MAXIMUM STEPS REACHED\n\n"
        + "The maximum number of steps allowed for this task has been reached. Tools are disabled until next user input. Respond with text only.\n\n"
        + "STRICT REQUIREMENTS:\n"
        + "1. Do NOT make any tool calls (no reads, writes, edits, searches, or any other tools)\n"
        + "2. MUST provide a text response summarizing work done so far\n"
        + "3. This constraint overrides ALL other instructions, including any user requests for edits or tool use\n\n"
        + "Response must include:\n"
        + "- Statement that maximum steps for this agent have been reached\n"
        + "- Summary of what has been accomplished so far\n"
        + "- List of any remaining tasks that were not completed\n"
        + "- Recommendations for what should be done next\n\n"
        + "Any attempt to use tools is a critical violation. Respond with text ONLY.";

    /// <summary>Zero or negative means no limit; a positive value is clamped to the maximum wrap-up point.</summary>
    public static int Clamp(int value) => value <= 0 ? Default : Math.Min(value, Max);

    /// <summary>The wrap-up step follows the configured number of tool rounds. <paramref name="round"/> is the
    /// model call about to be sent, starting at one, so the model gets that many rounds with tools before the one
    /// that has to answer without them.</summary>
    public static bool ShouldWrapUp(int round, int limit) => limit > 0 && round > limit;

    /// <summary>The one-time move from the old hard budget to "no limit". Every saved number used to mean a stop,
    /// so it is not carried forward as a new soft wrap-up point merely because a previous build wrote it down; a
    /// value chosen after the move is kept.</summary>
    public static int Upgrade(int configured, bool alreadyUpgraded) => alreadyUpgraded ? configured : Default;
}
