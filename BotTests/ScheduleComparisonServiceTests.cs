using System.Reflection;
using DtekParsers;
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using Moq;
using TelegramMultiBot.BackgroundServies;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;

namespace BotTests;

[TestClass]
public class ScheduleComparisonServiceTests
{
    [TestMethod]
    public void SnapshotComparesMatchingDatesGroupsAndHalfHours()
    {
        var old = CreateSchedule(new DateTime(2026, 12, 2), "1",
            ScheduleStatus.no, ScheduleStatus.yes, ScheduleStatus.first, ScheduleStatus.maybe);
        var snapshot = ScheduleComparisonService.CreateSnapshot(old, "1");
        var current = CreateSchedule(new DateTime(2026, 12, 2), "1",
            ScheduleStatus.yes, ScheduleStatus.no, ScheduleStatus.second, ScheduleStatus.yes);
        current.RealSchedule[0].DateTimeStamp = 999;

        ScheduleComparisonService.ApplySnapshot(current, "1", snapshot);
        var statuses = current.RealSchedule[0].Statuses["1"].ToArray();

        Assert.AreEqual(ZoneChangeType.LightRestored, statuses[0].FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRestored, statuses[0].SecondHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, statuses[1].FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, statuses[1].SecondHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRestored, statuses[2].FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, statuses[2].SecondHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, statuses[3].FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, statuses[3].SecondHalfChange);
    }

    [TestMethod]
    public void SnapshotDoesNotInventChangesForMissingDatesGroupsOrSlots()
    {
        var old = CreateSchedule(new DateTime(2026, 12, 2), "1", ScheduleStatus.no);
        var snapshot = ScheduleComparisonService.CreateSnapshot(old, "1");
        var otherDay = CreateSchedule(new DateTime(2026, 12, 3), "1", ScheduleStatus.yes);
        var otherGroup = CreateSchedule(new DateTime(2026, 12, 2), "2", ScheduleStatus.yes);
        var newSlot = CreateSchedule(new DateTime(2026, 12, 2), "1", ScheduleStatus.no, ScheduleStatus.no);

        ScheduleComparisonService.ApplySnapshot(otherDay, "1", snapshot);
        ScheduleComparisonService.ApplySnapshot(otherGroup, "1", snapshot);
        ScheduleComparisonService.ApplySnapshot(newSlot, "1", snapshot);

        Assert.AreEqual(ZoneChangeType.NoChange, otherDay.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, otherGroup.RealSchedule[0].Statuses["2"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, newSlot.RealSchedule[0].Statuses["1"].Last().FirstHalfChange);
    }

    [TestMethod]
    public async Task HtmlDisplaysRestoredSlotsEvenWhenNoOutagesRemain()
    {
        var previous = CreateSchedule(new DateTime(2026, 12, 2), "1", ScheduleStatus.no);
        var current = CreateSchedule(new DateTime(2026, 12, 2), "1", ScheduleStatus.yes);
        ScheduleComparisonService.ApplySnapshot(current, "1", ScheduleComparisonService.CreateSnapshot(previous, "1"), allGroups: true);
        var generator = new ScheduleImageGenerator(Mock.Of<ILogger<ScheduleImageGenerator>>());
        var tablesMethod = typeof(ScheduleImageGenerator).GetMethod("CreateAllGroupsTables", BindingFlags.Static | BindingFlags.NonPublic)!;
        var tables = (List<PrintTable>)tablesMethod.Invoke(null, [current])!;
        var method = typeof(ScheduleImageGenerator).GetMethod("GenerateScheduleBody", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = await (Task<string>)method.Invoke(generator, ["Schedule", tables, ""])!;
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        Assert.IsNotNull(doc.DocumentNode.SelectSingleNode("//td[contains(@class,'first-restored') and contains(@class,'second-restored')]"));
        Assert.IsNotNull(doc.GetElementbyId("legend-changes"));
        Assert.IsNotNull(doc.DocumentNode.SelectSingleNode("//style[contains(text(), 'first-restored')]"));
    }

    [TestMethod]
    public async Task ParserKeepsPreviousSnapshotForRegeneration()
    {
        var date = new DateTime(2026, 12, 2);
        var dbGroup = new ElectricityGroup
        {
            LocationRegion = "region", GroupCode = "1", GroupName = "Group 1", DataSnapshot = null
        };
        var db = new Mock<IMonitorDataService>();
        db.Setup(x => x.GetGroupByCodeAndLocationRegion("region", "1", false)).ReturnsAsync(dbGroup);
        var method = typeof(DtekSiteParser).GetMethod("PrepareScheduleComparisons", BindingFlags.Static | BindingFlags.NonPublic)!;

        async Task Prepare(Schedule schedule, bool updated, bool generate)
        {
            var task = (Task)method.Invoke(null, [db.Object, schedule, "region", updated, generate])!;
            await task;
        }

        await Prepare(CreateSchedule(date, "1", ScheduleStatus.no), false, false);
        var current = CreateSchedule(date, "1", ScheduleStatus.yes);
        await Prepare(current, true, true);
        Assert.AreEqual(ZoneChangeType.LightRestored, current.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
        Assert.IsNotNull(dbGroup.PreviousScheduleSnapshot);

        var regenerated = CreateSchedule(date, "1", ScheduleStatus.yes);
        await Prepare(regenerated, false, true);
        Assert.AreEqual(ZoneChangeType.LightRestored, regenerated.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
    }

    [TestMethod]
    public async Task ParserPreservesChangesForEachDateAcrossUnrelatedUpdates()
    {
        var date = new DateTime(2026, 12, 2);
        var dbGroup = new ElectricityGroup
        {
            LocationRegion = "region", GroupCode = "1", GroupName = "Group 1", DataSnapshot = null
        };
        var db = new Mock<IMonitorDataService>();
        db.Setup(x => x.GetGroupByCodeAndLocationRegion("region", "1", false)).ReturnsAsync(dbGroup);
        var method = typeof(DtekSiteParser).GetMethod("PrepareScheduleComparisons", BindingFlags.Static | BindingFlags.NonPublic)!;

        Schedule TwoDays(ScheduleStatus firstDay, ScheduleStatus secondDay)
        {
            var schedule = CreateSchedule(date, "1", firstDay);
            schedule.RealSchedule.Add(CreateSchedule(date.AddDays(1), "1", secondDay).RealSchedule[0]);
            return schedule;
        }

        async Task Prepare(Schedule schedule)
        {
            await (Task)method.Invoke(null, [db.Object, schedule, "region", true, true])!;
        }

        await Prepare(TwoDays(ScheduleStatus.no, ScheduleStatus.yes));
        var firstUpdate = TwoDays(ScheduleStatus.yes, ScheduleStatus.yes);
        await Prepare(firstUpdate);
        Assert.AreEqual(ZoneChangeType.LightRestored, firstUpdate.RealSchedule[0].Statuses["1"].First().FirstHalfChange);

        var secondUpdate = TwoDays(ScheduleStatus.yes, ScheduleStatus.no);
        await Prepare(secondUpdate);
        Assert.AreEqual(ZoneChangeType.LightRestored, secondUpdate.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, secondUpdate.RealSchedule[1].Statuses["1"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, secondUpdate.RealSchedule[0].Statuses["1"].First().AllGroupsFirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, secondUpdate.RealSchedule[1].Statuses["1"].First().AllGroupsFirstHalfChange);

        var unchangedUpdate = TwoDays(ScheduleStatus.yes, ScheduleStatus.no);
        await Prepare(unchangedUpdate);
        Assert.AreEqual(ZoneChangeType.LightRestored, unchangedUpdate.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, unchangedUpdate.RealSchedule[1].Statuses["1"].First().FirstHalfChange);

        var changedAgain = TwoDays(ScheduleStatus.no, ScheduleStatus.no);
        await Prepare(changedAgain);
        Assert.AreEqual(ZoneChangeType.LightRemoved, changedAgain.RealSchedule[0].Statuses["1"].First().FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, changedAgain.RealSchedule[1].Statuses["1"].First().FirstHalfChange);
    }

    [TestMethod]
    public async Task AllGroupsImageComparesOnlyWithImmediatelyPreviousUpdate()
    {
        var date = new DateTime(2026, 12, 2);
        var groups = new Dictionary<string, ElectricityGroup>
        {
            ["1"] = new() { LocationRegion = "region", GroupCode = "1", GroupName = "Group 1", DataSnapshot = null },
            ["2"] = new() { LocationRegion = "region", GroupCode = "2", GroupName = "Group 2", DataSnapshot = null }
        };
        var db = new Mock<IMonitorDataService>();
        db.Setup(x => x.GetGroupByCodeAndLocationRegion("region", It.IsAny<string>(), false))
            .ReturnsAsync((string _, string group, bool _) => groups[group]);
        var prepare = typeof(DtekSiteParser).GetMethod("PrepareScheduleComparisons", BindingFlags.Static | BindingFlags.NonPublic)!;

        Schedule TwoGroups(ScheduleStatus first, ScheduleStatus second)
        {
            var schedule = CreateSchedule(date, "1", first);
            var other = CreateSchedule(date, "2", second);
            schedule.Groups.Add(other.Groups[0]);
            schedule.RealSchedule[0].Statuses["2"] = other.RealSchedule[0].Statuses["2"];
            return schedule;
        }

        async Task Prepare(Schedule schedule, bool updated = true)
        {
            await (Task)prepare.Invoke(null, [db.Object, schedule, "region", updated, true])!;
        }

        await Prepare(TwoGroups(ScheduleStatus.yes, ScheduleStatus.yes));
        await Prepare(TwoGroups(ScheduleStatus.no, ScheduleStatus.yes));
        var current = TwoGroups(ScheduleStatus.no, ScheduleStatus.first);
        await Prepare(current);

        var unchanged = current.RealSchedule[0].Statuses["1"].First();
        var changed = current.RealSchedule[0].Statuses["2"].First();
        Assert.AreEqual(ZoneChangeType.LightRemoved, unchanged.FirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, unchanged.AllGroupsFirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, unchanged.AllGroupsSecondHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, changed.AllGroupsFirstHalfChange);
        Assert.AreEqual(ZoneChangeType.NoChange, changed.AllGroupsSecondHalfChange);

        var generator = new ScheduleImageGenerator(Mock.Of<ILogger<ScheduleImageGenerator>>());
        var tablesMethod = typeof(ScheduleImageGenerator).GetMethod("CreateAllGroupsTables", BindingFlags.Static | BindingFlags.NonPublic)!;
        var tables = (List<PrintTable>)tablesMethod.Invoke(null, [current])!;
        var bodyMethod = typeof(ScheduleImageGenerator).GetMethod("GenerateScheduleBody", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var html = await (Task<string>)bodyMethod.Invoke(generator, ["Schedule", tables, ""])!;
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        var rows = doc.DocumentNode.SelectNodes("//tbody[@id='schedule-body']/tr");
        Assert.AreEqual("no", rows[0].SelectNodes("td")[1].GetAttributeValue("class", ""));
        Assert.AreEqual("first first-removed", rows[1].SelectNodes("td")[1].GetAttributeValue("class", ""));

        var regenerated = TwoGroups(ScheduleStatus.no, ScheduleStatus.first);
        await Prepare(regenerated, updated: false);
        Assert.AreEqual(ZoneChangeType.NoChange, regenerated.RealSchedule[0].Statuses["1"].First().AllGroupsFirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, regenerated.RealSchedule[0].Statuses["2"].First().AllGroupsFirstHalfChange);

        var unchangedUpdate = TwoGroups(ScheduleStatus.no, ScheduleStatus.first);
        await Prepare(unchangedUpdate);
        Assert.AreEqual(ZoneChangeType.NoChange, unchangedUpdate.RealSchedule[0].Statuses["2"].First().AllGroupsFirstHalfChange);
        Assert.AreEqual(ZoneChangeType.LightRemoved, unchangedUpdate.RealSchedule[0].Statuses["2"].First().FirstHalfChange);

        var regeneratedUnchanged = TwoGroups(ScheduleStatus.no, ScheduleStatus.first);
        await Prepare(regeneratedUnchanged, updated: false);
        Assert.AreEqual(ZoneChangeType.NoChange, regeneratedUnchanged.RealSchedule[0].Statuses["2"].First().AllGroupsFirstHalfChange);
    }

    private static Schedule CreateSchedule(DateTime date, string group, params ScheduleStatus[] statuses) => new()
    {
        Updated = date,
        Groups = [new ScheduleGroup { Id = group, GroupName = "Group 1" }],
        TimeZones = statuses.Select((_, index) => new ScheduleTimeZone
        {
            Id = index + 1, Short = "00-01", Start = "00:00", End = "01:00"
        }).ToList(),
        RealSchedule =
        [
            new RealSchedule
            {
                Date = date,
                DateTimeStamp = 123,
                Updated = date,
                Statuses = new()
                {
                    [group] = statuses.Select((status, index) => new LightStatus { Id = index + 1, Status = status }).ToArray()
                }
            }
        ]
    };
}
