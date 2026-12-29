using System.Globalization;
using IracingOverlay.Core.LiveTiming;
using IracingOverlay.Core.Sdk;

namespace IracingOverlay.Core.Race;

/// <summary>
/// The same moment as numbers for the live timing website: every car, whatever the overlays are set to show, and always
/// from your team's car, also while the overlays follow another one.
/// </summary>
public static partial class RaceStateBuilder
{
    /// <summary>Out of the car iRacing runs some 20 s behind. Much further back and someone is watching a replay.</summary>
    private const double LongestDelay = 60;

    private static LiveTimingPacket BuildPacket(TelemetryFrame t, SessionData s, SessionDefinition? session, bool isRace,
        bool raceStarted, List<List<Car>> classes, Car? own, FuelSnapshot fuel, DeltaSnapshot delta, LapHistory? history,
        Func<Car, GapLap> lapOf)
    {
        int state = t.GetInt("SessionState");
        bool driving = t.GetBool("IsOnTrack") && !s.IsReplay;
        double? delay = s.IsReplay || !t.GetBool("IsReplayPlaying") ? 0
            : t.GetInt("ReplaySessionNum") == t.GetInt("SessionNum")
                && t.GetDouble("SessionTime") - t.GetDouble("ReplaySessionTime") is >= 0 and < LongestDelay and var behind ? behind : null;
        bool live = isRace && state == SessionStateRacing && delay == 0 && !s.IsReplay;

        var cars = new List<TimingCar>();
        foreach (var group in classes)
        {
            var official = group.OrderBy(c => c.OfficialPosition).ToList();
            var liveStandings = new Dictionary<Car, TimingStanding>();
            if (live)
            {
                var order = official.ToList();
                ReorderLive(order);
                var lap = lapOf(own != null && group.Contains(own) ? own : order[0]);
                for (int i = 0; i < order.Count; i++)
                    liveStandings[order[i]] = Standing(i + 1, i == 0 ? new(0) : RaceGap(order[i], order[0], lap),
                        i == 0 ? default : RaceInterval(order[i], order[i - 1], lap));
            }
            var iRatingChanges = isRace ? EstimateIRatingChanges(official) : null;
            for (int i = 0; i < official.Count; i++)
            {
                var car = official[i];
                var (gap, interval) = isRace
                    ? i == 0 ? (new Behind(0), default)
                        : !raceStarted ? default
                        : (RaceGap(car, official[0], null), RaceInterval(car, official[i - 1], null))
                    : (BestLapGap(car, official[0]), i == 0 ? default : BestLapGap(car, official[i - 1]));
                cars.Add(ToTimingCar(car, car == own, Standing(car.Ranked ? i + 1 : null, gap, interval), liveStandings.GetValueOrDefault(car),
                    iRatingChanges != null && iRatingChanges.TryGetValue(car.Idx, out int change) ? change : null,
                    onTrack: delay != null, history, s.TyreCompounds));
            }
        }

        double remaining = t.GetDouble("SessionTimeRemain", 0, -1);
        int laps = t.GetInt("SessionLapsTotal", 0, UnlimitedLaps);
        var ownClass = own == null ? null : classes.First(group => group.Contains(own));
        string timeOfDay = FormatTimeOfDay(t.GetDouble("SessionTimeOfDay", 0, -1));
        var wind = ReadWind(t, heading: null); // from north
        float bias = t.GetFloat("dcBrakeBias");
        return new LiveTimingPacket
        {
            Sender = new(s.DriverUserId, s.Drivers.Values.FirstOrDefault(d => d.UserId == s.DriverUserId)?.UserName, own?.Idx, driving,
                Number(delay, 1)),
            Session = new(s.SubSessionId, t.GetInt("SessionNum"),
                isRace ? SessionKind.Race
                    : session?.Type.Contains("qual", StringComparison.OrdinalIgnoreCase) == true ? SessionKind.Qualifying
                    : SessionKind.Practice,
                session?.Name ?? "",
                Enum.IsDefined((SessionPhase)state) ? (SessionPhase)state : null, s.IsTeamRacing,
                s.TrackName, Text(s.TrackConfig), s.TrackLengthMeters > 0 ? Number(s.TrackLengthMeters, 0) : null,
                Number(t.GetDouble("SessionTime")) ?? 0,
                remaining is >= 0 and <= LongestSession ? Number(remaining, 1) : null,
                laps is > 0 and < UnlimitedLaps ? laps : null,
                isRace && ownClass != null ? Number(LapsToGo(t, ownClass.MinBy(c => c.OfficialPosition)!), 2) : null,
                timeOfDay == "--:--" ? null : timeOfDay,
                new(t.GetInt("PlayerCarMyIncidentCount"), t.GetInt("PlayerCarTeamIncidentCount"),
                    int.TryParse(s.IncidentLimit, NumberStyles.None, Inv, out int limit) ? limit : null)),
            Weather = new(Number(t.GetFloat("AirTemp"), 1),
                Number(t.GetFloat(t.Has("TrackTempCrew") ? "TrackTempCrew" : "TrackTemp"), 1),
                Number(wind?.SpeedKph, 1) is double speed && Number(wind?.FromDegrees, 0) is double from ? new(speed, from % 360) : null),
            Classes = classes.Select(group => (Cars: group, First: group[0].Driver)).Select(c => new TimingClass(c.First.ClassId,
                c.First.ClassShortName, $"#{c.First.ClassColor & 0xFFFFFF:x6}", c.Cars.Count,
                StrengthOfField(c.Cars.Select(car => car.Driver.IRating)) is > 0 and var sof ? sof : null, c.Cars == ownClass)).ToList(),
            Cars = cars,
            Relative = own == null || delay == null ? []
                : BuildRelative(classes.SelectMany(group => group), own, raceStarted && own.InWorld,
                        new RaceOptions(RelativeAhead: int.MaxValue, RelativeBehind: int.MaxValue), lapOf(own))
                    .Select(row => new TimingRelative(row.CarIdx, Number(row.GapSeconds) ?? 0, row.Relation)).ToList(),
            Fuel = driving ? ToTimingFuel(fuel) : null,
            Lap = driving ? ToTimingLap(delta) : null,
            BrakeBias = driving && bias > 0 ? Number(bias, 2) : null,
            Share = driving ? new(Number(Heading(t), 1)) : null,
        };
    }

    private static TimingCar ToTimingCar(Car c, bool ours, TimingStanding official, TimingStanding? live, int? iRatingChange,
        bool onTrack, LapHistory? history, IReadOnlyList<string> tyreNames)
    {
        var d = c.Driver;
        bool seen = onTrack && c.InWorld;
        var tyre = seen ? ClassifyTyre(c.TyreIndex, tyreNames) : TyreCompound.Unknown;
        var penalties = new List<string>();
        if (c.Flags.HasFlag(DriverFlags.Black)) penalties.Add("black");
        if (c.Flags.HasFlag(DriverFlags.Disqualified)) penalties.Add("disqualified");
        if (c.Flags.HasFlag(DriverFlags.Furled)) penalties.Add("slowdown");
        if (c.Flags.HasFlag(DriverFlags.Repair)) penalties.Add("repair");
        return new TimingCar(c.Idx, d.CarNumber, d.ClassId, ours, Text(c.TeamName), d.UserName, d.UserId,
            Text(d.Icons.FlairName), ShortLicense(d.License), d.IRating > 0 ? d.IRating : null, iRatingChange, d.CarName, d.Icons.CarPath,
            Location: !seen ? null
                : c.Surface == 1 ? TrackLocation.PitStall
                : c.OnPitRoad ? TrackLocation.PitLane
                : c.Surface == 0 ? TrackLocation.OffTrack
                : TrackLocation.Track,
            TrackPosition: seen ? Number(c.Pct, 5) : null,
            Lap: seen && c.Lap >= 0 ? c.Lap : null,
            LapsCompleted: Math.Max(c.LapCompleted, 0),
            official, live,
            StartPosition: c.StartPosition > 0 ? c.StartPosition : null,
            LapTime(c.LastLap), LapTime(c.BestLap), LapTime(c.AverageLap),
            RecentLaps: (history?.Recent(c.Idx) ?? []).Select(lap => new TimingLapTime(lap.Number, Number(lap.Seconds) ?? 0)).ToList(),
            Tyre: tyre == TyreCompound.Unknown ? null : tyre,
            penalties);
    }

    private static TimingStanding Standing(int? position, Behind gap, Behind interval) =>
        new(position, Number(gap.Seconds), gap.Laps, Number(interval.Seconds), interval.Laps);

    private static Behind BestLapGap(Car car, Car reference) =>
        car.BestLap > 0 && reference.BestLap > 0 ? new(car.BestLap - reference.BestLap) : default;

    private static TimingFuel ToTimingFuel(FuelSnapshot f)
    {
        const int digits = 5; // enough for a teammate's overlay to show exactly the same
        FuelUse? Use(double? burn) => Number(burn, digits) is double perLap
            ? new(perLap, Number(f.LapsLeft(burn), 2), Number(f.PitsToEnd(burn), 2)) : null;
        return new(Number(f.Level, digits), Number(f.Capacity, digits), Number(f.LineLevel, digits), Number(f.LapsToGo, digits),
            Use(f.Last), Use(f.Last5), Use(f.Last10), Use(f.Personal), Use(f.Minimum), Use(f.Maximum), f.Count);
    }

    private static TimingLap ToTimingLap(DeltaSnapshot d) => new(
        Number(d.CurrentLap), Number(d.LastLap), Number(d.BestLap), Number(d.TheoreticalBest),
        Number(d.SessionBestLap), Number(d.SessionOptimal),
        // iRacing's "session" best is the driver's own one of this session (the other one can be from an earlier session).
        new(Number(d.SessionBestLapDelta), Number(d.SessionOptimalLapDelta), Number(d.LastLapDelta)),
        d.Sectors.Select(sector => new TimingSector(sector.Number, Number(sector.Time), Number(sector.Delta), sector.State,
            sector.FromPreviousLap)).ToList());

    private static double? LapTime(float seconds) => seconds > 0 ? Number(seconds) : null;

    /// <summary>Rounded; null when there's no number (JSON has no NaN or infinity).</summary>
    private static double? Number(double? value, int digits = 3) =>
        value is double number && double.IsFinite(number) ? Math.Round(number, digits) : null;

    private static string? Text(string text) => text.Length > 0 ? text : null;
}
