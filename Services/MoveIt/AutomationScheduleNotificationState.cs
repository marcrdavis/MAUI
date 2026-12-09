// Author: Marc R. Davis (marcdavis@comcast.net)
// Project: MAUI - MOVEit Automation UI
using System.Text.Json.Nodes;
using MoveItAutomationUI.Services.MoveIt.TraditionalTasks;

namespace MoveItAutomationUI.Services.MoveIt;

internal readonly record struct AutomationScheduleNotificationState(bool HasNotifications, bool AllSourcesNotify)
{
    // One inventory read per refresh; never fetch individual Tasks or Hosts for display text.
    internal static async Task<IReadOnlyDictionary<string, bool?>> LoadHostsAsync(
        IMoveItRestClient rest, IReadOnlyList<JsonObject> tasks, ILogger logger, CancellationToken cancellationToken)
    {
        if (!tasks.Any(task => Sources(task["steps"]).Any() && task["Schedules"] is not null))
            return new Dictionary<string, bool?>();
        try
        {
            return ReadHosts(await rest.GetHostsAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Schedule descriptions could not read Host notification settings; retaining interval wording.");
            return new Dictionary<string, bool?>();
        }
    }

    internal static IReadOnlyDictionary<string, bool?> ReadHosts(IReadOnlyList<JsonObject> hosts)
    {
        var result = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        foreach (var wrapper in hosts)
        {
            var host = wrapper;
            var type = MoveItRestClient.GetString(wrapper, "Type");
            foreach (var pair in wrapper)
            {
                if (pair.Value is not JsonObject typedHost) continue;
                if (MoveItRestClient.GetString(typedHost, "ID").Length == 0) continue;
                host = typedHost;
                type = pair.Key;
                break;
            }
            var id = MoveItRestClient.GetString(host, "ID").Trim();
            if (id.Length == 0) continue;
            type = TraditionalTaskHostCapabilities.NormalizeTypeCode(type);
            result[id] = TraditionalTaskHostCapabilities.SupportsFileNotifications(type)
                ? MoveItRestClient.GetString(host, "UseNotif").Trim().ToLowerInvariant() switch
                {
                    "1" or "true" => true,
                    "0" or "false" => false,
                    _ => null
                }
                : TraditionalTaskHostCapabilities.Get(type) is not null ? false : null;
        }
        return result;
    }

    internal static AutomationScheduleNotificationState ForTask(JsonObject task, IReadOnlyDictionary<string, bool?> hosts)
    {
        var states = Sources(task["steps"]).Select(source =>
        {
            var id = MoveItRestClient.GetString(source, "HostID").Trim();
            if (hosts.TryGetValue(id, out var state)) return state;
            // A known non-notifying protocol still polls even when its Host is unavailable.
            var type = TraditionalTaskHostCapabilities.NormalizeTypeCode(MoveItRestClient.GetString(source, "Type"));
            return TraditionalTaskHostCapabilities.Get(type) is not null
                && !TraditionalTaskHostCapabilities.SupportsFileNotifications(type) ? (bool?)false : null;
        }).ToList();
        return new(states.Any(state => state == true), states.Count > 0 && states.All(state => state == true));
    }

    private static IEnumerable<JsonObject> Sources(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj)
            {
                if (pair.Key.Equals("Source", StringComparison.OrdinalIgnoreCase) && pair.Value is JsonObject source)
                    yield return source;
                else
                    foreach (var nested in Sources(pair.Value)) yield return nested;
            }
        }
        else if (node is JsonArray array)
            foreach (var child in array)
                foreach (var source in Sources(child)) yield return source;
    }
}
