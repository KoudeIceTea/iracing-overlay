using IracingOverlay.Core.Sdk;

namespace IracingOverlay.Core.Race;

/// <summary>
/// How a lap's time is spread around the track: the share of the lap time that has passed at every point.
/// The relative needs it to turn track positions into seconds.
/// <para>
/// iRacing's own relative reads every car, whatever its class, off one hidden lap: a realistic one, fixed for the
/// track and the car you drive. What iRacing does publish (CarIdxEstTime) comes from an idealised lap that brakes
/// later and corners faster than anyone drives, so gaps from it alone are off in and around corners. This measures
/// clean laps that are really driven to correct for that. Laps by the same car model came closest to iRacing's.
/// </para>
/// <para>
/// The estimate also runs on a different curve for every car model, so comparing two cars' estimates puts a car of
/// another class off by a few tenths even when it's right next to you. The curves depend on the track position
/// alone, so this collects them too: then both cars can be read off the same one.
/// </para>
/// <para>Only the shape of a lap is learned. Cars are always shown where iRacing says they are right now.</para>
/// </summary>
public sealed class ReferenceLaps
{
    private const int Nodes = 1000;
    private const int LapsKept = 5;
    private const double SlowerThanBest = 1.05;    // laps slower than this x the best one aren't representative
    private const double SlowestLap = 1.2;         // x iRacing's lap time for the car: pace laps and the like
    private const double MinLapTime = 15;
    private const double MaxSampleGap = 0.6;       // seconds without a position; longer and the lap isn't used
    private const double MaxStep = 0.1;            // lap fraction between two samples; more is a tow or reset
    private const int OnTrack = 3;                 // irsdk_TrkLoc

    private readonly Dictionary<int, Trace> _cars = [];
    // Kept per track, also after the session: a lap learned in practice is still right in the race.
    private readonly Dictionary<(string Track, string CarPath), Laps> _models = [];
    private readonly Dictionary<(string Track, int ClassId), Laps> _classes = [];
    private readonly Dictionary<(string Track, string CarPath), double[]> _estimates = [];
    private string _track = "";
    private (int SubSession, int SessionId, int SessionNumber) _session = (-1, -1, -1);
    private double _time = double.NaN;
    private bool _replaying;

    /// <summary>Follows every car's lap. Call once per frame.</summary>
    public void Update(TelemetryFrame t, SessionData s, int sessionId, int sessionNumber)
    {
        // Out of the car, iRacing reports positions from the replay, a few seconds behind live (see SectorTimer).
        bool replaying = s.IsReplay || t.GetBool("IsReplayPlaying");
        double time = replaying && t.Has("ReplaySessionTime") ? t.GetDouble("ReplaySessionTime") : t.GetDouble("SessionTime");
        var session = (s.SubSessionId, sessionId, sessionNumber);
        // Another session, clock or point in the replay: laps in progress no longer add up.
        if (session != _session || replaying != _replaying || time < _time) _cars.Clear();
        _session = session;
        _replaying = replaying;
        _time = time;
        _track = s.FuelDataTrackKey; // track and layout

        foreach (var d in s.Drivers.Values)
        {
            if (d.IsPaceCar || d.IsSpectator) continue;
            float pct = t.GetFloat("CarIdxLapDistPct", d.CarIdx, -1);
            if (pct is < 0 or > 1)
            {
                _cars.Remove(d.CarIdx);
                continue;
            }
            if (!_cars.TryGetValue(d.CarIdx, out var car)) _cars[d.CarIdx] = car = new Trace();
            var model = (_track, d.Icons.CarPath);
            if (!_estimates.TryGetValue(model, out var estimates))
            {
                _estimates[model] = estimates = new double[Nodes + 1];
                Array.Fill(estimates, double.NaN);
            }
            bool clean = t.GetInt("CarIdxTrackSurface", d.CarIdx) == OnTrack && !t.GetBool("CarIdxOnPitRoad", d.CarIdx);
            bool known = d.ClassEstLapTime > MinLapTime; // 1.0 in replays
            double estimate = known ? t.GetFloat("CarIdxEstTime", d.CarIdx) / d.ClassEstLapTime : 0;
            if (car.Follow(time, pct, estimate, clean, estimates) is not { } lap || lap.Time < MinLapTime) continue;
            if (known && lap.Time > d.ClassEstLapTime * SlowestLap) continue;
            GetOrAdd(_models, model).Add(lap.Time, lap.Shares);
            GetOrAdd(_classes, (_track, d.ClassId)).Add(lap.Time, lap.Shares);
        }
    }

    /// <summary>
    /// The share of the lap time (0-1) at evenly spaced points around the lap: from laps by this car model, or by
    /// its class until there is one. Null when nobody has driven a clean lap yet.
    /// </summary>
    internal double[]? DrivenBy(DriverEntry driver) =>
        _models.TryGetValue((_track, driver.Icons.CarPath), out var model) ? model.Average
        : _classes.TryGetValue((_track, driver.ClassId), out var laps) ? laps.Average
        : null;

    /// <summary>
    /// The same for iRacing's estimate for this car model. NaN where no such car has been seen yet; one lap by any of
    /// them fills it.
    /// </summary>
    internal double[]? EstimateFor(DriverEntry driver) => _estimates.GetValueOrDefault((_track, driver.Icons.CarPath));

    /// <summary>The share of the lap time that has passed at a track position (NaN = not known there yet).</summary>
    internal static double ShareAt(double[] shape, double pct)
    {
        double at = Math.Clamp(pct, 0, 1) * (shape.Length - 1);
        int node = Math.Min((int)at, shape.Length - 2);
        return shape[node] + (shape[node + 1] - shape[node]) * (at - node);
    }

    private static Laps GetOrAdd<TKey>(Dictionary<TKey, Laps> all, TKey key) where TKey : notnull =>
        all.TryGetValue(key, out var laps) ? laps : all[key] = new Laps();

    /// <summary>The fastest clean laps of a car model or class, averaged so one driver's habits don't show.</summary>
    private sealed class Laps
    {
        private readonly List<(double Time, double[] Shares)> _fastest = [];
        public double[] Average { get; private set; } = [];

        public void Add(double time, double[] shares)
        {
            _fastest.Add((time, shares));
            _fastest.Sort((a, b) => a.Time.CompareTo(b.Time));
            double slowest = _fastest[0].Time * SlowerThanBest;
            _fastest.RemoveAll(lap => lap.Time > slowest);
            if (_fastest.Count > LapsKept) _fastest.RemoveRange(LapsKept, _fastest.Count - LapsKept);

            var average = new double[Nodes + 1];
            for (int i = 0; i <= Nodes; i++) average[i] = _fastest.Average(lap => lap.Shares[i]);
            Average = average;
        }
    }

    /// <summary>One car's lap in progress: when it passed each point of the track.</summary>
    private sealed class Trace
    {
        private readonly double[] _times = new double[Nodes + 1];
        private double _lastTime = double.NaN;
        private double _lastPct, _lastEstimate;
        private bool _timing; // clean and uninterrupted since the line

        /// <summary>Adds a position. Returns the lap when the car just completed a clean one.</summary>
        /// <param name="estimate">iRacing's estimate as a share of the lap, 0 = unknown.</param>
        /// <param name="estimates">Its curve for this car model, filled in along the way.</param>
        public (double Time, double[] Shares)? Follow(double time, double pct, double estimate, bool clean, double[] estimates)
        {
            if (time == _lastTime) return null; // paused
            double before = _lastTime, from = _lastPct, estimateBefore = _lastEstimate;
            (_lastTime, _lastPct, _lastEstimate) = (time, pct, estimate);

            bool crossed = from > 0.9 && pct < 0.1;
            double step = pct - from + (crossed ? 1 : 0);
            if (double.IsNaN(before) || time - before > MaxSampleGap || step is < 0 or > MaxStep)
            {
                _timing = false;
                return null;
            }
            bool estimated = estimateBefore > 0 && estimate > 0;
            if (!crossed)
            {
                _timing &= clean;
                if (step == 0) return null;
                if (estimated) Fill(estimates, from, pct, estimateBefore, estimate);
                if (_timing) Fill(_times, from, pct, before, time);
                return null;
            }

            if (estimated)
            {
                estimates[0] = 0;
                Fill(estimates, from, 1, estimateBefore, 1);
                Fill(estimates, 0, pct, 0, estimate);
            }
            double line = before + (time - before) * (1 - from) / step;
            (double, double[])? lap = null;
            if (_timing && clean)
            {
                Fill(_times, from, 1, before, line);
                double start = _times[0], total = line - start;
                lap = (total, Array.ConvertAll(_times, at => (at - start) / total));
            }
            _times[0] = line;
            _timing = clean;
            Fill(_times, 0, pct, line, time);
            return lap;
        }

        /// <summary>Fills in the points passed between two samples (after the first, up to and including the second).</summary>
        private static void Fill(double[] points, double from, double to, double start, double end)
        {
            for (int i = (int)Math.Floor(from * Nodes) + 1; i <= Nodes && i <= to * Nodes; i++)
                points[i] = start + (end - start) * ((double)i / Nodes - from) / (to - from);
        }
    }
}
