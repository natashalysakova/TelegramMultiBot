using DtekParsers;
using Microsoft.Extensions.Logging;
using Moq;
using TelegramMultiBot.Database.DTO;
using TelegramMultiBot.Database.Interfaces;

namespace BotTests;

[TestClass]
public class  ImageGenerationTests
{
    [TestMethod]
    public async Task Image_GeneratesMultipleImagesUsingRemoteChrome()
    {
        var date = new DateTime(2026, 1, 1);
        var schedule = new Schedule
        {
            Location = "Test",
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

