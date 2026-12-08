using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SledTuner
{
    /// <summary>Everything chosen for one sled, saved as a small text file in UserData/SledTuner.</summary>
    public class TuneProfile
    {
        /// <summary>Slider multipliers (Power is not used here: power comes from horsepower).</summary>
        public readonly Dictionary<StatCategory, float> Mult = new Dictionary<StatCategory, float>();
        public float WeightMult = 1f;
        /// <summary>Per-field multipliers from the Advanced section; these replace the category value for that field.</summary>
        public readonly Dictionary<string, float> Overrides = new Dictionary<string, float>();

        /// <summary>The sled's stock horsepower rating. 0 = not set yet (a guess is filled in on load).</summary>
        public float StockHp;
        /// <summary>The sled's stock max RPM rating. 0 = not set yet (a guess is filled in on load).</summary>
        public float StockRpm;
        /// <summary>Horsepower from the Extra power slider, on top of parts.</summary>
        public float ExtraHp;
        /// <summary>Clutch sliders, on top of clutch parts: grab point in rpm (negative = sooner), rev climb in percent,
        /// light-throttle pull in percentage points.</summary>
        public float ClutchEngage, ClutchHookup, ClutchFeather;
        /// <summary>Fitted part name per category. Missing = stock.</summary>
        public readonly Dictionary<string, string> Parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Wear and tear: part condition in percent (WearEngine=87.5 ...) and WearKm. Not touched by ResetAll.</summary>
        public readonly Dictionary<string, float> Wear = new Dictionary<string, float>();
        /// <summary>Lights: headlight brightness, reach and beam width (1 = stock), aim in degrees (+ = up); the helmet light
        /// (on/off) and its brightness, reach and width (1 = normal).</summary>
        public float LightBright = 1f, LightReach = 1f, LightWidth = 1f, LightAim, HelmetBright = 1f, HelmetReach = 1f, HelmetWidth = 1f;
        public bool Helmet;

        public TuneProfile()
        {
            foreach (var c in Categories.All) Mult[c] = 1f;
        }

        public float Get(StatCategory c)
        {
            float v;
            return Mult.TryGetValue(c, out v) ? v : 1f;
        }

        /// <summary>Back to stock, but keeps the sled's horsepower rating.</summary>
        public void ResetAll()
        {
            foreach (var c in Categories.All) Mult[c] = 1f;
            WeightMult = 1f;
            ExtraHp = 0f;
            ClutchEngage = ClutchHookup = ClutchFeather = 0f;
            Overrides.Clear();
            Parts.Clear();
            ResetLights();
        }

        public void ResetLights()
        {
            LightBright = LightReach = LightWidth = HelmetBright = HelmetReach = HelmetWidth = 1f;
            LightAim = 0f;
            Helmet = false;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string FileFor(string dir, string sledName)
        {
            var sb = new StringBuilder();
            foreach (char c in sledName)
                sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
            return Path.Combine(dir, sb.ToString().Trim() + ".cfg");
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var lines = new List<string> { "# Sled Tuner settings. Multipliers: 1 = stock, 1.5 = +50%." };
            lines.Add("StockHp=" + StockHp.ToString("0.#", Inv));
            lines.Add("StockRpm=" + StockRpm.ToString("0", Inv));
            lines.Add("ExtraHp=" + ExtraHp.ToString("0.#", Inv));
            lines.Add("ClutchEngage=" + ClutchEngage.ToString("0", Inv));
            lines.Add("ClutchHookup=" + ClutchHookup.ToString("0", Inv));
            lines.Add("ClutchFeather=" + ClutchFeather.ToString("0", Inv));
            foreach (var c in Categories.All)
                if (c != StatCategory.Power)
                    lines.Add(c + "=" + Get(c).ToString("0.###", Inv));
            lines.Add("Weight=" + WeightMult.ToString("0.###", Inv));
            lines.Add("LightBright=" + LightBright.ToString("0.##", Inv));
            lines.Add("LightReach=" + LightReach.ToString("0.##", Inv));
            lines.Add("LightWidth=" + LightWidth.ToString("0.##", Inv));
            lines.Add("LightAim=" + LightAim.ToString("0.#", Inv));
            lines.Add("Helmet=" + (Helmet ? "1" : "0"));
            lines.Add("HelmetBright=" + HelmetBright.ToString("0.##", Inv));
            lines.Add("HelmetReach=" + HelmetReach.ToString("0.##", Inv));
            lines.Add("HelmetWidth=" + HelmetWidth.ToString("0.##", Inv));
            foreach (var kv in Parts)
                lines.Add("part:" + kv.Key + "=" + kv.Value);
            foreach (var kv in Wear)
                lines.Add(kv.Key + "=" + kv.Value.ToString("0.#", Inv));
            foreach (var kv in Overrides)
                lines.Add("field:" + kv.Key + "=" + kv.Value.ToString("0.###", Inv));
            File.WriteAllLines(path, lines.ToArray());
        }

        public static TuneProfile Load(string path)
        {
            var p = new TuneProfile();
            if (!File.Exists(path)) return p;

            foreach (var raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                if (line.StartsWith("part:"))
                {
                    // part:Tune / Turbo=Bolt-on Turbo Kit  (part names may not contain '=')
                    int peq = line.IndexOf('=');
                    if (peq > 5) p.Parts[line.Substring(5, peq - 5)] = line.Substring(peq + 1);
                    continue;
                }

                int eq = line.LastIndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq);
                float val;
                if (!float.TryParse(line.Substring(eq + 1), NumberStyles.Float, Inv, out val)) continue;

                if (key.StartsWith("field:")) p.Overrides[key.Substring(6)] = val;
                else if (key == "Weight") p.WeightMult = val;
                else if (key == "StockHp") p.StockHp = val;
                else if (key == "StockRpm") p.StockRpm = val;
                else if (key == "ExtraHp") p.ExtraHp = val;
                else if (key == "ClutchEngage") p.ClutchEngage = val;
                else if (key == "ClutchHookup") p.ClutchHookup = val;
                else if (key == "ClutchFeather") p.ClutchFeather = val;
                else if (key == "LightBright") p.LightBright = Clamp(val, 0.25f, 4f);
                else if (key == "LightReach") p.LightReach = Clamp(val, 0.25f, 4f);
                else if (key == "LightWidth") p.LightWidth = Clamp(val, 0.25f, 3f);
                else if (key == "LightAim") p.LightAim = Clamp(val, -20f, 20f);
                else if (key == "Helmet") p.Helmet = val >= 0.5f;
                else if (key == "HelmetBright") p.HelmetBright = Clamp(val, 0.25f, 4f);
                else if (key == "HelmetReach") p.HelmetReach = Clamp(val, 0.25f, 4f);
                else if (key == "HelmetWidth") p.HelmetWidth = Clamp(val, 0.25f, 3f);
                else if (key.StartsWith("Wear", StringComparison.Ordinal)) p.Wear[key] = val;
                else
                {
                    try { p.Mult[(StatCategory)Enum.Parse(typeof(StatCategory), key)] = val; }
                    catch { /* unknown key from a newer/older version */ }
                }
            }
            return p;
        }

        static float Clamp(float v, float min, float max) { return v < min ? min : v > max ? max : v; }
    }
}
