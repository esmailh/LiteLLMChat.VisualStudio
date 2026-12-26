using System;
using LiteLLM.Core;
using LiteLLM.Core.Orchestration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class DelegatedResultReaderTests
{
    [Fact]
    public void ReadsCompleteContractWithoutChangingTextOrClaimingVerification()
    {
        var root = Valid();
        root["Findings"] = new JArray(Finding());
        root["Summary"] = "2026-12-21T00:00:00Z";
        Assert.True(DelegatedResultReader.TryRead(" \r\n" + Json(root) + "\t", out var result, out var error), error);
        Assert.Equal("", error);
        Assert.Equal(TaskResultStatus.Succeeded, result.Status);
        Assert.Equal(TaskFailureKind.None, result.FailureKind);
        Assert.Equal("2026-12-21T00:00:00Z", result.Summary);
        Assert.False(result.Verified);
        Assert.Equal("File.cs:3", Assert.Single(result.Evidence));
        var finding = Assert.Single(result.Findings);
        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Equal("Check this condition", finding.Message);
        Assert.Equal("File.cs", finding.File);
        Assert.Equal(3, finding.Line);
        result.Validate();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void AcceptsDefinedFailureKinds(int kind)
    {
        var root = Valid();
        root["Status"] = 1;
        root["FailureKind"] = kind;
        Assert.True(DelegatedResultReader.TryRead(Json(root), out var result, out var error), error);
        Assert.Equal(TaskResultStatus.Failed, result.Status);
        Assert.Equal((TaskFailureKind)kind, result.FailureKind);
    }

    [Theory]
    [InlineData("Status", -1)]
    [InlineData("Status", 2)]
    [InlineData("FailureKind", -1)]
    [InlineData("FailureKind", 6)]
    public void RejectsUndefinedNumericEnums(string field, int number)
    {
        var root = Valid(); root[field] = number; Reject(Json(root));
    }

    [Fact]
    public void RejectsSelfVerificationAndStatusFailureDisagreement()
    {
        var root = Valid(); root["Verified"] = true; Reject(Json(root), "Verified");
        root = Valid(); root["Status"] = 1; Reject(Json(root), "contract validation");
        root = Valid(); root["FailureKind"] = 1; Reject(Json(root), "contract validation");
    }

    [Theory]
    [InlineData("Status")]
    [InlineData("FailureKind")]
    [InlineData("Summary")]
    [InlineData("Verified")]
    [InlineData("Evidence")]
    [InlineData("Findings")]
    public void AllRootFieldsAreRequiredCaseSensitiveAndStrictlyTyped(string field)
    {
        var root = Valid(); root.Remove(field); Reject(Json(root), field + " is required");
        root = Valid(); root[field.ToLowerInvariant()] = root[field]!.DeepClone(); root.Remove(field); Reject(Json(root));
        foreach (var invalid in new JToken[] { JValue.CreateNull(), new JObject() })
        {
            root = Valid(); root[field] = invalid; Reject(Json(root), field);
        }
        root = Valid();
        root[field] = field == "Summary" ? (JToken)new JValue(42) : new JValue("0");
        Reject(Json(root), field);
    }

    [Theory]
    [InlineData("Status")]
    [InlineData("FailureKind")]
    public void DoesNotCoerceEnumStringsFloatsOrOverflow(string field)
    {
        foreach (var invalid in new[] { "\"Succeeded\"", "\"None\"", "0.0", "true", "2147483648", "99999999999999999999999999999" })
        {
            var json = Json(Valid()).Replace("\"" + field + "\":0", "\"" + field + "\":" + invalid);
            Reject(json, field);
        }
    }

    [Theory]
    [InlineData("Severity")]
    [InlineData("Message")]
    [InlineData("File")]
    [InlineData("Line")]
    public void FindingFieldsAreRequiredAndStrictlyTyped(string field)
    {
        var finding = Finding(); finding.Remove(field); Reject(WithFinding(finding), field + " is required");
        finding = Finding(); finding[field.ToLowerInvariant()] = finding[field]!.DeepClone(); finding.Remove(field); Reject(WithFinding(finding));
        finding = Finding(); finding[field] = new JObject(); Reject(WithFinding(finding), field);
        finding = Finding(); finding[field] = field == "Message" || field == "File" ? (JToken)new JValue(42) : new JValue("1");
        Reject(WithFinding(finding), field);
        if (field != "Line")
        {
            finding = Finding(); finding[field] = JValue.CreateNull(); Reject(WithFinding(finding), field);
        }
    }

    [Fact]
    public void AllowsNullableLineAndEmptyFileButRejectsInvalidFindingValues()
    {
        var finding = Finding(); finding["Line"] = JValue.CreateNull(); finding["File"] = "";
        Assert.True(DelegatedResultReader.TryRead(WithFinding(finding), out var result, out var error), error);
        Assert.Null(Assert.Single(result.Findings).Line);
        foreach (var number in new[] { 0, -1 })
        {
            finding = Finding(); finding["Line"] = number; Reject(WithFinding(finding), "contract validation");
        }
        finding = Finding(); finding["Severity"] = 3; Reject(WithFinding(finding), "contract validation");
        finding = Finding(); finding["Message"] = " "; Reject(WithFinding(finding), "contract validation");
        finding = Finding(); finding["Line"] = 1.5; Reject(WithFinding(finding), "Line");
        finding = Finding(); finding["Line"] = long.MaxValue; Reject(WithFinding(finding), "Line");
    }

    [Fact]
    public void EvidenceAndFindingsElementsAreNeverSilentlyDroppedOrCoerced()
    {
        foreach (var invalid in new JToken[] { JValue.CreateNull(), new JValue(42), new JValue(true), new JObject(), new JArray() })
        {
            var root = Valid(); root["Evidence"] = new JArray(invalid); Reject(Json(root));
        }
        foreach (var invalid in new JToken[] { JValue.CreateNull(), new JValue(42), new JValue("finding"), new JArray() })
        {
            var root = Valid(); root["Findings"] = new JArray(invalid); Reject(Json(root));
        }
        var empty = Valid(); empty["Evidence"] = new JArray();
        Assert.True(DelegatedResultReader.TryRead(Json(empty), out _, out var error), error);
    }

    [Fact]
    public void RejectsUnknownAndDuplicatePropertiesAtEveryContractLevel()
    {
        var root = Valid(); root["Unexpected"] = true; Reject(Json(root), "unknown field");
        var finding = Finding(); finding["unexpected"] = true; Reject(WithFinding(finding), "unknown field");
        Reject(Json(Valid()).Replace("\"Status\":0", "\"Status\":0,\"Status\":1"));
        Reject(WithFinding(Finding()).Replace("\"Severity\":1", "\"Severity\":1,\"Severity\":0"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData("\"result\"")]
    [InlineData("{unfinished")]
    public void RejectsAnythingOtherThanExactObject(string json) => Reject(json);

    [Fact]
    public void RejectsFencesProseCommentsTrailingContentAndNonJsonExtensions()
    {
        var json = Json(Valid());
        Reject(null!);
        Reject("```json\n" + json + "\n```");
        Reject("Result: " + json);
        Reject(json + " {}");
        Reject("/*comment*/" + json);
        Reject(json + "//comment");
        Reject(json.Replace("\"Status\":", "/*comment*/\"Status\":"));
        Reject(json.Replace("\"Status\":", "Status:"));
        Reject(json.Replace("\"Status\"", "'Status'"));
        Reject(json.Replace("\"Summary\":\"Investigated\"", "\"Summary\":'Investigated'"));
        Reject(json.Insert(json.Length - 1, ","));
        Reject(json.Replace("\"Findings\":[]", "\"Findings\":[null,]"));
    }

    [Fact]
    public void CommentAndCommaLikeTextInsideStringsIsPreserved()
    {
        var root = Valid();
        root["Summary"] = "URL https://example.test/ /* quoted */ ,] ,} escaped \"quote\" \\";
        Assert.True(DelegatedResultReader.TryRead(Json(root), out var result, out var error), error);
        Assert.Equal((string)root["Summary"]!, result.Summary);
    }

    [Fact]
    public void EnforcesLengthAndDepthLimits()
    {
        var json = Json(Valid());
        var boundary = json + new string(' ', DelegatedResultReader.MaxJsonChars - json.Length);
        Assert.True(DelegatedResultReader.TryRead(boundary, out _, out var error), error);
        Reject(boundary + " ", "32000");
        Reject("{\"Findings\":" + new string('[', 17) + "0" + new string(']', 17) + "}", "depth 16");
    }

    [Fact]
    public void AppliesContractEvidenceFindingAndTextBounds()
    {
        var root = Valid(); root["Evidence"] = new JArray(new string('x', 4001)); Reject(Json(root), "contract validation");
        root = Valid(); root["Evidence"] = new JArray(""); Reject(Json(root), "contract validation");
        root = Valid(); root["Summary"] = " "; Reject(Json(root), "contract validation");
        root = Valid(); root["Evidence"] = new JArray();
        for (var i = 0; i < 65; i++) ((JArray)root["Evidence"]!).Add("e");
        Reject(Json(root), "contract validation");
        root = Valid(); root["Findings"] = new JArray();
        for (var i = 0; i < 129; i++) ((JArray)root["Findings"]!).Add(Finding());
        Reject(Json(root), "contract validation");
    }

    [Fact]
    public void FailureIsDeterministicAndNeverReturnsPartialSuccess()
    {
        var json = WithFinding(new JObject());
        Assert.False(DelegatedResultReader.TryRead(json, out var result, out var error));
        Assert.False(DelegatedResultReader.TryRead(json, out var second, out var secondError));
        Assert.Equal(error, secondError);
        Assert.Equal(TaskResultStatus.Failed, result.Status);
        Assert.Equal(TaskFailureKind.Validation, result.FailureKind);
        Assert.False(result.Verified);
        Assert.Empty(result.Evidence);
        Assert.Empty(result.Findings);
        result.Validate();
        second.Validate();
    }

    private static JObject Valid() => new JObject
    {
        ["Status"] = 0, ["FailureKind"] = 0, ["Summary"] = "Investigated", ["Verified"] = false,
        ["Evidence"] = new JArray("File.cs:3"), ["Findings"] = new JArray()
    };

    private static JObject Finding() => new JObject
    {
        ["Severity"] = 1, ["Message"] = "Check this condition", ["File"] = "File.cs", ["Line"] = 3
    };

    private static string WithFinding(JObject finding)
    {
        var root = Valid(); root["Findings"] = new JArray(finding); return Json(root);
    }

    private static string Json(JObject value) => value.ToString(Formatting.None);

    private static void Reject(string json, string? fragment = null)
    {
        Assert.False(DelegatedResultReader.TryRead(json, out var result, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(result.Verified);
        Assert.Equal(TaskResultStatus.Failed, result.Status);
        if (fragment != null) Assert.Contains(fragment, error);
    }
}
