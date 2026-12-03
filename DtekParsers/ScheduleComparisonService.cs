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

    public static void ApplySnapshot(Schedule schedule, string groupId, string? snapshot, bool allGroups = false)
    {
        if (string.IsNullOrEmpty(snapshot))
            return;

        var days = ReadSnapshot(snapshot);

        foreach (var day in schedule.RealSchedule)
        {
            if (!days.TryGetValue(DateOnly.FromDateTime(day.Date), out var previousStatuses)
                || !day.Statuses.TryGetValue(groupId, out var statuses))
                continue;

            foreach (var status in statuses)
            {
                if (!previousStatuses.TryGetValue(status.Id, out var previous))
                    continue;

                var firstHalf = Compare(previous, status.Status, firstHalf: true);
                var secondHalf = Compare(previous, status.Status, firstHalf: false);
                if (allGroups)
                {
                    status.AllGroupsFirstHalfChange = firstHalf;
                    status.AllGroupsSecondHalfChange = secondHalf;
                }
                else
                {
                    status.FirstHalfChange = firstHalf;
                    status.SecondHalfChange = secondHalf;
                }
            }
        }
    }

    public static string? AdvancePreviousSnapshot(string currentSnapshot, string? oldSnapshot, string? previousSnapshot)
    {
        if (string.IsNullOrEmpty(oldSnapshot))
            return null;

        var current = ReadSnapshot(currentSnapshot);
        var old = ReadSnapshot(oldSnapshot);
        var previous = string.IsNullOrEmpty(previousSnapshot)
            ? new Dictionary<DateOnly, Dictionary<int, ScheduleStatus>>()
            : ReadSnapshot(previousSnapshot);
        var result = new Dictionary<DateOnly, Dictionary<int, ScheduleStatus>>();

        foreach (var (date, currentStatuses) in current)
        {
            if (!old.TryGetValue(date, out var oldStatuses))
                continue;

            var changed = oldStatuses.Count != currentStatuses.Count
                || oldStatuses.Any(item => !currentStatuses.TryGetValue(item.Key, out var status) || status != item.Value);
            if (changed)
                result[date] = oldStatuses;
            else if (previous.TryGetValue(date, out var previousStatuses))
                result[date] = previousStatuses;
        }

        return result.Count == 0 ? null : JsonSerializer.Serialize(result);
    }

    private static Dictionary<DateOnly, Dictionary<int, ScheduleStatus>> ReadSnapshot(string snapshot) =>
        JsonSerializer.Deserialize<Dictionary<DateOnly, Dictionary<int, ScheduleStatus>>>(snapshot)
        ?? throw new JsonException("Schedule snapshot is null");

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
