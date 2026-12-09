using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MoveItAutomationUI.Models;
using MoveItAutomationUI.Services.MoveIt;

namespace MoveItAutomationUI.Tests.MoveIt;

public sealed class AutomationScheduleDescriptionTests
{
    [Theory]
    [InlineData(true, true, false, "When files arrive")]
    [InlineData(true, true, true, "Every 15 minutes or when files arrive")]
    [InlineData(true, false, false, "Every 15 minutes or when files arrive")]
    [InlineData(true, false, true, "Every 15 minutes or when files arrive")]
    [InlineData(false, false, false, "Every 15 minutes")]
    [InlineData(false, false, true, "Every 15 minutes")]
    public void RepeatingScheduleUsesSourceAndPerSchedulePollingState(bool hasNotifications, bool allNotify, bool poll, string expected)
    {
        var task = Definition();
        task["Schedules"]!["Schedule"]!["RunEvenIfNotif"] = poll ? 1 : 0;
        var original = task.ToJsonString();
        Assert.Equal($"Daily · {expected}, 12:00 AM–11:59 PM",
            AutomationScheduleDescriptionFormatter.DescribeTaskSchedules(task["Schedules"], new(hasNotifications, allNotify)));
        Assert.Equal(original, task.ToJsonString());
    }

    [Fact]
    public void DifferentSchedulesKeepIndependentPollingAndSuccessOptions()
    {
        var schedule = Definition()["Schedules"]!["Schedule"]!.DeepClone();
        var polling = schedule.DeepClone();
        polling["RunEvenIfNotif"] = true;
        polling["OnlyUntilFirstSuccess"] = 1;
        var schedules = new JsonObject { ["Schedule"] = new JsonArray(schedule, polling) };
        Assert.Equal("Daily · When files arrive, 12:00 AM–11:59 PM; Daily · Every 15 minutes or when files arrive, 12:00 AM–11:59 PM · until first success",
            AutomationScheduleDescriptionFormatter.DescribeTaskSchedules(schedules, new(true, true)));
    }

    [Theory]
    [InlineData(0, " · overnight")]
    [InlineData(1, " · overnight (before midnight)")]
    [InlineData(2, " · overnight (after midnight)")]
    public void OvernightLabelsRemainIntact(int multi, string suffix)
    {
        Assert.Equal("When files arrive, 11:00 PM–1:00 AM" + suffix,
            AutomationScheduleDescriptionFormatter.DescribeInterval(new(23, 0), new(1, 0), 15, multi, new(true, true)));
    }

    [Fact]
    public void SingleRunAndInvalidTimesDoNotBecomeNotificationWindows()
    {
        Assert.Equal("At 8:00 AM", AutomationScheduleDescriptionFormatter.DescribeInterval(new(8, 0), new(8, 0), 15, 0, new(true, true)));
        var schedule = Definition()["Schedules"]!["Schedule"]!;
        schedule["Frequency"]!["Interval"]!["StartTime"] = "invalid";
        Assert.Equal("Daily · Schedule details unavailable", AutomationScheduleDescriptionFormatter.DescribeTaskSchedules(schedule, new(true, true)));
        Assert.Equal("", AutomationScheduleDescriptionFormatter.DescribeTaskSchedules(null));
        Assert.Equal("Every 1 minute, 8:00 AM–9:00 AM", AutomationScheduleDescriptionFormatter.DescribeInterval(new(8, 0), new(9, 0), 1, 0));
    }

    [Theory]
    [InlineData("Share")]
    [InlineData("siLock")]
    [InlineData("FileSystem")]
    public void NotificationCapableHostsUseAuthoritativeFlag(string type)
    {
        foreach (var flag in new[] { "1", "true", "True" })
        {
            var hosts = AutomationScheduleNotificationState.ReadHosts([new JsonObject
                { [type] = new JsonObject { ["ID"] = "1", ["UseNotif"] = flag } }]);
            Assert.Equal(new(true, true), AutomationScheduleNotificationState.ForTask(Definition(), hosts));
        }
    }

    [Fact]
    public void NestedAdvancedSourcesAndBothSyncFoldersIncludeMixedAndUnknownState()
    {
        var task = Definition();
        var source = task["steps"]![0]!.DeepClone();
        var second = source.DeepClone();
        second["Source"]!["HostID"] = "2";
        second["Source"]!["Type"] = "FTP";
        task["steps"] = new JsonArray(new JsonObject { ["For"] = new JsonObject { ["steps"] = new JsonArray(source, second) } });
        var hosts = AutomationScheduleNotificationState.ReadHosts([
            new JsonObject { ["Share"] = new JsonObject { ["ID"] = "1", ["UseNotif"] = 1 } },
            new JsonObject { ["FTP"] = new JsonObject { ["ID"] = "2", ["UseNotif"] = 1 } }]);
        Assert.Equal(new(true, false), AutomationScheduleNotificationState.ForTask(task, hosts));
        // Both Sync folders are native Source entries and use the same evaluation.
        task["steps"] = task["steps"]![0]!["For"]!["steps"]!.DeepClone();
        Assert.Equal(new(true, false), AutomationScheduleNotificationState.ForTask(task, hosts));
        task["steps"]![1]!["Source"]!["Type"] = "Share";
        Assert.Equal(new(true, false), AutomationScheduleNotificationState.ForTask(task,
            new Dictionary<string, bool?> { ["1"] = true }));
        Assert.Equal(default, AutomationScheduleNotificationState.ForTask(task, new Dictionary<string, bool?>()));
        task.Remove("steps");
        Assert.Equal(default, AutomationScheduleNotificationState.ForTask(task, hosts));
    }

    [Fact]
    public void MissingOrDisabledFlagsAndFlatLocalHostDoNotInventNotifications()
    {
        var task = Definition();
        task["steps"]![0]!["Source"]!["HostID"] = "0";
        foreach (var flag in new string?[] { null, "0", "false", "invalid" })
        {
            var hosts = AutomationScheduleNotificationState.ReadHosts([new JsonObject
                { ["ID"] = "0", ["Type"] = "FileSystem", ["UseNotif"] = flag }]);
            Assert.Equal(default, AutomationScheduleNotificationState.ForTask(task, hosts));
        }
        Assert.Equal(new(true, true), AutomationScheduleNotificationState.ForTask(task,
            AutomationScheduleNotificationState.ReadHosts([new JsonObject { ["ID"] = "0", ["Type"] = "FileSystem", ["UseNotif"] = true }])));
    }

    [Fact]
    public async Task HostReadFailureFallsBackAndCancellationPropagates()
    {
        var rest = DispatchProxy.Create<IMoveItRestClient, HostProxy>();
        var proxy = (HostProxy)(object)rest;
        var hosts = await AutomationScheduleNotificationState.LoadHostsAsync(rest, [Definition(), Definition()], NullLogger.Instance, default);
        Assert.Empty(hosts);
        Assert.Equal(1, proxy.Calls);
        Assert.Contains("Every 15 minutes", AutomationScheduleDescriptionFormatter.DescribeTaskSchedules(
            Definition()["Schedules"], AutomationScheduleNotificationState.ForTask(Definition(), hosts)));
        proxy.Cancel = true;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            AutomationScheduleNotificationState.LoadHostsAsync(rest, [Definition()], NullLogger.Instance, default));
    }

    [Fact]
    public async Task GridUsesOneHostReadAndRefreshesDescriptionsWhenNotificationSettingsChange()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var rest = DispatchProxy.Create<IMoveItRestClient, GridProxy>();
        var proxy = (GridProxy)(object)rest;
        // Supply identity for the existing user/server-scoped cache contract.
        var session = DispatchProxy.Create<IMoveItSessionService, SessionProxy>();
        var service = new AutomationTaskService(rest, null!, session, cache, new Options(), NullLogger<AutomationTaskService>.Instance);
        var first = await service.GetTaskSnapshotAsync(true);
        Assert.Equal(3, first.Tasks.Count);
        Assert.All(first.Tasks, task => Assert.Equal("Daily · When files arrive, 12:00 AM–11:59 PM", task.Schedule));
        Assert.Equal(1, proxy.HostReads);
        proxy.Notifications = false;
        var second = await service.GetTaskSnapshotAsync(true);
        Assert.All(second.Tasks, task => Assert.Equal("Daily · Every 15 minutes, 12:00 AM–11:59 PM", task.Schedule));
        Assert.Equal(2, proxy.HostReads);
    }

    private sealed class Options : IOptionsSnapshot<TaskBehaviorOptions>
    {
        public TaskBehaviorOptions Value { get; } = new();
        public TaskBehaviorOptions Get(string? name) => Value;
    }

    public class SessionProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => new MoveItSessionState { ServerKey = "Test", Username = "tester" };
    }

    public class GridProxy : DispatchProxy
    {
        public int HostReads { get; private set; }
        public bool Notifications { get; set; } = true;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IMoveItRestClient.GetTaskGridDefinitionsAsync):
                    return Task.FromResult<IReadOnlyList<JsonObject>>(new[] { "Tr", "COS", "Sy" }.Select(type =>
                    {
                        var task = Definition(); task["ID"] = type; task["Name"] = type; task["TT"] = type; task["Active"] = 1;
                        return task;
                    }).ToList());
                case nameof(IMoveItRestClient.GetHostsAsync):
                    HostReads++;
                    return Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject
                        { ["Share"] = new JsonObject { ["ID"] = "1", ["UseNotif"] = Notifications } }]);
                case nameof(IMoveItRestClient.GetRunningTasksAsync):
                    return Task.FromResult<IReadOnlyList<MoveItRunningTask>>([]);
                case nameof(IMoveItRestClient.GetTaskRunsAsync):
                    return Task.FromResult<IReadOnlyList<MoveItTaskRunRecord>>([]);
                default: throw new NotSupportedException(method.Name);
            }
        }
    }

    private static JsonObject Definition() => JsonNode.Parse("""
        {"ID":"1","steps":[{"Source":{"HostID":"1","Type":"Share"}}],
         "Schedules":{"Schedule":{"Days":{"DayOfWeek":["Monday","Tuesday","Wednesday","Thursday","Friday","Saturday","Sunday"]},
         "Frequency":{"Interval":{"StartTime":"00:00","EndTime":"23:59","EveryMinutes":15}},"RunEvenIfNotif":0}}}
        """)!.AsObject();

    public class HostProxy : DispatchProxy
    {
        public int Calls { get; private set; }
        public bool Cancel { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IMoveItRestClient.GetHostsAsync), method!.Name);
            Calls++;
            return Task.FromException<IReadOnlyList<JsonObject>>(Cancel ? new OperationCanceledException() : new InvalidOperationException("Host access unavailable"));
        }
    }
}
