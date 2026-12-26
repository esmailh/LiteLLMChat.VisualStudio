using System;
using System.Collections.Generic;
using System.Linq;
using LiteLLM.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiteLLM.Core.Tests;

public sealed class DelegationPlanTests
{
    [Fact]
    public void ReadsAllFieldsAndPreservesModelOrderEvenForForwardDependencies()
    {
        var json = Plan(Task("review", "reviewer", "discover"), Task("discover", "explore"));
        Assert.True(DelegationPlan.TryRead(" \r\n" + json + "\t", out var plan, out var error), error);
        Assert.Equal("", error);
        Assert.Equal(new[] { "review", "discover" }, plan.Tasks.Select(task => task.Id));
        var task = plan.Tasks[0];
        Assert.Equal("Title review", task.Title);
        Assert.Equal("Description review", task.Description);
        Assert.Equal("reviewer", task.Role);
        Assert.Equal("discover", Assert.Single(task.Dependencies));
        Assert.Equal("Cite source evidence", Assert.Single(task.AcceptanceCriteria));
    }

    [Theory]
    [InlineData("explore")]
    [InlineData("planner")]
    [InlineData("security")]
    [InlineData("reviewer")]
    [InlineData("test")]
    public void AcceptsOnlyDocumentedReadOnlyRoles(string role)
    {
        Assert.True(DelegationPlan.TryRead(Plan(Task("task", role)), out var plan, out var error), error);
        Assert.Equal(role, Assert.Single(plan.Tasks).Role);
    }

    [Theory]
    [InlineData("coder")]
    [InlineData("shell")]
    [InlineData("tester")]
    [InlineData("Explore")]
    [InlineData("test ")]
    public void RejectsUnsupportedRoles(string role) => Reject(Plan(Task("task", role)), ".role");

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("true")]
    [InlineData("42")]
    [InlineData("\"{\\\"tasks\\\":[]}\"")]
    [InlineData("{tasks:")]
    [InlineData("```json\n{\"tasks\":[]}\n```")]
    [InlineData("A plan: {\"tasks\":[]}")]
    [InlineData("{} {}")]
    public void RejectsAnythingOtherThanOneCompleteObject(string json) => Reject(json);

    [Fact]
    public void RejectsNullInput() => Reject(null!);

    [Theory]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("role")]
    public void RejectsEmptyRequiredText(string field)
    {
        foreach (var value in new[] { "", " \r\n\t" })
        {
            var task = Task("a");
            task[field] = value;
            Reject(Plan(task), field);
        }
    }

    [Fact]
    public void RejectsLeadingTrailingAndEmbeddedComments()
    {
        var json = Plan(Task("a"));
        Reject("/* explanation */" + json);
        Reject(json + "/* explanation */");
        Reject(json.Replace("\"tasks\":", "/* explanation */\"tasks\":"));
    }

    [Fact]
    public void EnforcesExactJsonLengthBound()
    {
        var json = Plan(Task("a"));
        var atLimit = json + new string(' ', DelegationPlan.MaxJsonChars - json.Length);
        Assert.True(DelegationPlan.TryRead(atLimit, out _, out var error), error);
        Reject(atLimit + " ", "32000");
    }

    [Fact]
    public void EnforcesTaskCountBound()
    {
        Reject(Plan(), "1 to 8");
        Assert.True(DelegationPlan.TryRead(Plan(Enumerable.Range(0, 8).Select(i => Task("t" + i)).ToArray()), out var plan, out var error), error);
        Assert.Equal(8, plan.Tasks.Count);
        Reject(Plan(Enumerable.Range(0, 9).Select(i => Task("t" + i)).ToArray()), "1 to 8");
    }

    [Fact]
    public void EnforcesIdBoundsAndUniquenessWithoutNormalizing()
    {
        Assert.True(DelegationPlan.TryRead(Plan(Task(new string('x', 64))), out _, out var error), error);
        Reject(Plan(Task(new string('x', 65))), "1 to 64");
        Reject(Plan(Task("")), ".id");
        Reject(Plan(Task(" ")), ".id");
        Reject(Plan(Task(" a")), ".id");
        Reject(Plan(Task("a ")), ".id");
        Reject(Plan(Task("same"), Task("same")), "Duplicate task id");
        Assert.True(DelegationPlan.TryRead(Plan(Task("a"), Task("A")), out _, out error), error);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("title")]
    [InlineData("description")]
    [InlineData("role")]
    [InlineData("dependencies")]
    [InlineData("acceptanceCriteria")]
    public void EveryDocumentedFieldIsRequiredAndWrongTypesAreNotCoerced(string field)
    {
        var task = Task("a");
        task.Remove(field);
        Reject(Plan(task), field + " is required");
        foreach (var invalid in new JToken[] { JValue.CreateNull(), new JValue(42), new JValue(true), new JObject() })
        {
            task = Task("a");
            task[field] = invalid;
            Reject(Plan(task), field);
        }
        task = Task("a");
        task[field] = field == "dependencies" || field == "acceptanceCriteria" ? (JToken)new JValue("not an array") : new JArray("not a string");
        Reject(Plan(task), field);
    }

    [Fact]
    public void RejectsMissingWrongTypedAndUnknownRootFields()
    {
        Reject("{}", "tasks is required");
        Reject("{\"Tasks\":[]}", "tasks is required");
        foreach (var value in new[] { "null", "42", "{}", "\"tasks\"" }) Reject("{\"tasks\":" + value + "}", "tasks");
        var root = JObject.Parse(Plan(Task("a")));
        root["unexpected"] = true;
        Reject(root.ToString(), "unknown field");
        var task = Task("a");
        task["writeFiles"] = true;
        Reject(Plan(task), "unknown field");
        Reject("{\"tasks\":[null]}", "must be an object");
    }

    [Theory]
    [InlineData("dependencies")]
    [InlineData("acceptanceCriteria")]
    public void RejectsWrongTypedAndEmptyArrayElements(string field)
    {
        foreach (var invalid in new JToken[] { JValue.CreateNull(), new JValue(1), new JValue(false), new JObject(), new JArray(), new JValue(" ") })
        {
            var task = Task("a");
            task[field] = new JArray(invalid);
            Reject(Plan(task), field + "[0]");
        }
    }

    [Fact]
    public void EmptyCriteriaAreAllowedButDoNotDisappearWhenPresent()
    {
        var task = Task("a");
        task["acceptanceCriteria"] = new JArray();
        Assert.True(DelegationPlan.TryRead(Plan(task), out var plan, out var error), error);
        Assert.Empty(Assert.Single(plan.Tasks).AcceptanceCriteria);
    }

    [Fact]
    public void RejectsUnknownSelfDuplicateAndCyclicDependencies()
    {
        Reject(Plan(Task("a", dependencies: new[] { "missing" })), "unknown dependency");
        Reject(Plan(Task("a", dependencies: new[] { "A" })), "unknown dependency");
        Reject(Plan(Task("a", dependencies: new[] { "a" })), "itself");
        Reject(Plan(Task("a", dependencies: new[] { "b", "b" }), Task("b")), "duplicate task id");
        Reject(Plan(Task("a", dependencies: new[] { "b" }), Task("b", dependencies: new[] { "a" })), "cycle");
        Reject(Plan(Task("ready"), Task("a", dependencies: new[] { "b" }),
            Task("b", dependencies: new[] { "c" }), Task("c", dependencies: new[] { "a" })), "cycle");
    }

    [Fact]
    public void AcceptsDiamondDependenciesAndDisconnectedTasks()
    {
        var json = Plan(Task("end", dependencies: new[] { "left", "right" }),
            Task("left", dependencies: new[] { "start" }), Task("right", dependencies: new[] { "start" }), Task("start"), Task("independent"));
        Assert.True(DelegationPlan.TryRead(json, out var plan, out var error), error);
        Assert.Equal(5, plan.Tasks.Count);
    }

    [Fact]
    public void RejectsDuplicateJsonPropertiesAndExcessiveDepth()
    {
        Reject("{\"tasks\":[],\"tasks\":[]}");
        var task = Task("a").ToString(Formatting.None);
        Reject("{\"tasks\":[" + task.Replace("\"id\":\"a\"", "\"id\":\"a\",\"id\":\"b\"") + "]}");
        Reject("{\"tasks\":" + new string('[', 40) + "0" + new string(']', 40) + "}");
    }

    [Fact]
    public void PlanAndTaskCollectionsAreImmutable()
    {
        Assert.True(DelegationPlan.TryRead(Plan(Task("a", dependencies: new[] { "b" }), Task("b")), out var plan, out var error), error);
        Assert.Throws<NotSupportedException>(() => ((IList<DelegationTask>)plan.Tasks).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)plan.Tasks[0].Dependencies).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)plan.Tasks[0].AcceptanceCriteria).Clear());
    }

    [Fact]
    public void ErrorsAreDeterministicAndNeverExposePartialTasks()
    {
        var json = Plan(Task("good"), Task("bad", dependencies: new[] { "missing" }));
        Assert.False(DelegationPlan.TryRead(json, out var first, out var firstError));
        Assert.False(DelegationPlan.TryRead(json, out var second, out var secondError));
        Assert.Empty(first.Tasks);
        Assert.Empty(second.Tasks);
        Assert.Equal(firstError, secondError);
    }

    private static JObject Task(string id, string role = "explore", params string[] dependencies) => new JObject
    {
        ["id"] = id, ["title"] = "Title " + id, ["description"] = "Description " + id,
        ["role"] = role, ["dependencies"] = new JArray(dependencies),
        ["acceptanceCriteria"] = new JArray("Cite source evidence")
    };

    private static string Plan(params JObject[] tasks) => new JObject { ["tasks"] = new JArray(tasks) }.ToString(Formatting.None);

    private static void Reject(string json, string? fragment = null)
    {
        Assert.False(DelegationPlan.TryRead(json, out var plan, out var error));
        Assert.Empty(plan.Tasks);
        Assert.False(string.IsNullOrWhiteSpace(error));
        if (fragment != null) Assert.Contains(fragment, error);
    }
}
