using Microsoft.Extensions.Logging;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TelegramMultiBot.BackgroundServies;
using TelegramMultiBot.ImageCompare;

namespace TelegramMultiBot.Svitlo;

public class TelegramScheduleSender(TelegramBotClient client, ILogger<TelegramScheduleSender> logger, MonitorService monitorService)
{
    public async void ReadyToSend(SendInfo info)
    {
        await Send(info);
    }

    public async Task<bool> SendAddressSchedule(SendInfo info) => await Send(info, requireAllImages: true);

    private async Task<bool> Send(SendInfo info, bool requireAllImages = false)
    {
        if (info is { Type: BotMessageType.Alert or BotMessageType.AddressJobInfo })
        {
            try
            {
                await client.SendMessage(info.ChatId, info.Caption, messageThreadId: info.MessageThreadId, parseMode: ParseMode.MarkdownV2);
                return true;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{message}", ex.Message);
                return false;
            }
        }

        var streams = new List<Stream>();
        try
        {
            List<IAlbumInputMedia> media = new List<IAlbumInputMedia>();
            InputFile? singleImage = null;
            var sendAsDocument = string.Equals(info.Region, "kem", StringComparison.OrdinalIgnoreCase)
                && !info.IsSingleGroupSchedule;
            foreach (var image in info.Filenames.Take(10))
            {
                logger.LogDebug("sending new schedule: {chatId} {message}", info.ChatId, image);

                if (!File.Exists(image))
                {
                    logger.LogWarning("file {image} not found, skipping", image);
                    continue;
                }

                var stream = File.OpenRead(image);
                streams.Add(stream);
                var inputFile = InputFile.FromStream(stream, Path.GetFileName(image));
                singleImage = inputFile;
                IAlbumInputMedia mediaItem = sendAsDocument
                    ? new InputMediaDocument(inputFile) { Caption = info.Caption }
                    : new InputMediaPhoto(inputFile) { Caption = info.Caption };
                media.Add(mediaItem);
            }

            if (media.Count > 0)
            {
                if (requireAllImages && media.Count != info.Filenames.Count)
                {
                    logger.LogWarning("Not all schedule images are available for chat {chatId}", info.ChatId);
                    return false;
                }
                if (requireAllImages && media.Count == 1 && singleImage != null)
                {
                    await client.SendPhoto(info.ChatId, singleImage, caption: info.Caption, messageThreadId: info.MessageThreadId);
                }
                else
                {
                    await client.SendMediaGroup(info.ChatId, media, messageThreadId: info.MessageThreadId);
                }
                return true;
            }
            else
            {
                if (requireAllImages)
                {
                    return false;
                }
                await client.SendMessage(info.ChatId, "Не маю графіків. Сподваюся расія розпалась :3", messageThreadId: info.MessageThreadId);
                return false;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{message}", ex.Message);
            if (ex.Message.Contains("chat not found") || ex.Message.Contains("PEER_ID_INVALID") || ex.Message.Contains("bot was kicked from the group chat"))
            {
                await monitorService.DisableJob(info.ChatId, ex.Message);
                logger.LogWarning("Removing all jobs for {id}", info.ChatId);
            }
            return false;
        }
        finally
        {
            foreach (var stream in streams)
            {
                stream.Close();
                stream.Dispose();
            }
        }
    }
}
