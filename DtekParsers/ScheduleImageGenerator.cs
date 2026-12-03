
using HtmlAgilityPack;
using Microsoft.Extensions.Logging;
using PuppeteerSharp;

namespace DtekParsers;

public class ScheduleImageGenerator
{
    private const int BASE_WIDTH = 1000;
    private const int ROW_HEIGHT = 35;
    private const int SCALE_FACTOR = 2;
    private const int HEADER_HEIGHT = 175;
    private readonly ILogger<ScheduleImageGenerator> _logger;

    public ScheduleImageGenerator(ILogger<ScheduleImageGenerator> logger)
    {
        _logger = logger;
    }

    public async Task<IEnumerable<ImageGenerationModel>> GenerateRealScheduleSingleGroupImages(Schedule schedule)
    {
        return await GenerateSingleGroupImages(
            $"Графік відключень {schedule.Location}",
            schedule.Groups,
            schedule.TimeZones.OrderBy(x => x.Id).Select(x => x.Short),
            schedule.RealSchedule, 
            schedule.AttentionNote, 
            false,
            schedule.RealSchedule.Min(x => x.DateTimeStamp));
    }

    public async Task<IEnumerable<ImageGenerationModel>> GeneratePlannedScheduleSingleGroupImages(Schedule schedule)
    {
        return await GenerateSingleGroupImages(
            $"Графік можливих відключень {schedule.Location}",
            schedule.Groups,
            schedule.TimeZones.OrderBy(x => x.Id).Select(x => x.Short),
            schedule.PlannedSchedule, 
            schedule.AttentionNote, 
            true,
            schedule.RealSchedule.Min(x => x.DateTimeStamp));
    }

    async Task<IEnumerable<ImageGenerationModel>> GenerateSingleGroupImages(
        string title,
        IEnumerable<ScheduleGroup> groups,
        IEnumerable<string> timeZones,
        IEnumerable<BaseSchedule> days, string attentionNote, bool isPlanned, long scheduleDay)
    {
        var requests = new List<ImageGenerationModel>();
        foreach (var group in groups)
        {
            var printTable = new PrintTable
            {
                Header = group.GroupName,
                TimeZones = timeZones,
                Updated = days.Max(x => x.Updated),
                Rows = days.Where(day => day.Statuses.ContainsKey(group.Id)).Select(day => new PrintRow
                {
                    Header = day.DateHeader,
                    Statuses = day.Statuses[group.Id],
                    DateHeader = day.DateHeader
                }),
            };

            var html = await GenerateScheduleBody($"{title}", [printTable], attentionNote);

            requests.Add(new ImageGenerationModel
            {
                Group = group.Id,
                HtmlContent = html,
                RowNumber = days.Count(),
                IsPlanned = isPlanned,
                Date = scheduleDay,
                LastScheduleDay = isPlanned ? null : days
                    .OfType<RealSchedule>()
                    .Where(day => day.Statuses.ContainsKey(group.Id))
                    .Select(day => (long?)day.DateTimeStamp)
                    .Max()
            });
        }

        var images = await GetHtmlImage(requests);
        return images;
    }

    public async Task<IEnumerable<ImageGenerationModel>> GenerateAllGroupsRealSchedule(Schedule schedule)
    {
        var tables = CreateAllGroupsTables(schedule);
        var html = await GenerateScheduleBody($"Графік відключень {schedule.Location}", tables, schedule.AttentionNote);

        List<ImageGenerationModel> requests = new();
        foreach (var day in schedule.RealSchedule)
        {
            requests.Add(new ImageGenerationModel
            {
                HtmlContent = html,
                RowNumber = schedule.RealSchedule.Count,
                Date = day.DateTimeStamp,
                LastScheduleDay = schedule.RealSchedule.Max(item => item.DateTimeStamp)
            });
        }

        var images = await GetHtmlImage(requests);
        return images;
    }

    private static List<PrintTable> CreateAllGroupsTables(Schedule schedule)
    {
        var tables = new List<PrintTable>();
        foreach (var day in schedule.RealSchedule.OrderBy(x => x.DateTimeStamp))
        {
            var printTable = new PrintTable
            {
                Header = day.DateHeader,
                TimeZones = schedule.TimeZones.OrderBy(x => x.Id).Select(x => x.Short),
                Updated = day.Updated,
                Rows = schedule.Groups.Where(group => day.Statuses.ContainsKey(group.Id)).Select(group => new PrintRow
                {
                    Header = group.GroupName,
                    Statuses = day.Statuses[group.Id].Select(status => new LightStatus
                    {
                        Id = status.Id,
                        Status = status.Status,
                        FirstHalfChange = status.AllGroupsFirstHalfChange,
                        SecondHalfChange = status.AllGroupsSecondHalfChange
                    }),
                    DateHeader = day.DateHeader
                })
            };
            tables.Add(printTable);
        }

        return tables;
    }

    private async Task<string> GenerateScheduleBody(
        string title,
        IEnumerable<PrintTable> tables, string attentionNote)
    {
        var doc = new HtmlDocument();

        doc.Load("Templates/template.html");

        // Find all stylesheet link tags and inline their CSS
        var cssBuilder = new System.Text.StringBuilder();
        var headNode = doc.DocumentNode.SelectSingleNode("//head");
        
        // Find all link elements with rel="stylesheet"
        var stylesheetLinks = doc.DocumentNode.SelectNodes("//link[@rel='stylesheet']");
        if (stylesheetLinks != null)
        {
            foreach (var linkNode in stylesheetLinks)
            {
                var href = linkNode.GetAttributeValue("href", null);
                if (!string.IsNullOrEmpty(href))
                {
                    // Resolve the file path (assume relative to Templates directory)
                    var cssPath = Path.Combine("Templates", href);
                    
                    if (File.Exists(cssPath))
                    {
                        var css = File.ReadAllText(cssPath);
                        
                        // Convert relative font/asset paths to base64 data URLs
                        css = ConvertAssetsToDataUrls(css, Path.GetDirectoryName(cssPath));
                        
                        cssBuilder.AppendLine(css);
                        cssBuilder.AppendLine();
                    }
                }
                
                // Remove the link tag
                linkNode.Remove();
            }
        }

        // Create a single style tag with all CSS
        if (cssBuilder.Length > 0)
        {
            var styleNode = doc.CreateElement("style");
            styleNode.InnerHtml = cssBuilder.ToString();
            headNode.PrependChild(styleNode);
        }

        var titleNode = doc.GetElementbyId("schedule-header");
        titleNode.InnerHtml = title;

        var container = doc.GetElementbyId("tables");
        //var templateNode = doc.GetElementbyId("table-template");

        foreach (var table in tables)
        {


            var currentTable = HtmlNode.CreateNode("" +
                "<table class=\"schedule-table\">" +
                "  <thead>" +
                "    <tr id=\"date-row\">" +
                "       <th class=\"table-header\" colspan=\"" + (table.TimeZones.Count() + 1) + "\">" + table.Header + "</th>" +
                "    </tr>" +
                "    <tr id=\"header-row\">" +
                "    </tr>" +
                "  </thead>" +
                "  <tbody id=\"schedule-body\">" +
                "  </tbody>" +
                "</table>");

            var headerRow = currentTable.SelectSingleNode("//thead/tr[@id='header-row']");
            headerRow.ChildNodes.Clear();

            if (table.Total == 0 && !table.Rows.SelectMany(row => row.Statuses)
                .Any(status => status.FirstHalfChange != ZoneChangeType.NoChange || status.SecondHalfChange != ZoneChangeType.NoChange))
            {
                var noOutagePlannedNode = HtmlNode.CreateNode($"<th class=\"table-header\">Станом на {table.Updated.ToString("dd.MM.yyyy HH:mm")} відключень не планується</th>");
                headerRow.PrependChild(noOutagePlannedNode);
                container.AppendChild(currentTable);
                continue;
            }


            headerRow.AppendChild(HtmlNode.CreateNode($"<th class=\"first-column-date\">Часові проміжки</th>"));
            foreach (var timezone in table.TimeZones)
            {
                headerRow.AppendChild(HtmlNode.CreateNode($"<th class=\"timezone\">{timezone}</th>"));
            }

            var tableBody = currentTable.SelectSingleNode("//tbody[@id='schedule-body']");
            tableBody.ChildNodes.Clear();
            foreach (var row in table.Rows)
            {
                var dayRowNode = HtmlNode.CreateNode("<tr></tr>");
                dayRowNode.AppendChild(HtmlNode.CreateNode($"<td class=\"first-column\">{row.Header}</td>"));

                foreach (var item in row.Statuses)
                {
                    var classes = new List<string> { item.Status.ToString() };
                    if (item.FirstHalfChange != ZoneChangeType.NoChange)
                        classes.Add(item.FirstHalfChange == ZoneChangeType.LightRestored ? "first-restored" : "first-removed");
                    if (item.SecondHalfChange != ZoneChangeType.NoChange)
                        classes.Add(item.SecondHalfChange == ZoneChangeType.LightRestored ? "second-restored" : "second-removed");

                    var classStr = string.Join(" ", classes);
                    dayRowNode.AppendChild(HtmlNode.CreateNode($"<td class=\"{classStr}\"></td>"));
                }

                tableBody.AppendChild(dayRowNode);
            }

            container.AppendChild(currentTable);
        }

        //templateNode.Remove();

        var hasChanges = tables.SelectMany(table => table.Rows).SelectMany(row => row.Statuses)
            .Any(status => status.FirstHalfChange != ZoneChangeType.NoChange || status.SecondHalfChange != ZoneChangeType.NoChange);
        if (!hasChanges)
            doc.GetElementbyId("legend-changes").Remove();

        if (tables.All(x=>x.Total == 0) && !hasChanges)
        {
            doc.GetElementbyId("legend-planned").Remove();
            doc.GetElementbyId("legend-real").Remove();
        }
        else if (tables.All(x => !x.IsPlanned))
        {
            doc.GetElementbyId("legend-planned").Remove();
        }
        else if (tables.All(x => x.IsPlanned))
        {
            doc.GetElementbyId("legend-real").Remove();
        } 

        var updatedInfo = doc.GetElementbyId("updated-info");
        updatedInfo.InnerHtml = $"Оновлено: {tables.Max(x => x.Updated).ToString("dd.MM.yyyy HH:mm")}";

        var attention = doc.GetElementbyId("attention");
        if (string.IsNullOrEmpty(attentionNote))
        {
            attention.Attributes.Append("hidden");
        }
        else
        {
            attention.InnerHtml = attentionNote;
            if (AttentionWarningLookupList.Any(x => attentionNote.ToLower().Contains(x)))
            {
                attention.Attributes.Append("class", "warning");
            }
            else
            {
                attention.Attributes.Append("class", "attention");
            }
        }

        //var fileName = $"{groupName}_{updated.ToString("ddMMyyyyHHmmss")}_{name_suffix}.html";
        return doc.DocumentNode.OuterHtml;
    }
    private IEnumerable<string> AttentionWarningLookupList =
        new List<string> { "екстрені", "аварійні", "аварія", "аварію" };
    private async Task<List<ImageGenerationModel>> GetHtmlImage(List<ImageGenerationModel> requests)
    {
        int retry = 0;
        var maxretry = 3;

        if (requests.Count == 0)
        {
            return new List<ImageGenerationModel>();
        }

        do
        {
            try
            {
                await using var browser = await Puppeteer.ConnectAsync(new ConnectOptions
                {
                    BrowserWSEndpoint = ChromeBrowserClient.ResolveEndpoint(),
                });

                await using var page = await browser.NewPageAsync();
                var rowNumber = requests.Max(x => x.RowNumber);

                var viewPortOptions = new ViewPortOptions
                {
                    Width = BASE_WIDTH,
                    Height = (HEADER_HEIGHT + (rowNumber * ROW_HEIGHT)) * SCALE_FACTOR,
                    DeviceScaleFactor = 1.5
                };

                await page.SetViewportAsync(viewPortOptions);

                foreach (var renderRequest in requests)
                {
                    await page.SetContentAsync(renderRequest.HtmlContent);

                    var selector = await page.WaitForSelectorAsync("#body");
                    renderRequest.ImageData = await selector.ScreenshotDataAsync(new ElementScreenshotOptions
                    {
                        Type = ScreenshotType.Png,
                        CaptureBeyondViewport = true,
                    });

                    _logger.LogDebug($"Generated image for group {renderRequest.Group}");
                }

                return requests;
            }
            catch (Exception ex)
            {
                retry += 1;
                _logger.LogWarning(ex, "Failed to make an image (attempt {Attempt}/{MaxAttempts})", retry, maxretry);
                if (retry == maxretry)
                {
                    throw new Exception("Cannot make a screenshot of page", ex);
                }

                await Task.Delay(1000);
            }
        } while (retry < maxretry);

        throw new Exception("Cannot make a screenshot of page");
    }

    public async Task<IEnumerable<ImageGenerationModel>> GenerateAllImages(Schedule schedule)
    {
        var allGroupsRealScheduleImages = await GenerateAllGroupsRealSchedule(schedule);
        var singleGroupRealScheduleImages = await GenerateRealScheduleSingleGroupImages(schedule);
        var singleGroupPlannedScheduleImages = await GeneratePlannedScheduleSingleGroupImages(schedule);

        return allGroupsRealScheduleImages
            .Concat(singleGroupRealScheduleImages)
            .Concat(singleGroupPlannedScheduleImages);
    }

    private string ConvertAssetsToDataUrls(string css, string baseDir)
    {
        // Pattern to match url() references
        var urlPattern = @"url\(['""]?(?!data:)(?!https?://)([^'"")]+)['""]?\)";
        
        return System.Text.RegularExpressions.Regex.Replace(css, urlPattern, match =>
        {
            var assetPath = match.Groups[1].Value;
            var fullPath = Path.Combine(baseDir, assetPath);
            
            if (File.Exists(fullPath))
            {
                try
                {
                    var fileBytes = File.ReadAllBytes(fullPath);
                    var base64 = Convert.ToBase64String(fileBytes);
                    var mimeType = GetMimeType(fullPath);
                    return $"url(\"data:{mimeType};base64,{base64}\")";
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to convert asset to data URL: {AssetPath}", fullPath);
                    return match.Value;
                }
            }
            
            return match.Value;
        });
    }

    private string GetMimeType(string filePath)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        
        return extension switch
        {
            ".ttf" => "font/ttf",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".otf" => "font/otf",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };
    }
}