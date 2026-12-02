using System.Text.Json;

namespace DtekParsers;

public enum ZoneChangeType
{
    NoChange,
    LightRestored,
    LightRemoved
}

public static class ScheduleComparisonService
{
    public static string CreateSnapshot(Schedule schedule, string groupId)
    {
        var days = schedule.RealSchedule
            .Where(day => day.Statuses.ContainsKey(groupId))
            .ToDictionary(day => DateOnly.FromDateTime(day.Date),
                day => day.Statuses[groupId].ToDictionary(status => status.Id, status => status.Status));
        return JsonSerializer.Serialize(days);
    }

    public static void ApplySnapshot(Schedule schedule, string groupId, string? snapshot)
    {
        if (string.IsNullOrEmpty(snapshot))
            return;

        var days = JsonSerializer.Deserialize<Dictionary<DateOnly, Dictionary<int, ScheduleStatus>>>(snapshot)
            ?? throw new JsonException("Schedule snapshot is null");

        foreach (var day in schedule.RealSchedule)
        {
            if (!days.TryGetValue(DateOnly.FromDateTime(day.Date), out var previousStatuses)
                || !day.Statuses.TryGetValue(groupId, out var statuses))
                continue;

            foreach (var status in statuses)
            {
                if (!previousStatuses.TryGetValue(status.Id, out var previous))
                    continue;

                status.FirstHalfChange = Compare(previous, status.Status, firstHalf: true);
                status.SecondHalfChange = Compare(previous, status.Status, firstHalf: false);
            }
        }
    }

    private static ZoneChangeType Compare(ScheduleStatus previous, ScheduleStatus current, bool firstHalf)
    {
        var before = HasLight(previous, firstHalf);
        var after = HasLight(current, firstHalf);
        if (before == null || after == null || before == after)
            return ZoneChangeType.NoChange;

        return after.Value ? ZoneChangeType.LightRestored : ZoneChangeType.LightRemoved;
    }

    private static bool? HasLight(ScheduleStatus status, bool firstHalf) => status switch
    {
        ScheduleStatus.yes => true,
        ScheduleStatus.no => false,
        ScheduleStatus.first => !firstHalf,
        ScheduleStatus.second => firstHalf,
        ScheduleStatus.maybe => null,
        ScheduleStatus.mfirst => firstHalf ? null : true,
        ScheduleStatus.msecond => firstHalf ? true : null,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown schedule status")
    };
}
