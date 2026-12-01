using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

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
        public readonly List<Part> Parts = new List<Part>();
    }

    /// <summary>Totals for every part fitted on a sled.</summary>
    public struct PartTotals
    {
        public float Hp, Rpm, Kg, GripPct, SteerPct, SuspPct, SpeedPct, LoudPct;
        public int Turbo;

        public void Add(Part p)
        {
            Hp += p.Hp; Rpm += p.Rpm; Kg += p.Kg; GripPct += p.GripPct;
            SteerPct += p.SteerPct; SuspPct += p.SuspPct; SpeedPct += p.SpeedPct;
            LoudPct += p.LoudPct;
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
# Every category automatically gets a 'Stock' option first. Categories show in this order.

Exhaust  | Lightweight Single Pipe    | hp=8, rpm=100, kg=-4, loud=20
Exhaust  | High-Flow Race Pipe        | hp=10, rpm=150, kg=-3, loud=35
Exhaust  | Slip-On Silencer           | hp=3, kg=-2, loud=-30

Intake   | Open Air Intake            | hp=3
Intake   | Ram Air Intake             | hp=4, kg=-1

Reeds    | Carbon Fiber Reeds         | hp=4, rpm=100
Reeds    | Performance Reed Cage      | hp=3

Clutch   | Sport Clutch Kit           | rpm=150
Clutch   | Mountain Clutch Kit        | rpm=200, grip=1
Clutch   | Race Clutch Kit            | rpm=300

Tune / Turbo | Stage 1 ECU Tune       | hp=12, rpm=200
Tune / Turbo | Upgraded Turbo         | hp=70, kg=12, turbo=1
Tune / Turbo | Big Turbo Kit          | hp=85, kg=14, turbo=2

Track    | Deep Powder Track          | grip=12, kg=2
Track    | Trail Track                | grip=8, steer=3
Track    | Studded Ice Track          | grip=15, kg=3

Skis     | Wide Mountain Skis         | steer=8, grip=1
Skis     | Sharp Carving Skis         | steer=5, grip=2

Shocks   | Adjustable Sport Shocks    | susp=10
Shocks   | Long-Travel Shocks         | susp=15
Shocks   | Race Shocks                | susp=18, kg=-1
";

        public static List<PartCategory> LoadOrCreate(string dir, Action<string> warn)
        {
            string path = Path.Combine(dir, "parts.cfg");
            try
            {
                if (!File.Exists(path)) File.WriteAllText(path, DefaultFile);
                return Parse(File.ReadAllLines(path), warn);
            }
            catch (Exception ex)
            {
                warn("Could not read parts.cfg, using built-in list: " + ex.Message);
                return Parse(DefaultFile.Split('\n'), warn);
            }
        }

        public static List<PartCategory> Parse(string[] lines, Action<string> warn)
        {
            var cats = new List<PartCategory>();
            var byName = new Dictionary<string, PartCategory>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                var cols = line.Split('|');
                if (cols.Length < 2) { warn("parts.cfg line " + (i + 1) + " ignored (needs Category | Name)"); continue; }

                string catName = cols[0].Trim();
                PartCategory cat;
                if (!byName.TryGetValue(catName, out cat))
                {
                    cat = new PartCategory { Name = catName };
                    cat.Parts.Add(new Part { Name = "Stock", IsStock = true });
                    byName[catName] = cat;
                    cats.Add(cat);
                }

                var part = new Part { Name = cols[1].Trim() };
                bool soundSet = false;
                if (cols.Length >= 3)
                {
                    foreach (var eff in cols[2].Split(','))
                    {
                        var kv = eff.Split('=');
                        if (kv.Length != 2) continue;
                        float v;
                        if (!float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                        switch (kv[0].Trim().ToLowerInvariant())
                        {
                            case "hp": part.Hp = v; break;
                            case "rpm": part.Rpm = v; break;
                            case "kg": part.Kg = v; break;
                            case "grip": part.GripPct = v; break;
                            case "steer": part.SteerPct = v; break;
                            case "susp": part.SuspPct = v; break;
                            case "speed": part.SpeedPct = v; break;
                            case "turbo": part.Turbo = Math.Max(0, Math.Min(2, (int)Math.Round(v))); soundSet = true; break;
                            case "loud": part.LoudPct = v; soundSet = true; break;
                            default: warn("parts.cfg line " + (i + 1) + ": unknown effect '" + kv[0].Trim() + "'"); break;
                        }
                    }
                }
                // parts.cfg files written before 0.4.0 have no sound settings; give the default parts theirs.
                if (!soundSet) DefaultSound(part);
                cat.Parts.Add(part);
            }
            return cats;
        }

        static void DefaultSound(Part p)
        {
            switch (p.Name.ToLowerInvariant())
            {
                case "upgraded turbo": p.Turbo = 1; break;
                case "big turbo kit": p.Turbo = 2; break;
                case "lightweight single pipe": p.LoudPct = 20f; break;
                case "high-flow race pipe": p.LoudPct = 35f; break;
                case "slip-on silencer": p.LoudPct = -30f; break;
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
