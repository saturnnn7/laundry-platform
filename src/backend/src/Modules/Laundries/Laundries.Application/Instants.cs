namespace Laundry.Laundries.Application;

internal static class Instants
{
    // The database keeps microseconds. An answer must show the same instant that a later read
    // shows, so a value is cut to whole microseconds before it is stored.
    public static DateTimeOffset WholeMicroseconds(DateTimeOffset time) =>
        new(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero);
}
