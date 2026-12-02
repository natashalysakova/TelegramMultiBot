using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TelegramMultiBot.BackgroundServies;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;
using TelegramMultiBot.ImageCompare;

namespace BotTests;

[TestClass]
public class AddressScheduleMonitorTests
{
    private BoberDbContext _context = null!;
    private ServiceProvider _services = null!;
    private MonitorService _monitor = null!;
    private AddressJob _job = null!;
    private ElectricityGroup _firstGroup = null!;
    private ElectricityGroup _secondGroup = null!;
    private string _firstImage = null!;
    private string _secondImage = null!;
    private readonly List<SendInfo> _schedules = new();
    private readonly List<SendInfo> _addressMessages = new();

    [TestInitialize]
    public async Task Setup()
    {
        var options = new DbContextOptionsBuilder<BoberDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new BoberDbContext(options);
        _services = new ServiceCollection()
            .AddSingleton<IMonitorDataService>(new MonitorDataService(_context))
            .BuildServiceProvider();
        _monitor = new MonitorService(NullLogger<MonitorService>.Instance, _services);
        _monitor.ReadyToSend += info => _addressMessages.Add(info);
        _monitor.SendAddressSchedule = info =>
        {
            _schedules.Add(info);
            return Task.FromResult(true);
        };

        _firstImage = Path.GetTempFileName();
        _secondImage = Path.GetTempFileName();
        var location = new ElectricityLocation { Id = Guid.NewGuid(), Region = "kem", Url = "https://example.com" };
        _firstGroup = CreateGroup("GPV1.1", "first", _firstImage, location.Id);
        _secondGroup = CreateGroup("GPV1.2", "second", _secondImage, location.Id);
        _job = new AddressJob
        {
            Id = Guid.NewGuid(),
            Location = location,
            LocationId = location.Id,
            IsActive = true,
            ChatId = 123,
            MessageThreadId = 42,
            City = "Київ",
            Street = "Вулиця",
            Number = "1",
            ShouldBeSent = true,
            LastFetchedInfo = Info("GPV1.1")
        };
        _context.AddRange(location, _firstGroup, _secondGroup, _job);
        await _context.SaveChangesAsync();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _services.Dispose();
        _context.Dispose();
        File.Delete(_firstImage);
        File.Delete(_secondImage);
    }

    [TestMethod]
    public async Task SendsOnlyWhenGroupScheduleOrAddressGroupChanges()
    {
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _addressMessages);
        Assert.HasCount(1, _schedules);
        Assert.AreEqual(_firstImage, _schedules[0].Filenames.Single());
        Assert.AreEqual(123, _schedules[0].ChatId);
        Assert.AreEqual(42, _schedules[0].MessageThreadId);
        Assert.IsTrue(_schedules[0].IsSingleGroupSchedule);

        _context.ChangeTracker.Clear();
        _job = await _context.AddressJobs.Include(job => job.Location).SingleAsync();
        _firstGroup = await _context.ElectricityGroups.SingleAsync(group => group.GroupCode == "GPV1.1");
        _secondGroup = await _context.ElectricityGroups.SingleAsync(group => group.GroupCode == "GPV1.2");
        await _monitor.CheckAddressJobs();
        _secondGroup.DataSnapshot = "unrelated change";
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);
        Assert.HasCount(1, _addressMessages);

        _firstGroup.DataSnapshot = "updated";
        _context.ElectricityHistory.Add(new ElectricityHistory
        {
            LocationId = _job.LocationId,
            GroupId = _firstGroup.Id,
            JobType = ElectricityJobType.SingleGroup,
            ScheduleDay = ElectricityScheduleTime.StartOfDayUnixTime(DateTimeOffset.UtcNow),
            Updated = DateTime.Now.AddMinutes(1),
            ImagePath = _secondImage
        });
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _schedules);
        Assert.AreEqual(_secondImage, _schedules[1].Filenames.Single());

        _job.LastFetchedInfo = Info("GPV1.2");
        _job.ShouldBeSent = true;
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _schedules);
        Assert.AreEqual(_secondImage, _schedules[2].Filenames.Single());
        Assert.HasCount(2, _addressMessages);
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _schedules);
    }

    [TestMethod]
    public async Task RetriesUnavailableImagesAndFailedDelivery()
    {
        File.Delete(_firstImage);
        await _monitor.CheckAddressJobs();
        Assert.IsNull(_job.LastSentScheduleSnapshots);
        Assert.HasCount(1, _addressMessages);
        Assert.IsEmpty(_schedules);

        await File.WriteAllTextAsync(_firstImage, "image");
        _monitor.SendAddressSchedule = _ => Task.FromResult(false);
        await _monitor.CheckAddressJobs();
        Assert.IsNull(_job.LastSentScheduleSnapshots);

        _monitor.SendAddressSchedule = info =>
        {
            _schedules.Add(info);
            return Task.FromResult(true);
        };
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);
        Assert.IsNotNull(_job.LastSentScheduleSnapshots);
        Assert.HasCount(1, _addressMessages);
    }

    [TestMethod]
    public async Task SendsAllGroupsWhenMembershipChangesAndWaitsForUnknownGroups()
    {
        await _monitor.CheckAddressJobs();
        _job.LastFetchedInfo = Info("GPV1.1", "GPV1.2", "unknown");
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);

        _job.LastFetchedInfo = Info("GPV1.1", "GPV1.2");
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _schedules);
        CollectionAssert.AreEquivalent(
            new[] { _firstImage, _secondImage },
            _schedules.Skip(1).SelectMany(info => info.Filenames).ToArray());
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _schedules);
    }

    [TestMethod]
    public async Task KremMembershipChangesDoNotSendSchedulesButLaterScheduleChangesDo()
    {
        _job.Location.Region = "krem";
        _firstGroup.LocationRegion = "krem";
        _secondGroup.LocationRegion = "krem";
        await _context.SaveChangesAsync();

        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);

        _job.LastFetchedInfo = Info("GPV1.1", "GPV1.2");
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);
        _context.ChangeTracker.Clear();
        _job = await _context.AddressJobs.Include(job => job.Location).SingleAsync();
        _firstGroup = await _context.ElectricityGroups.SingleAsync(group => group.GroupCode == "GPV1.1");
        _secondGroup = await _context.ElectricityGroups.SingleAsync(group => group.GroupCode == "GPV1.2");

        _secondGroup.DataSnapshot = "updated";
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _schedules);
        Assert.AreEqual(_secondImage, _schedules[1].Filenames.Single());

        _job.LastFetchedInfo = Info();
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        _job.LastFetchedInfo = Info("GPV1.1");
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _schedules);

        _firstGroup.DataSnapshot = "updated";
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _schedules);
        Assert.AreEqual(_firstImage, _schedules[2].Filenames.Single());
    }

    [TestMethod]
    public async Task KremRetriesChangedScheduleWhenMembershipChangesAtTheSameTime()
    {
        _job.Location.Region = "krem";
        _firstGroup.LocationRegion = "krem";
        _secondGroup.LocationRegion = "krem";
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();

        _job.LastFetchedInfo = Info("GPV1.1", "GPV1.2");
        _firstGroup.DataSnapshot = "updated";
        await _context.SaveChangesAsync();
        _monitor.SendAddressSchedule = _ => Task.FromResult(false);
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _schedules);

        _context.ChangeTracker.Clear();
        _job = await _context.AddressJobs.Include(job => job.Location).SingleAsync();
        _monitor.SendAddressSchedule = info =>
        {
            _schedules.Add(info);
            return Task.FromResult(true);
        };
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _schedules);
        Assert.AreEqual(_firstImage, _schedules[1].Filenames.Single());
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _schedules);
    }

    [TestMethod]
    public async Task AddressInfoSendsOnlyWhenDisplayedDetailsChange()
    {
        var original = new BuildingInfo
        {
            Type = "1",
            SubType = "Outage",
            StartDate = "00:48 02.12.2026",
            EndDate = "06:30 02.12.2026",
            SubTypeReason = ["GPV1.1"]
        };
        _job.LastFetchedInfo = null;
        _job.ShouldBeSent = false;
        UpdateAddressInfo(original);
        Assert.IsTrue(_job.ShouldBeSent);
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _addressMessages);

        var changedHiddenFields = new BuildingInfo
        {
            Type = "2",
            SubType = original.SubType,
            StartDate = original.StartDate,
            EndDate = original.EndDate,
            SubTypeReason = ["GPV1.2"],
            Voluntarily = true
        };
        UpdateAddressInfo(changedHiddenFields);
        Assert.IsFalse(_job.ShouldBeSent);
        Assert.AreEqual(JsonSerializer.Serialize(changedHiddenFields), _job.LastFetchedInfo);
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _addressMessages);
        Assert.HasCount(2, _schedules);
        Assert.AreEqual(_secondImage, _schedules[1].Filenames.Single());

        changedHiddenFields.EndDate = "07:00 02.12.2026";
        UpdateAddressInfo(changedHiddenFields);
        Assert.IsTrue(_job.ShouldBeSent);
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(2, _addressMessages);
        StringAssert.Contains(_addressMessages[1].Caption, "07:00");

        changedHiddenFields.SubType = "";
        UpdateAddressInfo(changedHiddenFields);
        Assert.IsTrue(_job.ShouldBeSent);
        changedHiddenFields.Type = "3";
        UpdateAddressInfo(changedHiddenFields);
        Assert.IsTrue(_job.ShouldBeSent);
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(3, _addressMessages);

        changedHiddenFields.SubTypeReason = ["GPV1.1"];
        UpdateAddressInfo(changedHiddenFields);
        Assert.IsTrue(_job.ShouldBeSent);
        await _context.SaveChangesAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(4, _addressMessages);
    }

    [TestMethod]
    public async Task BuildingGroupRefreshDoesNotQueueAddressMessages()
    {
        await _monitor.CheckAddressJobs();
        var city = new City { Id = Guid.NewGuid(), Location = _job.Location, Name = _job.City };
        var street = new Street { Id = Guid.NewGuid(), City = city, Name = _job.Street };
        var ownBuilding = new Building { Id = Guid.NewGuid(), Street = street, Number = "1", GroupNames = ["GPV1.1"] };
        var otherBuilding = new Building { Id = Guid.NewGuid(), Street = street, Number = "2", GroupNames = ["old"] };
        _context.AddRange(city, street, ownBuilding, otherBuilding);
        await _context.SaveChangesAsync();

        var parser = new DtekSiteParser(_services, NullLogger<DtekSiteParser>.Instance, null!);
        var method = typeof(DtekSiteParser).GetMethod("CreateMissingAddreses", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var buildings = new Dictionary<string, BuildingInfo>
        {
            ["1"] = new() { SubTypeReason = ["GPV1.1"] },
            ["2"] = new() { SubTypeReason = ["new"] }
        };
        await (Task)method.Invoke(parser, [_services.GetRequiredService<IMonitorDataService>(), _job, buildings])!;
        Assert.IsFalse(_job.ShouldBeSent);
        CollectionAssert.AreEqual(new[] { "new" }, otherBuilding.GroupNames.ToArray());
        Assert.AreEqual(ownBuilding.Id, _job.BuildingId);

        _context.ChangeTracker.Clear();
        _job = await _context.AddressJobs.Include(job => job.Location).SingleAsync();
        await _monitor.CheckAddressJobs();
        Assert.HasCount(1, _addressMessages);
    }

    private void UpdateAddressInfo(BuildingInfo info)
    {
        var method = typeof(DtekSiteParser).GetMethod("UpdateAddressInfo", BindingFlags.NonPublic | BindingFlags.Static)!;
        method.Invoke(null, [_job, info, JsonSerializer.Serialize(info)]);
    }

    private static string Info(params string[] codes) =>
        JsonSerializer.Serialize(new BuildingInfo { SubTypeReason = codes.ToList() });

    private static ElectricityGroup CreateGroup(string code, string snapshot, string image, Guid locationId) =>
        new()
        {
            Id = Guid.NewGuid(),
            LocationRegion = "kem",
            GroupCode = code,
            GroupName = code,
            DataSnapshot = snapshot,
            History =
            [
                new ElectricityHistory
                {
                    LocationId = locationId,
                    JobType = ElectricityJobType.SingleGroup,
                    ScheduleDay = ElectricityScheduleTime.StartOfDayUnixTime(DateTimeOffset.UtcNow),
                    Updated = DateTime.Now,
                    ImagePath = image
                }
            ]
        };
}
