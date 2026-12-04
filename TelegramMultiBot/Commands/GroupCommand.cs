using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Telegram.Bot.Types;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;

namespace TelegramMultiBot.Commands;

[ServiceKey("group", "Дізнатися групу відключень для адрес цього чату", isPublic: true)]
internal class GroupCommand(TelegramClientWrapper client, ILogger<GroupCommand> logger, BoberDbContext context, IMonitorDataService dataService) : BaseCommand
{
    public override async Task Handle(Message message)
    {
        var chatId = message.Chat.Id;

        var addressJobs = await context.AddressJobs
            .Include(aj => aj.Location)
            .Where(x => x.ChatId == chatId && x.IsActive)
            .ToListAsync();

        if (!addressJobs.Any())
        {
            await client.SendMessageAsync(message.Chat.Id, "У цьому чаті немає активних адресних завдань.", messageThreadId: message.MessageThreadId);
            return;
        }

        foreach (var job in addressJobs)
        {
            var line = $"Адреса: {job.City}, {job.Street}, {job.Number}\n";
            var response = string.Empty;
            string? imagePath = null;

            if(job.BuildingId == null)
            {
                response = $"{line}Група відключень: Невідомо (будівля не знайдена)";
            }
            else
            {
                var groupCodes = context.Buildings.FirstOrDefault(b => b.Id == job.BuildingId)?.GroupNames;
                if(groupCodes == null || !groupCodes.Any())
                {
                    response = $"{line}Група відключень: Невідомо (групи не знайдені)";
                }
                else
                {
                    var groups = context.ElectricityGroups
                        .Where(g => g.LocationRegion == job.Location.Region && groupCodes.Contains(g.GroupCode))
                        .ToList();

                    foreach (var group in groups)
                    {
                        var images = await dataService.GetCurrentScheduleImagesForGroupRegion(
                            group.GroupCode, job.Location.Region, ElectricityJobType.SingleGroup);
                        imagePath = images.FirstOrDefault(File.Exists);
                        if (imagePath is not null)
                        {
                            break;
                        }

                        foreach (var image in images.Where(image => !File.Exists(image)))
                        {
                            logger.LogDebug("Current schedule image not found for group {GroupCode}: {ImagePath}", group.GroupCode, image);
                        }
                    }

                    var groupInfo = string.Join(", ", groups.Select(g => g.GroupName));
                    response = $"{line}Група відключень: {groupInfo}";
                }
            }

            if (imagePath is null)
            {
                await client.SendMessageAsync(message.Chat.Id, response, messageThreadId: message.MessageThreadId);
            }
            else
            {
                await using var stream = File.OpenRead(imagePath);
                await client.SendPhotoAsync(
                    message.Chat,
                    InputFile.FromStream(stream, Path.GetFileName(imagePath)),
                    messageThreadId: message.IsTopicMessage ? message.MessageThreadId : null,
                    caption: response);
            }
        }
    }
}
