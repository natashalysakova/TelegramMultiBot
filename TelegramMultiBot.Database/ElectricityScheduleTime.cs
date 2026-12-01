namespace TelegramMultiBot.Database;

public static class ElectricityScheduleTime
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateTimeOffset ToKyiv(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Kyiv);

    public static long StartOfDayUnixTime(DateTimeOffset now)
    {
        var today = ToKyiv(now).Date;
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today, Kyiv)).ToUnixTimeSeconds();
    }
}
