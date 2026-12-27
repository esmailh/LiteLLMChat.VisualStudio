using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace LiteLLM.Core;

public static class RequestBudget
{
    // A character estimate used to trim old tool results before a request is sent, never a refusal: the provider's
    // own limit has the last word. Count the whole serialized request inputs, including system instructions and
    // schemas, rather than silently trusting the trimmed history alone.
    public static long Size(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition>? tools) =>
        (long)JsonConvert.SerializeObject(messages).Length + JsonConvert.SerializeObject(tools).Length;
}
