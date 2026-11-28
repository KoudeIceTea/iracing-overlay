namespace IracingOverlay.Core.Race;

/// <summary>
/// iRacing regularly leaves cars out of its car data for a moment (measured: a quarter of a second up to ~20 s,
/// dozens of times a minute in a 50-car race): lap, track position and timing read -1 / 0 while the car keeps
/// driving. This remembers each car's last real values so standings, gaps and the relative carry on through
/// such a gap (the car moved on at its own pace) instead of flickering to "+1L", odd times or a jump in order.
/// </summary>
public sealed class TrackMemory
{
    /// <summary>Seconds a car is carried on; a longer gap is treated as real (disconnected, towed, garage).</summary>
    internal const double MaxBridge = 10;

    internal readonly record struct Seen(double Time, int Lap, int LapCompleted, float Pct, float EstTime, float F2Time,
        int Surface, bool OnPitRoad, float Pace);

    private readonly Dictionary<int, Seen> _cars = [];
    private (int Id, int Number) _session = (-1, -1);
    private double _time = double.NaN;

    internal void BeginFrame(int sessionId, int sessionNumber, double time)
    {
        // A new session, or the clock going back (replay rewound): old positions no longer apply.
        if (_session != (sessionId, sessionNumber) || time < _time) _cars.Clear();
        _session = (sessionId, sessionNumber);
        _time = time;
    }

    internal void Remember(int carIdx, Seen seen) => _cars[carIdx] = seen;

    internal bool TryRecall(int carIdx, double time, out Seen seen) =>
        _cars.TryGetValue(carIdx, out seen) && time >= seen.Time && time - seen.Time <= MaxBridge;
}
