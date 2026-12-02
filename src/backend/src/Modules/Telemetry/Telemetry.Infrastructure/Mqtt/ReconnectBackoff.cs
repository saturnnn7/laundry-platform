namespace Laundry.Telemetry.Infrastructure.Mqtt;

// 1 s, 2 s, 4 s ... up to 30 s, each with a random spread of 20 percent, never above 30 s.
internal sealed class ReconnectBackoff(Func<double>? random = null)
{
    public static readonly TimeSpan Initial = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Max = TimeSpan.FromSeconds(30);

    private readonly Func<double> _random = random ?? Random.Shared.NextDouble;
    private int _attempt;

    public TimeSpan Next()
    {
        var seconds = Math.Min(Max.TotalSeconds, Initial.TotalSeconds * Math.Pow(2, Math.Min(_attempt, 10)));
        _attempt++;
        var factor = 0.8 + (0.4 * _random());
        return TimeSpan.FromSeconds(Math.Min(Max.TotalSeconds, seconds * factor));
    }

    // Called after a successful connect and subscribe.
    public void Reset() => _attempt = 0;
}
