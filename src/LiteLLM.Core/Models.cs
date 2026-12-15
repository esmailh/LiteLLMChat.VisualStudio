using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

public sealed class ServerConfiguration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Local LiteLLM";
    public string BaseUrl { get; set; } = "http://localhost:4000";
    public bool Enabled { get; set; } = true;
    public string ProtectedApiKey { get; set; } = "";
    /// <summary>Transport used by this connection. Existing settings are OpenAI-compatible.</summary>
    public string Provider { get; set; } = "OpenAI Compatible";
    public string Organization { get; set; } = "";
    public string Deployment { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    /// <summary>Optional OpenCode provider-entry JSON: provider settings, headers and body, plus per-model
    /// settings, headers, body, reasoning capabilities and variants. Parsed by <see cref="ServerModelConfig"/>.</summary>
    public string ModelConfigJson { get; set; } = "";
}
/// <summary>Where conversations are copied to, and how that repository authenticates. The token is stored
/// DPAPI-protected and never written in the clear; authentication mode <c>credential</c> uses whatever Git for
/// Windows has already stored, which is the default so no secret has to be handled at all.</summary>
public sealed class SessionSyncSettings
{
    public string RepositoryUrl { get; set; } = "";
    /// <summary>Empty means "create a timestamped branch on the next push". After a push the branch that was
    /// actually written is kept here, so pull can address it without retyping.</summary>
    public string Branch { get; set; } = "";
    /// <summary><c>credential</c>, <c>token</c> or <c>ssh</c>.</summary>
    public string Authentication { get; set; } = SessionSyncAuthModes.Credential;
    /// <summary>Only read in token mode. GitHub accepts any non-empty name; GitLab accepts the account name or
    /// <c>oauth2</c>.</summary>
    public string Username { get; set; } = "x-access-token";
    public string ProtectedToken { get; set; } = "";
    /// <summary>Also copy conversations from solutions other than the one that is open.</summary>
    public bool IncludeAllSolutions { get; set; }
    public int TimeoutSeconds { get; set; } = 300;
    /// <summary>The last branch a push wrote, and when. Shown in the Dashboard so a branch created for one push can
    /// be found again; it is not an instruction.</summary>
    public string LastBranch { get; set; } = "";
    public string LastPushUtc { get; set; } = "";
}

public sealed class UserSettings
{
    public List<ServerConfiguration> Servers { get; set; } = new List<ServerConfiguration>();
    public List<string> DisabledModelKeys { get; set; } = new List<string>();
    public string SelectedModelKey { get; set; } = "";
    public string ClaudeExecutable { get; set; } = "claude";
    public string ClaudeAllowedTools { get; set; } = "Read,Glob,Grep";
    public string ClaudeDisallowedTools { get; set; } = "WebFetch,WebSearch";
    public int RequestTimeoutSeconds { get; set; } = 120;
    /// <summary>How many times a streamed answer the server cut off is asked to continue. Each attempt is a
    /// whole new request, so this is also the most extra requests one dropped connection can cost; zero keeps
    /// the partial answer but does not ask for the rest.</summary>
    public int StreamResumeAttempts { get; set; } = 2;
    public bool EnableStreaming { get; set; } = true;
    public int MaxTokens { get; set; } = 8192;
    public double Temperature { get; set; } = .2;
    public bool ShowReasoning { get; set; } = true;
    public bool EnableToolCalling { get; set; } = true;
    /// <summary>Approval policy selected in the chat composer. "default" observes the individual edit and command
    /// confirmation settings; "allowAll" permits all enabled tools without approval.</summary>
    public string PermissionMode { get; set; } = "default";
    /// <summary>Whether the agent may change files. On by default: a chat that can read a solution but never correct
    /// it answers every request to fix something with a snippet to paste, which is the report this setting answers.</summary>
    public bool EnableFileEditing { get; set; } = true;
    /// <summary>Ask before each edit instead of applying it. Off by default, matching Visual Studio Code, which writes
    /// an ordinary workspace file without asking and leaves the editor's undo stack to take it back.</summary>
    public bool ConfirmEachEdit { get; set; }
    /// <summary>Build the solution after the agent edits files, and hand any errors back to it to fix. On by
    /// default because an edit that does not compile is the failure users notice last: without this the chat
    /// reports success and the breakage surfaces at the next manual build. Agent mode only, and it uses Visual
    /// Studio's own build so a solution of any project type is built the way its project system expects.</summary>
    public bool VerifyBuildAfterEdits { get; set; } = true;
    /// <summary>Run the solution's tests after the agent edits files and a build has passed, handing any
    /// failures back to it the same way build errors are. Off by default: a test run costs far more time than a
    /// build, so it is opted into per solution. It is a check on top of the build rather than instead of it —
    /// tests are only run against the assemblies that build just produced, since a test run against an older
    /// binary reports on code that is not in the editor any more.</summary>
    public bool VerifyTestsAfterEdits { get; set; }
    /// <summary>Allow the agent to run PowerShell and CMD commands from the open solution.</summary>
    public bool EnableTerminalTools { get; set; } = true;
    /// <summary>Ask before every command. Enabled by default because commands can affect resources outside files.</summary>
    public bool ConfirmEachCommand { get; set; } = true;
    /// <summary>Maximum duration of one command before its process is terminated.</summary>
    public int CommandTimeoutSeconds { get; set; } = 120;
    public RtkMode RtkOutputMode { get; set; } = RtkMode.Auto;
    public int FallbackContextTokens { get; set; } = 128000;
    public string ModelContextOverrides { get; set; } = "";
    /// <summary>Compact a conversation as it nears the model's ceiling, without being asked. The ceiling is the
    /// window minus a buffer, and the decision is made from the provider's measured prompt count plus what has
    /// changed since. Off leaves compaction to the <c>/compact</c> command, a provider's "too long" rejection
    /// included — the switch is the one opencode exposes as <c>compaction.auto</c>.</summary>
    public bool AutoCompaction { get; set; } = true;
    /// <summary>Tokens of the newest conversation kept verbatim beside the checkpoint. The rest of the folded
    /// span is what the checkpoint stands for.</summary>
    public int CompactionKeepTokens { get; set; } = ContextCompaction.DefaultKeepTokens;
    /// <summary>Tokens kept free below the model's window before automatic compaction. Zero is the opencode
    /// default: the larger of 15% of the window and 16 000 tokens. A count that would leave no room is ignored.</summary>
    public int CompactionBufferTokens { get; set; }
    /// <summary>Tool-calling rounds allowed before the chat asks whether to continue.</summary>
    public int MaxToolRounds { get; set; } = ChatStateLimits.DefaultToolRounds;
    /// <summary>Model the extension uses for its own calls — summarizing a long conversation's older messages
    /// so they can be dropped without losing the thread. A model id, or the full key from the model list when
    /// two servers offer the same id. Empty uses the model the chat is already talking to, which is what makes
    /// this work with no configuration at all.</summary>
    public string UtilityModelKey { get; set; } = "";
    /// <summary>Whether the file open in the editor rides along with every message, the way Visual Studio Code keeps
    /// the active editor in the chat's context. On by default; the composer's Auto button turns it off.</summary>
    public bool AutoAttachActiveDocument { get; set; } = true;
    public string LoggingLevel { get; set; } = "Information";
    /// <summary>Conversation transfer to a Git repository. Written by the Dashboard's Sessions page; the options
    /// page does not touch it, so applying options cannot wipe a configured repository.</summary>
    public SessionSyncSettings SessionSync { get; set; } = new SessionSyncSettings();

    /// <summary>MCP servers configured in the Dashboard. This list is saved by the Dashboard; the options page
    /// carries only the global switches, and ApplyOptions must not overwrite it.</summary>
    public List<McpServerConfiguration> McpServers { get; set; } = new List<McpServerConfiguration>();
    public bool EnableMcp { get; set; } = true;
    /// <summary>The global half of the read-only exception. A server can decline it, never grant it on its own.</summary>
    public bool McpAutoApproveReadOnly { get; set; }
    /// <summary>Sampling spends the user's tokens on a request the server asked for, so it is off unless chosen.</summary>
    public bool McpAllowSampling { get; set; }
    public bool McpAllowElicitation { get; set; } = true;
    public bool McpAllowRoots { get; set; } = true;
    public int McpConnectTimeoutSeconds { get; set; } = 30;
    public int McpToolTimeoutSeconds { get; set; } = 120;
    /// <summary>Every tool offered is a schema in every request, so this bounds what a message that names no tool
    /// is offered — it is the main lever on how long a turn takes before the model starts answering. It never hides
    /// a tool the message named: a <c>#server.tool</c> is offered however long the server's list is, because the
    /// alphabetical prefix this used to keep held sixteen tools out of sixty-five and the useful ones were not in
    /// it.</summary>
    public int McpMaxToolsPerTurn { get; set; } = McpToolSnapshot.DefaultAutomaticTools;
    /// <summary>Written by the first load after the automatic offer grew from sixteen tools, so a file that still
    /// says sixteen keeps meaning "the old default" only once. See <see cref="SettingsStore"/>.</summary>
    public bool McpToolsPerTurnUpgraded { get; set; }
    /// <summary>Offer a turn only the MCP tools its own message asked for. On, a message that says nothing about
    /// MCP is sent with no MCP tool at all — no schema, no description, and no round trip to re-read a list that
    /// has not changed — and the turn says so. Off is the older behaviour: every connected tool rides on every
    /// request, and the model may call one the user never mentioned.</summary>
    public bool McpToolsOnlyWhenMentioned { get; set; } = true;
    public string McpLogLevel { get; set; } = "info";
    /// <summary>Only the generated --mcp-config is given to the Claude CLI. Off also loads the user's own Claude
    /// MCP configuration, which can add tools the Dashboard does not show.</summary>
    public bool McpStrictClaudeConfig { get; set; } = true;

    /// <summary>Offer Agent Skills to a turn. With no skill discovered this asks for nothing, so the default is
    /// on: the feature is invisible until the user creates or imports one.</summary>
    public bool EnableSkills { get; set; } = true;
    /// <summary>Let the model choose from the skill catalog. Off leaves manual selection and <c>/skill</c>
    /// working; the catalog is simply not sent.</summary>
    public bool SkillAutomatic { get; set; } = true;
    /// <summary>Empty means <see cref="SkillLocations.DefaultPersonalDirectory"/>.</summary>
    public string SkillsPersonalDirectory { get; set; } = "";
    /// <summary>Absolute, or relative to the open solution. Empty means <c>.agents/skills</c>.</summary>
    public string SkillsProjectDirectory { get; set; } = SkillLocations.DefaultProjectDirectory;
    /// <summary>Also discover <c>.github/skills</c> and <c>.claude/skills</c>. The locations keep their own
    /// precedence; a skill found there is not automatically usable by every backend.</summary>
    public bool SkillsIncludeCompatibleLocations { get; set; } = true;
    /// <summary>Full paths of definitions the user turned off. Path-keyed so disabling one duplicate does not
    /// disable another copy with the same name.</summary>
    public List<string> DisabledSkillPaths { get; set; } = new List<string>();

    /// <summary>Every MCP server whose scope covers <paramref name="solutionRoot"/> and that the user enabled.</summary>
    public IEnumerable<McpServerConfiguration> EnabledMcpServers(string? solutionRoot) =>
        (McpServers ?? new List<McpServerConfiguration>())
            .Where(server => server != null && server.Enabled && server.AppliesTo(solutionRoot));
}
public sealed class ModelInfo
{
    public int ContextWindowTokens { get; set; }
    public int OutputWindowTokens { get; set; }
    public bool SupportsTools { get; set; }
    public bool SupportsVision { get; set; }
    public bool SupportsPdf { get; set; }
    public bool SupportsReasoning { get; set; }
    public bool IsClaude { get; set; }
    public double? InputCostPerMillion { get; set; }
    public double? OutputCostPerMillion { get; set; }
    public double? CacheReadCostPerMillion { get; set; }
    public double? CacheWriteCostPerMillion { get; set; }
    public string Id { get; set; } = "";
    /// <summary>The model id sent in a request when <c>modelID</c> aliases the catalog id. Empty falls back to <see cref="Id"/>.</summary>
    public string ApiModelId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public Guid ServerId { get; set; }
    public string ServerName { get; set; } = "";
    public string OwnedBy { get; set; } = "";
    /// <summary>The model variants offered by this model, after generation and configured overlay.</summary>
    public List<ModelVariant> Variants { get; set; } = new List<ModelVariant>();
    /// <summary>The variant applied to this resolved copy; empty means the model's default behavior.</summary>
    public string VariantId { get; set; } = "";
    /// <summary>Effective request settings after provider, model and selected variant overlays.</summary>
    public JObject? Settings { get; set; }
    /// <summary>Effective request headers after provider, model and selected variant overlays.</summary>
    public JObject? Headers { get; set; }
    /// <summary>Effective request body overlay after provider, model and selected variant overlays.</summary>
    public JObject? Body { get; set; }
    public string Key => ServerId.ToString("N") + ":" + Id;
    public string RequestModelId => string.IsNullOrEmpty(ApiModelId) ? Id : ApiModelId;
    /// <summary>The configured display name when one was given, otherwise the model id.</summary>
    public string Label => string.IsNullOrEmpty(DisplayName) ? Id : DisplayName;
    public string ShortId => Label.Length <= 16 ? Label : Label.Substring(0, 15) + "…";
    public override string ToString() => Label + " · " + ServerName;
}
public sealed class ChatMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    public string Reasoning { get; set; } = "";
    public List<ToolCall> ToolCalls { get; set; } = new List<ToolCall>();
    /// <summary>Set on <c>tool</c> messages: the id of the call this message answers.</summary>
    public string ToolCallId { get; set; } = "";
    /// <summary>Set on <c>tool</c> messages: the function the result came from.</summary>
    public string ToolName { get; set; } = "";
}
public sealed class ToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Arguments { get; set; } = "";
}
public sealed class StreamUpdate
{
    public string ContentDelta { get; set; } = "";
    public string ReasoningDelta { get; set; } = "";
    public List<ToolCall> ToolCalls { get; set; } = new List<ToolCall>();
    public string FinishReason { get; set; } = "";
    /// <summary>Set on the first chunk of a continuation: the previous attempt was cut off by the server and this
    /// update is the rest of the same answer, not a new one.</summary>
    public bool Resumed { get; set; }
    /// <summary>Set on the last chunk when the request asked the server to include usage; null on every chunk
    /// that only carries text.</summary>
    public TokenUsage? Usage { get; set; }
}
public sealed class ToolDefinition
{
    [JsonProperty("type")] public string Type { get; set; } = "function";
    [JsonProperty("function")] public JObject Function { get; set; } = new JObject();
}
