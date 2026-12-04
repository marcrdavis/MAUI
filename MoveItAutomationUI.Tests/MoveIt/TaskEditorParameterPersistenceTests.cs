using System.Reflection;
using System.Text.Json.Nodes;
using MoveItAutomationUI.Services.MoveIt;
using MoveItAutomationUI.Services.MoveIt.Tasks;
using MoveItAutomationUI.Services.MoveIt.Tasks.AdvancedTasks;
using MoveItAutomationUI.Services.MoveIt.TraditionalTasks;
using static MoveItAutomationUI.Services.MoveIt.TraditionalTasks.TraditionalTaskDefinitionEditorOperations;

namespace MoveItAutomationUI.Tests.MoveIt;

// Exercise the editor patch, fresh-definition merge, native transport and REST readback.
// All native transports are fakes; these tests do not contact a MOVEit installation.
public sealed class TaskEditorParameterPersistenceTests
{
    public static IEnumerable<object[]> ProcessShapes()
    {
        foreach (var type in new[] { "Tr", "COS" })
            foreach (var shape in new[] { "missing", "empty", "any", "single-any", "native", "single-native", "array", "keyed" })
                yield return new object[] { type, shape };
    }

    [Theory]
    [MemberData(nameof(ProcessShapes))]
    public async Task ProcessParametersUseNativeNamesAndWrapperForEveryReadShape(string type, string shape)
    {
        var fixture = new Fixture(type);
        var process = fixture.Saved["steps"]![0]!["Process"]!.AsObject();
        var existing = Existing(shape);
        if (existing is not null) process["Parameters"] = existing;
        var request = fixture.Request();
        request["steps"]![0]!["patch"]!["Parameters"] = Patch(
            Parameter("Old", "updated"), Parameter("New_Input", "new value"));
        await fixture.Save(request);
        var submitted = fixture.Submitted!["steps"]![0]!["Process"]!["Parameters"]!;
        var parameters = NativeParameters(submitted);
        Assert.Equal(new[] { "Old", "New_Input" }, parameters.Select(ParameterName));
        Assert.Equal("updated", parameters[0]["value"]!.ToString());
        Assert.Equal("new value", parameters[1]["value"]!.ToString());
        if (shape is not ("missing" or "empty")) Assert.Equal("keep", parameters[0]["NativeParameter"]!.ToString());
        Assert.Equal("retain", fixture.Submitted!["NativeOnly"]!.ToString());
        Assert.Equal("retain", fixture.Submitted!["steps"]![0]!["Process"]!["NativeProcess"]!.ToString());
        Assert.Equal(type == "Tr" ? "v1" : "v0", fixture.Transport);
        Assert.Equal(1, fixture.Writes);
        Assert.Equal(1, fixture.Releases);
    }

    [Theory]
    [InlineData("Tr")] [InlineData("COS")]
    public async Task NewlyCreatedProcessUsesTheSameParameterWriter(string type)
    {
        var fixture = new Fixture(type);
        fixture.Saved["steps"] = new JsonArray();
        var request = fixture.Request();
        request["steps"] = new JsonArray(new JsonObject
        {
            ["clientKey"] = "new-process", ["kind"] = "Process", ["id"] = "", ["index"] = 0,
            ["patch"] = new JsonObject { ["ScriptID"] = "123", ["Run"] = "PerFile", ["Parameters"] = Patch(Parameter("Input", "")) }
        });
        if (type == "COS") request["advancedFlow"] = new JsonArray(new JsonObject
        { ["key"] = "new-process", ["kind"] = "Process", ["id"] = "", ["order"] = 0, ["disabled"] = false });
        await fixture.Save(request);
        Assert.Equal("", Assert.Single(NativeParameters(fixture.Submitted!["steps"]![0]!["Process"]!["Parameters"]!))["value"]!.ToString());
    }

    [Theory]
    [InlineData("Tr")] [InlineData("COS")] [InlineData("Sy")]
    public async Task TaskParametersAndRunTaskOverridesRemainIndependent(string type)
    {
        var fixture = new Fixture(type);
        var request = fixture.Request();
        request["parameters"] = Patch(Parameter("Shared", "task override"));
        if (type == "COS")
        {
            fixture.Saved["steps"]!.AsArray().Add(new JsonObject { ["RunTask"] = new JsonObject { ["ID"] = "12", ["TaskID"] = "200", ["Wait"] = 0 } });
            request = fixture.Request();
            request["parameters"] = Patch(Parameter("Shared", "task override"));
            request["steps"]![0]!["patch"]!["Parameters"] = Patch(Parameter("Shared", "process override"));
            request["nextActions"] = new JsonArray(new JsonObject
            { ["clientKey"] = "12", ["id"] = "12", ["taskId"] = "200", ["wait"] = false, ["parameters"] = Patch(Parameter("Shared", "child override")) });
        }
        else request["nextActions"] = new JsonArray(new JsonObject
        { ["index"] = 0, ["serverIndex"] = -1, ["type"] = "Task", ["taskId"] = "200", ["doAfter"] = "Task", ["doIfSuccess"] = true, ["parameters"] = Patch(Parameter("Shared", "child override")) });
        await fixture.Save(request);
        Assert.Equal("task override", Assert.Single(NativeParameters(fixture.Submitted!["Parameters"]!))["value"]!.ToString());
        var action = type == "COS" ? fixture.Submitted!["steps"]![1]!["RunTask"]! : fixture.Submitted!["NextActions"]!["NextAction"]![0]!;
        Assert.Equal("child override", Assert.Single(NativeParameters(action["Parameters"]!))["value"]!.ToString());
        if (type == "COS") Assert.Equal("process override", Assert.Single(NativeParameters(fixture.Submitted!["steps"]![0]!["Process"]!["Parameters"]!))["value"]!.ToString());
        Assert.DoesNotContain(fixture.Calls, call => call.Contains("Global", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Tr")] [InlineData("COS")] [InlineData("Sy")]
    public async Task RenameSwapsKeepBothValuesAndTheirOriginalMetadata(string type)
    {
        var fixture = new Fixture(type);
        fixture.Saved["Parameters"] = JsonNode.Parse("""{"any":[{"name":"First","value":"one","secure":"0","NativeParameter":"first"},{"name":"Second","value":"two","secure":"0","NativeParameter":"second"}]}""");
        var request = fixture.Request();
        request["parameters"] = Patch(Parameter("Second", "one", "First"), Parameter("First", "two", "Second"));
        await fixture.Save(request);
        var parameters = NativeParameters(fixture.Submitted!["Parameters"]!);
        Assert.Equal(new[] { "Second", "First" }, parameters.Select(ParameterName));
        Assert.Equal(new[] { "one", "two" }, parameters.Select(p => p["value"]!.ToString()));
        Assert.Equal(new[] { "first", "second" }, parameters.Select(p => p["NativeParameter"]!.ToString()));
    }

    [Theory]
    [InlineData("task")] [InlineData("process")] [InlineData("run-task")]
    public void SecureRenameSwapPreservesOpaqueValuesWithinItsOwnScope(string scope)
    {
        var current = JsonNode.Parse("""{"any":[{"name":"First","value":"opaque-one","displayValue":"(suppressed)","secure":"1"},{"name":"Second","value":"opaque-two","displayValue":"(suppressed)","secure":"1"}]}""");
        var request = Patch(new JsonObject { ["name"] = "Second", ["originalName"] = "First", ["secure"] = 1, ["preserve"] = true },
            new JsonObject { ["name"] = "First", ["originalName"] = "Second", ["secure"] = 1, ["preserve"] = true });
        JsonNode result;
        if (scope == "process")
        {
            var process = new JsonObject { ["Parameters"] = current };
            MergeStepPatch(process, new JsonObject { ["Parameters"] = request }); result = process["Parameters"]!;
        }
        else if (scope == "run-task")
        {
            var task = new JsonObject { ["NextActions"] = new JsonObject { ["NextAction"] = new JsonArray(new JsonObject
                { ["ID"] = "9", ["Type"] = "Task", ["TaskID"] = "200", ["Parameters"] = current }) } };
            ApplyNextActions(task, new JsonArray(new JsonObject { ["id"] = "9", ["type"] = "Task", ["taskId"] = "200", ["parameters"] = request }));
            result = task["NextActions"]!["NextAction"]![0]!["Parameters"]!;
        }
        else result = MergeParameters(current, request);
        var parameters = NativeParameters(result);
        Assert.Equal(new[] { "Second", "First" }, parameters.Select(ParameterName));
        Assert.Equal(new[] { "opaque-one", "opaque-two" }, parameters.Select(p => p["value"]!.ToString()));
        Assert.All(parameters, p => { Assert.Equal(1, p["Secure"]!.GetValue<int>()); Assert.Equal("(suppressed)", p["DisplayValue"]!.ToString()); });
    }

    [Theory]
    [InlineData("any")] [InlineData("Parameter")]
    public async Task AdvancedRunTaskAcceptsBothSupportedParameterWrappers(string wrapper)
    {
        var fixture = new Fixture("COS");
        fixture.Saved["steps"] = new JsonArray(new JsonObject { ["RunTask"] = new JsonObject { ["ID"] = "12", ["TaskID"] = "200" } });
        var request = fixture.Request();
        request["nextActions"] = new JsonArray(new JsonObject
        {
            ["clientKey"] = "12", ["id"] = "12", ["taskId"] = "200", ["wait"] = false,
            ["parameters"] = new JsonObject { ["replace"] = true, [wrapper] = new JsonArray(Parameter("Input", "value")) }
        });
        await fixture.Save(request);
        Assert.Equal("Input", Assert.Single(NativeParameters(fixture.Submitted!["steps"]![0]!["RunTask"]!["Parameters"]!))["Name"]!.ToString());
    }

    [Theory]
    [InlineData("Tr")] [InlineData("COS")] [InlineData("Sy")]
    public async Task DuplicateNamesAreRejectedBeforePutAndCheckoutIsReleased(string type)
    {
        var fixture = new Fixture(type);
        var request = fixture.Request();
        request["parameters"] = Patch(Parameter("Input", "one"), Parameter("input", "two"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Save(request));
        Assert.Contains("input", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Writes); Assert.Equal(1, fixture.Releases);
    }

    [Theory]
    [InlineData("Tr")] [InlineData("COS")]
    public async Task RemovingAllProcessParametersPersistsAnEmptyCollection(string type)
    {
        var fixture = new Fixture(type);
        fixture.Saved["steps"]![0]!["Process"]!["Parameters"] = Existing("any");
        var request = fixture.Request(); request["steps"]![0]!["patch"]!["Parameters"] = Patch();
        await fixture.Save(request);
        Assert.Empty(ParseParameterObjects(fixture.Submitted!["steps"]![0]!["Process"]!["Parameters"]));
    }

    [Fact]
    public void CanonicalizationRemovesCaseAliasesAndStaleDisplayValuesWithoutMutatingReadback()
    {
        var existing = JsonNode.Parse("""{"any":[{"name":"Input","Name":"Input","value":"old","secure":"1","Secure":1,"DisplayValue":"(suppressed)","countedDisplayValue":"old","NativeParameter":"keep"}]}""")!;
        var snapshot = existing.ToJsonString();
        var result = NativeParameters(MergeParameters(existing, Patch(Parameter("Input", "reset"))));
        var parameter = Assert.Single(result);
        Assert.Equal(new[] { "Name", "NativeParameter", "Secure", "value" }, parameter.Select(p => p.Key).OrderBy(p => p, StringComparer.Ordinal));
        Assert.Equal(0, parameter["Secure"]!.GetValue<int>()); Assert.Equal("reset", parameter["value"]!.ToString());
        Assert.Equal(snapshot, existing.ToJsonString());
    }

    [Fact]
    public void MissingPreservedSecureParameterFailsBeforeAValueCanBeSubstituted()
    {
        var request = Patch(new JsonObject { ["name"] = "Token", ["secure"] = true, ["preserve"] = true });
        Assert.Throws<InvalidOperationException>(() => MergeParameters(new JsonObject(), request));
    }

    [Fact]
    public void NonReplacingPatchKeepsUnmentionedParametersAndAbsentPatchKeepsTheDefinition()
    {
        var existing = Existing("any")!;
        var patch = Patch(Parameter("New", "")); patch["replace"] = false;
        Assert.Equal(new[] { "Old", "New" }, NativeParameters(MergeParameters(existing, patch)).Select(ParameterName));
        Assert.True(JsonNode.DeepEquals(existing, MergeParameters(existing, null)));
    }

    private static JsonObject Parameter(string name, string value, string? original = null) => new()
    { ["name"] = name, ["originalName"] = original ?? name, ["value"] = value, ["secure"] = 0 };
    private static JsonObject Patch(params JsonObject[] parameters) => new()
    { ["replace"] = true, ["any"] = new JsonArray(parameters.Select(p => (JsonNode?)p).ToArray()) };
    private static JsonObject[] NativeParameters(JsonNode container)
    {
        var obj = container.AsObject(); Assert.Equal(new[] { "Parameter" }, obj.Select(p => p.Key));
        var result = obj["Parameter"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.All(result, p => { Assert.NotNull(p["Name"]); Assert.Null(p["name"]); Assert.Null(p["secure"]); Assert.InRange(p["Secure"]!.GetValue<int>(), 0, 1); });
        return result;
    }
    private static JsonNode? Existing(string shape)
    {
        var parameter = JsonNode.Parse("""{"name":"Old","value":"old","secure":"0","NativeParameter":"keep"}""")!.AsObject();
        return shape switch
        {
            "missing" => null, "empty" => new JsonObject(),
            "any" => new JsonObject { ["any"] = new JsonArray(parameter) },
            "single-any" => new JsonObject { ["any"] = parameter },
            "native" => new JsonObject { ["Parameter"] = new JsonArray(parameter) },
            "single-native" => new JsonObject { ["Parameter"] = parameter },
            "array" => new JsonArray(parameter),
            "keyed" => JsonNode.Parse("""{"Old":{"value":"old","secure":"0","NativeParameter":"keep"}}"""),
            _ => throw new ArgumentException(shape)
        };
    }

    private sealed class Fixture
    {
        public JsonObject Saved { get; }
        public JsonObject? Submitted { get; private set; }
        public int Writes { get; private set; }
        public int Releases { get; private set; }
        public string? Transport { get; private set; }
        public List<string> Calls { get; } = [];
        private readonly TaskDefinitionPatchService _service;
        private readonly string _type;
        public Fixture(string type)
        {
            _type = type;
            Saved = JsonNode.Parse("""{"ID":"100","TT":"Tr","Name":"Parameter test","Active":0,"xAlter":1,"CacheNames":"random","UseDefStateCaching":1,"SameSecs":-1,"NextEID":20,"NativeOnly":"retain","Info":{"Description":"","Notes":""},"steps":[],"NextActions":{},"Schedules":{}}""")!.AsObject();
            Saved["TT"] = type;
            if (type == "Sy")
                for (var i = 0; i < 2; i++) Saved["steps"]!.AsArray().Add(new JsonObject { ["Source"] = new JsonObject
                { ["ID"] = (11 + i).ToString(), ["Type"] = "FileSystem", ["HostID"] = "0", ["Path"] = i == 0 ? "/a" : "/b", ["FileMask"] = "*.*", ["SyF"] = 1 - i, ["SyT"] = i, ["SyDel"] = 0, ["UseLCaseComp"] = 0 } });
            else Saved["steps"]!.AsArray().Add(new JsonObject { ["Process"] = new JsonObject
            { ["ID"] = "11", ["ScriptID"] = "123", ["Run"] = "PerFile", ["IsDest"] = 0, ["NativeProcess"] = "retain" } });
            var rest = Stub<IMoveItRestClient>((method, args) =>
            {
                Calls.Add(method.Name);
                switch (method.Name)
                {
                    case nameof(IMoveItRestClient.GetTaskAsync): return Task.FromResult(Saved.DeepClone().AsObject());
                    case nameof(IMoveItRestClient.CheckoutTaskV0Async): return Task.CompletedTask;
                    case nameof(IMoveItRestClient.ReleaseTaskCheckoutV0Async): Releases++; return Task.CompletedTask;
                    case nameof(IMoveItRestClient.GetHostsAsync): return Task.FromResult<IReadOnlyList<JsonObject>>(Array.Empty<JsonObject>());
                    case nameof(IMoveItRestClient.UpdateTaskAsync): Write((JsonObject)args[1]!, "v1"); return Task.CompletedTask;
                    case nameof(IMoveItRestClient.UpdateTaskV0Async):
                        Write((JsonObject)args[1]!, "v0"); return Task.FromResult(new JsonObject { ["id"] = "100", ["status"] = "success", ["errorcode"] = 0 });
                    default: throw new NotSupportedException(method.Name);
                }
            });
            var com = Stub<IMoveItComClient>((method, _) => throw new NotSupportedException(method.Name));
            var composer = new TraditionalTaskDefinitionComposer(new TraditionalTaskHostProfileCatalog());
            var persistence = new TraditionalTaskPersistenceService(rest, com, composer);
            var crud = new TaskCrudCoordinator([new TraditionalTaskCrudStrategy(persistence), new RestV0TaskCrudStrategy(MoveItTaskKind.Advanced, rest),
                new RestV0TaskCrudStrategy(MoveItTaskKind.Synchronization, rest)], persistence, rest, com);
            _service = new TaskDefinitionPatchService(rest, crud, composer);
        }
        public JsonObject Request()
        {
            var steps = new JsonArray();
            foreach (var wrapper in Saved["steps"]!.AsArray().OfType<JsonObject>())
            {
                var kind = wrapper["Process"] is JsonObject ? "Process" : "Source";
                if (wrapper[kind] is not JsonObject body) continue;
                var id = body["ID"]!.ToString();
                steps.Add(new JsonObject { ["clientKey"] = id, ["kind"] = kind, ["index"] = steps.Count, ["id"] = id,
                    ["patch"] = _type == "Sy" ? null : new JsonObject { ["Parameters"] = Patch() } });
            }
            return new JsonObject
            {
                ["task"] = new JsonObject { ["name"] = "Parameter test", ["enabled"] = false, ["description"] = "", ["operatorNotes"] = "", ["cacheNames"] = "random", ["useDefaultStateCaching"] = true, ["useGlobalTaskLogRetention"] = true },
                ["steps"] = steps,
                ["schedules"] = new JsonArray(),
                ["nextActions"] = _type == "COS" ? null : new JsonArray(),
                ["advancedFlow"] = _type == "COS" ? AdvancedTaskDefinition.Project(Saved["steps"]) : null
            };
        }
        public Task Save(JsonObject request) => _service.ApplyEditorPatchAsync("100", request);
        private void Write(JsonObject proposed, string transport)
        {
            Writes++; Transport = transport; Submitted = proposed.DeepClone().AsObject();
            var saved = proposed.DeepClone().AsObject(); ProjectReadShape(saved);
            Saved.Clear(); foreach (var pair in saved) Saved[pair.Key] = pair.Value?.DeepClone();
        }
        private static void ProjectReadShape(JsonNode node)
        {
            if (node is JsonObject obj)
            {
                if (obj["Parameters"] is JsonObject parameters)
                    obj["Parameters"] = new JsonObject { ["any"] = new JsonArray(ParseParameterObjects(parameters).Select(p => (JsonNode?)new JsonObject
                    { ["name"] = ParameterName(p), ["secure"] = p["Secure"]?.ToString() ?? "0", ["value"] = p["value"]?.DeepClone(), ["displayValue"] = IsSecureParameter(p) ? "(suppressed)" : p["value"]?.ToString() }).ToArray()) };
                foreach (var pair in obj.ToArray()) if (pair.Key != "Parameters" && pair.Value is not null) ProjectReadShape(pair.Value);
            }
            else if (node is JsonArray array) foreach (var item in array) if (item is not null) ProjectReadShape(item);
        }
    }
    private static T Stub<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, TaskCommonMutationTests.Proxy>();
        ((TaskCommonMutationTests.Proxy)(object)proxy).Handler = handler; return proxy;
    }
}
