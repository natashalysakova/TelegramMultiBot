using System.Reflection;
using System.Net;
using DtekParsers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Telegram.Bot;
using TelegramMultiBot.BackgroundServies;
using TelegramMultiBot.Database.Interfaces;
using TelegramMultiBot.Database.Models;
using TelegramMultiBot.ImageCompare;
using TelegramMultiBot.Svitlo;

namespace BotTests;

[TestClass]
public class SvitloIntegrationTests
{
    [TestMethod]
    public void BotRegistersSvitloAndOtherCommandsFromTheirAssemblies()
    {
        var botAssembly = Assembly.Load("TelegramMultiBot");
        var program = botAssembly.GetType("Program", throwOnError: true)!;
        var commandType = Assembly.Load("TelegramMultiBot.Core")
            .GetType("TelegramMultiBot.Commands.Interfaces.ICommand", throwOnError: true)!;
        var register = program.GetMethod("RegisterMyKeyedServices", BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(commandType);
        var services = new ServiceCollection();

        register.Invoke(null, [services]);

        foreach (var key in new[] { "svitlo", "address", "group", "last", "grafic", "alerts", "cookie", "svitlobot", "help" })
        {
            Assert.HasCount(1, services.Where(service => service.ServiceType == commandType && Equals(service.ServiceKey, key)), key);
        }

        Assert.AreEqual("TelegramMultiBot.Svitlo", typeof(DtekSiteParser).Assembly.GetName().Name);
    }

    [TestMethod]
    public void ScheduleRenderingAssetsAreAvailableInOutput()
    {
        foreach (var asset in new[] { "template.html", "styles.css", "Roboto-VariableFont_wdth,wght.ttf" })
        {
            Assert.IsTrue(File.Exists(Path.Combine(AppContext.BaseDirectory, "Templates", asset)), asset);
        }
    }

    [TestMethod]
    public async Task ScheduleHtmlLoadsStylesAndFontFromOutput()
    {
        var generator = new ScheduleImageGenerator(NullLogger<ScheduleImageGenerator>.Instance);
        var generate = typeof(ScheduleImageGenerator).GetMethod("GenerateScheduleBody", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var table = new PrintTable { Header = "Today", Updated = DateTime.UtcNow, TimeZones = [], Rows = [] };
        var html = await (Task<string>)generate.Invoke(generator, ["Schedule", new[] { table }, ""])!;

        Assert.Contains("<style>", html);
        Assert.Contains("data:font/", html);
    }

    [TestMethod]
    public async Task CurrentSchedulesRetainSubscriptionKindAndTopic()
    {
        var data = new Mock<IMonitorDataService>();
        data.Setup(x => x.GetCurrentScheduleImagesForRegion("kem"))
            .ReturnsAsync(new[] { "all.png" });
        data.Setup(x => x.GetCurrentScheduleImagesForGroupRegion("GPV1.1", "kem", ElectricityJobType.SingleGroup))
            .ReturnsAsync(new[] { "group.png" });
        data.Setup(x => x.GetGroupByCodeAndLocationRegion("kem", "GPV1.1", false))
            .ReturnsAsync(new ElectricityGroup { LocationRegion = "kem", GroupCode = "GPV1.1", GroupName = "1.1", DataSnapshot = null });
        using var services = new ServiceCollection().AddSingleton(data.Object).BuildServiceProvider();
        var monitor = new MonitorService(NullLogger<MonitorService>.Instance, services);
        var sent = new List<SendInfo>();
        monitor.ReadyToSend += sent.Add;

        await monitor.SendExisiting(123, "kem", 42);
        await monitor.SendExisiting(123, "kem", "GPV1.1", ElectricityJobType.SingleGroup, 42);

        Assert.HasCount(2, sent);
        Assert.AreEqual("all.png", sent[0].Filenames.Single());
        Assert.IsFalse(sent[0].IsSingleGroupSchedule);
        Assert.AreEqual("group.png", sent[1].Filenames.Single());
        Assert.IsTrue(sent[1].IsSingleGroupSchedule);
        Assert.IsTrue(sent.All(info => info.ChatId == 123 && info.MessageThreadId == 42 && info.Region == "kem"));
    }

    [TestMethod]
    public async Task AddressDeliveryRequiresAllImagesAndPreservesTopic()
    {
        var image = Path.GetTempFileName();
        try
        {
            var handler = new RecordingHandler();
            using var http = new HttpClient(handler);
            var client = new TelegramBotClient("123456:example-token", http);
            using var services = new ServiceCollection().BuildServiceProvider();
            var monitor = new MonitorService(NullLogger<MonitorService>.Instance, services);
            var sender = new TelegramScheduleSender(client, NullLogger<TelegramScheduleSender>.Instance, monitor);
            var info = new SendInfo { ChatId = 123, MessageThreadId = 42, Caption = "schedule", Filenames = [image] };

            Assert.IsTrue(await sender.SendAddressSchedule(info));
            Assert.EndsWith("/sendPhoto", handler.Path);
            Assert.Contains("message_thread_id", handler.Body);
            Assert.Contains("42", handler.Body);

            handler.Path = null;
            info.Filenames.Add(image + ".missing");
            Assert.IsFalse(await sender.SendAddressSchedule(info));
            Assert.IsNull(handler.Path);
        }
        finally
        {
            File.Delete(image);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? Path { get; set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"result":{"message_id":1,"date":1,"chat":{"id":123,"type":"private"}}}""")
            };
        }
    }
}
