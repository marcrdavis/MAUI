// Author: Marc R. Davis (marcdavis@comcast.net)
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using static MoveItAutomationUI.Services.MoveIt.TraditionalTasks.TraditionalTaskDefinitionEditorOperations;

namespace MoveItAutomationUI.Services.MoveIt;

/// <summary>
/// Separator policy for Host-relative Folder fields only. This does not resolve paths,
/// add/remove roots, change case, rewrite Host Resources/URLs, or interpret runtime macros.
/// FileSystem and unknown profiles retain their existing contracts.
/// </summary>
public static class HostFolderPath
{
    private static readonly HashSet<string> ForwardSlashTypes = new(StringComparer.OrdinalIgnoreCase)
        { "FTP", "SSHFTP", "siLock", "SharePoint", "S3", "GoogleStorage", "AzureBlob", "OneDrive" };
    // MOVEit Transfer exposes a separate native Path; its editable Folder is FolderName.
    public static string Field(string type) => type.Equals("siLock", StringComparison.OrdinalIgnoreCase) ? "FolderName" : "Path";

    public static string Normalize(string? type, string? path, bool collapseSeparators = false)
    {
        var value = path ?? string.Empty;
        var separator = string.Equals(type, "Share", StringComparison.OrdinalIgnoreCase) ? '\\'
            : ForwardSlashTypes.Contains(type ?? string.Empty) ? '/' : '\0';
        if (separator == '\0' || value.Length == 0) return value;
        // Most saved folders already use the target separator. Avoid allocating a builder
        // in that case; browse/import collapse mode must still inspect repeated separators.
        if (!collapseSeparators && value.IndexOf(separator == '\\' ? '/' : '\\') < 0) return value;
        var output = new StringBuilder(value.Length);
        var depth = 0; var quote = '\0'; var escaped = false; var previousSeparator = false;
        foreach (var character in value)
        {
            // Preserve nested MOVEit macro expressions verbatim, including quoted brackets,
            // backslashes and URLs within arguments. Only literal Folder separators are changed.
            if (depth > 0)
            {
                output.Append(character);
                if (quote != '\0')
                {
                    if (escaped) escaped = false;
                    else if (character == '\\') escaped = true;
                    else if (character == quote) quote = '\0';
                }
                else if (character is '"' or '\'') quote = character;
                else if (character == '[') depth++;
                else if (character == ']') depth--;
                previousSeparator = false;
            }
            else if (character == '[') { depth = 1; output.Append(character); previousSeparator = false; }
            else if (character is '/' or '\\')
            {
                if (!collapseSeparators || !previousSeparator) output.Append(separator);
                previousSeparator = true;
            }
            else { output.Append(character); previousSeparator = false; }
        }
        return output.ToString();
    }

    public static bool IsFolderField(JsonObject task, JsonObject step, string field)
        => field.Equals(Field(GetString(step, "Type")), StringComparison.OrdinalIgnoreCase)
            && FolderSteps(task).Any(candidate => ReferenceEquals(candidate, step));

    public static void NormalizeStep(JsonObject step, JsonObject? submitted = null)
    {
        var type = GetString(step, "Type"); var field = Field(type);
        if (submitted is not null && GetNode(submitted, field) is null) return;
        var key = step.FirstOrDefault(pair => pair.Key.Equals(field, StringComparison.OrdinalIgnoreCase)).Key;
        if (key is not null && step[key] is JsonValue value && value.TryGetValue<string>(out var text))
            step[key] = Normalize(type, text);
    }

    // Only real Source/Destination bodies are visited. Parameter dictionaries, per-file state,
    // filenames and other objects coincidentally named Path must never be rewritten.
    public static IEnumerable<JsonObject> FolderSteps(JsonObject task) => VisitSteps(GetNode(task, "steps"));
    private static IEnumerable<JsonObject> VisitSteps(JsonNode? steps)
    {
        foreach (var wrapper in GetStepObjects(steps))
        {
            if (GetObject(wrapper, "Source") is JsonObject source) yield return source;
            if (GetObject(wrapper, "Destination") is JsonObject destination) yield return destination;
            if (GetObject(wrapper, "For") is JsonObject loop)
                foreach (var child in VisitSteps(GetNode(loop, "steps"))) yield return child;
            if (GetObject(wrapper, "If") is JsonObject conditional)
            {
                foreach (var branch in GetCollectionObjects(GetNode(conditional, "When"), "When"))
                    foreach (var child in VisitSteps(GetNode(branch, "steps"))) yield return child;
                if (GetObject(conditional, "Otherwise") is JsonObject otherwise)
                    foreach (var child in VisitSteps(GetNode(otherwise, "steps"))) yield return child;
            }
        }
    }
    public static void NormalizeCreation(JsonObject task)
    {
        foreach (var step in FolderSteps(task)) NormalizeStep(step);
    }
    public static void NormalizeChangedFolders(JsonObject current, JsonObject proposed)
    {
        // Index once for nested/large Tasks. Keep the former first-ID-match behavior,
        // including incomplete native definitions; blank IDs still represent new Steps.
        var originals = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var original in FolderSteps(current))
        {
            var originalId = GetString(original, "ID");
            if (originalId.Length > 0) originals.TryAdd(originalId, original);
        }
        foreach (var step in FolderSteps(proposed))
        {
            var id = GetString(step, "ID"); var field = Field(GetString(step, "Type"));
            originals.TryGetValue(id, out var before);
            // Pure Rename/Enable/Sync Swap operations preserve untouched locations. Editors
            // normalize explicitly submitted Folder fields in their shared composer instead.
            if (before is null || GetString(before, "Type") != GetString(step, "Type")
                || GetString(before, "HostID") != GetString(step, "HostID") || GetString(before, field) != GetString(step, field)) NormalizeStep(step);
        }
    }
    public static string NormalizeNativeCreation(string xml)
    {
        var task = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        if (task.Name.LocalName != "Task") return xml;
        var changed = false;
        void Visit(XElement parent)
        {
            foreach (var child in parent.Elements())
            {
                if (child.Name.LocalName is "Source" or "Destination")
                {
                    var type = (string?)child.Attribute("Type") ?? "";
                    if (child.Attribute(Field(type)) is XAttribute path)
                    {
                        var normalized = Normalize(type, path.Value);
                        if (normalized != path.Value) { path.Value = normalized; changed = true; }
                    }
                }
                if (child.Name.LocalName is "For" or "If" or "When" or "Otherwise") Visit(child);
            }
        }
        Visit(task);
        return changed ? task.ToString(SaveOptions.DisableFormatting) : xml;
    }
}
