# Sled Tuner

A tuning mod for **Sledders**: fit parts, tune handling and the clutch, time your runs, and compare your build
against stock with one key. Single-player only.

## Install

1. Install **MelonLoader 0.7** or newer into Sledders: run the
   [MelonLoader installer](https://github.com/LavaGang/MelonLoader/releases), pick `Sledders.exe`
   (Steam → Sledders → Manage → Browse local files), and install. Start the game once, then close it.
2. Download `SledTuner-x.y.z.zip` from the [Releases page](https://github.com/Sutekh285/SledTuner/releases) and put
   `SledTuner.dll` in `Sledders\Mods`.
3. Start the game, get on a sled and press **F8**.

**Update:** replace `SledTuner.dll` in `Sledders\Mods`. Your saved builds are kept.
**Uninstall:** delete `Sledders\Mods\SledTuner.dll`. Saves live in `Sledders\UserData\SledTuner`; delete that folder
too to remove everything. The game's own files are never changed, so the sleds go back to stock.

## Controls

| Key | What it does |
|-----|--------------|
| **F8** | Open or close the tuning panel |
| **F9** | Switch the sled between stock and your build |

## The panel

A yellow title strip shows the sled and a **TUNED · F9** badge (click it, or press F9, to switch to stock and back).
Drag the strip to move the panel. Every tab has **Reset to stock** at the bottom.

**Parts**
- Four cards at the top: **horsepower**, **weight**, **hp per 100 kg** and where the **clutch grabs**, each against stock.
- **Extra power** slider, in horsepower (−50 to +300 hp), added on top of your parts.
- **Builds** that set every part in one click: Stock, Bolt-ons, Handling, Turbo, Full build.
- Parts in three sections: **Engine** (exhaust, tune/turbo, intake, reeds, clutch), **Handling** (track, skis, shocks) and
  **Fuel** (fuel tank). Each part's options sit in one row, with what they do, e.g. `Lightweight Single Pipe / +8 hp, -4 kg`.

**Tuning**: grip, steering, suspension, top speed/RPM and weight sliders, plus the **clutch** (engagement, hook-up,
light-throttle pull). Part bonuses stack on top of these. **Advanced** gives any single value its own slider.

**Wear** (off by default; switch it on here or in Settings): your sled's parts wear out as you ride.
- **Engine**: wears with time at high revs. A tired engine loses up to 15% power.
- **Drive belt**: wears with hard launches and spinning in deep snow. A worn belt grabs later and slips on hard pulls.
- **Spark plugs**: foul with idling and bogging. Dirty plugs misfire, with short power cuts.
- **Shocks**: wear with hard landings. Worn shocks go soft and bottom out.
- **Turbo** (sleds with one): wears with time on boost. A worn turbo makes less boost and power.
- **Engine heat**: builds with revs and cools with speed. It wears everything faster, and above 90% the engine cuts
  power until it cools.

**Breakdowns** come without warning once a part is badly worn, more likely under load and when hot:
- **Blown turbo** (turbo under 25%, after its seals start leaking light smoke): a loud hiss and a cloud of smoke, no
  boost (and no blow-off when you let off), and less power than stock until you replace it. It keeps smoking while it runs.
- **Snapped belt** (belt under 20%): a puff of burnt smoke and no drive at all, the engine just revs. Replace the belt.
- **Overheating** shows as white steam.

Tuned sleds wear faster. A short message at the top of the screen warns you when a part gets to half and to a quarter.
A **Wear speed** slider (x0.25 to x3) sets how fast it all happens. Condition and distance are saved per sled.

**Repairs: garage and trailside**
- **In the garage**: when you take a sled out of the game's garage, you can **Replace** any part (or **Replace all**) for
  the next 2 minutes, as long as you stay near where it spawned. The garage also packs your spares.
- **On the trail**: stop and use **Fix with spare**. It needs the **tool roll** and one spare, and takes a while (a bar at
  the top counts down; moving cancels it and keeps the spare):
  - spare belt: 30 s, belt back to new (also fixes a snapped belt)
  - spark plug set: 15 s, plugs back to new
  - turbo seal kit: 45 s, a worn turbo back to 60% (a blown turbo needs the garage)
- **Garage only**: the engine, shocks and a blown turbo.
- **Spares in the tunnel bag**: set how many of each the garage packs (tool roll, up to 2 belts, 3 plug sets, 2 seal
  kits). They add weight in the middle of the tunnel, just behind the seat, where riders strap them: tool roll
  3 kg, belt 2 kg, plug set 0.5 kg, seal kit 1 kg. A new sled carries the tool roll, a
  belt and a plug set.

**Lights**: upgrades for night riding, saved per sled.
- **Headlight**: brightness, reach, beam width and aim (up or down) for the sled's own headlight.
- **Helmet light**: a light on the rider's helmet that comes on with the headlight and turns with your head, with its
  own brightness, reach and width. There's no lamp model, just the light.
- **F9** stock mode puts the headlight back to stock and turns the helmet light off. **Lights to stock** resets this tab.

**Timer**: best times for Stock and Tuned on this sled, recent runs, km/h or mph.

**Settings**: part sounds, the boost gauge, the sled's stock hp/RPM rating, and troubleshooting (wrong sled, Dump fields,
and **What's changing**: every value the mod edits on the sled, e.g. `EngineController.maxTorque: 450 → 580 x1.29 (+29%)`).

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
  the mod's own round gauge. A **Size** slider is on the Settings tab.
  Boost comes from the game's own turbo; the psi number is scaled to the turbo (stock about 9 psi, Big Turbo Kit 14–15).
  Drag it while the F8 panel is open to move it.

## Fuel

Turbo parts burn more fuel (Upgraded Turbo +15%, Big Turbo Kit +25%, ECU tune +5%); fuel tanks make a tank last longer
(Extended +25%, Long Range +50%). The mod changes the game's own `fuelUsageMultiplier`. Some game modes don't use fuel;
the Parts tab says so.

Everything saves for each sled in `Sledders\UserData\SledTuner\<sled name>.cfg`.

## How horsepower works

The game doesn't store horsepower. Each sled gets a **stock rating** (guessed from its name, e.g. 850 → 165 hp, and adjustable with the −5/+5 buttons on the Settings tab). The mod then scales the game's power values by `tuned hp ÷ stock hp`. Adding 50 hp to a 165 hp sled raises the game's power values by about 30%.

RPM works the same way: each sled has a stock RPM rating (e.g. 850 → 8150 rpm, adjustable with −50/+50 on the Settings tab). The Parts tab shows **stock rpm → tuned rpm (+gain)** from your parts and the Top speed / RPM slider, and the game's RPM and top-speed values are scaled by `tuned rpm ÷ stock rpm`.

If the mod can't find matching values in the game, the Parts tab says so: horsepower or RPM turns grey with **"not found in game"**, and a red line lists any missing handling categories (grip, steering, suspension). Upgrades for those won't change the sled until the matching is fixed. When everything is found, the warnings don't appear.

## Part sounds

Each sled keeps its own engine sound. Parts change it like this:

- **Turbo parts** switch on the game's turbo sounds on sleds that don't come with a turbo: the blow-off "pssh" when you
  let off the throttle, and the turbo whistle on engines the game has one for (ETEC 850, Patriot 9R). The **Big Turbo Kit**
  has a bigger blow-off than the **Upgraded Turbo**. On sleds that already have a turbo, both make the stock blow-off bigger.
- **Exhaust parts** make the engine louder (single pipe +20%, race pipe +35%) or quieter (silencer −30%).

Turn it off with **Part sounds** on the Settings tab. If anything goes wrong with sound, the mod switches sounds off
for that sled and keeps tuning working.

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

## Problems and bug reports

Open an [issue](https://github.com/Sutekh285/SledTuner/issues) with the sled name and what happened, and attach
`Sledders\MelonLoader\Latest.log`. For sound or turbo problems, tick **Detailed log** on the Settings tab first,
reproduce it, then send the log.

## mod.io fix

Sled Tuner also fixes a bug in the game's built-in **mod.io** browser where every mod download fails with
"The parameter is incorrect". With Sled Tuner installed, mod.io installs work again. Nothing to set up.

## Known limits

- Parts have no pictures yet (text buttons only).
- Single-player only. Don't use it in online lobbies.

## License

[MIT](LICENSE) © Sutekh285. Building it yourself: see [DEVELOPING.md](DEVELOPING.md).

Sled Tuner is a fan-made mod. It isn't made or supported by Hanki Games.
