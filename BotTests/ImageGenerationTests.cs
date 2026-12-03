using DtekParsers;
using ImageMagick;
using Microsoft.Extensions.Logging;
using Moq;
using PuppeteerSharp;
using TelegramMultiBot.Database.DTO;
using TelegramMultiBot.Database.Interfaces;

namespace BotTests;

[TestClass]
public class  ImageGenerationTests
{
    [TestMethod]
    public async Task AllGroupsImageShowsBothScheduleChanges()
    {
        var date = new DateTime(2026, 12, 2);
        Schedule CreateSchedule(params ScheduleStatus[] statuses) => new()
        {
            Location = "Test",
            Groups = [new ScheduleGroup { Id = "1", GroupName = "Group 1" }],
            TimeZones = statuses.Select((_, index) => new ScheduleTimeZone
            {
                Id = index + 1,
                Short = $"{index:00}-{index + 1:00}",
                Start = $"{index:00}:00",
                End = $"{index + 1:00}:00"
            }).ToList(),
            RealSchedule =
            [
                new RealSchedule
                {
                    Date = date, DateTimeStamp = 123, Updated = date,
                    Statuses = new()
                    {
                        ["1"] = statuses.Select((status, index) => new LightStatus { Id = index + 1, Status = status }).ToArray()
                    }
                }
            ]
        };
        var previous = CreateSchedule(
            ScheduleStatus.no, ScheduleStatus.yes,
            ScheduleStatus.no, ScheduleStatus.no, ScheduleStatus.yes, ScheduleStatus.yes,
            ScheduleStatus.yes, ScheduleStatus.no, ScheduleStatus.first, ScheduleStatus.second);
        var current = CreateSchedule(
            ScheduleStatus.yes, ScheduleStatus.no,
            ScheduleStatus.first, ScheduleStatus.second, ScheduleStatus.first, ScheduleStatus.second,
            ScheduleStatus.yes, ScheduleStatus.no, ScheduleStatus.first, ScheduleStatus.second);
        ScheduleComparisonService.ApplySnapshot(current, "1", ScheduleComparisonService.CreateSnapshot(previous, "1"), allGroups: true);

        var result = (await new ScheduleImageGenerator(Mock.Of<ILogger<ScheduleImageGenerator>>())
            .GenerateAllGroupsRealSchedule(current)).Single();
        Assert.IsNotNull(result.ImageData);
        var imageDirectory = Path.Combine(AppContext.BaseDirectory, "images");
        Directory.CreateDirectory(imageDirectory);
        var imagePath = Path.Combine(imageDirectory, "schedule-changes.png");
        await File.WriteAllBytesAsync(imagePath, result.ImageData);
        Console.WriteLine($"Schedule image saved to: {imagePath}");

        using var image = new MagickImage(result.ImageData);
        using var pixels = image.GetPixels();
        await using var browser = await Puppeteer.ConnectAsync(new ConnectOptions
        {
            BrowserWSEndpoint = ChromeBrowserClient.ResolveEndpoint()
        });
        await using var page = await browser.NewPageAsync();
        await page.SetViewportAsync(new ViewPortOptions { Width = 1000, Height = 420, DeviceScaleFactor = 1.5 });
        await page.SetContentAsync(result.HtmlContent);
        var body = await (await page.QuerySelectorAsync("#body"))!.BoundingBoxAsync();

        async Task<bool> CellContainsColor(string selector, string expected, bool? firstHalf = null)
        {
            var cell = await page.QuerySelectorAsync(selector);
            Assert.IsNotNull(cell);
            var bounds = await cell.BoundingBoxAsync();
            Assert.IsNotNull(bounds);
            Assert.IsNotNull(body);
            var color = new MagickColor(expected);
            var left = (int)((bounds.X - body.X) * 1.5m);
            var top = (int)((bounds.Y - body.Y) * 1.5m);
            var right = (int)((bounds.X + bounds.Width - body.X) * 1.5m);
            var bottom = (int)((bounds.Y + bounds.Height - body.Y) * 1.5m);
            var middle = (left + right) / 2;
            if (firstHalf == true)
                right = middle;
            else if (firstHalf == false)
                left = middle;
            for (var y = top + 2; y < bottom - 2; y += 3)
            {
                for (var x = left + 2; x < right - 2; x += 3)
                {
                    if (color.Equals(pixels.GetPixel(x, y).ToColor()))
                        return true;
                }
            }
            return false;
        }

        Assert.IsTrue(await CellContainsColor(".schedule-table td.first-restored", "#90ee90"));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.first-removed", "#ffb6c6"));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.first.second-restored", "#90ee90", false));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.second.first-restored", "#90ee90", true));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.first.first-removed", "#ffb6c6", true));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.second.second-removed", "#ffb6c6", false));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.first.second-restored", "#e2e8f0", true));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.second.first-restored", "#e2e8f0", false));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.first.first-removed", "#ffffff", false));
        Assert.IsTrue(await CellContainsColor(".schedule-table td.second.second-removed", "#ffffff", true));
        Assert.IsNotNull(await page.QuerySelectorAsync(".schedule-table td.yes:not(.first-restored):not(.second-restored):not(.first-removed):not(.second-removed)"));
        Assert.IsNotNull(await page.QuerySelectorAsync(".schedule-table td.no:not(.first-restored):not(.second-restored):not(.first-removed):not(.second-removed)"));
        Assert.IsNotNull(await page.QuerySelectorAsync(".schedule-table td.first:not(.first-restored):not(.second-restored):not(.first-removed):not(.second-removed)"));
        Assert.IsNotNull(await page.QuerySelectorAsync(".schedule-table td.second:not(.first-restored):not(.second-restored):not(.first-removed):not(.second-removed)"));
    }

    [TestMethod]
    public async Task Image_GeneratesMultipleImagesUsingRemoteChrome()
    {
        var date = new DateTime(2026, 1, 1);
        var schedule = new Schedule
        {
            Location = "Test",
            AttentionNote = "ATTENTION_NOTE_SENT_IN_TELEGRAM_MESSAGE",
            Groups =
            [
                new ScheduleGroup { Id = "1", GroupName = "Group 1" },
                new ScheduleGroup { Id = "2", GroupName = "Group 2" }
            ],
            TimeZones = [new ScheduleTimeZone { Id = 1, Short = "00:00", Start = "00:00", End = "01:00" }],
            RealSchedule =
            [
                new RealSchedule
                {
                    Date = date,
                    DateTimeStamp = 123,
                    Updated = date,
                    Statuses = new()
                    {
                        ["1"] = [new LightStatus { Id = 1, Status = ScheduleStatus.no }],
                        ["2"] = [new LightStatus { Id = 1, Status = ScheduleStatus.no }]
                    }
                },
                new RealSchedule
                {
                    Date = date.AddDays(1),
                    DateTimeStamp = 456,
                    Updated = date,
                    Statuses = new()
                    {
                        ["1"] = [new LightStatus { Id = 1, Status = ScheduleStatus.no }]
                    }
                }
            ]
        };
        var generator = new ScheduleImageGenerator(Mock.Of<ILogger<ScheduleImageGenerator>>());

        var images = (await generator.GenerateRealScheduleSingleGroupImages(schedule)).ToList();

        Assert.AreEqual(2, images.Count);
        Assert.IsTrue(images.All(image => image.HtmlContent.Contains(schedule.AttentionNote)));
        Assert.IsTrue(images.All(image => image.Date == 123 && image.ImageData != null
            && image.ImageData.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })));
        Assert.AreEqual(456L, images.Single(image => image.Group == "1").LastScheduleDay);
        Assert.AreEqual(123L, images.Single(image => image.Group == "2").LastScheduleDay);

        var allGroups = (await generator.GenerateAllGroupsRealSchedule(schedule)).ToList();
        Assert.HasCount(2, allGroups);
        Assert.IsTrue(allGroups.All(image => image.LastScheduleDay == 456));
    }

    [TestMethod]
    [DataRow("https://www.dtek-kem.com.ua/ua/shutdowns", "kem.real")]
    [DataRow("https://www.dtek-krem.com.ua/ua/shutdowns", "krem.real")]
    public async Task Image_RealScheduleSingleGroupImageReady(string url, string folder)
    {
        var parser = GetParser();
        var logger = new Mock<ILogger<ScheduleImageGenerator>>();

        var schedule = await parser.Parse(url);

        var image = await new ScheduleImageGenerator(logger.Object).GenerateRealScheduleSingleGroupImages(schedule);

        SaveImages(folder, image.Select(x=>x.ImageData));

        Assert.AreEqual(schedule.Groups.Count(), image.Count());
    }

    private static void SaveImages(string folder, IEnumerable<byte[]> image)
    {
        folder = Path.Combine("images", folder);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }

        Directory.CreateDirectory(folder);

        for (int i = 0; i < image.Count(); i++)
        {
            File.WriteAllBytes(Path.Combine(folder, $"{i}.png"), image.ElementAt(i));
        }
    }

    [TestMethod]
    [DataRow("https://www.dtek-kem.com.ua/ua/shutdowns", "kem.all")]
    [DataRow("https://www.dtek-krem.com.ua/ua/shutdowns", "krem.all")]
    public async Task Image_GenerateAllGroupsRealScheduleImageReady(string url, string folder)
    {
        var parser = GetParser();

        var logger = new Mock<ILogger<ScheduleImageGenerator>>();

        var schedule = await parser.Parse(url);

        var image = await new ScheduleImageGenerator(logger.Object).GenerateAllGroupsRealSchedule(schedule);

        SaveImages(folder, image.Select(x => x.ImageData));

        Assert.AreEqual(2, image.Count());
    }

    [TestMethod]
    [DataRow("https://www.dtek-kem.com.ua/ua/shutdowns", "kem.planned")]
    [DataRow("https://www.dtek-krem.com.ua/ua/shutdowns", "krem.planned")]
    public async Task Image_GeneratePlannedScheduleSingleGroupImageReady(string url, string folder)
    {
        ScheduleParser parser = GetParser();

        var logger = new Mock<ILogger<ScheduleImageGenerator>>();
        var schedule = await parser.Parse(url);

        var image = await new ScheduleImageGenerator(logger.Object).GeneratePlannedScheduleSingleGroupImages(schedule);

        SaveImages(folder, image.Select(x => x.ImageData));

        Assert.AreEqual(schedule.Groups.Count(), image.Count());
        Assert.IsTrue(image.All(x => x.IsPlanned));
        Assert.IsTrue(image.All(x => x.Date > 0));
    }

    private static ScheduleParser GetParser()
    {
        var config = new Mock<ISqlConfiguationService>();
        config.Setup(c => c.SvitlobotSettings).Returns(new SvitlobotSettings());
        var parser = new ScheduleParser(config.Object);
        return parser;
    }

    private string[] urls = [
        "https://www.dtek-kem.com.ua/ua/shutdowns",
        "https://www.dtek-krem.com.ua/ua/shutdowns",
        "https://www.dtek-oem.com.ua/ua/shutdowns",
        ];
}

