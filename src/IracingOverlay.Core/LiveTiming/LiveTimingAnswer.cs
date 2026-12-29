using System.Text.Json;

namespace IracingOverlay.Core.LiveTiming;

/// <summary>What the website says back to a packet it accepted, as far as the overlay uses it (see docs/live-timing.md).</summary>
/// <param name="Race">The race on the website this belongs to; null = none now, so nothing of it is shown there.</param>
/// <param name="Driver">Only there while a teammate who sends as well is driving.</param>
public sealed record LiveTimingAnswer(JsonElement Race, TeammateFuel? Driver)
{
    public bool NoRace => Race.ValueKind == JsonValueKind.Null; // not when the answer says nothing about it

    /// <summary>Throws when it's something else.</summary>
    public static LiveTimingAnswer? Parse(byte[] json)
    {
        var answer = JsonSerializer.Deserialize<LiveTimingAnswer>(json, JsonSerializerOptions.Web);
        return answer?.Driver is null or { Fuel: not null, Age: >= 0 and < 86400 } ? answer : answer! with { Driver = null };
    }
}

/// <summary>The fuel in your team's car, from the overlay of the teammate driving it: iRacing tells it only to them.</summary>
/// <param name="UserId">iRacing customer id of that teammate.</param>
/// <param name="Age">Seconds since the website heard this.</param>
public sealed record TeammateFuel(int UserId, string? Name, double Age, TimingFuel Fuel);
