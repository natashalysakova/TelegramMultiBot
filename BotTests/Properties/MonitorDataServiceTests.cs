using Microsoft.EntityFrameworkCore;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;

namespace BotTests.Properties
{
    [TestClass]
    public class MonitorDataServiceTests
    {
        IMonitorDataService _service;
        BoberDbContext _context;

        public MonitorDataServiceTests()
        {
            _context = GetContext(Guid.NewGuid().ToString());
            _service = new MonitorDataService(_context);
        }

        [TestMethod]
        public async Task GetLocationsTest()
        {
            var result = await _service.GetLocations();

            Assert.HasCount(2, result);
        }

        [TestMethod]
        [DataRow("kem")]
        [DataRow("krem")]
        public async Task GetLocationByRegion_ReturnsExpectedResult (string region)
        {
            var result = await _service.GetLocationByRegion(region);

            Assert.IsNotNull(result);
            Assert.AreEqual(region, result.Region);
        }

        [TestMethod]
        [DataRow("notExisting")]
        [DataRow("")]
        [DataRow(null)]
        [DataRow("     ")]
        public async Task GetLocationByRegion_ReturnsNull(string region)
        {
            var result = await _service.GetLocationByRegion(region);

            Assert.IsNull(result);
        }

        [TestMethod]
        public async Task GetAllGroupsTest()
        {
            var result = await _service.GetAllGroups();

            Assert.IsNotNull(result);
            Assert.HasCount(6, result);
        }

        [TestMethod]
        [DataRow("kem")]
        [DataRow("krem")]
        public async Task GetGroupByCodeAndLocationRegion_ReturnsExpectedResult(string region)
        {
            var result = await _service.GetGroupByCodeAndLocationRegion(region, "group_1");

            Assert.IsNotNull(result);
            Assert.AreEqual(region, result.LocationRegion);
            Assert.AreEqual("group_1", result.GroupCode);
        }

        [TestMethod]
        public async Task GetActiveAddressJobs_ReturnsOnlyActiveJobsForChat()
        {
            var location = await _context.ElectricityLocations.FirstAsync();
            _context.AddressJobs.AddRange(
                new AddressJob { Id = Guid.NewGuid(), LocationId = location.Id, ChatId = 123, City = "Київ", Street = "Вулиця 1", Number = "1", IsActive = true },
                new AddressJob { Id = Guid.NewGuid(), LocationId = location.Id, ChatId = 123, City = "Київ", Street = "Вулиця 2", Number = "2", IsActive = false },
                new AddressJob { Id = Guid.NewGuid(), LocationId = location.Id, ChatId = 456, City = "Київ", Street = "Вулиця 3", Number = "3", IsActive = true });
            await _context.SaveChangesAsync();

            var result = await _service.GetActiveAddressJobs(123);

            Assert.AreEqual(1, result.Count());
            Assert.AreEqual("Вулиця 1", result.Single().Street);
        }

        [TestMethod]
        public async Task DeactivateAddressJob_OnlyDeactivatesJobOwnedByChat()
        {
            var location = await _context.ElectricityLocations.FirstAsync();
            var job = new AddressJob
            {
                Id = Guid.NewGuid(),
                LocationId = location.Id,
                ChatId = 123,
                City = "Київ",
                Street = "Вулиця",
                Number = "1",
                IsActive = true
            };
            _context.AddressJobs.Add(job);
            await _context.SaveChangesAsync();

            Assert.IsFalse(await _service.DeactivateAddressJob(job.Id, 456));
            Assert.IsTrue(job.IsActive);
            Assert.IsTrue(await _service.DeactivateAddressJob(job.Id, 123));
            Assert.IsFalse(job.IsActive);
            Assert.IsFalse(await _service.DeactivateAddressJob(job.Id, 123));
        }

        [TestMethod]
        public async Task GetAddressChoices_ReturnsOnlyChildrenOfSelectedParent()
        {
            var location = await _context.ElectricityLocations.FirstAsync();
            var city = new City
            {
                Id = Guid.NewGuid(),
                LocationId = location.Id,
                Name = "Місто"
            };
            var otherCity = new City
            {
                Id = Guid.NewGuid(),
                LocationId = location.Id,
                Name = "Інше місто"
            };
            var street = new Street
            {
                Id = Guid.NewGuid(),
                CityId = city.Id,
                Name = "Вулиця"
            };
            var otherStreet = new Street
            {
                Id = Guid.NewGuid(),
                CityId = otherCity.Id,
                Name = "Інша вулиця"
            };
            _context.Cities.AddRange(city, otherCity);
            _context.Streets.AddRange(street, otherStreet);
            _context.Buildings.AddRange(
                new Building { Id = Guid.NewGuid(), StreetId = street.Id, Number = "2" },
                new Building { Id = Guid.NewGuid(), StreetId = street.Id, Number = "1" },
                new Building { Id = Guid.NewGuid(), StreetId = otherStreet.Id, Number = "3" });
            await _context.SaveChangesAsync();

            var streets = (await _service.GetAvailableStreetsByCity(city.Id)).ToList();
            var buildings = (await _service.GetAvailableBuildingsByStreet(street.Id)).ToList();

            CollectionAssert.AreEqual(new[] { street.Id }, streets.Select(item => item.Id).ToArray());
            CollectionAssert.AreEqual(new[] { "1", "2" }, buildings.Select(item => item.Number).ToArray());
        }

        [TestMethod]
        [DataRow("2025-12-01T21:30:00Z", "2025-11-30T22:00:00Z")]
        [DataRow("2025-12-01T22:30:00Z", "2025-12-01T22:00:00Z")]
        [DataRow("2026-07-01T21:30:00Z", "2026-07-01T21:00:00Z")]
        public async Task CurrentImagesUseKyivMidnight(string now, string expectedMidnight)
        {
            var midnight = DateTimeOffset.Parse(expectedMidnight).ToUnixTimeSeconds();
            var location = await _context.ElectricityLocations.SingleAsync(x => x.Region == "kem");
            var group = await _context.ElectricityGroups.SingleAsync(x => x.LocationRegion == "kem" && x.GroupCode == "group_1");
            _context.ElectricityHistory.AddRange(
                History("yesterday", midnight - 86400, DateTime.UnixEpoch, ElectricityJobType.SingleGroup, location.Id, group.Id),
                History("older", midnight, DateTime.UnixEpoch, ElectricityJobType.SingleGroup, location.Id, group.Id),
                History("today", midnight, DateTime.UnixEpoch.AddDays(1), ElectricityJobType.SingleGroup, location.Id, group.Id),
                History("tomorrow", midnight + 86400, DateTime.UnixEpoch, ElectricityJobType.SingleGroup, location.Id, group.Id),
                History("all-groups", midnight, DateTime.UnixEpoch, ElectricityJobType.AllGroups, location.Id, null));
            await _context.SaveChangesAsync();

            var service = new MonitorDataService(_context, new FixedTimeProvider(DateTimeOffset.Parse(now)));
            var groupImages = await service.GetCurrentScheduleImagesForGroupRegion("group_1", "kem", ElectricityJobType.SingleGroup);
            var regionImages = await service.GetCurrentScheduleImagesForRegion("kem");

            CollectionAssert.AreEquivalent(new[] { "today", "tomorrow" }, groupImages.ToArray());
            CollectionAssert.AreEquivalent(new[] { "all-groups" }, regionImages.ToArray());
        }

        [TestMethod]
        public async Task CurrentImagesUseLatestImageAndItsLastCoveredDay()
        {
            var today = DateTimeOffset.Parse("2025-12-01T22:00:00Z").ToUnixTimeSeconds();
            var location = await _context.ElectricityLocations.SingleAsync(x => x.Region == "kem");
            var group = await _context.ElectricityGroups.SingleAsync(x => x.LocationRegion == "kem" && x.GroupCode == "group_1");
            var older = History("older", today - 86400, DateTime.UnixEpoch, ElectricityJobType.SingleGroup, location.Id, group.Id);
            older.LastScheduleDay = today + 86400;
            older.CreatedAt = DateTimeOffset.Parse("2025-12-01T10:00:00Z");
            var latest = History("latest", today - 86400, DateTime.UnixEpoch, ElectricityJobType.SingleGroup, location.Id, group.Id);
            latest.LastScheduleDay = today;
            latest.CreatedAt = DateTimeOffset.Parse("2025-12-01T11:00:00Z");
            var allGroups = History("all-groups", today - 86400, DateTime.UnixEpoch, ElectricityJobType.AllGroups, location.Id, null);
            allGroups.LastScheduleDay = today;
            _context.ElectricityHistory.AddRange(older, latest, allGroups);
            await _context.SaveChangesAsync();
            var service = new MonitorDataService(_context, new FixedTimeProvider(DateTimeOffset.Parse("2025-12-02T12:00:00Z")));

            var images = await service.GetCurrentScheduleImagesForGroupRegion("group_1", "kem", ElectricityJobType.SingleGroup);
            CollectionAssert.AreEqual(new[] { "latest" }, images.ToArray());
            var regionImages = await service.GetCurrentScheduleImagesForRegion("kem");
            CollectionAssert.AreEqual(new[] { "all-groups" }, regionImages.ToArray());

            latest.LastScheduleDay = today - 86400;
            allGroups.LastScheduleDay = today - 86400;
            await _context.SaveChangesAsync();
            Assert.IsEmpty(await service.GetCurrentScheduleImagesForGroupRegion("group_1", "kem", ElectricityJobType.SingleGroup));
            Assert.IsEmpty(await service.GetCurrentScheduleImagesForRegion("kem"));
        }

        [TestMethod]
        public async Task MissingCoverageIsDetectedAndImageRegenerationUpdatesLatestRecord()
        {
            var location = await _context.ElectricityLocations.SingleAsync(x => x.Region == "kem");
            Assert.IsTrue(await _service.LatestScheduleNeedsCoverage(location.Id));
            var older = History("older", 100, DateTime.UnixEpoch, ElectricityJobType.AllGroups, location.Id, null);
            var latest = History("latest", 100, DateTime.UnixEpoch.AddDays(1), ElectricityJobType.AllGroups, location.Id, null);
            _context.ElectricityHistory.AddRange(older, latest);
            await _context.SaveChangesAsync();
            Assert.IsTrue(await _service.LatestScheduleNeedsCoverage(location.Id));

            await _service.UpdateHistoryImagePath(location.Id, null, 100, 200, ElectricityJobType.AllGroups, "regenerated", latest.Updated);
            await _service.ApplyChanges();

            Assert.AreEqual("older", older.ImagePath);
            Assert.AreEqual("regenerated", latest.ImagePath);
            Assert.AreEqual(200L, latest.LastScheduleDay);
            Assert.IsFalse(await _service.LatestScheduleNeedsCoverage(location.Id));
        }

        private static ElectricityHistory History(
            string path, long day, DateTime updated, ElectricityJobType type, Guid locationId, Guid? groupId) =>
            new()
            {
                ImagePath = path,
                ScheduleDay = day,
                Updated = updated,
                JobType = type,
                LocationId = locationId,
                GroupId = groupId
            };

        private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => now;
        }

        private static BoberDbContext GetContext(string name)
        {
            var builder = new DbContextOptionsBuilder<BoberDbContext>().UseInMemoryDatabase(name);

            var context = new BoberDbContext(builder.Options);
            context.Seed();

            SeedGroups(context);

            context.SaveChanges();
            return context;
        }

        private static void SeedGroups(BoberDbContext context)
        {
            foreach (var location in context.ElectricityLocations)
            {
                for (int i = 0; i < 3; i++)
                {
                    context.ElectricityGroups.Add(new ElectricityGroup
                    {
                        LocationRegion = location.Region,
                        DataSnapshot = string.Empty,
                        GroupCode = $"group_{i}",
                        GroupName = $"Group {i}"
                    });
                }
            }
        }
    }
}
