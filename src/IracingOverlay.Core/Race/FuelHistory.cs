using IracingOverlay.Core.LiveTiming;
using IracingOverlay.Core.Sdk;

namespace IracingOverlay.Core.Race;

/// <param name="Level">Fuel on board (litres): live while you're in the car, otherwise the setup fuel (see <paramref name="InGarage"/>).</param>
/// <param name="Count">Laps measured in this session.</param>
/// <param name="HistoricalCount">Laps from iRacing's fueldata.ini still in the 10-lap window (10 at the start, one fewer per measured lap).</param>
/// <param name="InGarage">True when you're not in the car: <paramref name="Level"/> is the setup fuel from the garage.</param>
/// <param name="LineLevel">Fuel on board as you last crossed the line (follows the fuel while refuelling), so laps
/// to empty and pits to end change together with the consumption figures, once a lap.</param>
/// <param name="LapsToGo">Races only: laps your class still had to drive as you last crossed the line, for "pits to end".</param>
/// <param name="Driver">Everything here is what this teammate sees while driving your car, shared through the website.</param>
/// <param name="Age">Seconds since they were last heard, once that's longer ago than usual.</param>
public sealed record FuelSnapshot(double? Level = null, double? Capacity = null, double? Last = null,
    double? Last5 = null, double? Last10 = null, double? Personal = null,
    double? Minimum = null, double? Maximum = null, int Count = 0, int HistoricalCount = 0, bool InGarage = false,
    double? LineLevel = null, double? LapsToGo = null, string? Driver = null, int? Age = null)
{
    /// <summary>A teammate is heard every second or two.</summary>
    private const int UsualAge = 10;

    internal static FuelSnapshot From(TeammateFuel teammate)
    {
        var f = teammate.Fuel;
        return new(f.Level, f.Capacity, f.LastLap?.PerLap, f.Average5?.PerLap, f.Average10?.PerLap, f.Session?.PerLap,
            f.Lowest?.PerLap, f.Highest?.PerLap, f.Laps, LineLevel: f.AtLine, LapsToGo: f.LapsToGo,
            Driver: string.IsNullOrWhiteSpace(teammate.Name) ? "Teammate" : teammate.Name.Trim(), Age: teammate.Age >= UsualAge ? (int)teammate.Age : null);
    }

    // Both from the fuel on board at the line, so they change with the consumption, once a lap.

    /// <summary>Laps to empty at a consumption (litres per lap).</summary>
    public double? LapsLeft(double? burn) => burn > 0 && LineLevel is double level ? level / burn : null;

    /// <summary>
    /// Races only: tanks of fuel still needed beyond what's on board at a consumption (0.00 = you can make it to
    /// the end; 1.35 = two stops, the second one a short one).
    /// </summary>
    public double? PitsToEnd(double? burn) =>
        burn > 0 && LapsToGo is double toGo && LineLevel is double level && Capacity is > 0 and double tank
            ? Math.Max(0, (toGo * burn.Value - level) / tank) : null;
}

/// <summary>
/// Measures line-to-line consumption in litres from live data of your own car while you drive it. iRacing doesn't
/// send a teammate's fuel data to your PC: during their stints this passes on what their overlay shares, if it does,
/// and your own figures stay as they were. The 10-lap window starts filled with
/// iRacing's own history for this car and track (fueldata.ini); each lap you drive replaces the oldest of those.
/// Kept per session and car, so getting out of the car or watching a replay never clears it.
/// </summary>
public sealed class FuelHistory
{
    private const int Window = 10;
    private readonly Queue<double> _recent = new(Window);
    private (int SubSession, int SessionId, int SessionNumber, int Car) _context = (-1, -1, -1, -1);
    private double _time, _lastLevel, _lastPct;
    private int _lastLap;
    private bool _sampling;
    private double? _lineFuel;
    private double? _levelAtLine, _toGoAtLine;
    private int _count, _historicalCount;
    private double _total;
    private double? _min, _max, _last, _last5, _last10;

    /// <param name="lapsToGo">Races: laps your class still has to drive right now.</param>
    /// <param name="teammate">The latest fuel in your car from the overlay of whoever drove it.</param>
    public FuelSnapshot Update(TelemetryFrame frame, SessionData session, int player, int sessionId, int number, double time,
        double? lapsToGo = null, TeammateFuel? teammate = null)
    {
        double? capacity = session.FuelCapacity > 0 && double.IsFinite(session.FuelCapacity) ? session.FuelCapacity : null;

        var context = (session.SubSessionId, sessionId, number, player);
        if (context != _context)
        {
            _context = context;
            _recent.Clear();
            foreach (double burn in FuelData.Load(session)) _recent.Enqueue(burn);
            _historicalCount = _recent.Count;
            _count = 0;
            _total = 0;
            _last = null;
            RecalculateRollingValues();
            _sampling = false;
            _levelAtLine = _toGoAtLine = null;
        }
        double elapsed = time - _time;
        _time = time;
        bool inCar = frame.GetBool("IsOnTrack");
        double raw = frame.GetDouble("FuelLevel", fallback: double.NaN);
        bool entry = session.Drivers.TryGetValue(player, out var driver) && !driver.IsPaceCar && !driver.IsSpectator;
        double? level = entry && inCar && double.IsFinite(raw) && raw >= 0 ? raw : null;
        double fraction = frame.GetDouble("FuelLevelPct");
        capacity ??= level > 0 && fraction is > 0 and <= 1 ? level / fraction : null;
        int lap = frame.GetInt("Lap", fallback: -1);
        double pct = frame.GetDouble("LapDistPct", fallback: -1);
        bool pit = frame.GetBool("OnPitRoad");
        if (level.HasValue && lap >= 0 && pct is >= 0 and <= 1 && !pit)
        {
            bool crossing = lap == _lastLap + 1 && _lastPct > 0.8 && pct < 0.2;
            bool continuous = _sampling && elapsed is >= 0 and < 3 && raw <= _lastLevel + 0.001 &&
                (crossing || (lap == _lastLap && pct >= _lastPct - 0.001 && pct - _lastPct < 0.2));
            if (!continuous) _lineFuel = null;
            else if (crossing)
            {
                double distance = 1 - _lastPct + pct;
                double line = distance > 0 ? _lastLevel + (raw - _lastLevel) * (1 - _lastPct) / distance : raw;
                if (_lineFuel is double start && start > line) Record(start - line);
                _lineFuel = line;
                _levelAtLine = line;
                _toGoAtLine = lapsToGo;
            }
            _sampling = true;
            _lastLevel = raw;
            _lastPct = pct;
            _lastLap = lap;
        }
        else _sampling = false;

        // Not in the car: show the fuel of the teammate who is, or else the setup fuel, which is what you'll have when you
        // get in. That's kept when you do: the figures stay as they were until you cross the line.
        if (!inCar && teammate != null && teammate.UserId != session.DriverUserId)
        {
            _levelAtLine = teammate.Fuel.Level;
            _toGoAtLine = lapsToGo;
            return FuelSnapshot.From(teammate);
        }
        if (!inCar || level is not double now)
        {
            double? setup = entry ? session.SetupFuel : null;
            _levelAtLine = setup;
            _toGoAtLine = lapsToGo;
            return Snapshot(setup, capacity, entry && setup.HasValue, setup, lapsToGo);
        }
        // While refuelling: what's on board now (also when there's nothing yet, e.g. connected mid-stint).
        if (_levelAtLine is not double atLine || now > atLine + 0.05)
        {
            _levelAtLine = now;
            _toGoAtLine = lapsToGo;
        }
        _toGoAtLine ??= lapsToGo;
        return Snapshot(now, capacity, false, _levelAtLine, _toGoAtLine);
    }

    private FuelSnapshot Snapshot(double? level, double? capacity, bool inGarage, double? lineLevel, double? lapsToGo) =>
        new(level, capacity, _last ?? (_recent.Count > 0 ? _recent.Last() : null), _last5, _last10,
            _count > 0 ? _total / _count : null, _min, _max, _count, _historicalCount, inGarage, lineLevel, lapsToGo);

    private void Record(double burn)
    {
        if (_recent.Count == Window)
        {
            _recent.Dequeue();
            if (_historicalCount > 0) _historicalCount--;
        }
        _recent.Enqueue(burn);
        _last = burn;
        _total += burn;
        _count++;
        RecalculateRollingValues();
    }

    private void RecalculateRollingValues()
    {
        _min = _recent.Count > 0 ? _recent.Min() : null;
        _max = _recent.Count > 0 ? _recent.Max() : null;
        _last5 = _recent.Count > 0 ? _recent.TakeLast(5).Average() : null;
        _last10 = _recent.Count > 0 ? _recent.Average() : null;
    }
}
