namespace LocalDocs.Host.Services;

internal static class TimeUtil
{
    public static long ToMilliseconds(DateTime utcTime)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    }
}
