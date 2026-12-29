# iRacing Overlay

Lightweight custom overlays for iRacing (C# / .NET 10 / WPF). Includes **Standings**, **Relative**, and **Fuel**.

## Run

```powershell
dotnet run --project src/IracingOverlay.App
```

- Run iRacing in **borderless windowed** mode, because exclusive fullscreen hides overlays.
- The app starts in the Windows notification area. Double-click the **iRacing Overlay** tray icon or right-click it and choose **Settings** to open the control panel. You can minimize it to the taskbar or close it to return to the tray. Choose **Exit** from the tray menu to close the overlays and stop the app.
- **Settings → General → Start with Windows** starts the app in the tray when you sign in (a per-user startup entry, listed in Task Manager → Startup apps, where it can also be disabled). Only one copy runs at a time: launching it again opens the running copy's settings.
- Enabled panels appear when the simulator executable starts, show a waiting state while telemetry loads, and disappear when it exits. This also works across simulator restarts.
- Press **F6** to cycle **Off → Edit → Live → Off**, even with the control panel minimized. The app starts in **Live** with click-through panels. **Off** hides all panels. **Edit** outlines each enabled panel so you can drag it to move or scroll to resize. Returning to **Live** saves the layout.
- In **Settings → General**, enable **Hide overlays when iRacing loses focus** to hide panels when you switch apps. It is off by default. **Edit** also allows a preview while the settings window has focus.
- Each overlay has four settings tabs. **General** controls visibility and scale. **Content** selects table fields, and **Header** and **Footer** select session information independently. Disabling every field in a strip hides it. The Standings footer starts empty. Changes apply immediately and are saved for the next launch.
- **Settings → General → Live timing website** shares your team sessions with a website: standings, relative, lap times, fuel and more, once a second. In return, your overlays show a teammate's fuel and wind direction while they drive. It needs the website's URL and key, and sends nothing without them. The key is saved encrypted for your Windows account. In other sessions, **Send test** sends one packet. [docs/live-timing.md](docs/live-timing.md) describes the packets and answers for whoever builds the website.
- Settings live in `%APPDATA%\IracingOverlay\settings.json`. Besides positions and scale, you can set:
  - `GlassBlur`: real blur of the game behind the panels (default `true`).
  - `StandingsFocusClassRows` / `StandingsOtherClassRows`: rows for your class / for each other class (10 / 3).
  - `RelativeCarsAhead` / `RelativeCarsBehind` (4 / 4) and `UpdateHz` (10).

## Release and distribution

From the repository root on Windows with the .NET 10 SDK installed, build the local Release executable with:

```powershell
dotnet build IracingOverlay.sln -c Release
```

The app is at `src\IracingOverlay.App\bin\Release\net10.0-windows\IracingOverlay.exe`. Keep its build-output files together when running it locally.

To create the self-contained Windows x64 distribution, run:

```powershell
.\scripts\dist.ps1
```

Share `dist\IracingOverlay-win-x64.zip`. Extract it and double-click `IracingOverlay.exe`. The .NET runtime, flags, car and tyre sprites, and tray icon are bundled with the executable. Double-click the tray icon to open Settings. Each user’s preferences are stored in their own Windows profile.

## Look & feel

- **Glass** uses a rounded Windows 11 compositor backdrop for each visible panel and penalty badge. The game shows through the gaps and corner cutouts. With blur disabled, or on Windows versions without host backdrop support, panels use their translucent tint.
- **Standings** show every class, fastest class first. Each class gets a header with its colored pill, car count and SoF, and its own rows: leaders, plus a window around you for your own class. In practice and qualifying, your class shows its top 10 instead until you (or the driver you follow) set a time. While fewer than 10 drivers have one, the remaining rows stay around you.
- **iRating ▲/▼** is a projection using the community-reverse-engineered iRacing formula, assuming the current class order is the finishing order. It ignores non-starters, so it's an estimate.
- Each overlay starts with one shared layout. Under the overlay’s **General** tab, turn off **Sync layouts between sessions** to edit Practice, Qualifying and Race separately in **Content**, **Header** and **Footer**. Each session starts with a copy of your current layout. Turning sync back on is immediate when the layouts match. If they differ, compare field visibility and positions side by side, then choose which session’s layout to share.
- **Standings → General** controls how many leaders appear in each other class and whether rows slide when class positions change. Zero keeps the class summaries. **Standings → Content** controls the column names beside the first class summary and the penalty badges beside affected drivers. Badges show the flag itself: a black flag (with DQ for a disqualification), the furled black flag of a slowdown, or the orange meatball for mandatory repairs. Choose whether they sit left or right of the table (also in the relative).
- **Standings → General → Updates** sets how the standings move in races. **Every lap** follows iRacing's official positions, gaps and intervals, which change as each car crosses the start/finish line. **Live** works out positions, gaps and intervals from where the cars are on track, with the same calculation as the relative: the interval to the car ahead of you is the gap the relative shows for it. Other classes are timed on a lap of their own. iRacing leaves part of a big field out of its live data, so those cars keep their official place and gap. From the checkered flag on, everything is official.
- **Relative** highlights race traffic by whole laps relative to its focus car. Blue marks cars you are lapping or have lapped, and red marks cars lapping you or already ahead by a lap. Gaps read like iRacing's own relative: positive for cars ahead, negative for cars behind. They come very close to it but aren't identical (see the relative gaps note under data quirks).
- The session badge shows **P**, **Q**, or **R** for practice, qualifying, or race.
- **INC** shows your incident points against the limit (`3/17`). In team sessions your own come first, then those of the whole team: `3, 10/17`. iRacing keeps the team's count, also of teammates who left the session, so it's right after a reconnect too.
- **Fuel** shows litres on board against tank capacity. Its lap range uses the highest and lowest measured consumption. Each row pairs litres per lap with projected laps to empty at that rate. Litres on board count down live; laps to empty, the lap range and pits to end use the fuel on board at your last start/finish crossing, so they change once a lap together with the consumption. While you refuel they follow the fuel going in. Under **Fuel → Content**, toggle or reorder last lap, rolling 5 and 10 laps, your session, and the lowest and highest usage.
- iRacing tells the fuel only to whoever is driving. If you both send to the live timing website, the fuel overlay shows your **teammate's fuel** while they drive: the same figures as on their screen, with their name, once a second. It's dimmed when they haven't been heard for 10 seconds, and after 5 minutes your own setup fuel is back. When you take over, your own averages are still there, and laps to empty count from what's really in the car.
- Fuel history starts at the first observed start/finish crossing and uses complete laps. The rolling averages use the available samples until their windows fill. Pit visits, fuel increases, driver swaps, and gaps in telemetry discard the partial lap. A new session or connection starts a fresh history. History stays on the PC running the overlay.
- **Best** shows each driver's session best, with the fastest in each class in purple. **Last** turns purple for a class best and green for a personal best.
- **Avg 10** averages the timed laps available from the driver's most recent ten completed laps. It appears after two known times. Joining mid-session starts the history with the lap data currently available.
- Driver rows in both overlays show the colored car make and the flag the driver selected in iRacing (`FlairName`). Global, missing and unrecognized flairs use the iRacing flag. The artwork ships with the app and works offline.
- Font: Montserrat if installed, otherwise Segoe UI Variable. Header icons come from Segoe Fluent Icons.

Debug what the overlay "sees" without the UI:

```powershell
dotnet run --project tools/IracingOverlay.Dump                       # standings + relative as text
dotnet run --project tools/IracingOverlay.Dump -- --yaml session.yaml # also dump raw session YAML
dotnet run --project tools/IracingOverlay.Dump -- --vars              # list all telemetry variables
```

## Structure

```
src/IracingOverlay.Core      no UI dependencies
  Sdk/IRacingSdk.cs          shared-memory reader (Local\IRSDKMemMapFileName)
  Sdk/TelemetryFrame.cs      typed access to one telemetry sample
  Sdk/YamlLite.cs            lenient parser for iRacing's session-info YAML
  Race/SessionData.cs        drivers, sessions, results from the YAML
  Race/RaceStateBuilder.cs   standings order, gaps, relative timing  <- the interesting logic
  Race/ReferenceLaps.cs      how a lap's time is spread around the track, for the relative gaps
  Race/RaceStateBuilder.Packet.cs  the same moment as numbers, for the live timing website
  LiveTiming/                the packet, when it's sent and what comes back (all described in docs/live-timing.md)
  TelemetryService.cs        background polling thread (10 Hz default), reconnects
src/IracingOverlay.App       WPF
  Overlays/OverlayWindow.cs  transparent / topmost / click-through / drag base window
  Overlays/*.xaml            the overlays
  ViewModels/                in-place-updated row view models (no per-tick allocations of UI rows)
tools/IracingOverlay.Dump    console debug tool
```

## iRacing data quirks handled

- **Relative gaps**: iRacing publishes no gap between two cars. Its own relative reads every car, whatever its class, off one hidden reference lap that is fixed for the track and the car you drive. Laps driven in the session, including your own, don't change it. `CarIdxEstTime` is something else: an idealised lap that corners faster than anyone drives, on a different curve for every car model, even within a class. Subtracting two cars' estimates therefore puts an LMP3 next to a GT4 a few tenths off. The overlay does what the game does instead: it reads every car off one lap, that of your car model. It collects your model's estimate curve as cars drive around (the curve depends on the track position alone), averages it with clean laps driven by your model (or by your class until there is one), and makes the lap last your car's `CarClassEstLapTime` + 4%. On a wet track iRacing raises `CarClassEstLapTime` and the hidden lap together, so the same rule holds.
- **Class names** are empty in offline sessions (test drives, AI). The class is then named after the words all its cars share (`GT4`), or after the car when there's only one model.
- **Session text** is UTF-8. iRacing cuts some short fields (such as `Initials`) in the middle of a special character, so not every byte in it is valid.
- **Replays**: `CarClassEstLapTime` is `1.0` and `CarIdxEstTime` is `0`, so relative gaps use the clean laps seen so far, or track-% before that, × a plausible lap time.
- **Replays**: session results in the YAML are the *final* results, so they aren't used as a live fallback.
- **Disconnected cars** lose live lap data, so in live sessions the session results are used instead.
- **Pre-race / gridding**: no live positions yet, so the order falls back to session results, then qualifying (the grid).
- Car arrays can be longer than 64 (currently 72), so always index by `CarIdx`.
- Number formatting is always invariant culture, so a Dutch locale won't turn `4.2` into `4,2`.
- **Out of the car** (garage) your car has no track position (`CarIdxLapDistPct = -1`). The relative still lists you at 0.0, and times the cars on track from the start/finish line until you drive out. In live sessions, enable **Follow spectated car** under **General** for either overlay to follow the camera while out of the car. Replays and spectator-only sessions follow the camera by default.
- **Tyres**: `CarIdxTireCompound` is an index into `DriverInfo.DriverTires`, which iRacing only lists for *your* car. Other car types are assumed to use the same scheme (index 0 = dry). Icons come from `base-icons-sprite.png` (tiles 30–34: hard, medium, soft, intermediate, wet).
- **Wind**: `WindDir` (the compass direction the wind comes from) minus `YawNorth` (your heading) gives the angle relative to the nose. `YawNorth` is only valid while you're in the car. While a teammate drives, their overlay shares it through the live timing website once a second, and the arrow turns along smoothly in between. Otherwise the arrow is relative to north and labelled `WIND N`.

## Ideas for next steps

- iRating gain/loss estimate per driver
- Inputs/pedal trace, track map
- Multiclass standings view (all classes, grouped)
- `.ibt` replay or mock provider for developing without the sim
