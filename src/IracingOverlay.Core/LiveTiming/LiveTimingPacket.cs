using System.Text.Json;
using System.Text.Json.Serialization;
using IracingOverlay.Core.Race;

namespace IracingOverlay.Core.LiveTiming;

/// <summary>
/// What the live timing website gets every second: everything about this moment, so a missed packet doesn't matter.
/// Times are in seconds. docs/live-timing.md explains every field for whoever builds the website: keep the two the
/// same, and raise <see cref="FormatVersion"/> when a field is renamed, removed or starts to mean something else.
/// </summary>
public sealed record LiveTimingPacket
{
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public int Version => FormatVersion;
    /// <summary>Version of the overlay.</summary>
    public string App { get; init; } = "";
    public string SentAt { get; init; } = "";
    /// <summary>Sent with the button outside a team session.</summary>
    public bool Test { get; init; }
    /// <summary>Null (like the session and weather) only in a test while iRacing isn't running.</summary>
    public TimingSender? Sender { get; init; }
    public TimingSession? Session { get; init; }
    public TimingWeather? Weather { get; init; }
    /// <summary>Fastest class first.</summary>
    public IReadOnlyList<TimingClass> Classes { get; init; } = [];
    /// <summary>Every car, by class and official position.</summary>
    public IReadOnlyList<TimingCar> Cars { get; init; } = [];
    /// <summary>The cars on track, from the furthest ahead of your team's car to the furthest behind it.</summary>
    public IReadOnlyList<TimingRelative> Relative { get; init; } = [];
    // iRacing gives these only to the driver in the car.
    public TimingFuel? Fuel { get; init; }
    public TimingLap? Lap { get; init; }
    public double? BrakeBias { get; init; }
    public TimingShare? Share { get; init; }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Json);
}

/// <param name="UserId">iRacing customer id of whoever sends this.</param>
/// <param name="Name">Null when iRacing doesn't say: in a team session it only names the drivers in the cars.</param>
/// <param name="CarIdx">Your team's car; null for a spectator without a team.</param>
/// <param name="Driving">In the car right now.</param>
/// <param name="Delay">Seconds the positions on track are behind: 0 for the driver. Out of the car iRacing shows the session
/// through its replay; null = scrolled back in it, so there are no positions on track.</param>
public sealed record TimingSender(int UserId, string? Name, int? CarIdx, bool Driving, double? Delay);

public enum SessionKind { Practice, Qualifying, Race }

/// <summary>iRacing's session state. Practice and qualifying are "racing" too while they run.</summary>
public enum SessionPhase { GetInCar = 1, Warmup, ParadeLaps, Racing, Checkered, CoolDown }

/// <param name="SubSessionId">iRacing's number for this server (0 offline).</param>
/// <param name="Number">Practice, qualifying and the race on one server each have their own number.</param>
/// <param name="Time">Seconds since the session began.</param>
/// <param name="TimeRemaining">Null = no time limit.</param>
/// <param name="Laps">Race distance; null = timed.</param>
/// <param name="LapsToGo">Races: laps the leader of your class still has to drive (an estimate in timed races).</param>
public sealed record TimingSession(int SubSessionId, int Number, SessionKind Type, string Name, SessionPhase? State, bool Team,
    string Track, string? TrackConfig, double? TrackLength, double Time, double? TimeRemaining, int? Laps, double? LapsToGo,
    string? TimeOfDay, TimingIncidents Incidents);

/// <param name="Mine">Incident points of whoever sends this.</param>
/// <param name="Limit">Null = no limit.</param>
public sealed record TimingIncidents(int Mine, int Team, int? Limit);

/// <summary>Temperatures in °C.</summary>
public sealed record TimingWeather(double? Air, double? Track, TimingWind? Wind);

/// <param name="Speed">km/h.</param>
/// <param name="From">Compass direction it blows from: 0 = north, 90 = east.</param>
public sealed record TimingWind(double Speed, double From);

/// <param name="Color">"#rrggbb".</param>
/// <param name="Sof">Strength of field; null = no iRatings.</param>
/// <param name="Ours">Your team's class.</param>
public sealed record TimingClass(int Id, string Name, string Color, int Cars, int? Sof, bool Ours);

public enum TrackLocation { Track, OffTrack, PitLane, PitStall }

/// <param name="Driver">Who's in the car now (in the garage: who was last).</param>
/// <param name="Flag">The flag the driver chose, as iRacing names it: "Netherlands".</param>
/// <param name="IRatingChange">Races: estimate if it ended like this.</param>
/// <param name="Location">Null = no position from iRacing: in the garage, gone, or too far away for it to send.</param>
/// <param name="TrackPosition">0-1 around the lap.</param>
/// <param name="Lap">The lap it's on.</param>
/// <param name="Official">As iRacing scores it; in races it changes when a car crosses the line.</param>
/// <param name="Live">From where the cars are on track. Only while racing, from the driver in the car.</param>
/// <param name="StartPosition">Place in class on the grid; null = not known (yet).</param>
/// <param name="RecentLaps">The driver's last ten laps as far as they have a time, oldest first.</param>
public sealed record TimingCar(int CarIdx, string Number, int ClassId, bool Ours, string? Team, string Driver, int DriverId,
    string? Flag, string License, int? IRating, int? IRatingChange, string Car, string CarPath,
    TrackLocation? Location, double? TrackPosition, int? Lap, int LapsCompleted,
    TimingStanding Official, TimingStanding? Live, int? StartPosition,
    double? LastLap, double? BestLap, double? Average10, IReadOnlyList<TimingLapTime> RecentLaps,
    TyreCompound? Tyre, IReadOnlyList<string> Penalties);

/// <summary>A place in class. From one lap on, a gap is in whole laps and the seconds are null.</summary>
/// <param name="Position">Null = no time yet (practice and qualifying).</param>
/// <param name="Gap">Seconds behind the leader of the class; in practice and qualifying between the best laps.</param>
/// <param name="Interval">The same to the car one place ahead.</param>
public sealed record TimingStanding(int? Position, double? Gap, int GapLaps, double? Interval, int IntervalLaps);

public sealed record TimingLapTime(int Lap, double Time);

/// <param name="Gap">Seconds: positive = ahead of your team's car, negative = behind it.</param>
public sealed record TimingRelative(int CarIdx, double Gap, LapRelation Laps);

/// <summary>Litres.</summary>
/// <param name="Level">On board now.</param>
/// <param name="AtLine">On board at the last start/finish crossing; what <see cref="FuelUse"/> counts with.</param>
/// <param name="LapsToGo">Races: laps still to drive as of that crossing.</param>
/// <param name="Session">Average of all laps measured in this driver's session.</param>
/// <param name="Laps">How many that are.</param>
public sealed record TimingFuel(double? Level, double? Capacity, double? AtLine, double? LapsToGo,
    FuelUse? LastLap, FuelUse? Average5, FuelUse? Average10, FuelUse? Session, FuelUse? Lowest, FuelUse? Highest, int Laps);

/// <param name="LapsLeft">Laps to empty at this consumption.</param>
/// <param name="PitsToEnd">Races: tanks still needed to make it to the end.</param>
public sealed record FuelUse(double PerLap, double? LapsLeft, double? PitsToEnd);

/// <summary>The driver's own lap timing.</summary>
/// <param name="Optimal">Best sectors added up.</param>
/// <param name="ClassBest">The fastest lap in the class, by anyone.</param>
/// <param name="ClassOptimal">The best sectors in the class added up.</param>
public sealed record TimingLap(double? Current, double? Last, double? Best, double? Optimal,
    double? ClassBest, double? ClassOptimal, TimingDelta Delta, IReadOnlyList<TimingSector> Sectors);

/// <summary>The lap in progress against the driver's own best lap, best sectors and last lap; negative = faster.</summary>
public sealed record TimingDelta(double? Best, double? Optimal, double? Last);

/// <summary>
/// For the overlays of the rest of the team. The website passes it on as it is, so there can be more in it without a
/// change there.
/// </summary>
/// <param name="Heading">Which way the car points: 0 = north, 90 = east.</param>
public sealed record TimingShare(double? Heading);

/// <param name="Delta">Against the driver's best time in this sector.</param>
/// <param name="PreviousLap">Not driven yet on this lap: this is the lap before.</param>
public sealed record TimingSector(int Number, double? Time, double? Delta, SectorState State, bool PreviousLap);
