using System.Text.Json;
using DtekParsers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;
using TelegramMultiBot.ImageCompare;

namespace TelegramMultiBot.BackgroundServies;

public class MonitorService
{
    private readonly ILogger<MonitorService> _logger;
    private readonly IServiceProvider _serviceProvider;

    public event Action<SendInfo> ReadyToSend = delegate { };
    public Func<SendInfo, Task<bool>>? SendAddressSchedule { get; set; }

    public MonitorService(ILogger<MonitorService> logger, IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
    }
    public void Run(CancellationToken token)
    {
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
            using var scope = _serviceProvider.CreateScope();
            var configurationService = scope.ServiceProvider.GetRequiredService<ISqlConfiguationService>();
            var delay = configurationService.SvitlobotSettings.MonitorDelay;

            try
                {
                    await CheckForUpdates();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred while checking for updates: {message}", ex.Message);
                }

                try
                {
                    await CheckForHelpNeeded();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred while checking for updates: {message}", ex.Message);
                }

                try
                {
                    await CheckAddressJobs();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred while checking address job: {message}", ex.Message);
                }

                await Task.Delay(TimeSpan.FromSeconds(delay));
            }

        }, token);
    }

    public async Task CheckAddressJobs()
    {
        using var scope = _serviceProvider.CreateScope();
        using var loggerScope = _logger.BeginScope("CheckAddressJobs");
        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var addressJobs = await dbservice.GetActiveAddressJobsWithInfo();
        var groups = (await dbservice.GetAllGroups()).ToList();
        foreach (var addressJob in addressJobs)
        {
            using var jobScope = _logger.BeginScope("AddressJobId:{jobId}", addressJob.Id);
            try
            {
                _logger.LogInformation("Processing address job for {city}, {street}, {building}", addressJob.City, addressJob.Street, addressJob.Building);

                var addresInfo = JsonSerializer.Deserialize<BuildingInfo>(addressJob.LastFetchedInfo!)
                    ?? throw new InvalidOperationException("Address information is null");
                //if (addressJob.ShouldBeSent)
                //{
                //    var info = new SendInfo()
                //    {
                //        Type = BotMessageType.AddressJobInfo,
                //        ChatId = addressJob.ChatId,
                //        MessageThreadId = addressJob.MessageThreadId,
                //        Filenames = new List<string>(),
                //        Caption = $"🏘 {addressJob.City.Escaped()} {addressJob.Street.Escaped()} {addressJob.Number.Escaped()}\n" +
                //            FormatAddressInfo(addresInfo),
                //    };

                //    ReadyToSend?.Invoke(info);
                //    addressJob.ShouldBeSent = false;
                //    await dbservice.ApplyChanges();
                //}

                await SendAddressScheduleUpdates(dbservice, addressJob, addresInfo, groups);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Address job error: {message}", ex.Message);
            }
        }
    }

    internal static string FormatAddressInfo(BuildingInfo info)
    {
        var groupNames = string.IsNullOrWhiteSpace(info.SubType)
            ? info.SubTypeReason
            : new List<string> { info.SubType };

        return $"*{string.Join(", ", groupNames.Distinct()).Escaped()}*\n" +
            $"🕔 Час початку: *{info.StartDate.Escaped()}*\n" +
            $"⌛️ Орієнтовний час відновлення електроенергії: *{info.EndDate.Escaped()}*";
    }

    private async Task SendAddressScheduleUpdates(
        IMonitorDataService dbservice, AddressJob addressJob, BuildingInfo addressInfo,
        IReadOnlyCollection<ElectricityGroup> groups)
    {
        var groupCodes = addressInfo.SubTypeReason
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var notifyMembershipChanges = string.Equals(addressJob.Location.Region, "kem", StringComparison.OrdinalIgnoreCase);
        if (groupCodes.Count == 0)
        {
            var emptySnapshots = notifyMembershipChanges || addressJob.LastSentScheduleSnapshots == null ? null : "{}";
            if (addressJob.LastSentScheduleSnapshots != emptySnapshots)
            {
                addressJob.LastSentScheduleSnapshots = emptySnapshots;
                await dbservice.ApplyChanges();
            }
            return;
        }

        var addressGroups = groups
            .Where(group => group.LocationRegion == addressJob.Location.Region && groupCodes.Contains(group.GroupCode))
            .ToList();
        if (addressGroups.Count != groupCodes.Count)
        {
            _logger.LogWarning("Cannot find all schedule groups for address job {id}: {groups}",
                addressJob.Id, string.Join(", ", groupCodes));
            return;
        }

        var initialSend = string.IsNullOrWhiteSpace(addressJob.LastSentScheduleSnapshots);
        var previous = initialSend
            ? new Dictionary<string, string?>()
            : JsonSerializer.Deserialize<Dictionary<string, string?>>(addressJob.LastSentScheduleSnapshots!)
                ?? throw new InvalidOperationException("Address schedule snapshots are null");
        var groupChanged = previous.Count != addressGroups.Count ||
            addressGroups.Any(group => !previous.ContainsKey(group.GroupCode));
        var messages = new List<SendInfo>();

        foreach (var group in addressGroups)
        {
            var scheduleChanged = previous.TryGetValue(group.GroupCode, out var snapshot) && snapshot != group.DataSnapshot;
            if (!initialSend && !(notifyMembershipChanges && groupChanged) && !scheduleChanged)
            {
                continue;
            }

            var images = (await dbservice.GetCurrentScheduleImagesForGroupRegion(
                group.GroupCode, addressJob.Location.Region, ElectricityJobType.SingleGroup)).ToList();
            if (images.Count == 0 || images.Any(path => !File.Exists(path)))
            {
                _logger.LogWarning("Real schedule images unavailable for address job {id}, group {group}",
                    addressJob.Id, group.GroupCode);
                return;
            }

            messages.Add(new SendInfo
            {
                ChatId = addressJob.ChatId,
                MessageThreadId = addressJob.MessageThreadId,
                Region = addressJob.Location.Region,
                IsSingleGroupSchedule = true,
                Filenames = images,
                Caption = $"Актуальний графік {addressJob.City} {addressJob.Street} {addressJob.Number} " +
                    $"{group.GroupName} на {DateTime.Now:dd.MM.yyyy HH:mm}",
            });
        }

        foreach (var message in messages)
        {
            if (SendAddressSchedule is null || !await SendAddressSchedule(message))
            {
                _logger.LogWarning("Failed to send real schedule for address job {id}", addressJob.Id);
                return;
            }
        }

        if (messages.Count > 0 || groupChanged)
        {
            addressJob.LastSentScheduleSnapshots = JsonSerializer.Serialize(
                addressGroups.ToDictionary(group => group.GroupCode, group => group.DataSnapshot));
            await dbservice.ApplyChanges();
        }
    }

    private string EncodeForMarkup(string caption)
    {
        caption = caption.Replace(".", @"\.");
        caption = caption.Replace("(", @"\(");
        caption = caption.Replace(")", @"\)");
        return caption;
    }

    private async Task CheckForHelpNeeded()
    {
        using var scope = _serviceProvider.CreateScope();
        using var loggerScope = _logger.BeginScope("CheckForHelpNeeded");

        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();
        var locationsNeedingHelp = await dbservice.GetUnresolvedAlerts();

        foreach (var alert in locationsNeedingHelp)
        {
            using var locationScope = _logger.BeginScope("AlertId: {id}", alert.Id);
            try
            {
                _logger.LogInformation("Location {region} needs help alert", alert.Location.Region);
                var info = new SendInfo()
                {
                    Type = BotMessageType.Alert,
                    ChatId = 80413249,
                    Filenames = new List<string>(),
                    Caption = $"{alert.Location.Region} Failures: {alert.FailureCount} -> {alert.AlertMessage}".Escaped(),
                };
                ReadyToSend?.Invoke(info);

                alert.AlertSent = true;
                alert.SentAt = DateTime.UtcNow;

                await dbservice.Update(alert);
            }
            catch (Exception ex)
            {
                _logger.LogError("Alert error: {message}", ex.Message);
            }
        }

    }

    private async Task CheckForUpdates()
    {
        using var scope = _serviceProvider.CreateScope();
        using var loggerScope = _logger.BeginScope("MonitorJobsCheck");
        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var activeJobs = await dbservice.GetActiveJobs();
        _logger.LogTrace("Found {count} active jobs to check for updates", activeJobs.Count());
        var sendList = new List<SendInfo>();
        foreach (var job in activeJobs)
        {
            using var jobScope = _logger.BeginScope("JobId:{jobId}", job.Id);

            try
            {
                bool sendUpdate = DecideIfSendUpdate(job);
                if (!sendUpdate)
                {
                    _logger.LogTrace("Schedule was not updated");
                    continue;
                }

                job.LastScheduleUpdate = job.Location.LastUpdated;

                if (job.GroupId.HasValue && job.Group is null)
                {
                    _logger.LogInformation("Loading group data with GroupId {groupId}", job.GroupId.Value);
                    var groupfromDb = await dbservice.GetGroupById(job.GroupId.Value);
                    job.Group = groupfromDb;
                }

                if (job.Group != null)
                {
                    var oldSnapshot = job.LastSentGroupSnapsot;
                    var newSnapshot = job.Group.DataSnapshot;

                    _logger.LogInformation("Before Update: LastScheduleUpdate={lastSchedule}, LastSentGroupSnapsot='{oldSnapshot}' -> '{newSnapshot}'",
                        job.LastScheduleUpdate, oldSnapshot, newSnapshot);

                    job.LastSentGroupSnapsot = job.Group.DataSnapshot;

                    _logger.LogInformation("After Assignment: LastSentGroupSnapsot='{snapshot}'",
                        job.LastSentGroupSnapsot);
                }

                await dbservice.Update(job);

                if (job.GroupId.HasValue)
                {
                    // Verify what was actually persisted
                    var verifyJob = await dbservice.GetJobById(job.Id);
                    _logger.LogInformation("After DB Update: LastScheduleUpdate={lastSchedule}, LastSentGroupSnapsot='{snapshot}'",
                        verifyJob.LastScheduleUpdate, verifyJob.LastSentGroupSnapsot);
                }

                await SendExisiting(job.Id);

            }
            catch (Exception ex)
            {
                _logger.LogError("Job error: {message}", ex.Message);
            }
        }
    }

    private bool DecideIfSendUpdate(MonitorJob job)
    {
        // Check if schedule has been updated since last send
        bool hasScheduleUpdate = job.LastScheduleUpdate != job.Location.LastUpdated;

        // For non-group jobs, send if schedule updated
        if (!job.GroupId.HasValue)
        {
            return hasScheduleUpdate;
        }

        // For group jobs with no schedule update, skip
        if (!hasScheduleUpdate)
        {
            return false;
        }

        // For group jobs, also check if group data changed
        return HasGroupDataChanged(job);
    }

    private bool HasGroupDataChanged(MonitorJob job)
    {
        if (job.Group == null)
        {
            // No group associated with the job, nothing to compare. Actually should not happen. Ever.
            _logger.LogInformation("Job has no group associated, treating as changed");
            return true;
        }

        // New snapshot available when previously none existed
        if (string.IsNullOrWhiteSpace(job.LastSentGroupSnapsot) && !string.IsNullOrWhiteSpace(job.Group.DataSnapshot))
        {
            _logger.LogInformation("Group data snapshot created:\n{new}",
                job.Group.DataSnapshot);
            return true;
        }

        // Snapshot length different, no need to compare content
        if (job.LastSentGroupSnapsot?.Length != job.Group.DataSnapshot?.Length)
        {
            _logger.LogInformation("Group data length changed:\nGroup(new)({newLength}): {new}\nJob(old)({oldLength}): {old}",
                job.Group.DataSnapshot?.Length, job.Group.DataSnapshot,
                job.LastSentGroupSnapsot?.Length, job.LastSentGroupSnapsot);
            return true;
        }

        var length = job.LastSentGroupSnapsot?.Length ?? 0; // Length is same for both schedule snapshot and job snapshot
        // Snapshot content has changed
        for (int i = 0; i < length; i++)
        {
            if (job.LastSentGroupSnapsot![i] != job.Group.DataSnapshot![i])
            {
                _logger.LogInformation("Group data changed at index {index}\t{old}\t{new}",
                    i, job.LastSentGroupSnapsot, job.Group.DataSnapshot);
                return true;
            }
        }
        return false;
    }

    internal async Task<Guid> AddDtekJob(long chatId, int? messageThreadId, string region, string? group)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var existing = await dataService.GetJobBySubscriptionParameters(chatId, region, group);

        if (existing != null && existing.IsActive)
        {
            return existing.Id;
        }
        else if (existing != null && existing.IsActive == false)
        {
            await dataService.ReactivateJob(existing.Id, messageThreadId);
            return existing.Id;
        }


        var location = await dataService.GetLocationByRegion(region);

        if (location == null)
        {
            return Guid.Empty;
        }

        ElectricityGroup? dbGroup = default;

        if (!string.IsNullOrEmpty(group))
        {
            dbGroup = await dataService.GetGroupByCodeAndLocationRegion(region, group);
        }

        var job = new MonitorJob()
        {
            ChatId = chatId,
            LocationId = location.Id,
            IsDtekJob = true,
            MessageThreadId = messageThreadId,
            GroupId = dbGroup?.Id,
            Type = dbGroup is null ? ElectricityJobType.AllGroups : ElectricityJobType.SingleGroup,
        };
        await dataService.Add(job);
        return job.Id;
    }

    public async Task<bool> SendExisiting(long chatId, string region, int? messageThreadId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        _logger.LogTrace("Preparing to send existing schedule for region {region} to chat {chatId}", region, chatId);
        var existingInfo = await dataService.GetCurrentScheduleImagesForRegion(region);

        string caption = $"Актуальний графік {LocationNameUtility.GetLocationByRegion(region)} на " + DateTime.Now.ToString("dd.MM.yyyy HH:mm");

        var info = new SendInfo()
        {
            ChatId = chatId,
            Filenames = existingInfo.ToList(),
            Caption = caption,
            MessageThreadId = messageThreadId,
            Region = region,
        };

        _logger.LogTrace("Sending existing schedule for region {region} to chat {chatId} with {count} files", region, chatId, info.Filenames.Count());

        ReadyToSend?.Invoke(info);
        return true;
    }

    public async Task<bool> SendExisiting(long chatId, string region, string group, ElectricityJobType jobType, int? messageThreadId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var existingInfo = await dataService.GetCurrentScheduleImagesForGroupRegion(group, region, jobType);
        var groupFromDb = await dataService.GetGroupByCodeAndLocationRegion(region, group);
        string groupName = groupFromDb?.GroupName ?? "";

        string caption = $"Актуальний графік {LocationNameUtility.GetLocationByRegion(region)} {groupName} на " + DateTime.Now.ToString("dd.MM.yyyy HH:mm");

        var info = new SendInfo()
        {
            ChatId = chatId,
            Filenames = existingInfo.ToList(),
            Caption = caption,
            MessageThreadId = messageThreadId,
            Region = region,
            IsSingleGroupSchedule = jobType is ElectricityJobType.SingleGroup or ElectricityJobType.SingleGroupPlan,
        };

        ReadyToSend?.Invoke(info);
        return true;
    }

    public async Task<bool> SendExisiting(Guid jobAdded)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var job = await dataService.GetJobById(jobAdded);
        if (job is null)
        {
            return false;
        }

        var info = await GetInfo(job);

        if (info == default || !info.Filenames.Any())
            return false;

        job.LastScheduleUpdate = job.Location.LastUpdated;
        await dataService.Update(job);

        ReadyToSend?.Invoke(info);
        return true;
    }

    internal async Task<SendInfo> GetInfo(MonitorJob job)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var images = await dataService.GetImagesForJob(job.Id);

        string caption = $"Актуальний графік {LocationNameUtility.GetLocationByRegion(job.Location.Region)} {job.Group?.GroupName ?? ""} на " + DateTime.Now.ToString("dd.MM.yyyy HH:mm");

        return new SendInfo()
        {
            ChatId = job.ChatId,
            Filenames = images.ToList(),
            Caption = caption,
            MessageThreadId = job.MessageThreadId,
            Region = job.Location.Region,
            IsSingleGroupSchedule = job.Type is ElectricityJobType.SingleGroup or ElectricityJobType.SingleGroupPlan,
        };
    }

    internal async Task<bool> DisableJob(long chatId, string region, string? group, string reason)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        await dataService.DisableJobs(chatId, region, group, reason);
        return true;
    }

    public async Task DisableJob(long chatId, string reason)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        await dataService.DisableJobs(chatId, reason);
    }


    internal async Task<IEnumerable<MonitorJob>> GetActiveJobs(long chatId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        return await dataService.GetActiveJobs(chatId);
    }

    internal async Task<Dictionary<string, bool>> IsSubscribed(long chatId, string region)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        return await dataService.GetSubscriptionList(chatId, region);
    }

    public async Task<bool> FetchBuildingsForStreet(Guid streetId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        try
        {
            var street = await dataService.Get<Street>(streetId);
            var city = street is null ? null : await dataService.Get<City>(street.CityId);
            var location = city is null ? null : await dataService.Get<ElectricityLocation>(city.LocationId);
            if (street is null || city is null || location is null)
            {
                _logger.LogWarning("Cannot fetch buildings: street {streetId} or its city/location was not found", streetId);
                return false;
            }

            var buildings = (await dataService.GetAvailableBuildingsByStreet(street.Id)).ToList();
            if (buildings.Count > 0)
            {
                return true;
            }

            var configurationService = scope.ServiceProvider.GetRequiredService<ISqlConfiguationService>();
            var addressParser = new AddressParser(configurationService);
            var buildingInfos = await addressParser.ParseAddress(location, city.Name, street.Name, DateTimeOffset.Now);

            foreach (var (number, info) in buildingInfos)
            {
                var validatedNumber = number.ValidateAndTrimBuildingNumber();
                if (string.IsNullOrWhiteSpace(validatedNumber) ||
                    buildings.Any(building => string.Equals(building.Number, validatedNumber, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var building = new Building
                {
                    Id = Guid.NewGuid(),
                    StreetId = street.Id,
                    Number = validatedNumber,
                    GroupNames = info.SubTypeReason.ToList()
                };
                await dataService.Add(building, saveChanges: false);
                buildings.Add(building);
            }

            if (buildings.Count > 0)
            {
                await dataService.ApplyChanges();
                _logger.LogInformation("Fetched and saved {buildingCount} buildings for {city}, {street}",
                    buildings.Count, city.Name, street.Name);
            }

            return buildings.Count > 0;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch buildings for street {streetId}", streetId);
            return false;
        }
    }

    internal async Task AddAddressJob(long chatId, string region, string city, string street, string number, int? messageThreadId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var location = await dataService.GetLocationByRegion(region);
        if(location == null)
        {
            throw new Exception("Location not found");
        }

        var job = new AddressJob()
        {
            ChatId = chatId,
            LocationId = location.Id,
            City = city.ValidateAndTrimCyrillicText(),
            Street = street.ValidateAndTrimCyrillicText(),
            Number = number.ValidateAndTrimBuildingNumber(),
            MessageThreadId = messageThreadId,
            ShouldBeSent = true,
            IsActive = true
        };

        var buildings = await dataService.GetAvailableBuildingsByRegionCityAndStreet(region, city, street);
        var building = buildings.FirstOrDefault(b => b.Number.Equals(job.Number, StringComparison.OrdinalIgnoreCase));
        if(building != null)
        {
            job.BuildingId = building.Id;
        }

        if(await dataService.AddressJobExists(job))
        {
            return;
        }

        await dataService.Add(job);
    }
}
