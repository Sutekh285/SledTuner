# Sled Tuner: project notes

A MelonLoader mod for the game **Sledders**: an in-game F8 panel to tune snowmobiles with
parts, an Extra power slider (in horsepower), handling sliders, and a "What's changing" list.
Single-player only. The owner works on it from two PCs via GitHub.

## Build and install

- Needs the **.NET 8 SDK**, plus **MelonLoader 0.7+** installed into Sledders (run the game once after installing it).
- `dotnet build -c Release` from this folder. The build copies `SledTuner.dll` into `<Sledders>\Mods` automatically.
- Default game path: `C:\Program Files (x86)\Steam\steamapps\common\Sledders`. If the game is somewhere else:
  `dotnet build -c Release -p:GamePath="D:\SteamLibrary\steamapps\common\Sledders"`.
- Close the game before building, or the copy into Mods can fail.
- Bump the version in `src/SledTunerMod.cs` (`public const string Version = "0.7.2"`, used by `MelonInfo`) when shipping a change.
- **Known-good builds** (DLL copies in `C:\Sledders Tuner Mod\Builds\` on the work PC; to go back, copy one into
  `<Sledders>\Mods` as `SledTuner.dll`, or `git checkout <tag>` and build). Tag each version that's confirmed working in game.
  - `v0.3.2`: last build without part sounds.
  - `v0.5.0`: F9 switch, timer, boost gauge, fuel parts and part sections confirmed working by the owner (2026-12-01).
    Known issue, fixed in 0.5.1: in game modes with fuel use on, it could reset `fuelUsageMultiplier` to 0.
  - `v0.7.2`: new panel look (yellow title strip, stat cards, uniform part grid), clutch tuning, LED boost gauge;
    confirmed looking good by the owner (2026-12-02).

## Files

- `src/SledTunerMod.cs`: the mod. Finds the sled, does the build math, draws the IMGUI panel, writes field dumps.
- `src/StatScanner.cs`: finds tunable float fields by name and sorts them into categories; keeps true stock values.
- `src/VehicleInfo.cs`: reads the sled's `VehicleScriptableObject` (real name, horsePower, maxRpm).
- `src/PartsCatalog.cs`: default parts list (written to `UserData/SledTuner/parts.cfg` on first run) and stock-rating guesses.
- `src/TuneProfile.cs`: per-sled save files.
- `src/SledAudio.cs`: part sounds (turbo sounds, exhaust volume) through Wwise. Every entry point catches its own errors
  and turns sounds off for that sled, so audio problems can't break tuning. It also reads RPM (`get_Rpm`) and boost.
- `src/BrandGauge.cs`: the boost gauge in the sled's own HUD style (0.6.0). Each `VehicleScriptableObject` has a
  `displayBrandStyle` (`DisplayScriptableObject`: `brandName`, `speedometerPrefab`, `fuelGaugeOnlyOffsetX`, `minimapUI`).
  Styles in resources.assets: Ski-Doo, Lynx, Polaris, Arctic Cat, Ruffian, Retro, plus the default "Speedometer Modern".
  `HudController.DOLDCNGAILF` instantiates the prefab under `speedMeterRoot` and takes its `Meter2` components in order:
  speed, rpm, fuel (`rpmMeter` is the second). `Meter2.SetValue(float)` sets `fill`/`gaugeFill` `fillAmount` (zeroFill to
  highFill up to `highValue`, highFill to maxFill up to `maxValue`, snapped to `fillSteps`), turns a `RetroSpeedMeter`
  needle (`maxValue`, min/maxAngle), and writes the label as a whole number every `labelUpdateDeltaTime`.
  0.6.0 copied the RPM gauge object and drove the copy; the owner found it laggy and the numbers badly placed, and
  asked for "fairly similar" instead of exact. Since 0.6.1 the mod reads the RPM gauge's look once per gauge (fill
  Image tint x sprite average colour via a GPU readback, other Images for the track, label colour, Radial360
  fillOrigin/fillClockwise + zeroFill/maxFill for the arc, fillSteps for segments, needle, Horizontal/Vertical = bar)
  and draws its own IMGUI gauge (arc from rotated quads, centred psi number with shadow) sized and placed relative
  to the RPM gauge's screen rect. It logs "Boost gauge: following the game's RPM gauge ..." with the style and colours.
  Falls back to `BoostGauge` when there's no HUD or anything fails.
  **0.6.5: drawn as an LED bar (owner picked style C, "LED bar", from the first gauge mockups) instead of the arc.** Still
  coloured from the RPM gauge (fill = lit segments, track = unlit, or a dim fill if the track is too dark; text colour for
  the psi value), 10 segments with the last 2 red. 0.6.5 had a dark panel behind it; the owner found that ugly, so 0.6.6
  draws no background, only a thin dark shadow around each segment and the text. Bar is 1.3x the RPM gauge width x Scale,
  a third as tall. If the HUD is on but its RPM gauge is hidden or off screen, the bar goes bottom-right (that spot isn't
  saved). **Ruffian's HUD has no visible RPM gauge** (its 'Rpm' Meter2 is 0x0 on screen), which is why its gauge never
  showed before 0.6.5; it now uses the corner spot. Log: "Boost gauge: on screen above the RPM gauge ..." or
  "... RPM gauge is hidden/off screen ..., so the boost bar is in the bottom-right corner instead."
- `src/BoostGauge.cs`: the mod's own round boost gauge (fallback; dial texture drawn once, needle rotated with `GUIUtility.RotateAroundPivot`).
- `src/ClutchTuner.cs`: the clutch band, rev climb and light-throttle drive on `SnowmobileController` (0.6.7; see Clutch below).
- `src/ModioInstallFix.cs`: Harmony prefix that fixes the game's built-in mod.io browser failing every install (1.0.1,
  see "mod.io installs" below). The only Harmony patch in the mod; `0Harmony` is referenced from `MelonLoader\net35`.
- `src/WearTracker.cs`: wear and tear (1.1.0): part condition, heat, misfires and belt slip; see "Wear and tear stage 1".
- `src/PerfTimer.cs`: 0-50/0-100 km/h (or 0-30/0-60 mph) timer, top speed, peak RPM; best times per sled for Stock and Tuned (in memory only).
- `UserData/SledTuner/settings.cfg`: settings for every sled (PartSounds, BoostGauge, Timer, Units, GaugeX, GaugeY,
  GaugeHud, GaugeSize, HudGaugeX/Y = screen-pixel offset of the HUD-style gauge from the game's RPM gauge).

## Features added in 0.5.0

- **F9 Stock/Tuned switch** (`_stockMode`): stock mode just runs `RestoreAll()` instead of `ApplyAll()`. Resets to Tuned on a new sled.
- **Boost** = the game's hidden pressure field on `TurboSoundController` divided by `maxPressure`. The field's name is
  scrambled, so `SledAudio.FindPressureField` finds it in `UpdateSound`'s IL (`ldarg.0; ldfld X; ldarg.0; ldfld maxPressure; div`).
  Without a running game turbo script, it falls back to an estimate from throttle (`gp_throttle` RTPC) and RPM. psi is
  cosmetic: boost x peak psi (stock turbo 9, +Upgraded 11, +Big 15; non-turbo sled with Upgraded 9, Big 14).
- **Fuel**: `SnowmobileController.fuelUsageMultiplier` (public, not obfuscated) x (1 + fuel%) / (1 + tank%). The game burns
  `fuel -= input x rate x fuelUsageMultiplier x dt` when `enableFuelConsumption` is on; the HUD tank size is still the stock one.
- **Parts sections**: `[Engine]`/`[Handling]`/`[Fuel]` lines in parts.cfg; categories are always sorted Engine (Exhaust,
  Tune / Turbo, Intake, Reeds, Clutch), Handling (Track, Skis, Shocks), Fuel (Fuel Tank). Old parts.cfg files get the Fuel
  Tank lines appended once, and default turbo/ECU parts get their fuel % by name.
- Not done yet, saved for the next big update: clutch tuning sliders, saved custom builds, part pictures.

## Testing workflow

- In game: get on a sled, press **F8**, fit parts, press **Dump fields**.
- Log: `<Sledders>\MelonLoader\Latest.log` (mod lines are tagged `[Sled_Tuner]`).
- Dumps and saves: `<Sledders>\UserData\SledTuner\` (`dump_*.txt`, `<sled name>.cfg`, `parts.cfg`).
  Dumps list every field on the sled; fields the mod changes are marked `<-- TUNED`, and the header shows the
  vehicle asset and the rev limiter it found. Compare TUNED values with the parts in that sled's `.cfg` to verify the math.

## What we learned about Sledders (Unity 6000.0.60, **Mono** build, uses the new Input System)

- **Every sled's root object is `Snowmobile(Clone)`**, with a `Body` child holding the Rigidbody and scripts.
  Per-sled save names come from `VehicleScriptableObject.displayName` (e.g. "RMK Khaos 155").
- **Main scripts on Body:** `SnowmobileController`, `SnowmobileControllerBase`, `MeshInterpretter` (track physics),
  `SuspensionController`, `SnowParameters` (x2).
- Many private fields and some types are **obfuscated** (names like `EMEAKLJFBBN`) and may change in game updates.
  Don't hard-code obfuscated names.
- **`VehicleScriptableObject`** (referenced by an obfuscated private field on `SnowmobileController`) holds per-sled
  stats: `displayName`, `horsePower` (182 on the sleds we tested), `maxRpm` (7900–8250), `powerFactor`, `weight`,
  `lugHeight`, `coefficientOfFriction`, and `SnowmobileStats snowmobileStats` (power/climbing/agility, used for UI).
  The mod **reads** it but does **not** modify it (the game copies values from it at spawn, so editing it risks double-boosting).
- **Rev limiter:** a private runtime float on `SnowmobileControllerBase` that equals `maxRpm` at spawn
  (currently `EMEAKLJFBBN`). `StatScanner.FindMirrors` finds it **by value**, not by name. **It only caps the RPM the
  HUD shows** (`get_RpmForSpeedoMeter` = Clamp(rpm, 0, limiter), `get_MaxDisplayRpm`); physics never reads it. The real
  engine RPM always heads for a hard-coded 8500 at full throttle (see Clutch below), so raising the limiter lets the
  gauge show up to 8500 and no further (timer runs all peaked at 8500 rpm). Higher RPM doesn't add power.
- **Clutch and RPM (read from `SnowmobileController.UpdateSimulation` IL, 2026-12-01):**
  - `t = throttle ^ throttleExponent`.
  - Target RPM = 1100 (idle) when t = 0, otherwise `Lerp(clutchRpmMax, 8500, t)`. 8500 is a constant in the code.
  - Current RPM (`ABOLHJGEOPL`) moves toward the target each step by `Lerp(rpm, target, rpmSensitivity)` going up,
    `rpmSensitivityDown` going down.
  - Drive sent to the track = `Lerp(minThrottleOnClutchEngagement, 1, t) x InverseLerp(clutchRpmMin, clutchRpmMax, rpm)`,
    passed to `MeshInterpretter.Simulate` along with `power`. So the clutch only matters while RPM climbs from
    `clutchRpmMin` (starts to grab) to `clutchRpmMax` (fully engaged); above that RPM changes nothing physical.
  - Code defaults (constructor): `clutchRpmMin` 3800, `clutchRpmMax` 4300, `minThrottleOnClutchEngagement` 0.1.
    Per-sled prefabs may override them (check a field dump).
  - So in this game **lower or narrower engagement = sooner, harder hook-up**; higher engagement only delays drive,
    since power doesn't depend on RPM. `rpmSensitivity` decides how fast revs climb into the band (snappier launch).
    `minThrottleOnClutchEngagement` sets drive at light throttle (feathering/part-throttle pull).
  - Today the mod scales `clutchRpmMin/Max` up with RPM parts (TopSpeed category), which slightly delays engagement,
    and `rpmSensitivity` is excluded as a gauge/sound value. Clutch kits' real effect is only via the speed caps.
  - **Clutch tuning (0.6.7, `src/ClutchTuner.cs`):** `clutchRpmMin/Max` are excluded from the scanner (ExcludeNames),
    so RPM parts no longer move them. Part effects `engage=` (moves the whole band; clamped to grab >= 1500 rpm and a
    band >= 100 rpm), `hookup=` (% on rpmSensitivity, clamped <= 0.95) and `feather=` (percentage points on
    minThrottleOnClutchEngagement), plus Engagement / Hook-up / Light-throttle sliders on the Tuning tab (profile keys
    ClutchEngage/ClutchHookup/ClutchFeather), stacked on the parts. Kits: Sport engage -300 hookup 15; Mountain -500,
    hookup 20, feather 10; Race -700, hookup 40 (they keep their rpm= for the speed caps). Old default clutch lines in
    parts.cfg are rewritten by `UpdateOldDefaults`. Restored with everything else on F9 stock / sled change. Logs
    "Clutch: grabs at ..." on attach, and the build line gains "clutch 3800-4300 -> 3300-3800 rpm, rev climb x1.25, ...".
    Untested in game: stock rpmSensitivity per sled is unknown (logged on attach); check feel and the log.
    RPM past 8500 would need a Harmony patch of the constant and is only cosmetic (sound/gauge).
  - `MeshInterpretter.drivetrainMinSpeed/MaxSpeed1/MaxSpeed2` are the real speed caps (what RPM parts actually raise).
- **Power:** `MeshInterpretter.power` (≈113k–142k) is the drive force and is what the mod scales.
  The game multiplies it by `powerEfficiency`, so **`efficiency` is excluded** (scaling both double-counted power).
- **Top speed / RPM category:** the rev limiter, `drivetrainMaxSpeed1/2` (speed caps), and `clutchRpmMin/Max`.
- **Grip:** `grip` (x6 presets), `coefficientOfFriction`, `lugHeight`. **`frictionForce` and `snowFrictionFactor` are
  drag, not traction**, and are excluded by name.
- **Steering:** `SnowmobileControllerBase.skisMaxAngle` (45° stock). Rider `*LeanDistance` fields are excluded.
- **Suspension:** `springFactor`, `rearSpringFactor`. No separate damping value was found on these sleds, so shock parts
  only stiffen springs.
- **Excluded on purpose:** sound/gauge (`rpmSensitivity`, `rpmSmoothingSpeed`...), rider animation (`*HandDamp`,
  `bodyDamp`, `spineStiffness`, `driverTorgueFactor*`), and types with Driver/Audio/UI/Camera/etc. in the name.
- **Sled detection:** only objects with a `SnowmobileController*` script count. Before 0.3.2 the mod picked the map
  object `LevelEssentials` while the player was on foot.
- **Shared preset assets** (ScriptableObjects) keep edits in memory after a sled despawns, so the scanner remembers
  each value's first-seen stock number and the mod restores everything when the sled goes away.
- **Sound is Wwise**, not Unity audio (banks in `Sledders_Data\StreamingAssets\Audio\GeneratedSoundBanks\Windows`; the
  `.txt` files there list every event, switch and parameter). Each sled keeps the engine sound it comes with
  (`VehicleScriptableObject.engineAudioType`: Patriot850, Etec850, Kitty858, Ace900, Triple700, Etec850GgbQuiet,
  Liberty700, Ctec4_998, Twin700; Ace900 and Ctec4_998 are 4-strokes).
- **Turbo sound in the game:** only sleds with `isTurboOn` get a `TurboSoundController` (fetched at spawn into a private
  field on `SnowmobileControllerBase`, then `UpdateSound` every frame from `SnowmobileController.UpdateGraphics`). It plays
  a blow-off event when you let off the throttle (`evt_local_2stroke_turbo_release` / `evt_local_4stroke_turbo_release`,
  sized by RTPC `gp_turbo_pressure`). The turbo **whistle** is inside the engine sound, picked by switch `sw_IsTurbo`, and
  only the ETEC 850 and Patriot 9R engine banks contain one.
- **What the mod does for sound (0.4.0):** turbo parts on a non-turbo sled set `sw_IsTurbo=True`, then either hook up the
  game's own `TurboSoundController` (if the sled has one) or post the blow-off event itself from throttle (`gp_throttle`
  RTPC) and RPM. On a stock-turbo sled, turbo parts scale `pressureReleaseVolume` (x1.25 / x1.6). Big Turbo = bigger
  blow-off than Upgraded Turbo. Exhaust parts change engine loudness with `SetGameObjectOutputBusVolume` on the engine and
  exhaust emitters (the engine sound itself isn't swapped). Parts get `turbo=1|2` and `loud=%` in parts.cfg.
- **IMGUI:** anything that changes how many controls draw (tabs, foldouts, rescans) goes through `Defer()` so it runs
  on the next Layout pass, avoiding "Getting control N's position" errors.

## Multiplayer: other players' sleds (found 2026-12-06, fixed in 1.0.2)

- Owner tried 1.0.1 online. The mod locked onto "SnowmobileRemote" (another player's sled: 150 hp / 8000 rpm / 100 kg
  guesses, clutch and fuel not found, `ExhaustEmitter` "gave up" warnings every 15 s), so the panel showed stock and
  parts went on that sled. Own sled (M 858 Sno Pro) was only picked up again after a respawn, with the saved build.
- Cause: remote sleds carry `SnowmobileControllerRemote`, and `HasSledController` accepted any type name starting with
  "SnowmobileController", so the nearest remote sled could win. Game types: SnowmobileController (local),
  SnowmobileControllerBase, SnowmobileControllerRemote, SnowmobilePriorityController, SnowmobileVFXController.
- Fix: `IsRemoteSled` (root name contains "Remote" or any `*ControllerRemote` script) drops the candidate entirely, and
  `HasSledController` ignores "Remote" types. Untested online.
- The mod is still meant for single-player (README: not for online lobbies); this only stops it touching other sleds.

## mod.io installs (found 2026-12-06, fixed in 1.0.1)

- Symptom: every download or update in the game's mod.io panel errors. Player.log
  (`%USERPROFILE%\AppData\LocalLow\Hanki Games\Sledders\Player.log`) shows
  `[mod.io] [ERROR] Exception moving extracted files: System.IO.IOException: The parameter is incorrect` from
  `Directory.Move` in `Modio.FileIO.BaseDataStorage.MoveTempInstallToCorrectLocation`. The mod is fully extracted in
  `C:\Users\Public\mod.io\11371\Temp\<modId>_<fileId>\` but never reaches `...\mods\`, and isn't added to
  `11371_mod_index.json`.
- Cause: `GetInstallPath` / `GetTemporaryInstallPath` (Modio.dll) build both paths as `Path.Combine(...) + '\'`.
  Windows `MoveFileW` rejects a folder rename whose paths end in a separator (ERROR_INVALID_PARAMETER 87, checked with
  a P/Invoke test; without the trailing `\` it succeeds). The trailing `\` also makes mod.io's `GetDirectoryName`
  "parent exists" check look at the target folder itself.
- Not caused by MelonLoader or this mod: an install succeeded a minute after MelonLoader's first launch (2026-12-01
  17:03). Installs were failing by 2026-12-06; the game update and a Defender platform update both landed on the
  morning of 2026-12-05, so which one changed it is unknown.
- Fix: Harmony prefix on `MoveTempInstallToCorrectLocation` trims trailing separators from both path arguments
  (`__1`, `__2`). It skips itself (log line says so) if the type/method is missing or changes shape. Log line on
  load: "mod.io install fix active (trailing-slash folder move)."
- Stuck downloads in `Temp` are re-downloaded by mod.io on the next try, so nothing needs cleaning up by hand.

## Panel look (0.7.0, for public release)

- 1.0.1: owner found the grey text hard to read on the grey cards, so all panel text is white now (card labels,
  "stock ..." lines, unselected tabs, hints). Only yellow (gains/sections), blue (stock mode) and red (not found) stay
  coloured. Don't reintroduce grey text.

The owner picked mockup A ("Clean") with C's yellow title strip. `DrawWindow` draws: a 1 px yellow outline, `DrawStrip`
(title, sled name, TUNED/STOCK badge = F9, X; it's the drag area, `StripHeight`), stat cards (`DrawStatCards`, Parts tab
only: hp, weight, hp/100 kg, clutch grab rpm or RPM), underlined tabs Parts / Tuning / Timer / Settings, the tab in a
scroll view, and `DrawFooter` (status or "Saved for this sled", Reset to stock). Each part's options are one row of
buttons (wraps after 4; 3 per row for 5-6 options), name plus effects. Developer tools (Prev/Next/Rescan, Dump fields,
keep re-applying, stock hp/rpm rating, What's changing) live on Settings with sound and gauge options. The window style
has zero padding so the strip spans the full width; `_body` and `_footer` styles add the padding.
0.7.1: the owner found the part buttons too small with text cut off, so the panel is 680 px wide, part buttons use
`_partButton`/`_partButtonOn` (12 pt, more padding), and each row's height is the tallest label's `CalcHeight` + 6.
0.7.2: the owner wanted every button the same size, so parts always use 4 columns (fewer options leave gaps) and one
height for all part buttons (`PartButtonHeight`: tallest label in the whole catalog at that width, cached per width).
Builds are 5 equal buttons in the part style, 34 px tall; `_button` is 12 pt with more padding.

## Owner's preferences

- Keep part names **generic** (e.g. "Lightweight Single Pipe", "Upgraded Turbo", "Big Turbo Kit"), and don't copy the
  other tuning mods.
- Horsepower and RPM gains show on the Parts tab; show a "not found in game" warning only when a value is missing.
- Single-player only.

## Home PC test of 0.6.3 (2026-12-01): passed in the log

No errors. Sleds: PRO RMK 165 (Polaris), HCR 858 154 (Arctic Cat), Summit X 165 (Ski-Doo), Pro Mountain X2 129/156 (Ruffian).
HUD-style gauge read colours on all four brands (Lynx and Retro untested); all sound calls AK_Success; exhaust volume
set first time on PRO RMK (no retry needed); F9 timer: PRO RMK 0-50 4.43 s stock vs 2.21 s tuned, HCR 0-60 mph 9.78 vs
5.75 s; fuel multipliers as expected. Owner reported the Ruffian boost gauge didn't show (fixed in 0.6.5, see BrandGauge).
0.6.4: build log lines wait until a slider is let go (`GUIUtility.hotControl`), so dragging no longer floods the log.
Second session (0.6.5): LED bar showed on Polaris, Ski-Doo, Arctic Cat, Retro, and in the corner on Ruffian. Owner:
handling parts "work great", all audio works, blow-off heard on every sled with a turbo part, but no turbo whistle. That's
expected so far: the only non-turbo sleds tried were Twin700, Kitty858 and Triple700 engines, which have no whistle in
the game's banks; the stock-turbo ETEC/Patriot sleds already have their own. Owner found the turbos too strong, so 0.6.6
lowers Upgraded Turbo 70 -> 50 hp and Big Turbo Kit 85 -> 70 hp (parts.cfg lines still at the old defaults are
rewritten on load by `UpdateOldTurboPower`; edited lines are left alone).
0.6.6 confirmed by the owner in game: turbo power "good", boost gauge "good".
0.6.7 clutch tuning confirmed by the owner in game ("the new clutching felt good"), no errors in the log. Stock values
logged on PRO RMK 165 and HCR 858 154: clutch 3800-4300 rpm, rpmSensitivity 0.03, minThrottleOnClutchEngagement 0.20
(not the constructor's 0.1: the prefab sets 0.2). Old clutch-kit lines in parts.cfg were rewritten on load as intended.
This PC has Sledders on E:, set in an untracked `Directory.Build.props` (ignored via `.git/info/exclude`).

## Earlier checklist: home PC (has audio), build 0.6.3

Set up first: close the game, `git pull`, `dotnet build -c Release` (copies the DLL to Mods). The full conversation is in
the private `SledTuner-notes` repo next to this one (its `claude-history\restore.ps1` puts it where `claude --resume` finds it). The startup line in
`Sledders\MelonLoader\Latest.log` should read "Sled Tuner v0.6.3". When the owner says they've tested, read that log
and check each item below. All the log lines start with `[Sled_Tuner]`.

1. **Boost gauge (0.6.1 HUD style)** on a few brands with a turbo. Log: "Boost gauge: following the game's RPM gauge
   'Rpm' (brand ..., style ..., fill ... #RRGGBB, track ..., text ..., arc ... to ..., steps ...)". Ask the owner whether
   each brand looks like its RPM gauge, keeps up with the throttle, and has a readable number. Expected styles from the
   0.6.0 log: Polaris, Lynx and Arctic Cat have an Image fill (arc or bar), Retro has a needle and no number label.
   Wrong colours or shape → `ReadStyle` in BrandGauge.cs. "can't use the sled's HUD style" warning → it fell back.
2. **Sounds, by ear** (see Part sounds below): blow-off on a non-turbo sled with a turbo part, Big vs Upgraded,
   louder exhaust, whistle on a non-turbo Patriot/ETEC. Log: "Part sounds: ..." lines, all AK_Success.
3. **Exhaust retry (0.6.2)** on PRO RMK 165: either no "can't set volume" line, or "can't set volume on 'ExhaustEmitter'
   yet ... Trying again" followed by "volume on 'ExhaustEmitter' set to x1.2". "gave up on the volume" = still broken.
4. **Power** with F9 back to back. Log: "Build on <sled>: 165 -> 230 hp, ... rpm, ... kg; parts: ..." (when the build
   changes) and "Timer: Stock/Tuned <sled>: 0-50 x.xx s   0-100 x.xx s   top ..." per run (0.6.3). Tuned runs should be
   clearly quicker; compare times and the owner's feel, then tune part hp values in `PartsCatalog.cs` if needed.
5. **Fuel** in a fuel-on mode. Log: "Fuel: fuelUsageMultiplier set to 1.15 (stock 1 x1.15, burns faster)" etc. Ask
   whether the fuel bar drops faster with turbo parts and lasts longer with a fuel tank.

## Open items

- **0.6.1 HUD-styled boost gauge is untested in game** (owner approved the mockups; size and placement from 0.6.0
  were confirmed "perfect"). Check per brand that the colours read from the RPM gauge look right (log line
  "Boost gauge: following the game's RPM gauge ..."); if a brand comes out wrong, adjust `ReadStyle` in BrandGauge.cs.
  Fallback is the mod's own gauge (untick "Match the sled's HUD").

- **Part sounds: log test passed on the work PC (no audio there), not yet heard.** Tested 2026-12-01 with 0.4.1 on
  HCR 858 154 (Kitty858, no stock turbo) and PRO RMK 165 (Patriot850, stock turbo):
  - Every sled tested has the game's `TurboSoundController` (on a `TurboSounds` child), so on non-turbo sleds the mod
    hooks up the game's own turbo script; the mod's own blow-off fallback hasn't been needed yet.
  - The game's blow-off ran (`gp_turbo_pressure` peaks at 1.0 stock, 1.25 / 1.5 / 1.6 with the turbo parts), the
    `sw_IsTurbo` switch, and every volume change (turbo, engine, exhaust emitters, listener "Camera") returned AK_Success.
  - Stock `pressureReleaseVolume` is 1, so `gp_turbo_pressure` is probably 0–1 and values above 1 may be clamped;
    the louder big-turbo blow-off then comes from the volume on the `TurboSounds` emitter.
  - Still to check **by ear at home**: the blow-off on a non-turbo sled, Big vs Upgraded difference, exhaust loudness,
    and the whistle on a non-turbo Patriot/ETEC sled (the Kitty858 engine has no whistle in the game's sound files).
  - 0.4.1 couldn't read RPM (the game strips property info); 0.4.2 reads it via `get_Rpm`. Only the fallback blow-off uses it.
  - If it misbehaves, the known-good build is tag `v0.3.2`.

- **Power feel is untested.** The owner will compare Stock vs Full build back to back with a controller at home.
  If upgrades feel weak or too strong, adjust part hp values in `PartsCatalog.cs` (or the user's `parts.cfg`).
- **Check the 0.3.2 LevelEssentials fix:** the log should show no "Found ... on LevelEssentials" line.
- Shock parts may feel bouncy since only springs change; consider lowering their susp % if so.
- **Fuel fix confirmed (0.6.0 build, 2026-12-01):** in a fuel-on mode the log read "fuelUsageMultiplier stock 1, fuel use
  on" on SKS 700 and PRO RMK 165, with no "game set fuelUsageMultiplier" lines, so the mod and game agreed. 0.6.2 also
  logs the value it sets ("Fuel: fuelUsageMultiplier set to ..."). Same log: on PRO RMK 165's first spawn 'ExhaustEmitter'
  had no AkGameObj yet (volume failed), but it worked after F9; 0.6.2 retries failed volumes twice a second for 15 s.
- **0.5.0 features work in game** (owner tested). Fuel use is 0 in modes without fuel (the game's
  `FuelManager.RefreshFuelUsage` sets `fuelUsageMultiplier` and `enableFuelConsumption`); 0.5.1 adopts the game's new
  value as stock whenever it changes. Confirmed in a fuel-on mode (see the fuel item above); the feel of faster burn
  and longer tanks is still to check.
## Next features to build (owner's decision 2026-12-16, after 1.3.1)

Build these next, in this order:

1. **Air control:** sliders for how strongly the rider's lean pitches and rolls the sled, on the ground and in the air
   (100% = stock). Find the game's lean/pitch/roll input force on the sled scripts (Dump fields) and scale it like the
   other handling values; F9 stock mode and Reset to stock put it back.
2. **Saved custom builds:** name and save your own part setups per sled, next to the 5 preset builds (Stock, Bolt-ons,
   Handling, Turbo, Full build). Load, rename/overwrite and delete them from the Parts tab.

**Dropped** (owner's call 2026-12-16, don't build): garage-style orbit preview, part recolouring, first-person camera
tweaks, part pictures. Tunnel bag weight is covered by the spares (1.3.x).

## Earlier plan (decided 2026-12-07, after 1.0.0; all built in 1.1.0-1.3.1)

The owner can't make 3D models, so only **code-only** features: nothing that needs new meshes (no new hoods, shock
brands, visible bags/cans, or model-based tunnel cuts). Build order agreed:

1. **Wear and tear:** parts wear with distance, hard landings, over-revving and heat. Effects through values the mod
   already controls (belt/clutch slip, softer springs, power loss). Wear bar per part and a Repair button in the panel;
   wear saved per sled.
2. **Light tweaks:** longer reach/brightness/aim for the sled headlight (find the game's headlight `Light` on the sled).
3. **Helmet light**, if possible: a spot light parented to the rider's head bone, using the headlight switch.

Panel key: stays **F8** (owner's decision 2026-12-09, even though Rude Tunes also opens on F8). Don't make it configurable.
Don't copy other mods' code, models or names. Next features: see "Next features to build" above.

### Wear and tear design (agreed with the owner 2026-12-07)

Inspired by another creator's description ("toggle it on or off... shit is gonna break and you'll have to head into the
garage to fix it... blown turbos with smoke... spark plug wrench, drive belts, and turbo seals"). Our own take, no
copying. **On/off switch** in Settings (off by default). Failures are mostly a **surprise**: chance-based, weighted by
how the sled is used, with only small hints first.

| Breakdown | Caused by | Effect | Fix |
|---|---|---|---|
| Blown turbo | long high boost, over-revving | bang + smoke from the engine, boost to 0, power below stock | new turbo (garage) |
| Turbo seals leaking (warning before a blow) | turbo wear | light smoke, boost fades | turbo seals |
| Fouled spark plug | lots of idling/bogging, rich tune | misfire: power cuts in pulses, rough on throttle | spark plugs |
| Worn / snapped drive belt | hard launches, clutch abuse, heat | clutch slip (revs climb, no pull), then snaps = no drive | drive belt |
| Tired shocks | hard landings | bouncy, bottoms out | shock rebuild |
| Overheating | running hard with no snow cooling | power drops until it cools | let it cool |

- **Garage / Wear tab:** health bar per part and warnings ("belt slipping", "turbo seal leaking"). Wear saved per sled.
- **Spares** carried in the tunnel (belts, plugs, seals, wrench) allow some trailside fixes; out of spares = garage.
- To check in game first: smoke via a code-built `ParticleSystem` or borrowing the game's exhaust/snow particles;
  whether the game has a Wwise event usable as a "bang" (misfire stutter comes free from pulsing power); whether the mod
  can tell the player is in the game's garage / at a respawn (if not, repair from the panel while stopped).
- **Build order:** (1) wear without breakdowns: health bars, belt slip, misfires, power loss; (2) breakdowns + smoke;
  (3) spares and repairs; (4) headlight range/brightness/width sliders and the helmet light (a `Light` on the rider's
  head bone, no visible lamp; follows the headlight switch or its own key).

### Wear and tear stage 1 (1.1.0, built 2026-12-07, untested in game)

- `src/WearTracker.cs`: condition 0..1 for Engine, Belt, Plugs, Shocks, Turbo (turbo only when `HasTurbo`), plus heat
  (not saved) and km. Inputs are only update-proof signals: RPM from `get_Rpm` (new `ClutchTuner.ReadRpm`, falls back to
  `SledAudio.Rpm`), Rigidbody velocity, stock clutch band. Throttle is NOT read: it lives in an obfuscated struct
  (`SnowmobileController.GJKCDNOBELI.AINANLMJJDH` in 1.1.8) that may be renamed by any game update.
- Wear sources (hours of full abuse to 0% at x1 speed): engine 6 h at 6500-8500 rpm (x TuneFactor²), belt 0.75 h of
  load while slower than 8 m/s, plugs 1.5 h lugging in the clutch band below 6 m/s (idle counts 25%), turbo 4 h of load,
  shocks 250 landings of 8 m/s (impact²). Heat >80% speeds wear up to x3. TuneFactor = tuned hp / stock hp (1-3).
  Heat: full revs settle ~60% at speed on a stock sled, overheat in ~2 min when barely moving.
- Landing detection: remembered fall speed (decays 25 m/s per s); a landing = vy back above -1.5 m/s while it's > 6 m/s.
- Effects in `ApplyAll` (only with wear on, never in F9 stock mode): Power stats x `PowerMult` (engine up to -15%,
  turbo share x60% of turbo wear, belt up to -8%, heat >90% down to -30%, misfire pulse x0.45, slip pulse x0.55);
  Suspension x 0.65-1.0; clutch band later by up to 700 rpm (+900 during a slip) via `ClutchTuner.Apply`'s
  `wearLateRpm` (kept out of the build log line so it doesn't spam). Boost gauge psi x 0.4-1.0 with turbo wear.
  Misfire/slip pulses start/end trigger an immediate `ApplyAll`.
- Saved as `WearEngine=`, `WearBelt=`, ..., `WearKm=` in the sled's .cfg (`TuneProfile.Wear`; `ResetAll` keeps it),
  written by `SaveIfPending` (UpdateWear schedules a save every 15 s). Settings: `Wear=0|1` (default off),
  `WearSpeed=` (0.25-3). Hints: toast + "Wear hint:" log line at 50% and 25% per part, and at overheat.
- Wear tab: toggle, bars per part, symptom line under 50%, heat bar, km, Replace / Replace all (only when stopped,
  speed < 1 m/s), Wear speed slider. Settings tab has the same toggle.
- First ride (2026-12-07, x3 speed): wear moves and saves per sled (Indy 700 XC with turbo after 3.7 km: engine 95.5,
  belt 95.6, plugs 98, shocks 85.8, turbo 95.4). Belt and plugs too slow to reach their effects in a test, so the Wear
  tab got a **TESTING** foldout (condition sliders per part + heat, `WearTracker.SetHealth/SetHeat`) and a 30 s log
  line "Wear: N misfire(s), N belt slip(s) in the last 30 s, heat N%". Fixed: switching wear on now sets HasTurbo
  before logging the summary. (Startup errors from another mod, "Indy_700_XC", are its own Harmony patches failing
  after the game update, not ours.)
- Test sliders confirmed by the owner 2026-12-07 ("noticed the power down and everything"). Log: plugs 15% → 38-41
  misfires per 30 s, plugs 0% → 67; belt 10-20% → 8-15 slips per 30 s; every part's 50%/25% hint fired; heat hint at
  100%; Replace all logged. No Sled Tuner warnings. Heat stayed at 0-10% in normal riding (natural overheating in deep
  snow not tried yet).
- Misfire sound (owner asked for it to be more obvious, 2026-12-07; untested): the game's banks have no backfire/pop
  event (checked every SB_*.txt: only turbo release, reverse gear, steer, collisions, ambience), so it's made from the
  engine's own sound in `SledAudio`: `SetRough(roughness, misfire)` from `UpdateWear` each frame. During a misfire the
  engine and exhaust emitters drop to x0.06 volume, and in `OnLateUpdate` the engine's `gp_RPM` RTPC is read and set to
  x0.7 (may lose to the game's own per-frame set; volume cut is the main effect). Between misfires `Roughness` (plugs
  under 50%, engine under 25%) makes the volume flutter every 50-140 ms down by up to 50%. Uses `FastVolume` (no
  logging, listeners cached 2 s); `DoApply` resets `_roughWritten` so its own volume write is followed by ours. Off
  with Part sounds off and in F9 stock mode.
- Owner: misfire sound "a little too much" → toned down: constants at the top of the rough-running block in
  SledAudio.cs: `MisfireVolume = 0.3` (was 0.06), `MisfireRpm = 0.85` (was 0.7), `RoughDepth = 0.3` (was 0.5). The
  owner may want to adjust these later.

### Wear and tear stage 2: breakdowns and smoke (1.1.0, built 2026-12-07, untested in game)

- `WearTracker`: `TurboBlown` and `BeltSnapped` (saved as `WearTurboBlown=` / `WearBeltSnapped=` 0|1). Chance per second
  only when badly worn, times load and (1 + heat): turbo under 25% → `(0.25-h)/0.25 * 0.02`, about 45 s of hard running
  at 0%; belt under 20% → `(0.2-h)/0.2 * 0.015`, about a minute. `Break(part)` (also the TESTING buttons) calls the
  `broke` callback. `SealsLeaking` = turbo under 25% and not blown. Replace (or dragging the test slider back above the
  break point) clears them.
- Effects: blown turbo → power x (1 - turboShare) x 0.85, boost 0, roughness at least 0.4. Snapped belt → power x0.02 and
  `ClutchLateRpm` 6000 (band starts above the 8500 cap, so no drive; the engine just revs). F9 stock mode still ignores
  wear (RestoreAll), including breakdowns.
- `OnBreakdown`: red "BREAKDOWN" banner 7 s, "BREAKDOWN: ..." log line, smoke burst, and for the turbo
  `SledAudio.BreakdownHiss()` (posts the game's turbo release event at gp_turbo_pressure 100 on the engine emitter;
  logs "blown-turbo hiss played/NOT played"). No bang: the game has no backfire/explosion event.
- `src/WearSmoke.cs`: one ParticleSystem made in code, child of the engine sound object (`SledAudio.EngineObject`,
  +0.3 m up) or the sled body; world-space so it trails. Material, in order: `Universal Render Pipeline/Particles/Unlit`
  (in the build) with a code-made soft dot texture set to transparent → a copy of a see-through (queue >= 3000) game
  particle material with its texture swapped for the dot. The game's own "Smoke (2)" (matDiscoveryPointFound) material
  was tried in 1.1.0 and drew as squares (flipbook sheet), so game smoke materials are no longer used (1.1.1).
  `DontUnloadUnusedAsset`, rebuilt if lost. Confirmed in game 1.1.1: smoke looks right, the hiss plays.
- Spares and trailside repairs (1.3.0, `src/SpareKit.cs`, untested in game): the game has no "in garage" flag
  (searched: only DriverGarageController/cosmetics UI, Respawnable, SpawnPointManager). Garage = a new sled root object
  (`_lastRootId` in SelectCandidate; picking a sled in the garage spawns a new object, a shovel respawn moves the same one),
  open 120 s and within 40 m of the spawn spot. Garage: Replace any part, restock bag to the loadout. Trail: tool roll +
  spare, timed job (belt 30 s, plugs 15 s, seals 45 s → turbo 60%, not when blown), cancelled if speed > 1 m/s. Engine,
  shocks, blown turbo: garage only. Spares weigh (3/2/0.5/1 kg) and go into TunedMass with wear on. 1.3.1: their
  weight sits mid-tunnel (owner's call: where riders strap spares): `SetBalance` moves `rb.centerOfMass` toward a point
  0.7 m behind / 0.3 m above the stock balance point (back = opposite the level headlight direction), restored in
  RestoreAll. Stock COM is kept per rigidbody (`_stockCom`). Logs "Spares: X kg in the tunnel bag, balance point N cm
  further back." The owner found 1.3.0 front heavy, but the log showed a track/shock swap at the same time. Keys WearCarry*/WearSpare*
  in the sled's .cfg. TESTING has "Garage visit". Logs "Garage: ..." and "Trailside: ...".
- Lights (1.2.0, `src/SledLights.cs`, Lights tab, untested in game): the game's `HeadLight` MonoBehaviour (on
  `SnowmobileControllerBase.headLightController`) holds the spot `Light` in an obfuscated field (found by type); settings
  come from `HeadLightScriptableObject.headLightSettings` (intensity, range, cookie, position/rotation). The on/off state is
  `SnowmobileController.isHeadlightOn`. Values are scaled in OnLateUpdate; a value that differs from what we wrote last is
  taken as the game's new stock (it fades the light with `intensityCurve`). Helmet light: spot `Light` on the humanoid
  Animator's head bone (or a bone named head, or the nearest humanoid within 4 m), aimed like the headlight when made,
  no shadows. Profile keys LightBright/Reach/Width/Aim, Helmet, HelmetBright/Reach/Width; ResetAll resets them too.
  Needs the `UnityEngine.AnimationModule` reference. Log line "Lights: headlight ..., rider head ...".
- Blown turbo sound (1.1.2): the game's turbo script still blew off after a blowout. `SledAudio.SetTurboBlown` (set every
  frame from UpdateWear, also with part sounds off, not in F9 stock) makes `LateUpdate` write 0 to the game turbo's boost
  field (`_pressureField`) after every script's Update, and skips the mod's own blow-off. Logs "Part sounds: blown
  turbo, ..." once per blowout. The boost gauge reads 0 too. Logs "Wear smoke: ready, material
  ...". Rates: seals leaking grey 2-10/s, blown turbo blue-grey 10-35/s (70/s for 4 s when it blows), steam white over
  90% heat up to 18/s, snapped belt one dark puff. Needs the `UnityEngine.ParticleSystemModule` reference (csproj).
- To check in game: the smoke material line (if the URP route draws opaque squares, the transparent keyword was
  stripped: switch the order to prefer a borrowed game material), smoke position on a few sleds, the hiss, no drive with
  a snapped belt, and that Replace brings it all back.
- To check in game: the "Wear: ..." summary on sled load, that wear moves at sensible rates (try Wear speed x3),
  misfires/slip feel like stutters not a wall, landings register on big jumps, heat behaviour in deep snow.
