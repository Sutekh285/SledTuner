# Sled Tuner: project notes

A MelonLoader mod for the game **Sledders**: an in-game F8 panel to tune snowmobiles with
parts, an Extra power slider (in horsepower), handling sliders, and a "What's changing" list.
Single-player only. The owner works on it from two PCs (a work PC and a home Ryzen PC) via GitHub.

## Build and install

- Needs the **.NET 8 SDK**, plus **MelonLoader 0.7+** installed into Sledders (run the game once after installing it).
- `dotnet build -c Release` from this folder. The build copies `SledTuner.dll` into `<Sledders>\Mods` automatically.
- Default game path: `C:\Program Files (x86)\Steam\steamapps\common\Sledders`. If the game is somewhere else:
  `dotnet build -c Release -p:GamePath="D:\SteamLibrary\steamapps\common\Sledders"`.
- Close the game before building, or the copy into Mods can fail.
- Bump the version in `src/SledTunerMod.cs` (`MelonInfo(... "0.3.2" ...)`) when shipping a change.

## Files

- `src/SledTunerMod.cs`: the mod. Finds the sled, does the build math, draws the IMGUI panel, writes field dumps.
- `src/StatScanner.cs`: finds tunable float fields by name and sorts them into categories; keeps true stock values.
- `src/VehicleInfo.cs`: reads the sled's `VehicleScriptableObject` (real name, horsePower, maxRpm).
- `src/PartsCatalog.cs`: default parts list (written to `UserData/SledTuner/parts.cfg` on first run) and stock-rating guesses.
- `src/TuneProfile.cs`: per-sled save files.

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
  (currently `EMEAKLJFBBN`). `StatScanner.FindMirrors` finds it **by value**, not by name. Raising it lets RPM go
  past stock. Confirmed working: 8250 → 8850 with +600 rpm of parts.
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
- **IMGUI:** anything that changes how many controls draw (tabs, foldouts, rescans) goes through `Defer()` so it runs
  on the next Layout pass, avoiding "Getting control N's position" errors.

## Owner's preferences

- Keep part names **generic** (e.g. "Lightweight Single Pipe", "Upgraded Turbo", "Big Turbo Kit"), and don't copy the
  "Pine Works Tuning" mod that inspired this one.
- Horsepower and RPM gains show in the panel header; show a "not found in game" warning only when a value is missing.
- Single-player only.

## Open items

- **Power feel is untested.** The owner will compare Stock vs Full build back to back with a controller at home.
  If upgrades feel weak or too strong, adjust part hp values in `PartsCatalog.cs` (or the user's `parts.cfg`).
- **Check the 0.3.2 LevelEssentials fix:** the log should show no "Found ... on LevelEssentials" line.
- Shock parts may feel bouncy since only springs change; consider lowering their susp % if so.
- Ideas not started yet: part pictures in the Parts tab, an RPM slider.
