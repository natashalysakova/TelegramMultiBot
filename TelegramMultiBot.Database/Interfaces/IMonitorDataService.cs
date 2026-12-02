using Microsoft.EntityFrameworkCore;
using TelegramMultiBot.Database.Models;

namespace TelegramMultiBot.Database.Interfaces;

public interface IMonitorDataService
{
    Task<IEnumerable<ElectricityLocation>> GetLocations();
    Task<ElectricityLocation?> GetLocationByRegion(string region);

    Task<IEnumerable<MonitorJob>> GetActiveJobs();
    Task<MonitorJob?> GetJobBySubscriptionParameters(long chatId, string region, string? group);
    Task<MonitorJob?> GetJobById(Guid jobAdded);
    Task<IEnumerable<MonitorJob>> GetJobByChatId(long chatId);
    Task<IEnumerable<MonitorJob>> GetActiveJobs(long chatId);
    Task DisableJobs(long chatId, string reason);
    Task DisableJobs(long chatId, string region, string? group, string reason);
    Task ReactivateJob(Guid id, int? messageThreadId);

    Task<IEnumerable<string>> GetImagesForJob(Guid id);
    Task<IEnumerable<string>> GetCurrentScheduleImagesForRegion(string region);
    Task<IEnumerable<string>> GetCurrentScheduleImagesForGroupRegion(string group, string region, ElectricityJobType jobType);
    Task<Dictionary<string, bool>> GetSubscriptionList(long chatId, string region);

    Task<IEnumerable<ElectricityGroup>> GetAllGroups();
    Task<ElectricityGroup?> GetGroupByCodeAndLocationRegion(string region, string code, bool partialMatch = false);

    Task<int> Add<T>(T entity, bool saveChanges = true) where T : class;
    Task Update<T>(T entity, bool saveChanges = true) where T : class;
    Task<IEnumerable<ElectricityHistory>> DeleteOldHistory(DateTime cutoffDate);
    Task<IEnumerable<string>> GetLatestUpdateFiles(Guid locationId);
    Task<bool> LatestScheduleNeedsCoverage(Guid locationId);
    Task DeleteHistoryWithMissingFiles(IEnumerable<string> missingFiles);
    Task<SvitlobotData> AddSvitlobotKey(string key, Guid id);
    Task<bool> RemoveSvitlobotKey(string key, Guid id);
    Task<IEnumerable<SvitlobotData>> GetAllSvitlobots();
    Task DeleteAllHistory();
    Task<ElectricityGroup> GetGroupById(Guid value);
    Task<IEnumerable<Alert>> GetUnresolvedAlerts(int maxFailureCount = 5);
    Task<IEnumerable<Alert>> GetNotResolvedAlertsByLocation(Guid locationId, DateTimeOffset? createdBefore = null);
    Task<IEnumerable<AddressJob>> GetActiveAddresesJobs(Guid locationId);
    Task<IEnumerable<AddressJob>> GetActiveAddressJobsWithInfo();
    Task<IEnumerable<AddressJob>> GetActiveAddressJobs(long chatId);
    Task<bool> DeactivateAddressJob(Guid jobId, long chatId);
    Task<bool> AddressJobExists(AddressJob job);
    Task<IEnumerable<Alert>> DeleteOldResolvedAlerts(DateTime cutoffDate);
    Task<IEnumerable<string>> GetGroupNamesByCodes(string region, List<string> subTypeReason);
    Task<IEnumerable<City>> GetAvailableCitiesByRegionAndPartialName(string regionPart, string partialCityName  );
    Task<IEnumerable<Street>> GetAvailableStreetsByRegionAndCity(string regionPart, string cityPart);
    Task<IEnumerable<Building>> GetAvailableBuildingsByRegionCityAndStreet(string regionPart, string cityPart, string streetPart);
    Task<IEnumerable<Street>> GetAvailableStreetsByCity(Guid cityId);
    Task<IEnumerable<Building>> GetAvailableBuildingsByStreet(Guid streetId);
    Task<City?> GetCityByNameAndLocation(Guid locationId, string citytName);
    Task<Street?> GetStreetByNameAndCity(Guid cityId, string street);
    Task ApplyChanges();
    Task<IEnumerable<RegionConfigSnapshot>> GetNotProcessedSnapshots();
    Task<int> RemoveProcessedSnapshots();
    Task<T?> Get<T>(Guid id) where T : class;
    Task UpdateHistoryImagePath(Guid locationId, Guid? groupId, long scheduleDay, long? lastScheduleDay, ElectricityJobType jobType, string newImagePath, DateTime updated);
}

public class MonitorDataService(BoberDbContext context, TimeProvider? timeProvider = null) : IMonitorDataService
{
    public async Task<IEnumerable<ElectricityLocation>> GetLocations()
    {
        return await context.ElectricityLocations.Include(x => x.History).ToListAsync();
    }

    public async Task SaveChangesAsync()
    {
        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<MonitorJob>> GetActiveJobs()
    {
        return await GetJobsInternal(disableTracking: false)
            .Where(x => x.IsActive).ToListAsync();
    }

    public async Task<MonitorJob?> GetJobBySubscriptionParameters(long chatId, string region, string? group)
    {
        return await GetJobsInternal()
            .Where(x => x.ChatId == chatId && x.Location!.Region == region && x.Group.GroupCode == group)
            .FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<MonitorJob>> GetJobByChatId(long chatId)
    {
        return await GetJobsInternal()
            .Where(x => x.ChatId == chatId).ToListAsync();
    }

    private IQueryable<MonitorJob> GetJobsInternal(Guid? id = default, bool disableTracking = true)
    {
        var jobs = context.Monitor
            .Include(x => x.Location)
                .ThenInclude(x => x!.History)
                    .ThenInclude(x => x.Group)
            .Include(x => x.Group)
            .AsQueryable();

        if (disableTracking)
        {
            jobs = jobs.AsNoTracking();
        }

        if (id.HasValue)
        {
            jobs = jobs.Where(x => x.Id == id.Value);
        }

        return jobs;
    }

    public async Task DisableJobs(long chatId, string reason)
    {
        var jobs = context.Monitor.Where(x => x.ChatId == chatId);

        await DisableJobs(jobs, reason);
    }

    public async Task DisableJobs(long chatId, string region, string? group, string reason)
    {
        var jobs = GetJobsInternal(disableTracking: false).Where(x => x.ChatId == chatId && x.Location.Region == region && x.Group.GroupCode == group);

        await DisableJobs(jobs, reason);
    }
    private async Task DisableJob(MonitorJob job, string reason)
    {
        await DisableJobs([job], reason);
    }
    private async Task DisableJobs(IEnumerable<MonitorJob> jobs, string reason)
    {
        foreach (var job in jobs)
        {
            job.IsActive = false;
            job.DeactivationReason = reason;
        }

        await SaveChangesAsync();
    }

    public async Task<IEnumerable<MonitorJob>> GetActiveJobs(long chatId)
    {
        return await GetJobsInternal()
            .Where(x => x.IsActive && x.ChatId == chatId).ToListAsync();
    }

    public async Task<Dictionary<string, bool>> GetSubscriptionList(long chatId, string region)
    {
        var groupList = await context.ElectricityGroups
            .Where(x => x.LocationRegion == region)
            .Select(x => x.GroupCode).ToListAsync();
        var subscriptions = await GetJobsInternal().Where(x => x.ChatId == chatId && x.Location.Region == region && x.IsActive).Select(x => x.Group).ToListAsync();

        var result = new Dictionary<string, bool>();
        foreach (var group in groupList)
        {
            result[group] = subscriptions.Any(x => x?.GroupCode == group);
        }

        result["all"] = subscriptions.Any(x => x is null);

        return result;
    }



    public async Task<MonitorJob?> GetJobById(Guid jobAdded)
    {
        return await context.Monitor
            .Include(x => x.Location)
                .ThenInclude(x => x.History)
            .FirstOrDefaultAsync(x => x.Id == jobAdded);
    }

    public async Task<ElectricityLocation?> GetLocationByRegion(string region)
    {
        return await context.ElectricityLocations
            .Include(x => x.History)
            .FirstOrDefaultAsync(x => x.Region == region);
    }

    public async Task ReactivateJob(Guid id, int? messageThreadId)
    {
        var job = context.Monitor.Find(id);
        job.IsActive = true;
        job.DeactivationReason = null;
        job.MessageThreadId = messageThreadId;
        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<ElectricityGroup>> GetAllGroups()
    {
        return await context.ElectricityGroups.AsNoTracking().ToListAsync();
    }


    public async Task Update<T>(T entity, bool saveChanges = true) where T : class
    {
        context.Entry(entity).State = EntityState.Modified;
        if (saveChanges)
        {
            await context.SaveChangesAsync();
        }
    }

    public Task<int> Add<T>(T entity, bool saveChanges = true) where T : class
    {
        context.Add(entity);
        
        if (saveChanges)
        {
            return context.SaveChangesAsync();
        }
        else
        {
            return Task.FromResult(0);
        }
    }

    public async Task<ElectricityGroup?> GetGroupByCodeAndLocationRegion(string region, string code, bool partialMatch = false)
    {
        var query = context.ElectricityGroups.Where(x => x.LocationRegion == region);

        if(partialMatch)
        {
            query = query.Where(x => EF.Functions.Like(x.GroupCode, $"%{code}%"));
        }
        else
        {
            query = query.Where(x => x.GroupCode == code);
        }

        return await query.SingleOrDefaultAsync();
    }

    public async Task<IEnumerable<string>> GetCurrentScheduleImagesForRegion(string region)
    {
        var location = await context.ElectricityLocations
            .Include(x => x.History)
            .FirstOrDefaultAsync(x => x.Region == region);

        if (location == null)
            return Array.Empty<string>();

        return GetLatestFromHistory(ElectricityJobType.AllGroups, location.History);
    }

    public async Task<IEnumerable<string>> GetCurrentScheduleImagesForGroupRegion(string group, string region, ElectricityJobType jobType)
    {
        var groupDb = await context.ElectricityGroups
            .Include(x => x.History)
            .FirstOrDefaultAsync(x => x.GroupCode == group && x.LocationRegion == region);

        return GetLatestFromHistory(jobType, groupDb.History);
    }

    public async Task<IEnumerable<string>> GetImagesForJob(Guid id)
    {
        var job = await GetJobsInternal(id).FirstOrDefaultAsync();
        ICollection<ElectricityHistory> history;

        switch (job.Type)
        {
            case ElectricityJobType.AllGroups:
                history = job.Location.History;
                break;
            case ElectricityJobType.SingleGroupPlan:
            case ElectricityJobType.SingleGroup:

                if (job.GroupId is null)
                {
                    await DisableJob(job, "GroupId missing for job type + " + job.Type);
                    return Enumerable.Empty<string>();
                }

                history = job.Group.History;
                break;
            default:
                return Enumerable.Empty<string>();
        }

        return GetLatestFromHistory(job.Type, history);

    }

    private IEnumerable<string> GetLatestFromHistory(ElectricityJobType jobType, ICollection<ElectricityHistory> history)
    {
        var toSend = new List<string>();

        var filteredHistory = history
            .Where(x => x.JobType == jobType);


        if (jobType == ElectricityJobType.SingleGroupPlan)
        {
            toSend.AddRange(filteredHistory.Where(x=>x.Updated == filteredHistory.Max(x=>x.Updated)).Select(x=>x.ImagePath).Distinct());
        }
        else
        {
            var todayUnixTime = ElectricityScheduleTime.StartOfDayUnixTime(
                (timeProvider ?? TimeProvider.System).GetUtcNow());
            var latest = filteredHistory
                .OrderByDescending(x => x.Updated)
                .ThenByDescending(x => x.CreatedAt)
                .FirstOrDefault();

            if (latest?.LastScheduleDay is long lastScheduleDay)
            {
                if (lastScheduleDay >= todayUnixTime)
                {
                    toSend.Add(latest.ImagePath);
                }
                return toSend;
            }

            filteredHistory = filteredHistory
                .Where(x => x.ScheduleDay >= todayUnixTime);

            foreach (var day in filteredHistory.GroupBy(x => x.ScheduleDay))
            {
                var latestImage = day.OrderByDescending(x => x.Updated).FirstOrDefault();
                if (latestImage != null)
                {
                    toSend.Add(latestImage.ImagePath);
                }
            }
        }

        return toSend.Distinct();
    }

    public async Task<IEnumerable<ElectricityHistory>> DeleteOldHistory(DateTime cutoffDate)
    {
        var toDelete = await context.ElectricityHistory
            .Where(x => x.CreatedAt < cutoffDate).ToListAsync();
        context.ElectricityHistory.RemoveRange(toDelete);
       
        await context.SaveChangesAsync();

        return toDelete;
    }

    // Fetch the latest update date first, then filter by it to avoid a correlated subquery
    public async Task<IEnumerable<string>> GetLatestUpdateFiles(Guid locationId)
    {
        var latestUpdate = await context.ElectricityHistory
            .Where(x => x.LocationId == locationId)
            .MaxAsync(x => (DateTime?)x.Updated);

        if (latestUpdate == null)
            return new List<string>();

        return await context.ElectricityHistory
            .Where(x => x.LocationId == locationId && x.Updated == latestUpdate)
            .Select(x => x.ImagePath)
            .ToListAsync();
    }

    public async Task<bool> LatestScheduleNeedsCoverage(Guid locationId)
    {
        var latest = await context.ElectricityHistory
            .Where(x => x.LocationId == locationId && x.JobType == ElectricityJobType.AllGroups)
            .OrderByDescending(x => x.Updated)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync();
        return latest == null || latest.LastScheduleDay == null;
    }

    public async Task DeleteHistoryWithMissingFiles(IEnumerable<string> missingFiles)
    {
        var recordsToDelete = context.ElectricityHistory
            .Where(x => missingFiles.Contains(x.ImagePath));

        context.ElectricityHistory.RemoveRange(recordsToDelete);
        await context.SaveChangesAsync();
    }

    public async Task<SvitlobotData> AddSvitlobotKey(string key, Guid id)
    {
        var existingRecord = await context.Svitlobot.FirstOrDefaultAsync(x => x.GroupId == id && x.SvitlobotKey == key);
        if (existingRecord != null)
        {
            return existingRecord;
        }

        var record = new SvitlobotData
        {
            GroupId = id,
            SvitlobotKey = key
        };

        context.Svitlobot.Add(record);
        await context.SaveChangesAsync();

        return record;
    }

    public async Task<bool> RemoveSvitlobotKey(string key, Guid id)
    {
        var record = await context.Svitlobot
            .FirstOrDefaultAsync(x => x.GroupId == id && x.SvitlobotKey == key);
        if (record != null)
        {
            context.Svitlobot.Remove(record);
            await context.SaveChangesAsync();
            return true;
        }

        return false;
    }

    public async Task<IEnumerable<SvitlobotData>> GetAllSvitlobots()
    {
        var records = context.Svitlobot
            .Include(x=>x.Group);

        return await records.ToListAsync();
    }
    
    public Task DeleteAllHistory()
    {
        var allRecords = context.ElectricityHistory;
        context.ElectricityHistory.RemoveRange(allRecords);
        return context.SaveChangesAsync();
    }

    public Task<ElectricityGroup> GetGroupById(Guid value)
    {
        return context.ElectricityGroups.FirstAsync(x => x.Id == value);
    }

    public async Task<IEnumerable<Alert>> GetUnresolvedAlerts(int maxFailureCount = 5)
    {
        var date = DateTimeOffset.UtcNow.AddHours(-12);

        return await context.Alerts
            .Include(x=>x.Location)
            .Where(x => 
                (x.AlertSent == false || 
                x.SentAt < date ) && 
                x.FailureCount >= maxFailureCount && 
                x.ResolvedAt == null)
            .ToListAsync(); 
    }

    public async Task<IEnumerable<Alert>> GetNotResolvedAlertsByLocation(Guid locationId, DateTimeOffset? createdBefore = null)
    {
        return await context.Alerts
            .Include(x=>x.Location)
            .Where(x => x.LocationId == locationId 
                && x.ResolvedAt == null 
                && (createdBefore == null || x.CreatedAt < createdBefore))
            .ToListAsync();
    }

    public async Task<IEnumerable<AddressJob>> GetActiveAddresesJobs(Guid locationId)
    {
        return await context.AddressJobs
            .Include(x=>x.Location)
            .Where(x => x.LocationId == locationId && x.IsActive)
            .ToListAsync();
    }

    public async Task<IEnumerable<AddressJob>> GetActiveAddressJobsWithInfo()
    {
        return await context.AddressJobs
            .Include(x => x.Location)
            .Where(x => x.IsActive && x.LastFetchedInfo != null)
            .ToListAsync();
    }

    public async Task<IEnumerable<AddressJob>> GetActiveAddressJobs(long chatId)
    {
        return await context.AddressJobs
            .Include(x => x.Location)
            .Where(x => x.ChatId == chatId && x.IsActive)
            .ToListAsync();
    }

    public async Task<bool> DeactivateAddressJob(Guid jobId, long chatId)
    {
        var addressJob = await context.AddressJobs
            .SingleOrDefaultAsync(x => x.Id == jobId && x.ChatId == chatId && x.IsActive);

        if (addressJob is null)
        {
            return false;
        }

        addressJob.IsActive = false;
        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> AddressJobExists(AddressJob job)
    {
        return await context.AddressJobs
            .AnyAsync(x=>
                x.IsActive && 
                x.LocationId == job.LocationId && 
                x.City == job.City && 
                x.Street == job.Street && 
                x.Building == job.Building && 
                x.ChatId == job.ChatId);
    }

    public async Task<IEnumerable<Alert>> DeleteOldResolvedAlerts(DateTime cutoffDate)
    {
        var toDelete = await context.Alerts
            .Where(x => x.ResolvedAt != null && x.ResolvedAt < cutoffDate)
            .ToListAsync();

        context.Alerts.RemoveRange(toDelete);

        await context.SaveChangesAsync();   
        return toDelete;
    }

    public async Task<IEnumerable<string>> GetGroupNamesByCodes(string region, List<string> subTypeReason)
    {
        return await context.ElectricityGroups
            .Where(x => x.LocationRegion == region && subTypeReason.Contains(x.GroupCode))
            .Select(x => x.GroupName)
            .ToListAsync();
    }

    async Task<IEnumerable<City>> IMonitorDataService.GetAvailableCitiesByRegionAndPartialName(string regionPart, string partialCityName)
    {
        return await context.Cities
            .Include(c => c.Location)
            .Where(c => c.Location.Region == regionPart && EF.Functions.Like(c.Name, $"%{partialCityName}%"))
            .ToListAsync();
    }

    async Task<IEnumerable<Street>> IMonitorDataService.GetAvailableStreetsByRegionAndCity(string regionPart, string cityPart)
    {
        return await context.Streets
            .Include(s => s.City)
                .ThenInclude(c => c.Location)
            .Where(s => s.City.Location.Region == regionPart && s.City.Name == cityPart)
            .ToListAsync();
    }

    async Task<IEnumerable<Building>> IMonitorDataService.GetAvailableBuildingsByRegionCityAndStreet(string regionPart, string cityPart, string streetPart)
    {
        return await context.Buildings
            .Include(b => b.Street)
                .ThenInclude(s => s.City)
                    .ThenInclude(c => c.Location)
            .Where(b => b.Street.City.Location.Region == regionPart 
                && b.Street.City.Name == cityPart 
                && b.Street.Name == streetPart)
            .ToListAsync();
    }

    public async Task<IEnumerable<Street>> GetAvailableStreetsByCity(Guid cityId)
    {
        return await context.Streets
            .Where(street => street.CityId == cityId)
            .OrderBy(street => street.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Building>> GetAvailableBuildingsByStreet(Guid streetId)
    {
        return await context.Buildings
            .Where(building => building.StreetId == streetId)
            .OrderBy(building => building.Number)
            .ToListAsync();
    }

    public async Task<City?> GetCityByNameAndLocation(Guid locationId, string citytName)
    {
        return await context.Cities
            .Include(c=>c.Streets)
            .FirstOrDefaultAsync(c => c.LocationId == locationId && c.Name == citytName);
    }

    public async Task<City> CreateCity(Guid id, string city, List<string> streets, bool saveChanges = true)
    {
        var newCity = new City
        {
            Id = Guid.NewGuid(),
            LocationId = id,
            Name = city
        };

        foreach (var streetName in streets)
        {
            var dbStreet = new Street
            {
                Id = Guid.NewGuid(),
                CityId = newCity.Id,
                Name = streetName
            };
            newCity.Streets.Add(dbStreet);
        }    

        await Add(newCity, saveChanges: saveChanges);    
        return newCity;
    }

    public async Task<Street?> GetStreetByNameAndCity(Guid cityId, string street)
    {
        return await context.Streets
            .FirstOrDefaultAsync(s => s.CityId == cityId && s.Name == street);
    }

    public async Task ApplyChanges()
    {
        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<RegionConfigSnapshot>> GetNotProcessedSnapshots()
    {
        return await context.RegionConfigSnapshots
            .Where(x => !x.IsProcessed)
            .ToListAsync();
    }

    public async Task<int> RemoveProcessedSnapshots()
    {
        var toDelete = await context.RegionConfigSnapshots
            .Where(x => x.IsProcessed).ToListAsync();

        context.RegionConfigSnapshots.RemoveRange(toDelete);
        return await context.SaveChangesAsync();
    }

    public async Task<T?> Get<T>(Guid id) where T : class
    {
        return await context.FindAsync<T>(id);
    }

    public async Task UpdateHistoryImagePath(Guid locationId, Guid? groupId, long scheduleDay, long? lastScheduleDay, ElectricityJobType jobType, string newImagePath, DateTime updated)
    {
        var historyRecord = await context.ElectricityHistory
            .Where(x =>
                x.LocationId == locationId && 
                x.GroupId == groupId && 
                x.ScheduleDay == scheduleDay && 
                x.JobType == jobType)
            .OrderByDescending(x => x.Updated)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync();

        if (historyRecord != null)
        {
            historyRecord.ImagePath = newImagePath;
            historyRecord.Updated = updated;
            historyRecord.LastScheduleDay = lastScheduleDay;
            await Update(historyRecord, false);
        }
        else
        {
            await Add(new ElectricityHistory()
            {
                Updated = updated,
                ImagePath = newImagePath,
                GroupId = groupId,
                LocationId = locationId,
                ScheduleDay = scheduleDay,
                LastScheduleDay = lastScheduleDay,
                JobType = jobType
            }, false);
        }
    }
}
