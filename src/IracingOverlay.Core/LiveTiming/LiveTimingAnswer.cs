using System.Text.Json;

namespace IracingOverlay.Core.LiveTiming;

/// <summary>What the website says back to a packet it accepted, as far as the overlay uses it (see docs/live-timing.md).</summary>
/// <param name="Race">The race on the website this belongs to; null = none now, so nothing of it is shown there.</param>
/// <param name="Driver">Only there while a teammate who sends as well is driving.</param>
public sealed record LiveTimingAnswer(JsonElement Race, TeammateNews? Driver)
{
    public bool NoRace => Race.ValueKind == JsonValueKind.Null; // not when the answer says nothing about it

    /// <summary>Throws when it's something else.</summary>
    public static LiveTimingAnswer? Parse(byte[] json)
    {
        var answer = JsonSerializer.Deserialize<LiveTimingAnswer>(json, JsonSerializerOptions.Web);
        return answer?.Driver is null or { Fuel: not null, Age: >= 0 and < 86400 } ? answer : answer! with { Driver = null };
    }
}

/// <summary>What iRacing tells only to whoever drives your team's car, from the overlay of that teammate.</summary>
/// <param name="UserId">iRacing customer id of that teammate.</param>
/// <param name="Age">Seconds since the website heard this.</param>
/// <param name="Share">Null from an older overlay or website.</param>
public sealed record TeammateNews(int UserId, string? Name, double Age, TimingFuel Fuel, TimingShare? Share = null)
{
    /// <summary>They're heard every second or two. This long without news isn't normal any more.</summary>
    public const int UsualAge = 10;

    public bool IsOld => Age >= UsualAge;
}
