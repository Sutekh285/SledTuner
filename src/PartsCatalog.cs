using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SledTuner
{
    /// <summary>One bolt-on part. Percentages add to that category's multiplier (grip=10 means +10% grip).</summary>
    public class Part
    {
        public string Name;
        public float Hp, Rpm, Kg, GripPct, SteerPct, SuspPct, SpeedPct;
        /// <summary>Sound: 1 = turbo sounds, 2 = big turbo sounds. LoudPct = engine volume change in percent.</summary>
        public int Turbo;
        public float LoudPct;
        /// <summary>Fuel: FuelPct = how much more fuel the engine burns, TankPct = how much bigger the tank is (percent).</summary>
        public float FuelPct, TankPct;
        /// <summary>Clutch: Engage = rpm the grab point moves (negative = sooner), HookupPct = faster rev climb,
        /// FeatherPct = percentage points more drive at light throttle.</summary>
        public float Engage, HookupPct, FeatherPct;
        public bool IsStock;

        /// <summary>"Lightweight Single Pipe (+8 hp, -4 kg)"</summary>
        public string ButtonLabel()
        {
            var bits = Effects();
            return bits.Count == 0 ? Name : Name + "  (" + string.Join(", ", bits.ToArray()) + ")";
        }

        public List<string> Effects()
        {
            var bits = new List<string>();
            if (Hp != 0) bits.Add(Signed(Hp) + " hp");
            if (Rpm != 0) bits.Add(Signed(Rpm) + " rpm");
            if (Kg != 0) bits.Add(Signed(Kg) + " kg");
            if (GripPct != 0) bits.Add("grip " + Signed(GripPct) + "%");
            if (SteerPct != 0) bits.Add("steer " + Signed(SteerPct) + "%");
            if (SuspPct != 0) bits.Add("susp " + Signed(SuspPct) + "%");
            if (SpeedPct != 0) bits.Add("rpm/speed " + Signed(SpeedPct) + "%");
            if (Engage < 0) bits.Add("grabs " + Signed(-Engage).TrimStart('+') + " rpm sooner");
            else if (Engage > 0) bits.Add("grabs " + Signed(Engage).TrimStart('+') + " rpm later");
            if (HookupPct != 0) bits.Add("hook-up " + Signed(HookupPct) + "%");
            if (FeatherPct != 0) bits.Add("light-throttle pull " + Signed(FeatherPct) + "%");
            if (TankPct != 0) bits.Add("tank " + Signed(TankPct) + "%");
            if (FuelPct != 0) bits.Add("fuel use " + Signed(FuelPct) + "%");
            if (Turbo >= 2) bits.Add("big turbo sound");
            else if (Turbo == 1) bits.Add("turbo sound");
            if (LoudPct > 0) bits.Add(Signed(LoudPct) + "% louder");
            else if (LoudPct < 0) bits.Add(Signed(-LoudPct).TrimStart('+') + "% quieter");
            return bits;
        }

        static string Signed(float v)
        {
            return (v > 0 ? "+" : "") + v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    public class PartCategory
    {
        public string Name;
        /// <summary>Which section of the Parts tab it shows in (Engine, Handling, Fuel...).</summary>
        public string Section;
        public readonly List<Part> Parts = new List<Part>();
    }

    /// <summary>Totals for every part fitted on a sled.</summary>
    public struct PartTotals
    {
        public float Hp, Rpm, Kg, GripPct, SteerPct, SuspPct, SpeedPct, LoudPct, FuelPct, TankPct;
        public float Engage, HookupPct, FeatherPct;
        public int Turbo;

        public void Add(Part p)
        {
            Hp += p.Hp; Rpm += p.Rpm; Kg += p.Kg; GripPct += p.GripPct;
            SteerPct += p.SteerPct; SuspPct += p.SuspPct; SpeedPct += p.SpeedPct;
            LoudPct += p.LoudPct; FuelPct += p.FuelPct; TankPct += p.TankPct;
            Engage += p.Engage; HookupPct += p.HookupPct; FeatherPct += p.FeatherPct;
            if (p.Turbo > Turbo) Turbo = p.Turbo;
        }
    }

    /// <summary>
    /// The parts list. It lives in UserData/SledTuner/parts.cfg so you can add parts or change
    /// numbers without rebuilding the mod. Delete that file to get the defaults back.
    /// </summary>
    public static class PartsCatalog
    {
        public const string DefaultFile =
@"# Sled Tuner parts list. Edit freely, then restart the game.
# Format:   Category | Part name | effects
# Effects:  hp=  rpm=  kg=  grip=  steer=  susp=  speed=   (grip/steer/susp/speed are percent)
# Sound:    turbo=1 (turbo sounds) or turbo=2 (big turbo sounds),  loud=  (engine volume, percent; negative = quieter)
# Fuel:     tank=  (bigger tank, percent)   fuel=  (burns more fuel, percent)
# Clutch:   engage=  (rpm the clutch grabs at; negative = sooner)   hookup=  (revs climb faster, percent)
#           feather=  (more pull at light throttle, percentage points)
# A line like [Engine] starts a section on the Parts tab. Every category automatically gets a 'Stock' option first.

[Engine]
Exhaust  | Lightweight Single Pipe    | hp=8, rpm=100, kg=-4, loud=20
Exhaust  | High-Flow Race Pipe        | hp=10, rpm=150, kg=-3, loud=35
Exhaust  | Slip-On Silencer           | hp=3, kg=-2, loud=-30

Tune / Turbo | Stage 1 ECU Tune       | hp=12, rpm=200, fuel=5
Tune / Turbo | Upgraded Turbo         | hp=50, kg=12, turbo=1, fuel=15
Tune / Turbo | Big Turbo Kit          | hp=70, kg=14, turbo=2, fuel=25

Intake   | Open Air Intake            | hp=3
Intake   | Ram Air Intake             | hp=4, kg=-1

Reeds    | Carbon Fiber Reeds         | hp=4, rpm=100
Reeds    | Performance Reed Cage      | hp=3

Clutch   | Sport Clutch Kit           | rpm=150, engage=-300, hookup=15
Clutch   | Mountain Clutch Kit        | rpm=200, grip=1, engage=-500, hookup=20, feather=10
Clutch   | Race Clutch Kit            | rpm=300, engage=-700, hookup=40

[Handling]
Track    | Deep Powder Track          | grip=12, kg=2
Track    | Trail Track                | grip=8, steer=3
Track    | Studded Ice Track          | grip=15, kg=3

Skis     | Wide Mountain Skis         | steer=8, grip=1
Skis     | Sharp Carving Skis         | steer=5, grip=2

Shocks   | Adjustable Sport Shocks    | susp=10
Shocks   | Long-Travel Shocks         | susp=15
Shocks   | Race Shocks                | susp=18, kg=-1

[Fuel]
Fuel Tank | Extended Fuel Tank        | tank=25, kg=5
Fuel Tank | Long Range Tank           | tank=50, kg=10
";

        const string FuelTankBlock =
@"
[Fuel]
Fuel Tank | Extended Fuel Tank        | tank=25, kg=5
Fuel Tank | Long Range Tank           | tank=50, kg=10
";

        // Display order. Categories not listed here keep the order they have in parts.cfg, after these.
        static readonly string[] SectionOrder = { "Engine", "Handling", "Fuel" };
        static readonly string[] CategoryOrder =
            { "Exhaust", "Tune / Turbo", "Intake", "Reeds", "Clutch", "Track", "Skis", "Shocks", "Fuel Tank" };

        static string DefaultSection(string category)
        {
            switch (category.ToLowerInvariant())
            {
                case "exhaust": case "tune / turbo": case "intake": case "reeds": case "clutch": return "Engine";
                case "track": case "skis": case "shocks": return "Handling";
                case "fuel tank": return "Fuel";
                default: return "Other";
            }
        }

        public static List<PartCategory> LoadOrCreate(string dir, Action<string> warn)
        {
            string path = Path.Combine(dir, "parts.cfg");
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, DefaultFile);
                UpdateOldDefaults(path, warn);
                var cats = Parse(File.ReadAllLines(path), warn);
                // parts.cfg files from before 0.5.0 have no fuel tanks; add them once.
                if (!cats.Any(c => c.Name.Equals("Fuel Tank", StringComparison.OrdinalIgnoreCase)))
                {
                    File.AppendAllText(path, FuelTankBlock);
                    cats = Parse(File.ReadAllLines(path), warn);
                }
                return cats;
            }
            catch (Exception ex)
            {
                warn("Could not read parts.cfg, using built-in list: " + ex.Message);
                return Parse(DefaultFile.Split('\n'), warn);
            }
        }

        /// <summary>
        /// Default parts that changed: 0.6.6 lowered the turbos (Upgraded 70 -> 50 hp, Big 85 -> 70 hp) and 0.6.7 gave
        /// the clutch kits real clutch effects. parts.cfg files still holding an old default line get the new one;
        /// lines the player has edited are left alone.
        /// </summary>
        static void UpdateOldDefaults(string path, Action<string> warn)
        {
            var old = new[]
            {
                new[] { "Upgraded Turbo", "hp=70, kg=12, turbo=1, fuel=15", "hp=50, kg=12, turbo=1, fuel=15" },
                new[] { "Big Turbo Kit", "hp=85, kg=14, turbo=2, fuel=25", "hp=70, kg=14, turbo=2, fuel=25" },
                new[] { "Sport Clutch Kit", "rpm=150", "rpm=150, engage=-300, hookup=15" },
                new[] { "Mountain Clutch Kit", "rpm=200, grip=1", "rpm=200, grip=1, engage=-500, hookup=20, feather=10" },
                new[] { "Race Clutch Kit", "rpm=300", "rpm=300, engage=-700, hookup=40" },
            };
            var lines = File.ReadAllLines(path);
            bool changed = false;
            for (int i = 0; i < lines.Length; i++)
            {
                var cols = lines[i].Split('|');
                if (cols.Length != 3) continue;
                foreach (var o in old)
                {
                    if (cols[1].Trim() != o[0] || cols[2].Trim() != o[1]) continue;
                    lines[i] = cols[0] + "|" + cols[1] + "| " + o[2];
                    changed = true;
                    warn("parts.cfg: " + o[0] + " updated to the new default (" + o[2] + ").");
                }
            }
            if (changed) File.WriteAllLines(path, lines);
        }

        public static List<PartCategory> Parse(string[] lines, Action<string> warn)
        {
            var cats = new List<PartCategory>();
            var byName = new Dictionary<string, PartCategory>(StringComparer.OrdinalIgnoreCase);
            string section = null;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    if (section.Length == 0) section = null;
                    continue;
                }

                var cols = line.Split('|');
                if (cols.Length < 2) { warn("parts.cfg line " + (i + 1) + " ignored (needs Category | Name)"); continue; }

                string catName = cols[0].Trim();
                PartCategory cat;
                if (!byName.TryGetValue(catName, out cat))
                {
                    cat = new PartCategory { Name = catName, Section = section ?? DefaultSection(catName) };
                    cat.Parts.Add(new Part { Name = "Stock", IsStock = true });
                    byName[catName] = cat;
                    cats.Add(cat);
                }

                var part = new Part { Name = cols[1].Trim() };
                var set = new HashSet<string>();
                if (cols.Length >= 3)
                {
                    foreach (var eff in cols[2].Split(','))
                    {
                        var kv = eff.Split('=');
                        if (kv.Length != 2) continue;
                        float v;
                        if (!float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                        string key = kv[0].Trim().ToLowerInvariant();
                        set.Add(key);
                        switch (key)
                        {
                            case "hp": part.Hp = v; break;
                            case "rpm": part.Rpm = v; break;
                            case "kg": part.Kg = v; break;
                            case "grip": part.GripPct = v; break;
                            case "steer": part.SteerPct = v; break;
                            case "susp": part.SuspPct = v; break;
                            case "speed": part.SpeedPct = v; break;
                            case "turbo": part.Turbo = Math.Max(0, Math.Min(2, (int)Math.Round(v))); break;
                            case "loud": part.LoudPct = v; break;
                            case "fuel": part.FuelPct = v; break;
                            case "tank": part.TankPct = v; break;
                            case "engage": part.Engage = v; break;
                            case "hookup": part.HookupPct = v; break;
                            case "feather": part.FeatherPct = v; break;
                            default: warn("parts.cfg line " + (i + 1) + ": unknown effect '" + kv[0].Trim() + "'"); break;
                        }
                    }
                }
                // Older parts.cfg files lack the newer settings; give the default parts theirs.
                DefaultExtras(part, set);
                cat.Parts.Add(part);
            }

            // Engine parts together, then handling, then fuel; within a section, the usual order.
            return cats
                .Select((c, idx) => new { c, idx })
                .OrderBy(x => Rank(SectionOrder, x.c.Section))
                .ThenBy(x => Rank(CategoryOrder, x.c.Name))
                .ThenBy(x => x.idx)
                .Select(x => x.c)
                .ToList();
        }

        static int Rank(string[] order, string name)
        {
            for (int i = 0; i < order.Length; i++)
                if (string.Equals(order[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return order.Length;
        }

        static void DefaultExtras(Part p, HashSet<string> set)
        {
            bool sound = set.Contains("turbo") || set.Contains("loud");
            switch (p.Name.ToLowerInvariant())
            {
                case "upgraded turbo":
                    if (!sound) p.Turbo = 1;
                    if (!set.Contains("fuel")) p.FuelPct = 15f;
                    break;
                case "big turbo kit":
                    if (!sound) p.Turbo = 2;
                    if (!set.Contains("fuel")) p.FuelPct = 25f;
                    break;
                case "stage 1 ecu tune":
                    if (!set.Contains("fuel")) p.FuelPct = 5f;
                    break;
                case "lightweight single pipe": if (!sound) p.LoudPct = 20f; break;
                case "high-flow race pipe": if (!sound) p.LoudPct = 35f; break;
                case "slip-on silencer": if (!sound) p.LoudPct = -30f; break;
            }
        }

        /// <summary>A starting horsepower rating guessed from the sled's name. Adjustable in the panel.</summary>
        public static float GuessStockHp(string sledName)
        {
            string n = sledName.ToLowerInvariant();
            bool turbo = n.Contains("turbo");
            if (n.Contains("850")) return turbo ? 200f : 165f;
            if (n.Contains("800")) return turbo ? 180f : 155f;
            if (n.Contains("900")) return turbo ? 180f : 130f;
            if (n.Contains("600")) return 125f;
            if (n.Contains("998") || n.Contains("1000")) return 180f;
            return turbo ? 180f : 150f;
        }

        /// <summary>A starting max-RPM rating guessed from the sled's name. Adjustable in the panel.</summary>
        public static float GuessStockRpm(string sledName)
        {
            string n = sledName.ToLowerInvariant();
            if (n.Contains("850")) return 8150f;
            if (n.Contains("800")) return 7950f;
            if (n.Contains("600")) return 8100f;
            if (n.Contains("900") || n.Contains("998") || n.Contains("1000")) return 8500f;
            return 8000f;
        }
    }
}
