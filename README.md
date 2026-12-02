# Sled Tuner (MelonLoader mod for Sledders)

A single-player tuning panel for your sled. Press **F8** in game.

## Tabs

**Parts**
- The header shows **stock hp → tuned hp**, weight, hp per 100 kg, a power bar, and the parts you've fitted.
- **Extra power** slider, in horsepower (−50 to +300 hp), added on top of your parts.
- **Builds** that set every part in one click: Stock, Bolt-ons, Handling, Turbo, Full build.
- Parts in three sections: **Engine** (exhaust, tune/turbo, intake, reeds, clutch), **Handling** (track, skis, shocks) and
  **Fuel** (fuel tank). Each button shows what the part does, e.g. `Lightweight Single Pipe (+8 hp, -4 kg)`.

**Sliders**: grip, steering, suspension, top speed/RPM and weight. Part bonuses stack on top of these. The **Advanced** section gives any single value its own slider.

**Clutch** (on the Sliders tab, and the clutch kits on the Parts tab):
- **Engagement**: the RPM where the clutch starts to grab and where it's fully locked. Lower = power reaches the track sooner.
- **Hook-up**: how fast the revs climb into that range, for a snappier launch.
- **Light-throttle pull**: how much drive you get when feathering the throttle (stock is 20% on the sleds tested).

In Sledders, engine power doesn't rise with RPM and every engine revs to 8500 at full throttle, so grabbing *sooner* is
what helps (unlike a real sled, where you'd set engagement near peak power). Clutch kits: Sport grabs 300 rpm sooner
(+15% hook-up), Mountain 500 sooner (+20% hook-up, +10% light-throttle pull, for deep snow), Race 700 sooner (+40% hook-up).

**What's changing**: every value the mod edits on the sled, e.g. `EngineController.maxTorque: 450 → 580 x1.29 (+29%)`.

**Timer & gauge**: best and recent times, km/h or mph, and the boost gauge settings.

## While riding

- **F9** switches the sled between **stock** and **your build**, so you can compare back to back. Your build stays saved.
  A banner at the top of the screen says which one is on.
- **Performance timer**: stop, then go. It times 0–50 and 0–100 km/h (or 0–30 and 0–60 mph), and records top speed and
  peak RPM. The result shows at the top of the screen, and the Timer tab keeps the best for Stock and Tuned on each sled.
- **Boost gauge**: a psi gauge on sleds with a turbo (stock or fitted). The game already shows speed and RPM.
  It's an **LED bar** (a row of segments that light up, with the last two as a red zone) in the colours of the sled's own
  HUD: the mod reads the colours of the brand's RPM gauge (Ski-Doo, Lynx, Polaris, Arctic Cat, Ruffian, Retro or the
  default style) and draws the bar just above it, with a thin shadow so it reads over snow. If a HUD has no RPM gauge on
  screen (Ruffian), the bar sits in the bottom-right corner instead. Turn off **Match the sled's HUD** for
  the mod's own round gauge. A **Size** slider is on the Timer tab.
  Boost comes from the game's own turbo; the psi number is scaled to the turbo (stock about 9 psi, Big Turbo Kit 14–15).
  Drag it while the F8 panel is open to move it.

## Fuel

Turbo parts burn more fuel (Upgraded Turbo +15%, Big Turbo Kit +25%, ECU tune +5%); fuel tanks make a tank last longer
(Extended +25%, Long Range +50%). The mod changes the game's own `fuelUsageMultiplier`. Some game modes don't use fuel;
the header says so.

Everything saves for each sled in `Sledders\UserData\SledTuner\<sled name>.cfg`.

## How horsepower works

The game doesn't store horsepower. Each sled gets a **stock rating** (guessed from its name, e.g. 850 → 165 hp, and adjustable with the −5/+5 buttons in the header). The mod then scales the game's power values by `tuned hp ÷ stock hp`. Adding 50 hp to a 165 hp sled raises the game's power values by about 30%.

RPM works the same way: each sled has a stock RPM rating (e.g. 850 → 8150 rpm, adjustable with −50/+50). The header shows **stock rpm → tuned rpm (+gain)** from your parts and the Top speed / RPM slider, and the game's RPM and top-speed values are scaled by `tuned rpm ÷ stock rpm`.

If the mod can't find matching values in the game, the header says so: horsepower or RPM turns grey with **"not found in game"**, and a red line lists any missing handling categories (grip, steering, suspension). Upgrades for those won't change the sled until the matching is fixed. When everything is found, the warnings don't appear.

## Part sounds

Each sled keeps its own engine sound. Parts change it like this:

- **Turbo parts** switch on the game's turbo sounds on sleds that don't come with a turbo: the blow-off "pssh" when you
  let off the throttle, and the turbo whistle on engines the game has one for (ETEC 850, Patriot 9R). The **Big Turbo Kit**
  has a bigger blow-off than the **Upgraded Turbo**. On sleds that already have a turbo, both make the stock blow-off bigger.
- **Exhaust parts** make the engine louder (single pipe +20%, race pipe +35%) or quieter (silencer −30%).

Turn it off with **Part sounds** on the Sliders tab. If anything goes wrong with sound, the mod switches sounds off
for that sled and keeps tuning working. The last build without sounds is saved as git tag `v0.3.2`.

## Editing parts

`Sledders\UserData\SledTuner\parts.cfg` is created the first time you run the mod. Add parts or change numbers there, then restart the game. One part per line:

```
Exhaust  | Lightweight Single Pipe  | hp=8, kg=-4
Track    | Deep Powder Track        | grip=12, kg=2
```

Effects: `hp`, `rpm`, `kg`, `grip`, `steer`, `susp`, `speed` (the last four are percent). Sound: `turbo=1` (turbo sounds)
or `turbo=2` (big turbo sounds), and `loud=` (engine volume in percent, negative for quieter). Fuel: `tank=` and `fuel=`
(percent). Clutch: `engage=` (rpm the clutch grabs at, negative = sooner), `hookup=` (percent faster rev climb) and
`feather=` (percentage points more pull at light throttle). A line like `[Engine]` starts a section; categories without one are sorted into Engine, Handling or Fuel by name. Delete the file to get the default list back.

## How it finds the stats

The mod doesn't know Sledders' code ahead of time. It finds your sled (the physics object nearest the camera, preferring names like "sled" or "snowmobile"). Then it reads the saved settings on the sled's scripts and groups them by name: `torque` and `power` go under Power, `grip` and `traction` under Grip, and so on. If it picks the wrong object, use **Prev / Next / Rescan**. If it misses values, press **Dump fields** and send over the file from `UserData\SledTuner`.

## Setup (once the game is installed)

1. Install **MelonLoader** into Sledders (MelonLoader installer → pick `Sledders.exe`). Run the game once, then close it.
2. Install the **.NET SDK 8** (or newer) from https://dotnet.microsoft.com/download.
3. Build (from this folder):

   ```powershell
   dotnet build -c Release
   ```

   If the game isn't in the default Steam folder, add `-p:GamePath="D:\path\to\Sledders"`.
   The build copies `SledTuner.dll` into `Sledders\Mods` automatically.
4. Start the game, get on a sled, and press **F8**.

## Working from two PCs

The source lives in a private GitHub repo. On a new PC:

1. Install Git, the .NET 8 SDK, Sledders, and MelonLoader (run the game once afterwards).
2. Clone the repo: `git clone https://github.com/<your-account>/SledTuner.git`
3. Build as above (add `-p:GamePath=...` if Sledders is on another drive).

Before starting work on either PC, run `git pull` to get the latest changes. When you're done, commit and `git push`.
Your per-sled saves and `parts.cfg` live in each PC's `Sledders\UserData\SledTuner` folder and are **not** synced.

**Claude conversation history** is kept in `claude-history` so nothing is lost between PCs:

- Before you commit and push, save the latest conversation into the repo:
  `powershell -ExecutionPolicy Bypass -File claude-history\save.ps1`
- After `git pull` on the other PC, put it where Claude finds it, then pick it up with `claude --resume` in the
  project folder: `powershell -ExecutionPolicy Bypass -File claude-history\restore.ps1`

Both scripts assume Claude is opened in the folder that holds this repo (e.g. `C:\Sledders Tuner Mod`). If it's somewhere
else, add `-ProjectPath "D:\path\to\that folder"`. `restore.ps1` never overwrites a newer conversation on that PC.
`CLAUDE.md` has the detailed notes on how the mod works and what we learned about Sledders.

## Known limits

- Written for **Mono** Unity games. If Sledders' folder has `GameAssembly.dll` and no `Sledders_Data\Managed\Assembly-CSharp.dll`, it's an IL2CPP build and the scanner needs changing.
- If the game's data folder isn't called `Sledders_Data`, build with `-p:DataFolder="Whatever_Data"`.
- Parts have no pictures yet (text buttons only).
- Single-player only. Don't use it in online lobbies.
