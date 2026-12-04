using Microsoft.Extensions.Logging;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;
using TelegramMultiBot.BackgroundServies;
using TelegramMultiBot.Commands.Interfaces;
using TelegramMultiBot.Database;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;

namespace TelegramMultiBot.Commands;

[ServiceKey("address", "Бобер Електрик буде спостерігати за адресою")]
internal class AddressCommand(
        TelegramClientWrapper client, 
        IMonitorDataService dataService, 
        MonitorService monitorService,
        ILogger<AddressCommand> logger) : BaseCommand, ICallbackHandler, IInlineQueryHandler
{
    private const int SelectionPageSize = 10;
    private const string AllLetters = "*";
    private static readonly string[] SettlementPrefixes = ["с-ще", "смт.", "хут.", "смт", "хут", "м.", "с."];
    private static readonly string[] StreetPrefixes = [
        "просп.", "узвіз", "хутір", "шосе", "с-ще", "смт.", "хут.", "бул.", "пров.",
        "вул.", "сел.", "мас.", "пл.", "смт", "хут", "м.", "с."
    ];

    public override bool CanHandle(InlineQuery query)
    {
        return query.Query.StartsWith("address|");
    }

    private string format = "/address | <регіон> | <місто> | <вулиця> | <будинок> | [<chatId>]";
    public async override Task Handle(Message message)
    {
        var split = message.Text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (split.Length == 1 && message.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 1)
        {
            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("Додати адресу", "address|add"),
                    InlineKeyboardButton.WithCallbackData("Мої адреси", "address|list")
                }
            });

            await client.SendMessageAsync(
                message.Chat.Id,
                "Виберіть дію:",
                replyMarkup: keyboard,
                messageThreadId: message.MessageThreadId);
            return;
        }

        // possible options
        // /command region city street building <optional chatId>
        // /command region street building <optional chatId> - for KEM ONLY

        if(split.Length > 6 || split.Length < 5)
        {
            await client.SendMessageAsync(
                message.Chat.Id, 
                $"Напишіть /address, щоб вибрати адресу зі списку.\nДля ручного введення використовуйте:\n{format}",
                messageThreadId: message.MessageThreadId);
            return;
        }

        var chatId = message.Chat.Id;
        bool hasChatId = split.Length == 6;
        if (hasChatId)
        {
            if(!long.TryParse(split[5], out chatId))
            {
                await client.SendMessageAsync(
                    message.Chat.Id, 
                    $"Невірний формат chatId. Використання:\n{format}",
                    messageThreadId: message.MessageThreadId);
                return;
            }
        }

        var region = split[1];
        var city = split[2];
        var street = split[3];
        var building = split[4];
 
        var messageThread = chatId == message.Chat.Id ? message.MessageThreadId : null;
        await monitorService.AddAddressJob(chatId, region, city, street, building, messageThread);
        await client.SendMessageAsync(message.Chat, "Адресне завдання збережено.", messageThreadId: messageThread);
    }

    public async Task HandleCallback(CallbackQuery callbackQuery)
    {
        var data = callbackQuery.Data ?? string.Empty;
        var callbackParts = data.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (callbackQuery.Message is not Message message)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Не вдалося визначити чат.", true);
            return;
        }

        if (callbackParts.Length < 2)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Недійсний вибір.", true);
            return;
        }

        switch (callbackParts[1])
        {
            case "list":
                await client.AnswerCallbackQueryAsync(callbackQuery.Id);
                await UpdateAddressJobs(message);
                break;
            case "unsub" when callbackParts.Length == 3:
                await Unsubscribe(callbackQuery, message, callbackParts[2]);
                break;
            case "add":
                await client.AnswerCallbackQueryAsync(callbackQuery.Id);
                await ShowRegions(message);
                break;
            case "r" when callbackParts.Length == 3:
                await ShowCities(callbackQuery, message, callbackParts[2], 0);
                break;
            case "cp" when callbackParts.Length == 4 && int.TryParse(callbackParts[3], out var cityPage):
                await ShowCities(callbackQuery, message, callbackParts[2], cityPage);
                break;
            case "cp" when callbackParts.Length == 5 && int.TryParse(callbackParts[4], out var filteredCityPage):
                await ShowCities(callbackQuery, message, callbackParts[2], filteredCityPage, callbackParts[3]);
                break;
            case "ca" when callbackParts.Length == 4:
                await ShowCities(callbackQuery, message, callbackParts[2], 0, callbackParts[3]);
                break;
            case "c" when callbackParts.Length == 3 && Guid.TryParse(callbackParts[2], out var cityId):
                await SelectCity(callbackQuery, message, cityId);
                break;
            case "sp" when callbackParts.Length == 4
                && Guid.TryParse(callbackParts[2], out var streetPageCityId)
                && int.TryParse(callbackParts[3], out var streetPage):
                await ShowStreets(callbackQuery, message, streetPageCityId, streetPage);
                break;
            case "sp" when callbackParts.Length == 5
                && Guid.TryParse(callbackParts[2], out var filteredStreetPageCityId)
                && int.TryParse(callbackParts[4], out var filteredStreetPage):
                await ShowStreets(callbackQuery, message, filteredStreetPageCityId, filteredStreetPage, callbackParts[3]);
                break;
            case "sa" when callbackParts.Length == 4 && Guid.TryParse(callbackParts[2], out var alphabetStreetCityId):
                await ShowStreets(callbackQuery, message, alphabetStreetCityId, 0, callbackParts[3]);
                break;
            case "s" when callbackParts.Length == 3 && Guid.TryParse(callbackParts[2], out var streetId):
                await SelectStreet(callbackQuery, message, streetId);
                break;
            case "bp" when callbackParts.Length == 4
                && Guid.TryParse(callbackParts[2], out var buildingPageStreetId)
                && int.TryParse(callbackParts[3], out var buildingPage):
                await ShowBuildings(callbackQuery, message, buildingPageStreetId, buildingPage);
                break;
            case "b" when callbackParts.Length == 3 && Guid.TryParse(callbackParts[2], out var buildingId):
                await SelectBuilding(callbackQuery, message, buildingId);
                break;
            default:
                await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Недійсний вибір.", true);
                break;
        }
    }

    private async Task ShowRegions(Message message)
    {
        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("м. Київ", "address|r|kem"),
                InlineKeyboardButton.WithCallbackData("Київська область", "address|r|krem")
            },
            new[] { InlineKeyboardButton.WithCallbackData("Скасувати", "address|list") }
        });

        await client.EditMessageTextAsync(message, "Оберіть регіон:", keyboard);
    }

    private async Task UpdateAddressJobs(Message message)
    {
        var addressJobs = await dataService.GetActiveAddressJobs(message.Chat.Id);
        if (!addressJobs.Any())
        {
            await client.EditMessageTextAsync(
                message,
                "У цьому чаті немає активних адресних завдань.",
                new InlineKeyboardMarkup(new[]
                {
                    new[] { InlineKeyboardButton.WithCallbackData("Додати адресу", "address|add") }
                }));
            return;
        }

        var buttons = addressJobs.Select(job => new[]
        {
            InlineKeyboardButton.WithCallbackData(
                $"❌ {job.City}, {job.Street}, {job.Number}",
                $"address|unsub|{job.Id}")
        }).ToArray();

        await client.EditMessageTextAsync(
            message,
            "Ваші активні адресні завдання (натисніть, щоб відписатися):",
            new InlineKeyboardMarkup(buttons));
    }

    private async Task ShowCities(CallbackQuery callbackQuery, Message message, string region, int page, string letter = AllLetters)
    {
        var location = await dataService.GetLocationByRegion(region);
        if (location is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Регіон не знайдено.", true);
            return;
        }

        var cities = (await dataService.GetAvailableCitiesByRegionAndPartialName(region, string.Empty))
            .OrderBy(city => GetDirectName(city.Name), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(city => city.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var useAlphabet = !string.Equals(region, "kem", StringComparison.OrdinalIgnoreCase);
        var selectedLetter = useAlphabet ? letter : AllLetters;
        var visibleCities = FilterByLetter(cities, city => city.Name, selectedLetter);
        await client.AnswerCallbackQueryAsync(callbackQuery.Id);

        if (visibleCities.Count == 0)
        {
            await client.EditMessageTextAsync(
                message,
                selectedLetter == AllLetters
                    ? "У цьому регіоні поки немає доступних міст."
                    : $"Не знайдено міст на літеру {selectedLetter}.",
                new InlineKeyboardMarkup(new[]
                {
                    new[] { InlineKeyboardButton.WithCallbackData("Назад", "address|add") }
                }));
            return;
        }

        var totalPages = (visibleCities.Count + SelectionPageSize - 1) / SelectionPageSize;
        page = Math.Clamp(page, 0, totalPages - 1);
        var letterRows = useAlphabet
            ? BuildLetterRows(cities, city => city.Name, selectedLetter, value => $"address|ca|{region}|{value}")
            : null;
        var keyboard = BuildPagedKeyboard(
            visibleCities,
            page,
            city => InlineKeyboardButton.WithCallbackData(city.Name, $"address|c|{city.Id}"),
            currentPage => useAlphabet
                ? $"address|cp|{region}|{selectedLetter}|{currentPage}"
                : $"address|cp|{region}|{currentPage}",
            "address|add",
            letterRows);
        var letterLabel = useAlphabet && selectedLetter != AllLetters ? $", літера {selectedLetter}" : string.Empty;
        await client.EditMessageTextAsync(message, $"Оберіть місто{letterLabel} ({page + 1}/{totalPages}):", keyboard);
    }

    private async Task SelectCity(CallbackQuery callbackQuery, Message message, Guid cityId)
    {
        var city = await dataService.Get<City>(cityId);
        if (city is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Місто не знайдено.", true);
            return;
        }

        await client.AnswerCallbackQueryAsync(callbackQuery.Id);
        await ShowStreets(message, city, 0);
    }

    private async Task ShowStreets(CallbackQuery callbackQuery, Message message, Guid cityId, int page, string letter = AllLetters)
    {
        var city = await dataService.Get<City>(cityId);
        if (city is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Місто не знайдено.", true);
            return;
        }

        await client.AnswerCallbackQueryAsync(callbackQuery.Id);
        await ShowStreets(message, city, page, letter);
    }

    private async Task ShowStreets(Message message, City city, int page, string letter = AllLetters)
    {
        var streets = (await dataService.GetAvailableStreetsByCity(city.Id))
            .OrderBy(street => GetDirectName(street.Name, isStreet: true), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(street => street.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var location = await dataService.Get<ElectricityLocation>(city.LocationId);
        var useAlphabet = true;
        var selectedLetter = useAlphabet ? letter : AllLetters;
        var visibleStreets = FilterByLetter(streets, street => street.Name, selectedLetter, isStreet: true);
        var backCallback = location is null ? "address|add" : $"address|r|{location.Region}";

        if (visibleStreets.Count == 0)
        {
            await client.EditMessageTextAsync(
                message,
                selectedLetter == AllLetters
                    ? $"Для міста {city.Name} немає доступних вулиць."
                    : $"Для міста {city.Name} не знайдено вулиць на літеру {selectedLetter}.",
                new InlineKeyboardMarkup(new[]
                {
                    new[] { InlineKeyboardButton.WithCallbackData("Назад", backCallback) }
                }));
            return;
        }

        var totalPages = (visibleStreets.Count + SelectionPageSize - 1) / SelectionPageSize;
        page = Math.Clamp(page, 0, totalPages - 1);
        var letterRows = useAlphabet
            ? BuildLetterRows(streets, street => street.Name, selectedLetter, value => $"address|sa|{city.Id}|{value}", isStreet: true)
            : null;
        var keyboard = BuildPagedKeyboard(
            visibleStreets,
            page,
            street => InlineKeyboardButton.WithCallbackData(street.Name, $"address|s|{street.Id}"),
            currentPage => useAlphabet
                ? $"address|sp|{city.Id}|{selectedLetter}|{currentPage}"
                : $"address|sp|{city.Id}|{currentPage}",
            backCallback,
            letterRows);
        var letterLabel = useAlphabet && selectedLetter != AllLetters ? $", літера {selectedLetter}" : string.Empty;
        await client.EditMessageTextAsync(message, $"Оберіть вулицю в місті {city.Name}{letterLabel} ({page + 1}/{totalPages}):", keyboard);
    }

    private async Task SelectStreet(CallbackQuery callbackQuery, Message message, Guid streetId)
    {
        var street = await dataService.Get<Street>(streetId);
        if (street is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Вулицю не знайдено.", true);
            return;
        }

        await client.AnswerCallbackQueryAsync(callbackQuery.Id);
        await ShowBuildings(message, street, 0);
    }

    private async Task ShowBuildings(CallbackQuery callbackQuery, Message message, Guid streetId, int page)
    {
        var street = await dataService.Get<Street>(streetId);
        if (street is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Вулицю не знайдено.", true);
            return;
        }

        await client.AnswerCallbackQueryAsync(callbackQuery.Id);
        await ShowBuildings(message, street, page);
    }

    private async Task ShowBuildings(Message message, Street street, int page)
    {
        var buildings = (await dataService.GetAvailableBuildingsByStreet(street.Id))
            .OrderBy(building => building.Number, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var city = await dataService.Get<City>(street.CityId);

        if (buildings.Count == 0)
        {
            await client.EditMessageTextAsync(message, $"Завантажую список будинків для {street.Name}...");
            await monitorService.FetchBuildingsForStreet(street.Id);
            buildings = (await dataService.GetAvailableBuildingsByStreet(street.Id))
                .OrderBy(building => building.Number, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        if (buildings.Count == 0)
        {
            await client.EditMessageTextAsync(
                message,
                $"Не вдалося завантажити будинки для вулиці {street.Name}. Спробуйте пізніше.",
                new InlineKeyboardMarkup(new[]
                {
                    new[] { InlineKeyboardButton.WithCallbackData("Назад", $"address|sp|{street.CityId}|0") }
                }));
            return;
        }

        var totalPages = (buildings.Count + SelectionPageSize - 1) / SelectionPageSize;
        page = Math.Clamp(page, 0, totalPages - 1);
        var keyboard = BuildPagedKeyboard(
            buildings,
            page,
            building => InlineKeyboardButton.WithCallbackData(building.Number, $"address|b|{building.Id}"),
            currentPage => $"address|bp|{street.Id}|{currentPage}",
            $"address|sp|{street.CityId}|0");
        var cityName = city?.Name ?? "місті";
        await client.EditMessageTextAsync(message, $"Оберіть будинок: {street.Name}, {cityName} ({page + 1}/{totalPages}):", keyboard);
    }

    private async Task SelectBuilding(CallbackQuery callbackQuery, Message message, Guid buildingId)
    {
        var building = await dataService.Get<Building>(buildingId);
        var street = building is null ? null : await dataService.Get<Street>(building.StreetId);
        var city = street is null ? null : await dataService.Get<City>(street.CityId);
        var location = city is null ? null : await dataService.Get<ElectricityLocation>(city.LocationId);
        if (building is null || street is null || city is null || location is null)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Не вдалося знайти адресу.", true);
            return;
        }

        await monitorService.AddAddressJob(
            message.Chat.Id,
            location.Region,
            city.Name,
            street.Name,
            building.Number,
            message.MessageThreadId);

        await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Адресу додано");
        await client.EditMessageTextAsync(
            message,
            $"✅ Адресне завдання додано: {city.Name}, {street.Name}, {building.Number}",
            new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("Додати адресу", "address|add"),
                    InlineKeyboardButton.WithCallbackData("Мої адреси", "address|list")
                }
            }));
    }

    private async Task Unsubscribe(CallbackQuery callbackQuery, Message message, string jobIdText)
    {
        if (!Guid.TryParse(jobIdText, out var jobId))
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Некоректне адресне завдання.", true);
            return;
        }

        var deactivated = await dataService.DeactivateAddressJob(jobId, message.Chat.Id);
        if (!deactivated)
        {
            await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Адресне завдання не знайдено або вже вимкнене.", true);
            return;
        }

        await client.AnswerCallbackQueryAsync(callbackQuery.Id, "Відписку оформлено");
        await UpdateAddressJobs(message);
    }

    private static InlineKeyboardMarkup BuildPagedKeyboard<T>(
        IReadOnlyList<T> items,
        int page,
        Func<T, InlineKeyboardButton> itemButton,
        Func<int, string> pageCallback,
        string backCallback,
        IReadOnlyList<List<InlineKeyboardButton>>? extraRows = null)
    {
        var totalPages = Math.Max(1, (items.Count + SelectionPageSize - 1) / SelectionPageSize);
        page = Math.Clamp(page, 0, totalPages - 1);
        var rows = items
            .Skip(page * SelectionPageSize)
            .Take(SelectionPageSize)
            .Select(item => new List<InlineKeyboardButton> { itemButton(item) })
            .ToList();
        if (extraRows is not null)
        {
            rows.InsertRange(0, extraRows);
        }
        var navigation = new List<InlineKeyboardButton>();

        if (page > 0)
        {
            navigation.Add(InlineKeyboardButton.WithCallbackData("⬅️ Назад", pageCallback(page - 1)));
        }
        if (page < totalPages - 1)
        {
            navigation.Add(InlineKeyboardButton.WithCallbackData("Далі ➡️", pageCallback(page + 1)));
        }
        if (navigation.Count > 0)
        {
            rows.Add(navigation);
        }
        rows.Add(new List<InlineKeyboardButton>
        {
            InlineKeyboardButton.WithCallbackData("⬅️ Назад", backCallback)
        });

        return new InlineKeyboardMarkup(rows);
    }

    private static IReadOnlyList<T> FilterByLetter<T>(
        IReadOnlyList<T> items,
        Func<T, string> nameSelector,
        string letter,
        bool isStreet = false)
    {
        return letter == AllLetters
            ? items
            : items.Where(item => GetDirectName(nameSelector(item), isStreet)
                .StartsWith(letter, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private static IReadOnlyList<List<InlineKeyboardButton>> BuildLetterRows<T>(
        IReadOnlyList<T> items,
        Func<T, string> nameSelector,
        string selectedLetter,
        Func<string, string> callback,
        bool isStreet = false)
    {
        const int buttonsPerRow = 8;
        var letters = items
            .Select(item => GetDirectName(nameSelector(item), isStreet))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => char.ToUpper(name[0], System.Globalization.CultureInfo.CurrentCulture).ToString())
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)
            .Prepend(AllLetters)
            .ToList();

        return letters
            .Select(value => InlineKeyboardButton.WithCallbackData(
                value == AllLetters ? (selectedLetter == AllLetters ? "✓ Усі" : "Усі") :
                    selectedLetter == value ? $"✓ {value}" : value,
                callback(value)))
            .Select((button, index) => (button, index))
            .GroupBy(item => item.index / buttonsPerRow)
            .Select(group => group.Select(item => item.button).ToList())
            .ToList();
    }

    private static string GetDirectName(string name, bool isStreet = false)
    {
        var directName = name.TrimStart();
        foreach (var prefix in isStreet ? StreetPrefixes : SettlementPrefixes)
        {
            if (!directName.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            if (directName.Length > prefix.Length && !char.IsWhiteSpace(directName[prefix.Length]) && directName[prefix.Length] != '.')
            {
                continue;
            }

            return directName[prefix.Length..].TrimStart(' ', '\t', '.', '\u00A0');
        }

        return directName;
    }

    public async Task HandleInlineQuery(InlineQuery inlineQuery)
    {
        var streetPart = inlineQuery.Query
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(x => x.StartsWith("s="))?
            .Substring(2) ?? "";
        var cityPart = inlineQuery.Query
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(x => x.StartsWith("c="))?
            .Substring(2) ?? "";
        var regionPart = inlineQuery.Query
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(x => x.StartsWith("r="))?
            .Substring(2) ?? "";
        var buildingPart = inlineQuery.Query
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(x => x.StartsWith("b="))?
            .Substring(2) ?? "";

        var lastPart = inlineQuery.Query
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        var value = lastPart?.Contains('=') == true ? lastPart.Split('=')[1] : "";
        lastPart = lastPart?.Contains('=') == true ? lastPart.Split('=')[0] : lastPart;

        if (value.Length < 3)
        {
            // user is typing, do not show any results
            await client.AnswerInlineQueryAsync(
                inlineQuery.Id,
                Array.Empty<Telegram.Bot.Types.InlineQueryResults.InlineQueryResult>());
            return;
        }


        if(lastPart == "c")
        {

            var cities = await dataService.GetAvailableCitiesByRegionAndPartialName(regionPart, value);
            cities = cities.Where(c => c.Name.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList();
            var results = cities.Select(city => new Telegram.Bot.Types.InlineQueryResults.InlineQueryResultArticle(
                id: $"address_city_{city.Id}",
                title: city.Name,
                inputMessageContent: new Telegram.Bot.Types.InlineQueryResults.InputTextMessageContent($"address|r={regionPart}|c={city.Name}|s=")
            )).ToArray();

            await client.AnswerInlineQueryAsync(
                inlineQuery.Id,
                results);
            return;
        }

        if(lastPart == "s")
        {
            var streets = await dataService.GetAvailableStreetsByRegionAndCity(regionPart, cityPart);
            streets = streets.Where(s => s.Name.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList();
            var results = streets.Select(street => new Telegram.Bot.Types.InlineQueryResults.InlineQueryResultArticle(
                id: $"address_street_{street.Id}",
                title: street.Name,
                inputMessageContent: new Telegram.Bot.Types.InlineQueryResults.InputTextMessageContent($"address|r={regionPart}|c={cityPart}|s={street.Name}|b=")
            )).ToArray();

            await client.AnswerInlineQueryAsync(
                inlineQuery.Id,
                results);
            return;
        }

        if(lastPart == "b")
        {
            var buildings = await dataService.GetAvailableBuildingsByRegionCityAndStreet(regionPart, cityPart, streetPart);
            buildings = buildings.Where(b => b.Number.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList();
            var results = buildings.Select(building => new Telegram.Bot.Types.InlineQueryResults.InlineQueryResultArticle(
                id: $"address_building_{building.Id}",
                title: building.Number,
                inputMessageContent: new Telegram.Bot.Types.InlineQueryResults.InputTextMessageContent($"address|r={regionPart}|c={cityPart}|s={streetPart}|b={building.Number}")
            )).ToArray();

            await client.AnswerInlineQueryAsync(
                inlineQuery.Id,
                results);
            return;
        }  
    }
}