using DtekParsers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;
using TelegramMultiBot.ImageCompare;

namespace TelegramMultiBot.BackgroundServies;

public class DtekSiteParser : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DtekSiteParser> _logger;
    private readonly ISvitlobotClient _svitlobotClient;
    private ISqlConfiguationService _configuationService;
    private CancellationTokenSource _delayCancellationTokenSource;
    public event Action<SendInfo> ReadyToSend = delegate { };


    const string baseDirectory = "monitor";
    private static volatile int delay = 300;

    public DtekSiteParser(IServiceProvider serviceProvider, ILogger<DtekSiteParser> logger, ISvitlobotClient svitlobotClient)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _svitlobotClient = svitlobotClient;
        _delayCancellationTokenSource = new CancellationTokenSource();

        if (!Directory.Exists(baseDirectory))
        {
            Directory.CreateDirectory(baseDirectory);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await ParseSites();

            await SendUpdatesToSvitlobot();

            await DoCleanup();

            try
            {
                _delayCancellationTokenSource = new CancellationTokenSource();
                _logger.LogDebug("Waiting for {delay} seconds before next check", delay);
                await Task.Delay(TimeSpan.FromSeconds(delay), _delayCancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Delay cancelled, running the parser again immediately");
            }
        }
    }

    private async Task ParseSites()
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            using var loggerScope = _logger.BeginScope("ParseSites");
            _configuationService = scope.ServiceProvider.GetRequiredService<ISqlConfiguationService>();
            delay = _configuationService.SvitlobotSettings.DtekParserDelay;

            var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();
            var locations = await dbservice.GetLocations();
            foreach (var location in locations)
            {
                using var locationScope = _logger.BeginScope(location.Region);

                _logger.LogDebug("Parsing site");
                var retryCount = 0;
                bool success = false;
                do
                {
                    try
                    {
                        await ParseSite(location.Id);

                        await ParseAddreses(location.Id);

                        success = true;
                        delay = _configuationService.SvitlobotSettings.DtekParserDelay; // reset delay on success

                        await ResetAlertAfterSuccess(location.Id);
                    }
                    catch (IncapsulaException ex) // incapsula blocking
                    {
                        _logger.LogError(ex, "Incapsula blocking detected. Updating alert");
                        await CreateOrUpdateAlertForIncapsulaBlocking(location.Id);
                        retryCount = 2; // stop retrying
                    }
                    catch (ParseException ex) // parsing error - maybe page wasn't loaded correctly
                    {
                        retryCount++;
                        _logger.LogError(ex, "Error occurred while parsing: {message}", ex.Message);
                        await Task.Delay(TimeSpan.FromSeconds(20 * retryCount)); // wait before retry
                    }
                    catch (Exception ex)
                    {
                        retryCount++;
                        _logger.LogError(ex, "Error occurred while execution. {message}", ex.Message);
                    }
                }
                while (retryCount < 2 && !success);
                if (!success)
                {
                    _logger.LogError("Failed to parse site after {retries} retries", retryCount);
                }
                else
                {
                    _logger.LogInformation("Finished parsing site");
                }
            }
        }
        catch (Exception ex)
        {
            var newDelay = Math.Min(delay * 2, 6000); // exponential backoff up to 100 minutes
            _logger.LogError(ex, "Error occurred while execution. Delay {delay} seconds: {message}", newDelay, ex.Message);
            delay = newDelay;
        }
        finally
        {
            _logger.LogTrace("checking all locations ended");
        }
    }

    private async Task ResetAlertAfterSuccess(Guid locationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var existingAlerts = await dbservice.GetNotResolvedAlertsByLocation(locationId);

        foreach (var existingAlert in existingAlerts)
        {
            existingAlert.ResolvedAt = DateTimeOffset.Now;
            await dbservice.Update(existingAlert);
            _logger.LogDebug("Resolve alert after success: {region}", existingAlert.Location.Region);

            var info = new SendInfo()
            {
                Type = BotMessageType.Alert,
                ChatId = 80413249,
                Filenames = new List<string>(),
                Caption = $"{existingAlert.Location.Region} is resolved",
            };

            ReadyToSend?.Invoke(info);
        }
    }

    private async Task ParseAddreses(Guid locationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var addressesToCheck = (await dbservice.GetActiveAddresesJobs(locationId)).ToList();
        if (addressesToCheck.Count == 0)
        {
            return;
        }

        var infoParser = new AddressParser(_configuationService);

        // one browser session per location: the challenge is solved once for all addresses
        await using var session = await new ChromeBrowserClient(_logger)
            .OpenSessionAsync(addressesToCheck[0].Location.Url, "DisconSchedule.fact");

        foreach (var address in addressesToCheck)
        {
            _logger.LogInformation("Parsing address job {id}", address.Id);
            try
            {
                var buildingInfos = await infoParser.ParseAddress(address, DateTimeOffset.Now, session);

                await CreateMissingAddreses(dbservice, address, buildingInfos);

                var validatedBuilding = address.Number.ValidateAndTrimBuildingNumber();
                var buildingInfo = buildingInfos[validatedBuilding];
                var fetchedInfo = JsonSerializer.Serialize(buildingInfo);

                if (address.LastFetchedInfo != fetchedInfo && (buildingInfo.Type != "" || buildingInfo.SubTypeReason.Any()))
                {
                    UpdateAddressInfo(address, buildingInfo, fetchedInfo);
                    await dbservice.Update(address);
                    _logger.LogInformation("Address job {id} info updated", address.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to parse address job {id}: {ex}", address.Id, ex.Message);
                continue;
            }
        }
    }

    private static void UpdateAddressInfo(AddressJob address, BuildingInfo buildingInfo, string fetchedInfo)
    {
        var previousInfo = address.LastFetchedInfo == null
            ? null
            : JsonSerializer.Deserialize<BuildingInfo>(address.LastFetchedInfo)
                ?? throw new InvalidOperationException("Address information is null");

        // Compare the previous and current addres group information. If they differ, mark the address as needing to be sent.
        if (previousInfo == null || previousInfo.Type != buildingInfo.Type || !previousInfo.SubTypeReason.SequenceEqual(buildingInfo.SubTypeReason))
        {
            address.ShouldBeSent = true;
        }

        address.LastFetchedInfo = fetchedInfo;
    }

    private async Task CreateMissingAddreses(IMonitorDataService dbservice, AddressJob address, Dictionary<string, BuildingInfo> buildingInfos)
    {
        var validatedBuilding = address.Number.ValidateAndTrimBuildingNumber();
        var validatedStreet = address.Street.ValidateAndTrimCyrillicText();
        var validatedCity = address.City.ValidateAndTrimCyrillicText();
        var region = address.Location.Region;

        var existingBuildings = await dbservice
            .GetAvailableBuildingsByRegionCityAndStreet(
                region,
                validatedCity,
                validatedStreet);

        var existingStrets = await dbservice
            .GetAvailableStreetsByRegionAndCity(region, validatedCity);

        if (!existingStrets.Any())
        {
            _logger.LogWarning("No streets found for region {region} and city {city}", region, validatedCity);
            return;
        }

        var street = existingStrets.FirstOrDefault(x => x.Name == validatedStreet);
        if (street == null)
        {
            _logger.LogWarning("Street {street} not found for region {region} and city {city}", validatedStreet, region, validatedCity);
            return;
        }

        foreach (var buildingName in buildingInfos.Keys)
        {
            var building = existingBuildings.FirstOrDefault(x => x.Number == buildingName);
            var groupNames = buildingInfos[buildingName].SubTypeReason;
            if (building == null)
            {
                building = new Building()
                {
                    Id = Guid.NewGuid(),
                    Number = buildingName,
                    StreetId = street.Id,
                    GroupNames = groupNames
                };

                await dbservice.Add(building, false);
            }
            else
            {
                if (!building.GroupNames.SequenceEqual(groupNames))
                {
                    building.GroupNames = groupNames;
                }
            }

            if (address.BuildingId == null && building.Number == validatedBuilding)
            {
                address.BuildingId = building.Id;
            }
        }

        await dbservice.ApplyChanges();
    }

    private async Task CreateOrUpdateAlertForIncapsulaBlocking(Guid locationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dataService = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

        var existingAlerts = await dataService.GetNotResolvedAlertsByLocation(locationId);

        if (!existingAlerts.Any())
        {
            Alert alert = new Alert()
            {
                LocationId = locationId,
                CreatedAt = DateTimeOffset.Now,
                AlertMessage = "Incapsula blocking detected. The remote Chrome could not pass the challenge."
            };
            await dataService.Add(alert);
            return;
        }
        else // actually should be only one
        {
            foreach (var existingAlert in existingAlerts)
            {
                existingAlert.FailureCount += 1;
                await dataService.Update(existingAlert, false);
            }
            await dataService.ApplyChanges();
        }
    }

    public async Task SendUpdatesToSvitlobot()
    {
        using var loggerscope = _logger.BeginScope("SendUpdatesToSvitlobot");
        try
        {
            _logger.LogTrace("Starting sending updates to svitlobot");
            await SendUpdatesToSvitlobotInternal();
        }
        catch (Exception ex)
        {
            _logger.LogError("Error during sending updates to svitlobot: {message}", ex.Message);
        }
        finally
        {
            _logger.LogTrace("Sending updates to svitlobot ended");
        }

        async Task SendUpdatesToSvitlobotInternal()
        {
            var scope = _serviceProvider.CreateScope();
            var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();

            var svitlobots = await dbservice.GetAllSvitlobots();
            foreach (var svitlobot in svitlobots)
            {
                string data = string.Empty;

                if (svitlobot.LastSentData == svitlobot.Group.DataSnapshot)
                {
                    _logger.LogTrace("Svitlobot key {key} data snapshot not changed, skipping", svitlobot.SvitlobotKey);
                    continue;
                }

                data = await _svitlobotClient.GetTimetable(svitlobot.SvitlobotKey);

                if (data == $@"Channel ""{svitlobot.SvitlobotKey}"" is not found! Insert correct key from chat bot!")
                {
                    await dbservice.RemoveSvitlobotKey(svitlobot.SvitlobotKey, svitlobot.GroupId);
                    _logger.LogWarning("Svitlobot key {key} not found, removed from db", svitlobot.SvitlobotKey);
                    continue;
                }

                var schedule = data?.Split(";&&&;", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

                var newSchedule = ConvertDataSnapshotToNewSchedule(schedule, svitlobot.Group.DataSnapshot);
                if (newSchedule is null)
                {
                    _logger.LogWarning("Svitlobot key {key} conversion returned null new schedule", svitlobot.SvitlobotKey);
                    continue;
                }

                var updateResponse = await _svitlobotClient.UpdateTimetable(svitlobot.SvitlobotKey, newSchedule);
                if (!updateResponse)
                {
                    _logger.LogWarning("Svitlobot key {key} update returned failure", svitlobot.SvitlobotKey);
                }

                svitlobot.LastSentData = svitlobot.Group.DataSnapshot;
                await dbservice.Update(svitlobot);

            }
        }
    }

    public string ConvertDataSnapshotToNewSchedule(string? schedule, string? dataSnapshot)
    {
        // 1764885600|1:0|2:0|3:0|4:0|5:0|6:0|7:0|8:0|9:1|10:1|11:0|12:0|13:0|14:0|15:0|16:0|17:0|18:1|19:1|20:1|21:3|22:0|23:0|24:0;
        // |
        // V
        // 031200000000000000000000%3B000000000000100100000000%3B000000000000000030000000%3B000000000000000000000000%3B010000010000000100000000%3B000000000000000000000000%3B00000000000000000000000

        var splitted = dataSnapshot?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new Dictionary<int, string>();

        if (splitted != null && splitted.Any())
        {
            foreach (string day in splitted)
            {
                var row = day.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                var date = row[0];

                StringBuilder stringBuilder = new StringBuilder();
                for (int i = 1; i < row.Length; i++)
                {
                    var splittedInfo = row[i].Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (splittedInfo.Length != 2)
                    {
                        break;
                    }

                    var valueToInsert = ParseFromSnapshot(splittedInfo[1]);

                    stringBuilder.Append(valueToInsert);
                }
                var readyDay = stringBuilder.ToString();

                var dayofWeek = (int)ElectricityScheduleTime.ToKyiv(DateTimeOffset.FromUnixTimeSeconds(long.Parse(date))).DayOfWeek;

                // Convert from .NET DayOfWeek enum (Sunday=0, Monday=1, ..., Saturday=6)
                // to schedule array index (Monday=0, Tuesday=1, ..., Sunday=6)
                dayofWeek = dayofWeek == 0 ? 6 : dayofWeek - 1;

                result[dayofWeek] = readyDay;
            }
        }

        int[][]? scheduleArray = null;
        if (schedule == "no data")
        {
            _logger.LogWarning("Schedule is 'no data'");
        }
        else if (schedule != null)
        {
            try
            {
                scheduleArray = JsonSerializer.Deserialize<int[][]>(schedule);
            }
            catch (Exception)
            {
                _logger.LogWarning("Failed to deserialize schedule: {schedule}", schedule);
            }
        }

        for (int i = 0; i < 7; i++)
        {
            if (!result.ContainsKey(i) && scheduleArray != null && i < scheduleArray.Length)
            {
                var dayData = scheduleArray[i];
                StringBuilder stringBuilder = new StringBuilder();
                foreach (var hour in dayData)
                {
                    stringBuilder.Append(hour.ToString());
                }
                result[i] = stringBuilder.ToString();
            }
            else if (!result.ContainsKey(i))
            {
                // fill with zeros
                result[i] = new string('0', 24);
            }
        }

        var finalResult = string.Join("%3B", result.OrderBy(x => x.Key).Select(x => x.Value));

        return finalResult;
    }

    private string ParseFromSnapshot(string value)
    {
        /// See LightStatus enum in DtekParsers project
        /// We ignore 'maybe' and 'mfirst' and 'msecond' statuses for snapshot conversion

        return value switch
        {
            "0" => "0",
            "1" => "1",
            "3" => "2",
            "4" => "3",
            _ => "1",
        };
    }

    public async Task DoCleanup()
    {
        using var loggerscope = _logger.BeginScope("DoCleanup");
        try
        {
            _logger.LogTrace("Starting cleanup process");
            await DoCleanupInternal();
        }
        catch (Exception ex)
        {
            _logger.LogError("Error during cleanup: {message}", ex.Message);
        }
        finally
        {
            _logger.LogTrace("Cleanup ended");
        }

        async Task DoCleanupInternal()
        {
            using var scope = _serviceProvider.CreateScope();
            var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();
            var cutoffDate = DateTime.Today.AddDays(-7);

            var removedHistory = await dbservice.DeleteOldHistory(cutoffDate);

            var files = Directory.GetFiles(baseDirectory, "*.png", SearchOption.AllDirectories);

            foreach (var file in removedHistory)
            {
                var fullPath = files.SingleOrDefault(x => x.Contains(file.ImagePath));

                if (file != null && File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                    _logger.LogInformation("Deleted file: {file}", fullPath);
                }
            }
            var removedAlerts = await dbservice.DeleteOldResolvedAlerts(cutoffDate);
            if (removedAlerts.Any())
            {
                _logger.LogInformation("Deleted {count} old resolved alerts", removedAlerts.Count());
            }
        }

    }

    private async Task ParseSite(Guid locationId)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbservice = scope.ServiceProvider.GetRequiredService<IMonitorDataService>();
        var scheduleImageGenerator = scope.ServiceProvider.GetRequiredService<ScheduleImageGenerator>();

        var location = await dbservice.Get<ElectricityLocation>(locationId);
        if (location == null)
        {
            _logger.LogWarning("Location with id {id} not found", locationId);
            return;
        }

        var schedule = await new ScheduleParser(_configuationService).Parse(location.Url);

        location.LastChecked = DateTime.Now;

        var scheduleUpdateDate = schedule.Updated;

        var wasUpdated = location.LastUpdated < scheduleUpdateDate;
        bool generateImages = false;
        bool needsCoverage = false;
        if (!wasUpdated)
        {
            _logger.LogDebug("location was not updated. Last update at {date}", location.LastUpdated);
            needsCoverage = await dbservice.LatestScheduleNeedsCoverage(location.Id);
            if (needsCoverage || await HasMissingImages(dbservice, location))
            {
                generateImages = true;
            }
        }
        else
        {
            generateImages = true;
            _logger.LogInformation("Location was updated. Saving new schedule images.");
            location.LastUpdated = scheduleUpdateDate;
            location.ConfigSnapshots.Add(new RegionConfigSnapshot()
            {
                ConfigJson = JsonSerializer.Serialize(schedule.Streets),
            });
        }

        var groupCache = await PrepareScheduleComparisons(dbservice, schedule, location.Region, wasUpdated, generateImages);

        if (generateImages)
        {
            var changes = schedule.RealSchedule
                .SelectMany(day => day.Statuses.Values)
                .SelectMany(statuses => statuses)
                .SelectMany(status => new[] { status.FirstHalfChange, status.SecondHalfChange })
                .ToList();
            _logger.LogInformation(
                "Schedule comparison for {region}: {groupsWithBaseline}/{groups} groups have a previous snapshot; {restored} restored and {removed} removed half-hour periods",
                location.Region,
                groupCache.Values.Count(group => !string.IsNullOrEmpty(group?.PreviousScheduleSnapshot)),
                schedule.Groups.Count,
                changes.Count(change => change == ZoneChangeType.LightRestored),
                changes.Count(change => change == ZoneChangeType.LightRemoved));

            var images = await scheduleImageGenerator.GenerateAllImages(schedule);

            var updatedGroups = new HashSet<string>();
            var scheduleUpdateTimestamp = schedule.RealSchedule.Max(x => x.Updated);

            foreach (var image in images)
            {
                if (image.Date <= 0)
                {
                    throw new InvalidOperationException($"Generated image for group {image.Group} has invalid schedule day {image.Date}");
                }

                var filename = SaveFile(location.Region, scheduleUpdateDate, image);

                var group = schedule.Groups.SingleOrDefault(x => x.Id == image.Group);
                ElectricityGroup? dbGroup = null;

                if (group != null)
                {
                    if (updatedGroups.Add(group.Id))
                    {
                        dbGroup = groupCache[group.Id];
                        if (dbGroup == null)
                        {
                            dbGroup = new ElectricityGroup()
                            {
                                LocationRegion = location.Region,
                                GroupCode = group.Id,
                                GroupName = group.GroupName,
                                DataSnapshot = group.DataSnapshot,
                                ScheduleSnapshot = ScheduleComparisonService.CreateSnapshot(schedule, group.Id),
                            };
                            await dbservice.Add(dbGroup, false);
                        }
                        else
                        {
                            dbGroup.DataSnapshot = group.DataSnapshot;
                            await dbservice.Update(dbGroup, false);
                        }
                        groupCache[group.Id] = dbGroup;
                    }
                    else
                    {
                        dbGroup = groupCache[group.Id];
                    }
                }

                if (wasUpdated || needsCoverage)
                {              
                    await dbservice.Add(new ElectricityHistory()
                    {
                        Updated = scheduleUpdateTimestamp,
                        ImagePath = filename,
                        GroupId = dbGroup?.Id,
                        LocationId = location.Id,
                        ScheduleDay = image.Date,
                        LastScheduleDay = image.LastScheduleDay,
                        JobType = GetJobType(image)
                    }, false);
                }
                else
                {
                    var currentJobType = GetJobType(image);
                    await dbservice.UpdateHistoryImagePath(location.Id, dbGroup?.Id, image.Date, image.LastScheduleDay, currentJobType, filename, scheduleUpdateTimestamp);
                }
            }
        }

        await dbservice.ApplyChanges();
        _logger.LogInformation("Schedule and images updated in database");
    }

    private static async Task<Dictionary<string, ElectricityGroup?>> PrepareScheduleComparisons(
        IMonitorDataService dbservice, Schedule schedule, string region, bool wasUpdated, bool generateImages)
    {
        var groupCache = new Dictionary<string, ElectricityGroup?>();
        foreach (var group in schedule.Groups)
        {
            var dbGroup = await dbservice.GetGroupByCodeAndLocationRegion(region, group.Id);
            groupCache[group.Id] = dbGroup;
            if (dbGroup == null)
                continue;

            var currentSnapshot = ScheduleComparisonService.CreateSnapshot(schedule, group.Id);
            var previousSnapshot = wasUpdated
                ? ScheduleComparisonService.AdvancePreviousSnapshot(currentSnapshot, dbGroup.ScheduleSnapshot, dbGroup.PreviousScheduleSnapshot)
                : dbGroup.PreviousScheduleSnapshot;
            var previousAllGroupsSnapshot = wasUpdated
                ? dbGroup.ScheduleSnapshot
                : dbGroup.PreviousAllGroupsScheduleSnapshot;
            if (generateImages)
            {
                ScheduleComparisonService.ApplySnapshot(schedule, group.Id, previousSnapshot);
                ScheduleComparisonService.ApplySnapshot(schedule, group.Id, previousAllGroupsSnapshot, allGroups: true);
            }

            if (wasUpdated)
            {
                dbGroup.PreviousScheduleSnapshot = previousSnapshot;
                dbGroup.PreviousAllGroupsScheduleSnapshot = previousAllGroupsSnapshot;
            }

            if (wasUpdated || dbGroup.ScheduleSnapshot == null)
            {
                dbGroup.ScheduleSnapshot = currentSnapshot;
                await dbservice.Update(dbGroup, false);
            }
        }

        return groupCache;
    }

    private async Task<bool> HasMissingImages(IMonitorDataService dbservice, ElectricityLocation location)
    {
        var files = Directory.GetFiles(baseDirectory, "*.png", SearchOption.AllDirectories);
        var filesInDb = await dbservice.GetLatestUpdateFiles(location.Id);
        var missingFiles = filesInDb.Except(files);
        if (missingFiles.Any())
        {
            _logger.LogWarning("Missing files in storage: {file}", string.Join("\n", missingFiles));
            //await dbservice.DeleteHistoryWithMissingFiles(missingFiles);
            return true;
        }

        return false;
    }

    private ElectricityJobType GetJobType(ImageGenerationModel image)
    {
        if (image.IsPlanned)
        {
            return ElectricityJobType.SingleGroupPlan;
        }
        else if (image.Group != null)
        {
            return ElectricityJobType.SingleGroup;
        }
        else
        {
            return ElectricityJobType.AllGroups;
        }
    }

    private string SaveFile(string region, DateTime updated, ImageGenerationModel image)
    {
        var folder = Path.Combine(baseDirectory, region);
        string subfolder = GeSubFolder(image);
        folder = Path.Combine(folder, subfolder);
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder);
        }
        var extention = "png";
        var prefix = image.IsPlanned ? "p_" : "";
        var filename = $"{prefix}{updated.Ticks}.{extention}";
        var filePath = Path.Combine(folder, filename);
        File.WriteAllBytes(filePath, image.ImageData);
        _logger.LogTrace("Saving image {date} {group} {file}", image.Date, image.Group, filePath);
        return filePath;
    }

    static string ConvertUrlToValidFilename(string url)
    {
        //Convert the URL to a file-safe format
        string filename = url
            .Replace("https://", "") // Remove protocol part
            .Replace("http://", "")  // Remove protocol part
            .Replace("/", "_")       // Replace slashes with underscores
            .Replace(":", "_")       // Replace colons with underscores
            .Replace("?", "_")       // Replace question marks with underscores
            .Replace("&", "_")       // Replace ampersands with underscores
            .Replace("=", "_")       // Replace equal signs with underscores
            .Replace(" ", "_");      // Replace spaces with underscores

        filename = RemoveInvalidFilenameChars(filename);
        filename = filename.Length > 128 ? filename.Substring(0, 128) : filename;

        return filename;
    }

    static string RemoveInvalidFilenameChars(string filename)
    {
        string invalidCharsPattern = new string(Path.GetInvalidFileNameChars());
        return Regex.Replace(filename, $"[{Regex.Escape(invalidCharsPattern)}]", "_");
    }

    private static string GeSubFolder(ImageGenerationModel image)
    {
        if (!string.IsNullOrWhiteSpace(image.Group))
        {
            return image.Group;
        }
        return string.Empty;
    }

    internal void CancelDelay()
    {
        _delayCancellationTokenSource?.Cancel();
    }
}