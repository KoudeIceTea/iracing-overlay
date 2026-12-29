# Live timing: what the website gets, and what it answers

With a URL and a key in **Settings → General → Live timing website**, the overlay sends one packet a second to that URL
during every team session in iRacing: practice, qualifying and the race. In the answer it gets what iRacing tells only to
the teammate who's driving, such as the fuel.

## Request

```http
POST /api/live-timing
Authorization: Bearer <key>
Content-Type: application/json
```

The body is JSON (UTF-8), 25 to 35 KB with 40 to 48 cars. Every packet is complete, so a missed one doesn't matter.

## Answer

| Status | Means | The overlay then |
|---|---|---|
| any 2xx | accepted | sends the next packet a second later |
| 401 (or 403) | key not valid | tries again after an hour |
| anything else, or no answer within 10 seconds | trouble | tries again after 2, 4, 8, … seconds, up to every minute |

- Accept packets when there's no race as well. Nothing has to be shown then, but the team still shares the fuel and wind.
- Redirects aren't followed.
- The overlay starts over (tries at once, then short waits again) when it joins a session, when iRacing moves on to
  qualifying or the race, when the URL or key changes, and with the button in the settings. It stops when it leaves the
  team session.
- `test: true` is a packet from that button outside a team session. Answer it like any other, but don't store it. If
  iRacing isn't running, it has no session and no cars.

The body of a 2xx is JSON. The overlay ignores what it doesn't know, and an answer without a body only means that there's
nothing from a teammate.

```ts
interface Answer {
  race: string | null;            // the race on the website this goes to; null = none now, so nothing is shown
  driver?: {                      // the teammate who's driving; left out when that isn't known
    userId: number;               // both from the `sender` of their packet
    name: string | null;
    age: number;                  // seconds since that packet came in, by the clock of the website
    fuel: Fuel;                   // the `fuel` and `share` of that packet, unchanged
    share?: Share | null;
  };
}
```

To fill in `driver`:

1. A packet with `sender.driving` and `fuel` comes from whoever is in the car. Remember its `sender`, `fuel`, `share` and
   when it came in, for that car (the start number of the one with `ours`), `session.subSessionId` and `session.number`.
2. Answer every other packet with what is remembered for the same three.
3. Leave out packets with `test: true`, and forget it after five minutes without news.

While you aren't in the car yourself, the overlay shows the driver's name and fuel in the fuel calculator: dimmed when
it's older than 10 seconds, and no longer after 5 minutes. The wind arrow is then relative to the nose of the car they're
in, instead of to north. Pass on everything in `share`, also what isn't described here: a newer overlay can have more.

## Several teammates at once

Everyone in the team with a key sends. iRacing gives fuel, lap deltas and live gaps only to the driver in the car, and
shows everyone else the positions on track about 20 seconds late. So for what the website shows:

1. Keep the newest packet of each `sender.userId`.
2. Show the one with `sender.driving`. If that's more than a few seconds old (driver change, driver without a key), show
   the newest one of a teammate instead.
3. `session.subSessionId` and `session.number` say which session a packet is from. Someone in another server has
   another `subSessionId`.

## Packet

Times are in seconds, temperatures in °C, fuel in litres. `null` means not known or not there.

```ts
interface LiveTimingPacket {
  version: 1;                     // goes up when a field is renamed, removed or changes meaning
  app: string;                    // version of the overlay, "0.0.12"
  sentAt: string;                 // "2026-12-29T19:03:21.123Z"
  test: boolean;                  // sent with the button, outside a team session
  sender: Sender | null;          // null only in a test without iRacing, like session and weather
  session: Session | null;
  weather: Weather | null;
  classes: CarClass[];            // fastest class first
  cars: Car[];                    // every car, by class and official position
  relative: RelativeCar[];        // cars on track, from furthest ahead of our car to furthest behind; ours has gap 0
  fuel: Fuel | null;              // only from the driver in the car; goes back to the others, see Answer
  share: Share | null;            // the same, and only meant for the other overlays
  lap: Lap | null;                // only from the driver in the car
  brakeBias: number | null;       // only from the driver in the car, %
}

interface Sender {
  userId: number;                 // iRacing customer id
  name: string | null;            // iRacing only names teammates while they're in the car
  carIdx: number | null;          // our car in `cars`; null = a spectator without a team
  driving: boolean;               // in the car right now
  delay: number | null;           // seconds the positions on track are behind; null = scrolled back in the replay, no positions
}

interface Session {
  subSessionId: number;           // iRacing's number for this server
  number: number;                 // practice, qualifying and the race on one server each have their own
  type: "practice" | "qualifying" | "race";
  name: string;                   // iRacing's name: "PRACTICE", "QUALIFY", "RACE"
  state: "getInCar" | "warmup" | "paradeLaps" | "racing" | "checkered" | "coolDown" | null; // practice and qualifying are "racing" too
  team: boolean;
  track: string;
  trackConfig: string | null;     // layout, "Full Course"
  trackLength: number | null;     // metres
  time: number;                   // since this session began
  timeRemaining: number | null;   // null = no time limit
  laps: number | null;            // race distance; null = timed
  lapsToGo: number | null;        // race: laps the leader of our class still has to drive (estimate in timed races)
  timeOfDay: string | null;       // in the game, "14:05"
  incidents: { mine: number; team: number; limit: number | null };  // mine = the sender's; team = everyone together
}

interface Weather {
  air: number | null;
  track: number | null;
  wind: { speed: number; from: number } | null;  // km/h, and the direction it comes from: 0 = north, 90 = east
}

interface CarClass {
  id: number;
  name: string;
  color: string;                  // "#33ceff"
  cars: number;
  sof: number | null;             // strength of field
  ours: boolean;
}

interface Car {
  carIdx: number;                 // stays the same on one server; `relative` and `sender` refer to it
  number: string;                 // on the car, "012"
  classId: number;
  ours: boolean;
  team: string | null;
  driver: string;                 // in the car now
  driverId: number;               // iRacing customer id
  flag: string | null;            // "Netherlands"
  license: string;                // "A 4.1"
  iRating: number | null;
  iRatingChange: number | null;   // race: estimate if it ended like this
  car: string;                    // "BMW M4 GT4"
  carPath: string;                // fixed name of the model, handy for logos: "bmwm4gt4"
  location: "track" | "offTrack" | "pitLane" | "pitStall" | null;  // null = garage, gone, or too far away for iRacing to send
  trackPosition: number | null;   // 0 to 1 around the lap
  lap: number | null;             // the lap it's on
  lapsCompleted: number;
  official: Standing;             // as iRacing scores it: in a race this changes when a car crosses the line
  live: Standing | null;          // from where the cars are on track; only while racing, from the driver in the car
  startPosition: number | null;   // in class, on the grid
  lastLap: number | null;
  bestLap: number | null;
  average10: number | null;       // over the last ten laps
  recentLaps: { lap: number; time: number }[];  // this driver's last ten laps that have a time, oldest first
  tyre: "hard" | "medium" | "soft" | "intermediate" | "wet" | null;  // hard = also the only dry tyre
  penalties: ("black" | "disqualified" | "slowdown" | "repair")[];
}

interface Standing {
  position: number | null;        // in class; null = no time yet (practice and qualifying)
  gap: number | null;             // behind the class leader; practice and qualifying: between the best laps
  gapLaps: number;                // whole laps behind; from 1 on, gap is null
  interval: number | null;        // the same, to the car one place ahead
  intervalLaps: number;
}

interface RelativeCar {
  carIdx: number;
  gap: number;                    // + ahead of our car, - behind it
  laps: "sameLap" | "lapsAhead" | "lapsBehind";  // race: it's lapping us, or we're lapping it
}

interface Fuel {
  level: number | null;           // on board now
  capacity: number | null;
  atLine: number | null;          // on board at the last start/finish crossing; lapsLeft and pitsToEnd count with this
  lapsToGo: number | null;        // race: laps to go as of that crossing
  lastLap: FuelUse | null;
  average5: FuelUse | null;
  average10: FuelUse | null;
  session: FuelUse | null;        // all laps this driver drove in this session
  lowest: FuelUse | null;
  highest: FuelUse | null;
  laps: number;                   // measured in this session
}

interface Share {
  heading: number | null;         // which way our car points: 0 = north, 90 = east
}

interface FuelUse {
  perLap: number;
  lapsLeft: number | null;        // laps to empty
  pitsToEnd: number | null;       // race: tanks still needed; 0 = makes it, 1.35 = two stops
}

interface Lap {
  current: number | null;         // time of the lap in progress
  last: number | null;
  best: number | null;
  optimal: number | null;         // best sectors added up
  classBest: number | null;       // fastest lap of the class, by anyone
  classOptimal: number | null;
  delta: {                        // the lap in progress against the driver's own best lap, best sectors and last lap; - is faster
    best: number | null;
    optimal: number | null;
    last: number | null;
  };
  sectors: {
    number: number;
    time: number | null;
    delta: number | null;         // against the driver's best time in this sector
    state: "none" | "running" | "slower" | "personalBest" | "sessionBest";
    previousLap: boolean;         // not driven yet on this lap: this is the lap before
  }[];
}
```

## Good to know

- **Standings:** `car.live ?? car.official` gives gaps that move every second when there are any. `car.official` alone
  is what iRacing shows.
- **Lap times:** save `recentLaps` by car and lap number, and overwrite what's there. That gives every lap from the first
  packet on, also when packets are missed. The list starts again when another driver gets in, so keep the laps you have.
- **Laps before the first packet** are gone: iRacing only gives the last and the best one.
- **Incidents:** `incidents.team` is iRacing's own count for the whole team, and the same in everyone's packets. There's
  nothing to add up, and `limit` counts for that one.
- **Wind from the car:** `weather.wind.from - share.heading` is where it comes from as seen from the nose: 0 = headwind,
  90 = from the right.
