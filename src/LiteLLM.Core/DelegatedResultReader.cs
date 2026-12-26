using System;
using System.IO;
using System.Linq;
using LiteLLM.Core.Orchestration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core;

/// <summary>Model output is data, never independent verification or a permissively deserialized contract.</summary>
public static class DelegatedResultReader
{
    public const int MaxJsonChars = 32000;

    public static bool TryRead(string json, out TaskExecutionResult result, out string error)
    {
        result = TaskExecutionResult.Failure(TaskFailureKind.Validation, "Invalid delegated result.");
        error = "";
        if (json == null || string.IsNullOrWhiteSpace(json)) return Fail("A delegated result must be a JSON object.", out error);
        if (json.Length > MaxJsonChars) return Fail("The delegated result exceeds 32000 characters.", out error);
        try
        {
            // Json.NET accepts JavaScript conveniences. Refuse them before loading a JSON contract.
            using (var text = new StringReader(json))
            using (var reader = Reader(text))
            {
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.Comment || reader.TokenType == JsonToken.Undefined ||
                        reader.TokenType == JsonToken.StartConstructor ||
                        ((reader.TokenType == JsonToken.PropertyName || reader.TokenType == JsonToken.String) && reader.QuoteChar != '"'))
                        return Fail("The delegated result must use strict JSON without comments.", out error);
                }
            }
            if (HasTrailingComma(json)) return Fail("Trailing commas are not valid JSON.", out error);

            JObject root;
            using (var text = new StringReader(json))
            using (var reader = Reader(text))
            {
                var token = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (!(token is JObject parsed)) return Fail("A delegated result must be a JSON object.", out error);
                if (reader.Read()) return Fail("Expected exactly one JSON object.", out error);
                root = parsed;
            }
            if (!Fields(root, new[] { "Status", "FailureKind", "Summary", "Verified", "Evidence", "Findings" }, "result", out error)) return false;
            if (!Integer(root["Status"], "Status", out var status, out error) ||
                !Integer(root["FailureKind"], "FailureKind", out var failure, out error)) return false;
            if (!Enum.IsDefined(typeof(TaskResultStatus), status) || !Enum.IsDefined(typeof(TaskFailureKind), failure))
                return Fail("Status or FailureKind is not a defined numeric enum value.", out error);
            if (!Text(root["Summary"], "Summary", out var summary, out error)) return false;
            if (root["Verified"]?.Type != JTokenType.Boolean) return Fail("Verified must be a boolean.", out error);
            if (root["Verified"]!.Value<bool>()) return Fail("A model cannot mark its own result Verified.", out error);
            if (!(root["Evidence"] is JArray evidence)) return Fail("Evidence must be an array of strings.", out error);
            if (!(root["Findings"] is JArray findings)) return Fail("Findings must be an array of finding objects.", out error);
            var candidate = new TaskExecutionResult { Status = (TaskResultStatus)status, FailureKind = (TaskFailureKind)failure, Summary = summary, Verified = false };
            for (var index = 0; index < evidence.Count; index++)
            {
                if (!Text(evidence[index], "Evidence[" + index + "]", out var entry, out error)) return false;
                candidate.Evidence.Add(entry);
            }
            for (var index = 0; index < findings.Count; index++)
            {
                var location = "Findings[" + index + "]";
                if (!(findings[index] is JObject finding)) return Fail(location + " must be an object.", out error);
                if (!Fields(finding, new[] { "Severity", "Message", "File", "Line" }, location, out error)) return false;
                if (!Integer(finding["Severity"], location + ".Severity", out var severity, out error) ||
                    !Text(finding["Message"], location + ".Message", out var message, out error) ||
                    !Text(finding["File"], location + ".File", out var file, out error)) return false;
                int? line = null;
                if (finding["Line"]!.Type != JTokenType.Null)
                {
                    if (!Integer(finding["Line"], location + ".Line", out var number, out error)) return false;
                    line = number;
                }
                candidate.Findings.Add(new TaskFinding { Severity = (FindingSeverity)severity, Message = message, File = file, Line = line });
            }
            try { candidate.Validate(); }
            catch (ArgumentException) { return Fail("The delegated result failed contract validation.", out error); }
            result = candidate;
            return true;
        }
        catch (JsonException) { return Fail("The delegated result is invalid JSON or exceeds depth 16.", out error); }
    }

    private static JsonTextReader Reader(TextReader text) => new JsonTextReader(text)
    {
        DateParseHandling = DateParseHandling.None, MaxDepth = 16
    };

    private static bool Fields(JObject value, string[] fields, string location, out string error)
    {
        foreach (var field in fields)
            if (value.Property(field, StringComparison.Ordinal) == null) return Fail(location + "." + field + " is required.", out error);
        foreach (var property in value.Properties())
            if (!fields.Contains(property.Name, StringComparer.Ordinal)) return Fail(location + " has unknown field '" + property.Name + "'.", out error);
        error = "";
        return true;
    }

    private static bool Text(JToken? token, string location, out string value, out string error)
    {
        value = "";
        if (token?.Type != JTokenType.String) return Fail(location + " must be a string.", out error);
        value = token.Value<string>()!;
        error = "";
        return true;
    }

    private static bool Integer(JToken? token, string location, out int value, out string error)
    {
        value = 0;
        if (token?.Type != JTokenType.Integer || !int.TryParse(token.ToString(Formatting.None),
            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value))
            return Fail(location + " must be a 32-bit integer.", out error);
        error = "";
        return true;
    }

    private static bool HasTrailingComma(string json)
    {
        var quoted = false;
        var previous = '\0';
        for (var index = 0; index < json.Length; index++)
        {
            var character = json[index];
            if (character == '\0') return true;
            if (quoted && character == '\\') { index++; continue; }
            if (character == '"') { quoted = !quoted; previous = '"'; continue; }
            if (quoted || char.IsWhiteSpace(character)) continue;
            if ((character == '}' || character == ']') && previous == ',') return true;
            previous = character;
        }
        return false;
    }

    private static bool Fail(string message, out string error) { error = message; return false; }
}
