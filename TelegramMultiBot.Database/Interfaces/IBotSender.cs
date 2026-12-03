using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.InlineQueryResults;
using Telegram.Bot.Types.ReplyMarkups;

namespace TelegramMultiBot.Database.Interfaces;

public interface IBotSender
{
    long? BotId { get; }

    void SetUpdateHandlers(TelegramBotClient.OnUpdateHandler onUpdate, TelegramBotClient.OnErrorHandler onError);

    Task<User> GetMe(CancellationToken cancellationToken = default);
    Task SetMyCommands(IEnumerable<BotCommand> commandList, BotCommandScope scope, CancellationToken cancellationToken = default);

    Task<bool> DeleteMessageAsync(Message message, CancellationToken cancellationToken = default);
    Task<bool> DeleteMessageAsync(ChatId chatId, int messageId, CancellationToken cancellationToken = default);

    Task<bool> AnswerCallbackQueryAsync(string id, string? text = null, bool showAlert = false, CancellationToken cancellationToken = default);
    Task<bool> AnswerInlineQueryAsync(string inlineQueryId, InlineQueryResult[] results, CancellationToken cancellationToken = default);

    Task<Message> SendMessageAsync(ChatId chatId, string text, ReplyMarkup? replyMarkup = null, int? messageThreadId = null, int? replyMessageId = null, bool disableNotification = default, ParseMode parseMode = default, bool protectContent = default, LinkPreviewOptions? linkPreviewOptions = null, CancellationToken cancellationToken = default);
    Task<Message> SendMessageAsync(Message message, string text, bool replyToMessage = false, ReplyMarkup? replyMarkup = null, bool disableNotification = default, ParseMode parseMode = default, bool protectContent = default, LinkPreviewOptions? linkPreviewOptions = null, CancellationToken cancellationToken = default);
    Task<Message> SendPhotoAsync(ChatId chatId, InputFile photo, int? messageThreadId = null, string? caption = null, bool reply = false, int? messageId = null, ReplyMarkup? markup = null, ParseMode parseMode = default, CancellationToken cancellationToken = default);
    Task<Message[]> SendMediaAlbumAsync(ChatId chatId, IEnumerable<IAlbumInputMedia> media, int? messageThreadId = null, int? replyToMessageId = null, CancellationToken cancellationToken = default);
    Task<Message> SendVideoAsync(ChatId chatId, InputFile video, int? messageThreadId = null, string? caption = null, int? width = null, int? height = null, bool supportsStreaming = true, CancellationToken cancellationToken = default);

    Task<Message> EditMessageTextAsync(ChatId chatId, int messageId, string text, InlineKeyboardMarkup? keyboardMarkup = null, ParseMode parseMode = default, LinkPreviewOptions? linkPreviewOptions = null, CancellationToken cancellationToken = default);
    Task<ChatMember> GetChatMemberAsync(ChatId chatId, long userId, CancellationToken cancellationToken = default);
}