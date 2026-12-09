// Author: Marc R. Davis (marcdavis@comcast.net)
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using MoveItAutomationUI.Services.MoveIt;
using MoveItAutomationUI.Services.MoveIt.Tasks;
using static MoveItAutomationUI.Services.MoveIt.TraditionalTasks.TraditionalTaskDefinitionEditorOperations;

namespace MoveItAutomationUI.Tests.MoveIt;

public sealed class HostFolderPathTests
{
    public static IEnumerable<object[]> SeparatorCases()
    {
        using var stream = typeof(HostFolderPathTests).Assembly.GetManifestResourceStream("MoveItAutomationUI.Tests.MoveIt.Fixtures.HostFolderPathCases.json")!;
        using var cases = JsonDocument.Parse(stream);
        foreach (var item in cases.RootElement.EnumerateArray())
            yield return new object[] { item.GetProperty("type").GetString()!, item.GetProperty("input").GetString()!,
                item.GetProperty("expected").GetString()!, item.GetProperty("collapse").GetBoolean() };
    }

    [Theory]
    [MemberData(nameof(SeparatorCases))]
    public void SeparatorsPreserveRootsWhitespaceAndMacroArguments(string type, string input, string expected, bool collapse)
    {
        Assert.Equal(expected, HostFolderPath.Normalize(type, input, collapse));
        Assert.Equal(expected, HostFolderPath.Normalize(type, expected, collapse));
    }

    private static JsonObject TaskDefinition() => JsonNode.Parse("""
        {"ID":"100","TT":"","Name":"Example","NextEID":12,"Active":0,
         "steps":[{"Source":{"ID":"11","Type":"Share","HostID":"42","Path":"/old/folder","FileMask":"*.*",
         "Parameters":{"Path":"keep/a\\b"}}}],"Parameters":{"Path":"keep/a\\b"}}
        """)!.AsObject();

    [Theory]
    [InlineData("Share", @"\in\daily")]
    [InlineData("FTP", "/in/daily")]
    public void CanonicalSaveFoldersReturnTheOriginalStringButCollapseModeStillRuns(string type, string path)
    {
        Assert.Same(path, HostFolderPath.Normalize(type, path));
        var repeated = type == "Share" ? @"\in\\daily" : "/in//daily";
        Assert.Equal(path, HostFolderPath.Normalize(type, repeated, collapseSeparators: true));
    }

    [Fact]
    public void ChangedFolderIndexMatchesIdsAcrossReorderingAndRetainsFirstMatchSemantics()
    {
        var current = TaskDefinition();
        current["steps"]!.AsArray().Add(JsonNode.Parse("""{"Source":{"ID":"12","Type":"Share","HostID":"42","Path":"/second"}}"""));
        var proposed = current.DeepClone().AsObject();
        var steps = proposed["steps"]!.AsArray();
        var first = steps[0]!.DeepClone(); steps.RemoveAt(0); steps.Add(first);
        HostFolderPath.NormalizeChangedFolders(current, proposed);
        Assert.Equal("/second", steps[0]!["Source"]!["Path"]!.ToString());
        Assert.Equal("/old/folder", steps[1]!["Source"]!["Path"]!.ToString());

        // Indexing must not introduce a duplicate-key exception or choose the last ID.
        current["steps"]!.AsArray().Add(JsonNode.Parse("""{"Destination":{"ID":"11","Type":"Share","HostID":"42","Path":"/other"}}"""));
        HostFolderPath.NormalizeChangedFolders(current, proposed);
        Assert.Equal("/old/folder", steps[1]!["Source"]!["Path"]!.ToString());
        steps[1]!["Source"]!["ID"] = "";
        HostFolderPath.NormalizeChangedFolders(current, proposed);
        Assert.Equal(@"\old\folder", steps[1]!["Source"]!["Path"]!.ToString());
        Assert.Equal("/old/folder", current["steps"]![0]!["Source"]!["Path"]!.ToString());
    }

    [Theory]
    [InlineData("Share", @"\in\daily")]
    [InlineData("FTP", "/in/daily")]
    [InlineData("SSHFTP", "/in/daily")]
    [InlineData("siLock", "/in/daily")]
    [InlineData("S3", "/in/daily")]
    [InlineData("AzureBlob", "/in/daily")]
    [InlineData("SharePoint", "/in/daily")]
    [InlineData("GoogleStorage", "/in/daily")]
    public void SharedStepComposerAndReadbackUseTheCanonicalSubmittedFolder(string type, string expected)
    {
        foreach (var kind in new[] { "Source", "Destination" })
        {
            var field = HostFolderPath.Field(type);
            var body = new JsonObject { ["ID"] = "11", ["Type"] = type, ["HostID"] = "42", [field] = "/old", ["FileMask"] = "*.*" };
            var task = new JsonObject { ["NextEID"] = 12, ["steps"] = new JsonArray(new JsonObject { [kind] = body }) };
            var patch = new JsonObject { ["Type"] = type, ["HostID"] = "42", [field] = @"/in\daily" };
            ApplySteps(task, new JsonArray(new JsonObject { ["kind"] = kind, ["id"] = "11", ["patch"] = patch.DeepClone() }));
            var saved = task["steps"]![0]![kind]!.AsObject();
            Assert.Equal(expected, saved[field]!.ToString());
            VerifyStepPatch(kind, patch, saved);
            saved[field] = "/in\\daily";
            Assert.Throws<InvalidOperationException>(() => VerifyStepPatch(kind, patch, saved));
        }
    }

    [Fact]
    public void OmittedFolderAndUnrelatedMutationsKeepAuthoritativeLocations()
    {
        var original = TaskDefinition(); var proposed = original.DeepClone().AsObject();
        proposed["Name"] = "Renamed"; proposed["Active"] = 1;
        HostFolderPath.NormalizeChangedFolders(original, proposed);
        Assert.Equal("/old/folder", proposed["steps"]![0]!["Source"]!["Path"]!.ToString());
        HostFolderPath.NormalizeStep(proposed["steps"]![0]!["Source"]!.AsObject(), new JsonObject { ["FileMask"] = "*.csv" });
        Assert.Equal("/old/folder", proposed["steps"]![0]!["Source"]!["Path"]!.ToString());
        proposed["steps"]![0]!["Source"]!["Path"] = "/new/folder";
        HostFolderPath.NormalizeChangedFolders(original, proposed);
        Assert.Equal(@"\new\folder", proposed["steps"]![0]!["Source"]!["Path"]!.ToString());
        Assert.Equal("/old/folder", original["steps"]![0]!["Source"]!["Path"]!.ToString());
        Assert.True(JsonNode.DeepEquals(original["Parameters"], proposed["Parameters"]));
    }

    [Fact]
    public void CreationTraversesNativeNestedStepsWithoutRewritingOtherPathProperties()
    {
        var task = JsonNode.Parse("""
            {"steps":[{"For":{"steps":[{"If":{"When":[{"steps":[{"Source":{"Type":"Share","Path":"a/b","FileMask":"a/b"}}]}],
              "Otherwise":{"steps":[{"Destination":{"Type":"siLock","FolderName":"a\\b","FolderID":"keep/id","Path":"opaque\\path"}}]}}}]}},
              {"Source":{"Type":"FileSystem","Path":"C:/local"}}, {"Process":{"Path":"command/arg"}}],
              "Parameters":{"Source":{"Type":"Share","Path":"parameter/value"}}}
            """)!.AsObject();
        HostFolderPath.NormalizeCreation(task);
        var folders = HostFolderPath.FolderSteps(task).ToArray();
        Assert.Equal(3, folders.Length);
        Assert.Equal(@"a\b", folders[0]["Path"]!.ToString());
        Assert.Equal("a/b", folders[0]["FileMask"]!.ToString());
        Assert.Equal("a/b", folders[1]["FolderName"]!.ToString());
        Assert.Equal("keep/id", folders[1]["FolderID"]!.ToString());
        Assert.Equal(@"opaque\path", folders[1]["Path"]!.ToString());
        Assert.Equal("C:/local", folders[2]["Path"]!.ToString());
        Assert.Equal("parameter/value", task["Parameters"]!["Source"]!["Path"]!.ToString());
        Assert.Equal("command/arg", task["steps"]![2]!["Process"]!["Path"]!.ToString());
    }

    [Fact]
    public void JsonEditorCorrectsOnlyTheChangedRealFolderAndVerifiesRawReadback()
    {
        var original = TaskDefinition();
        TaskJsonValueChange[] changes = [new(new[] { "steps", "0", "Source", "Path" }, JsonValue.Create("/new/folder")),
            new(new[] { "Parameters", "Path" }, JsonValue.Create("literal/a\\b"))];
        var saved = TaskJsonValues.Apply(original, changes);
        Assert.Equal(@"\new\folder", saved["steps"]![0]!["Source"]!["Path"]!.ToString());
        Assert.Equal("literal/a\\b", saved["Parameters"]!["Path"]!.ToString());
        TaskJsonValues.Verify(saved, changes);
        saved["steps"]![0]!["Source"]!["Path"] = "/new/folder";
        Assert.Throws<InvalidOperationException>(() => TaskJsonValues.Verify(saved, changes));
        Assert.Equal("/old/folder", original["steps"]![0]!["Source"]!["Path"]!.ToString());
    }

    [Fact]
    public void NativeCreationChangesOnlyRealFolderAttributesAndLeavesExactNoopXmlAlone()
    {
        const string xml = """
            <Task ID="100"><For><If><When><Source Type="Share" Path="/in/daily" FileMask="a/b" /></When>
            <Otherwise><Destination Type="FTP" Path="\out\daily" /></Otherwise></If></For>
            <Source Type="FileSystem" Path="C:/local" /><Parameters><Source Type="Share" Path="keep/a" /></Parameters></Task>
            """;
        var task = XElement.Parse(HostFolderPath.NormalizeNativeCreation(xml));
        Assert.Equal(@"\in\daily", task.Descendants("Source").First().Attribute("Path")!.Value);
        Assert.Equal("/out/daily", task.Descendants("Destination").Single().Attribute("Path")!.Value);
        Assert.Equal("a/b", task.Descendants("Source").First().Attribute("FileMask")!.Value);
        Assert.Equal("keep/a", task.Element("Parameters")!.Element("Source")!.Attribute("Path")!.Value);
        const string noop = "<Task>  <Source Type='FileSystem' Path='C:/local' />  </Task>";
        Assert.Equal(noop, HostFolderPath.NormalizeNativeCreation(noop));
    }

    [Fact]
    public async Task SharedSaveCorrectsDetachedPayloadBetweenCheckoutAndReadback()
    {
        var original = TaskDefinition(); var persisted = original.DeepClone().AsObject(); var events = new List<string>();
        var rest = DispatchProxy.Create<IMoveItRestClient, HostSharedCrudTests.CrudProxy>();
        ((HostSharedCrudTests.CrudProxy)(object)rest).Handler = (method, args) =>
        {
            events.Add(method.Name);
            if (method.Name == nameof(IMoveItRestClient.GetTaskAsync)) return Task.FromResult(persisted.DeepClone().AsObject());
            if (method.Name == nameof(IMoveItRestClient.UpdateTaskAsync)) persisted = ((JsonObject)args[1]!).DeepClone().AsObject();
            return Task.CompletedTask;
        };
        await new TaskJsonPersistenceService(rest).UpdateFreshAsync("100", MoveItTaskKind.Traditional,
            draft => { draft["steps"]![0]!["Source"]!["Path"] = "/new/folder"; return draft; },
            verify: saved => Assert.Equal(@"\new\folder", saved["steps"]![0]!["Source"]!["Path"]!.ToString()), requireReadback: true);
        Assert.Equal(new[] { nameof(IMoveItRestClient.CheckoutTaskV0Async), nameof(IMoveItRestClient.GetTaskAsync),
            nameof(IMoveItRestClient.UpdateTaskAsync), nameof(IMoveItRestClient.GetTaskAsync), nameof(IMoveItRestClient.ReleaseTaskCheckoutV0Async) }, events);
        Assert.Equal("/old/folder", original["steps"]![0]!["Source"]!["Path"]!.ToString());
    }

    [Fact]
    public void ImportConventionsPreserveFullUncResourceAndMacroArguments()
    {
        Assert.Equal(@"\\server\share\daily", TaskSpreadsheetPathNormalizer.NormalizeForShareHost("//server/share/daily"));
        Assert.Equal("/[Replace(\"a\\b\",\"c/d\")]/daily", TaskSpreadsheetPathNormalizer.NormalizeForNonShareHost("[Replace(\"a\\b\",\"c/d\")]\\daily"));
        Assert.Equal("\\[Replace(\"a/b\",\"c\\d\")]\\daily", TaskSpreadsheetPathNormalizer.NormalizeForShareHost("[Replace(\"a/b\",\"c\\d\")]/daily"));
    }
}
