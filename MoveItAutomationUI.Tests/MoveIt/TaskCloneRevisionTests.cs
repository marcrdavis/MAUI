using System.Reflection;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MoveItAutomationUI.Services.MoveIt;
using MoveItAutomationUI.Services.MoveIt.Tasks;
using MoveItAutomationUI.Services.MoveIt.TraditionalTasks;

namespace MoveItAutomationUI.Tests.MoveIt;

public sealed class TaskCloneRevisionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloneEditorFirstShortCheckoutAcceptsBookkeepingButRejectsRealChanges(bool externalChange)
    {
        var saved = JsonNode.Parse("""
            {"ID":"101","Name":"Cloned Task","TT":"","Active":0,"CacheNames":"","NextEID":12,
             "ClonedFromTaskID":"100","xAlter":1,"UseDefStateCaching":1,"SameSecs":-1,
             "Info":{"Description":"Original description","Notes":""},"steps":[],"Schedules":{},"NextActions":{},"NativeOnly":"retain"}
            """)!.AsObject();
        var calls = new List<string>(); var writes = 0; var releases = 0; var acquired = false;
        string NativeXml()
        {
            var root = new XElement("Task", new XAttribute("ID", "101"), new XAttribute("Name", saved["Name"]!.ToString()),
                new XAttribute("TT", saved["TT"]!.ToString()), new XAttribute("CacheNames", saved["CacheNames"]!.ToString()), new XAttribute("NextEID", saved["NextEID"]!.ToString()),
                saved["ClonedFromTaskID"] is JsonNode source ? new XAttribute("ClonedFromTaskID", source.ToString()) : null,
                new XElement("Info", new XAttribute("Description", saved["Info"]!["Description"]!.ToString())));
            foreach (var wrapper in saved["steps"]!.AsArray().OfType<JsonObject>())
                if (wrapper["Process"] is JsonObject process)
                    root.Add(new XElement("Process", new XAttribute("ID", process["ID"]!.ToString()), new XAttribute("ScriptID", process["ScriptID"]!.ToString())));
            return root.ToString(SaveOptions.DisableFormatting);
        }
        Task Acquire()
        {
            calls.Add("checkout"); acquired = true;
            // Simulate server-maintained clone bookkeeping changing on the first checkout.
            saved["NextEID"] = 40; saved.Remove("ClonedFromTaskID"); saved["CacheNames"] = "random"; saved["TT"] = "Tr";
            if (externalChange) saved["Info"]!["Description"] = "Another editor changed this";
            return Task.CompletedTask;
        }
        Task Release() { calls.Add("release"); acquired = false; releases++; return Task.CompletedTask; }
        var rest = Stub<IMoveItRestClient>((method, args) => method.Name switch
        {
            nameof(IMoveItRestClient.GetTaskAsync) => Read(),
            nameof(IMoveItRestClient.CheckoutTaskV0Async) => Acquire(),
            nameof(IMoveItRestClient.ReleaseTaskCheckoutV0Async) => Release(),
            nameof(IMoveItRestClient.UpdateTaskAsync) => Write((JsonObject)args[1]!),
            _ when method.ReturnType == typeof(Task<IReadOnlyList<JsonObject>>) => Task.FromResult<IReadOnlyList<JsonObject>>(Array.Empty<JsonObject>()),
            _ => throw new NotSupportedException(method.Name)
        });
        Task<JsonObject> Read() { calls.Add("GET"); return Task.FromResult(saved.DeepClone().AsObject()); }
        Task Write(JsonObject proposed)
        {
            Assert.True(acquired); Assert.Equal(40, proposed["NextEID"]!.GetValue<int>());
            Assert.Null(proposed["ClonedFromTaskID"]); Assert.Equal("retain", proposed["NativeOnly"]!.ToString());
            writes++; saved = proposed.DeepClone().AsObject();
            // The fake native writer assigns the new Step from the fresh allocator.
            foreach (var wrapper in saved["steps"]!.AsArray().OfType<JsonObject>())
                if (wrapper["Process"] is JsonObject process && process["ID"] is null)
                { process["ID"] = saved["NextEID"]!.ToString(); saved["NextEID"] = saved["NextEID"]!.GetValue<int>() + 1; }
            return Task.CompletedTask;
        }
        var com = Stub<IMoveItComClient>((method, _) =>
        {
            Assert.Equal(nameof(IMoveItComClient.GetTaskConfigurationAsync), method.Name);
            calls.Add("XML"); return Task.FromResult(new MoveItTaskConfiguration("101", "Cloned Task", NativeXml()));
        });
        var composer = new TraditionalTaskDefinitionComposer(new TraditionalTaskHostProfileCatalog());
        var persistence = new TraditionalTaskPersistenceService(rest, com, composer);
        var crud = new TaskCrudCoordinator([new TraditionalTaskCrudStrategy(persistence), new RestV0TaskCrudStrategy(MoveItTaskKind.Advanced, rest),
            new RestV0TaskCrudStrategy(MoveItTaskKind.Synchronization, rest)], persistence, rest, com);
        var model = await new TraditionalTaskEditorService(rest, crud).GetDefinitionAsync("101");
        Assert.True(calls.IndexOf("XML") < calls.IndexOf("GET"), "The native baseline must precede the REST editor projection.");
        Assert.DoesNotContain("checkout", calls);
        var request = JsonNode.Parse("""
            {"task":{"name":"Cloned Task","description":"My changes","operatorNotes":"","enabled":false,
               "cacheNames":"random","useDefaultStateCaching":true,"useGlobalTaskLogRetention":true},
             "steps":[{"kind":"Process","id":"","index":0,"patch":{"ScriptID":"123","Run":"PerFile","Parameters":{"replace":true,"any":[]}}}],
             "schedules":[],"nextActions":[]}
            """)!.AsObject();
        using var revision = ObjectEditVersion.Require("Task", "101", model.EditVersion);
        var patch = new TaskDefinitionPatchService(rest, crud, composer);
        if (externalChange)
        {
            await Assert.ThrowsAsync<ObjectEditConflictException>(() => patch.ApplyEditorPatchAsync("101", request));
            Assert.Equal(0, writes);
            Assert.Equal("Another editor changed this", saved["Info"]!["Description"]!.ToString());
        }
        else
        {
            await patch.ApplyEditorPatchAsync("101", request);
            Assert.Equal(1, writes); Assert.NotNull(ObjectEditVersion.SavedVersion);
            Assert.Equal("40", saved["steps"]![0]!["Process"]!["ID"]!.ToString());
            Assert.Equal(41, saved["NextEID"]!.GetValue<int>());
            Assert.Equal("My changes", saved["Info"]!["Description"]!.ToString());
        }
        Assert.Equal(1, releases); Assert.False(acquired);
    }

    [Theory]
    [InlineData(null, "random")]
    [InlineData("", "random")]
    [InlineData(" RANDOM ", "random")]
    [InlineData("orig", " ORIG ")]
    public void EquivalentCacheDefaultsAndRootCloneBookkeepingProduceTheSameRevision(string? before, string after)
    {
        var task = new JsonObject { ["ID"] = "101", ["Name"] = "Clone", ["NextEID"] = 12, ["ClonedFromTaskID"] = "100" };
        if (before is not null) task["CacheNames"] = before;
        var root = new XElement("Task", new XAttribute("ID", "101"), new XAttribute("NextEID", "12"), new XAttribute("ClonedFromTaskID", "100"));
        if (before is not null) root.SetAttributeValue("CacheNames", before);
        var revision = Version(task, root.ToString());
        task["CacheNames"] = after; task["NextEID"] = 99; task.Remove("ClonedFromTaskID");
        root.SetAttributeValue("CacheNames", after); root.SetAttributeValue("NextEID", "99"); root.Attribute("ClonedFromTaskID")!.Remove();
        Assert.Equal(revision, Version(task, root.ToString()));
    }

    [Theory]
    [InlineData("NextEID")]
    [InlineData("ClonedFromTaskID")]
    [InlineData("CacheNames")]
    [InlineData("TT")]
    public void ParameterNamesThatMatchRootBookkeepingStillProtectTheirValues(string name)
    {
        var task = new JsonObject { ["Parameters"] = new JsonObject { [name] = new JsonObject { ["value"] = "original" } } };
        var revision = Version(task, "<Task ID='101' />");
        task["Parameters"]![name]!["value"] = "changed";
        Assert.NotEqual(revision, Version(task, "<Task ID='101' />"));
        Assert.NotEqual(Version(new JsonObject(), $"<Task ID='101'><Parameters><Parameter Name='{name}' value='old' /></Parameters></Task>"),
            Version(new JsonObject(), $"<Task ID='101'><Parameters><Parameter Name='{name}' value='new' /></Parameters></Task>"));
    }

    [Theory]
    [InlineData("Name", "Changed")]
    [InlineData("Active", "1")]
    [InlineData("FutureSetting", "changed")]
    [InlineData("TT", "COS")]
    public void RealTaskFieldsAndUnknownNativeAttributesStillInvalidateTheRevision(string field, string value)
    {
        var task = new JsonObject { [field] = "original" }; var revision = Version(task, "<Task ID='101' />");
        task[field] = value; Assert.NotEqual(revision, Version(task, "<Task ID='101' />"));
        Assert.NotEqual(Version(new JsonObject(), $"<Task ID='101' {field}='original' />"),
            Version(new JsonObject(), $"<Task ID='101' {field}='{value}' />"));
    }

    [Fact]
    public void ChangingTheActualCacheChoiceStillInvalidatesBothRepresentations()
    {
        Assert.NotEqual(Version(new JsonObject { ["CacheNames"] = "random" }, "<Task ID='101' />"),
            Version(new JsonObject { ["CacheNames"] = "orig" }, "<Task ID='101' />"));
        Assert.NotEqual(Version(new JsonObject(), "<Task ID='101' CacheNames='random' />"),
            Version(new JsonObject(), "<Task ID='101' CacheNames='orig' />"));
    }

    [Theory]
    [InlineData(null, "Tr")]
    [InlineData("", "Tr")]
    [InlineData("Traditional", "tr")]
    [InlineData("Advanced", "COS")]
    [InlineData("Sync", "Sy")]
    [InlineData("Synchronization", "Sy")]
    public void EquivalentKindLabelsDoNotConflictButAnActualKindChangeDoes(string? before, string after)
    {
        var task = new JsonObject(); var xml = new XElement("Task", new XAttribute("ID", "101"));
        if (before is not null) { task["TT"] = before; xml.SetAttributeValue("TT", before); }
        var original = Version(task, xml.ToString());
        task["TT"] = after; xml.SetAttributeValue("TT", after);
        Assert.Equal(original, Version(task, xml.ToString()));
        var changed = after.Equals("Tr", StringComparison.OrdinalIgnoreCase) ? "Sy" : "Tr";
        task["TT"] = changed;
        Assert.NotEqual(original, Version(task, xml.ToString()));
        task["TT"] = after; xml.SetAttributeValue("TT", changed);
        Assert.NotEqual(original, Version(task, xml.ToString()));
    }

    [Fact]
    public void NonTaskObjectsAndNestedFieldsKeepTheirOriginalRevisionSemantics()
    {
        Assert.NotEqual(ObjectEditVersion.Create("Host", "101", ObjectEditVersion.Definition(new JsonObject { ["NextEID"] = 1 }, "<Host ID='101' />")),
            ObjectEditVersion.Create("Host", "101", ObjectEditVersion.Definition(new JsonObject { ["NextEID"] = 2 }, "<Host ID='101' />")));
        Assert.NotEqual(Version(new JsonObject(), "<Task ID='101'><Source NextEID='1' /></Task>"),
            Version(new JsonObject(), "<Task ID='101'><Source NextEID='2' /></Task>"));
    }

    private static string Version(JsonObject task, string xml)
        => ObjectEditVersion.Create("Task", "101", ObjectEditVersion.Definition(task, xml));
    private static T Stub<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        var result = DispatchProxy.Create<T, TaskCommonMutationTests.Proxy>();
        ((TaskCommonMutationTests.Proxy)(object)result).Handler = handler; return result;
    }
}
