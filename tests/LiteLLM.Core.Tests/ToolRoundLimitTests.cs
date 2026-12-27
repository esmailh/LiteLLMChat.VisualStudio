using LiteLLM.Core;
using Xunit;

namespace LiteLLM.Core.Tests;

/// <summary>opencode's loop has no default step cap and an optional <c>steps</c> setting is a wrap-up, not a hard
/// stop. These tests are about that behaviour: zero means no limit, a positive value adds opencode's maximum-steps
/// instruction to the next round, and the old hard budget saved by earlier builds is lifted once.</summary>
public sealed class ToolRoundLimitTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(25, 25)]
    [InlineData(9999, 200)]
    public void ClampKeepsAHandEditedSettingUsable(int stored, int expected) =>
        Assert.Equal(expected, ToolRoundLimit.Clamp(stored));

    [Fact]
    public void ZeroMeansNoLimitAndAPositiveValueWrapsUpAfterThatManyRounds()
    {
        Assert.False(ToolRoundLimit.ShouldWrapUp(1, 0));
        Assert.False(ToolRoundLimit.ShouldWrapUp(1000, 0));
        Assert.False(ToolRoundLimit.ShouldWrapUp(5, 5));
        Assert.True(ToolRoundLimit.ShouldWrapUp(6, 5));
    }

    [Fact]
    public void UpgradeLiftsTheOldHardBudgetOnceAndKeepsALaterChoice()
    {
        Assert.Equal(0, ToolRoundLimit.Upgrade(40, alreadyUpgraded: false));
        Assert.Equal(40, ToolRoundLimit.Upgrade(40, alreadyUpgraded: true));
        Assert.Equal(0, ToolRoundLimit.Upgrade(0, alreadyUpgraded: false));
    }

    [Fact]
    public void TheMaximumStepsInstructionJoinsTheSystemPromptOnlyWhenSupplied()
    {
        var plain = AgentPrompt.Instructions("agent", true, true);
        var wrapped = AgentPrompt.Instructions("agent", true, true, toolRoundNotice: ToolRoundLimit.MaxStepsPrompt);
        Assert.DoesNotContain("MAXIMUM STEPS REACHED", plain);
        Assert.Contains(ToolRoundLimit.MaxStepsPrompt, wrapped);
        Assert.EndsWith(ToolRoundLimit.MaxStepsPrompt, wrapped);

        var built = AgentPrompt.Build(new[] { new ChatMessage { Role = "user", Content = "hi" } }, null, "agent", false, true,
            toolRoundNotice: ToolRoundLimit.MaxStepsPrompt);
        Assert.Contains(ToolRoundLimit.MaxStepsPrompt, built[0].Content);
        Assert.Equal(2, built.Count);
    }
}
