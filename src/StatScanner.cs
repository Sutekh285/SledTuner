using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SledTuner
{
    public enum StatCategory
    {
        Power,
        TopSpeed,
        Grip,
        Steering,
        Suspension,
    }

    public static class Categories
    {
        public static readonly StatCategory[] All = (StatCategory[])Enum.GetValues(typeof(StatCategory));

        public static string Label(StatCategory c)
        {
            switch (c)
            {
                case StatCategory.Power: return "Power";
                case StatCategory.TopSpeed: return "Top speed / RPM";
                case StatCategory.Grip: return "Grip / traction";
                case StatCategory.Steering: return "Steering";
                case StatCategory.Suspension: return "Suspension";
                default: return c.ToString();
            }
        }

        public static string Short(StatCategory c)
        {
            switch (c)
            {
                case StatCategory.TopSpeed: return "Speed";
                case StatCategory.Suspension: return "Susp";
                default: return c.ToString();
            }
        }
    }

    /// <summary>One number on the sled that the tuner can scale.</summary>
    public class TunableStat
    {
        /// <summary>The Unity object the value lives on: the sled's script, or a preset asset it uses
        /// (used to detect when it has been destroyed).</summary>
        public UnityEngine.Object Component;
        /// <summary>The object that owns the field (the component itself, or a nested settings class).</summary>
        public object Target;
        public FieldInfo Field;
        public float Original;
        public StatCategory Category;
        /// <summary>Stable id used for saving per-field overrides.</summary>
        public string Key;
        /// <summary>Short readable name, e.g. "EngineController.maxTorque".</summary>
        public string Label;

        public bool Alive { get { return Component != null; } }

        public void Set(float value)
        {
            try { Field.SetValue(Target, value); } catch { /* component torn down mid-write */ }
        }

        public float Read()
        {
            try { return (float)Field.GetValue(Target); } catch { return Original; }
        }
    }

    /// <summary>
    /// Finds tuning values on a sled without knowing the game's code in advance:
    /// it walks every script on the sled and picks out saved float settings whose
    /// names look like power, speed, grip, steering or suspension values.
    /// </summary>
    public static class StatScanner
    {
        const BindingFlags InstanceFields =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        // Names containing these are live state (current rpm, input, timers), sound/gauge settings,
        // or rider animation, not sled tuning. Several come straight from Sledders' own field names
        // (rpmSensitivity, rpmSmoothingSpeed, leftHandDamp, bodyDamp, fresnelFadePower...).
        static readonly HashSet<string> ExcludeTokens = new HashSet<string>
        {
            "current", "cur", "input", "timer", "time", "delta", "velocity", "vel", "last", "prev",
            "previous", "debug", "normalized", "old", "temp", "tmp", "actual", "brake", "idle",
            "volume", "vol", "pitch", "audio", "sound", "sfx", "fov", "camera", "cam", "ui", "alpha", "color",
            "sensitivity", "smoothing", "threshold", "noise", "interval", "variation", "clip",
            "meter", "needle", "display", "speedometer", "text", "slider",
            "hand", "leg", "thigh", "shoulder", "body", "hopover", "head", "arm", "finger",
            "preview", "rotation", "position", "movement", "fresnel", "glow", "fade", "remote", "auto",
            "distance", "spine", "driver", "torgue",
            // Sledders multiplies power by powerEfficiency, so scaling both would double-count horsepower.
            "efficiency",
        };

        // Whole names to skip. In Sledders these are drag/resistance, not traction:
        // raising them with "grip" upgrades would slow the sled down.
        static readonly HashSet<string> ExcludeNames = new HashSet<string>
        {
            "frictionforce", "snowfrictionfactor",
            // The clutch band is tuned on its own (ClutchTuner); scaling it with RPM only delayed engagement.
            "clutchrpmmin", "clutchrpmmax",
        };

        // Scripts whose names contain these belong to the rider, sound, UI or cosmetics, not the sled's physics.
        static readonly string[] SkipTypeNameParts =
        {
            "Driver", "Animation", "Audio", "Sfx", "SFX", "Sound", "Ui", "UI", "Camera", "Preview",
            "Lod", "LOD", "Photo", "Garage", "Accessor", "Outfit", "Wrap", "Decal", "Visual",
        };

        // Checked in this order; the first category that matches wins.
        static readonly KeyValuePair<StatCategory, string[]>[] Keywords =
        {
            new KeyValuePair<StatCategory, string[]>(StatCategory.Suspension,
                new[] { "spring", "damp", "shock", "suspension", "stiff", "rebound", "compression" }),
            new KeyValuePair<StatCategory, string[]>(StatCategory.Steering,
                new[] { "steer", "turn", "handling", "carve", "skismaxangle", "skimaxangle" }),
            new KeyValuePair<StatCategory, string[]>(StatCategory.Grip,
                new[] { "grip", "traction", "friction", "lug", "bite" }),
            new KeyValuePair<StatCategory, string[]>(StatCategory.TopSpeed,
                new[] { "maxspeed", "topspeed", "speedlimit", "maxrpm", "rpm", "redline" }),
            new KeyValuePair<StatCategory, string[]>(StatCategory.Power,
                new[] { "power", "torque", "horsepower", "hp", "thrust", "accel", "driveforce",
                        "motorforce", "engineforce", "boost" }),
        };

        static readonly string[] SkipNamespaces =
        {
            "UnityEngine", "Unity.", "TMPro", "Cinemachine", "Photon", "Mirror", "FishNet",
            "Steamworks", "FMOD", "MelonLoader", "Rewired", "Ak", "AK.",
        };

        // ---- true stock values ------------------------------------------------
        // Shared preset assets (ScriptableObjects) keep the mod's changes in memory after a sled
        // despawns. Remembering each value's first-seen number stops the next scan from treating an
        // already-boosted value as stock and boosting it again.
        sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) { return ReferenceEquals(a, b); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }
        static readonly Dictionary<object, Dictionary<FieldInfo, float>> Originals =
            new Dictionary<object, Dictionary<FieldInfo, float>>(new RefEq());

        /// <summary>
        /// Finds hidden runtime copies of a known stock value (e.g. the rev limiter, copied from the sled's
        /// maxRpm at spawn). Matching by value keeps working even when the game renames its fields.
        /// </summary>
        public static List<TunableStat> FindMirrors(GameObject root, float stockValue, StatCategory category, string label)
        {
            var result = new List<TunableStat>();
            if (stockValue <= 0f) return result;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var type = mb.GetType();
                if (ShouldSkipType(type)) continue;
                for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
                {
                    foreach (var f in t.GetFields(InstanceFields))
                    {
                        if (f.FieldType != typeof(float) || f.IsInitOnly || IsSavedSetting(f)) continue;
                        float v;
                        try { v = (float)f.GetValue(mb); } catch { continue; }
                        if (float.IsNaN(v)) continue;
                        v = StockValue(mb, f, v);
                        if (Math.Abs(v - stockValue) > 0.5f) continue;

                        string path = PathFrom(root.transform, mb.transform);
                        result.Add(new TunableStat
                        {
                            Component = mb,
                            Target = mb,
                            Field = f,
                            Original = v,
                            Category = category,
                            Key = path + "/" + type.Name + "." + f.Name,
                            Label = type.Name + " " + label,
                        });
                    }
                }
            }
            return result;
        }

        static float StockValue(object target, FieldInfo f, float current)
        {
            Dictionary<FieldInfo, float> byField;
            if (!Originals.TryGetValue(target, out byField))
                Originals[target] = byField = new Dictionary<FieldInfo, float>();
            float stock;
            if (!byField.TryGetValue(f, out stock))
                byField[f] = stock = current;
            return stock;
        }

        public static List<TunableStat> Scan(GameObject root)
        {
            var result = new List<TunableStat>();
            var visited = new HashSet<object>(new RefEq());
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                var type = mb.GetType();
                if (ShouldSkipType(type)) continue;

                string path = PathFrom(root.transform, mb.transform);
                ScanObject(mb, mb, type, path + "/" + type.Name, type.Name, null, 0, result, visited);
            }
            return result;
        }

        static void ScanObject(UnityEngine.Object component, object target, Type type, string keyPrefix,
                               string labelPrefix, string parentFieldName, int depth, List<TunableStat> result,
                               HashSet<object> visited)
        {
            if (!visited.Add(target)) return; // a preset shared by several scripts is only listed once

            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(ScriptableObject) && t != typeof(object); t = t.BaseType)
            {
                foreach (var f in t.GetFields(InstanceFields))
                {
                    if (!IsSavedSetting(f)) continue;
                    string clean = CleanName(f.Name);

                    if (f.FieldType == typeof(float))
                    {
                        float v;
                        try { v = (float)f.GetValue(target); } catch { continue; }
                        if (float.IsNaN(v) || float.IsInfinity(v)) continue;
                        v = StockValue(target, f, v);
                        if (v == 0f) continue;

                        StatCategory cat;
                        if (!TryClassify(clean, out cat) &&
                            !(parentFieldName != null && TryClassify(parentFieldName + "_" + clean, out cat)))
                            continue;

                        result.Add(new TunableStat
                        {
                            Component = component,
                            Target = target,
                            Field = f,
                            Original = v,
                            Category = cat,
                            Key = keyPrefix + "." + clean,
                            Label = labelPrefix + "." + clean,
                        });
                    }
                    else if (depth < 2 && IsNestedSettingsClass(f.FieldType))
                    {
                        // e.g. a serializable "ShockSettings shock" field holding spring/damper values
                        object nested;
                        try { nested = f.GetValue(target); } catch { continue; }
                        if (nested == null) continue;
                        ScanObject(component, nested, f.FieldType, keyPrefix + "." + clean,
                                   labelPrefix + "." + clean, clean, depth + 1, result, visited);
                    }
                    else if (depth < 2 && typeof(ScriptableObject).IsAssignableFrom(f.FieldType) && !ShouldSkipType(f.FieldType))
                    {
                        // e.g. a grip or friction preset asset referenced by the track script
                        ScriptableObject so;
                        try { so = f.GetValue(target) as ScriptableObject; } catch { continue; }
                        if (so == null) continue;
                        ScanObject(so, so, so.GetType(), keyPrefix + "." + clean,
                                   labelPrefix + "." + clean, clean, depth + 1, result, visited);
                    }
                }
            }
        }

        public static bool TryClassify(string fieldName, out StatCategory category)
        {
            category = StatCategory.Power;
            var tokens = Tokens(fieldName);
            foreach (var tok in tokens)
                if (ExcludeTokens.Contains(tok)) return false;

            string joined = string.Concat(tokens.ToArray());
            if (ExcludeNames.Contains(joined)) return false;
            foreach (var pair in Keywords)
            {
                foreach (var kw in pair.Value)
                {
                    // Short keywords (hp, rpm, lug) must be a whole word; longer ones can be part of one.
                    bool hit = kw.Length >= 4 ? joined.Contains(kw) : tokens.Contains(kw);
                    if (hit) { category = pair.Key; return true; }
                }
            }
            return false;
        }

        /// <summary>Public or [SerializeField] and not [NonSerialized]: i.e. a value set in the editor, not runtime state.</summary>
        public static bool IsSavedSetting(FieldInfo f)
        {
            if (f.IsStatic || f.IsLiteral || f.IsInitOnly || f.IsNotSerialized) return false;
            return f.IsPublic || f.IsDefined(typeof(SerializeField), true);
        }

        static bool IsNestedSettingsClass(Type t)
        {
            return t.IsClass && t != typeof(string) && !t.IsArray &&
                   !typeof(UnityEngine.Object).IsAssignableFrom(t) &&
                   !(t.IsGenericType) &&
                   t.IsDefined(typeof(SerializableAttribute), false) &&
                   !ShouldSkipType(t);
        }

        public static bool ShouldSkipType(Type t)
        {
            string ns = t.Namespace ?? "";
            string asm = t.Assembly.GetName().Name ?? "";
            foreach (var s in SkipNamespaces)
                if (ns.StartsWith(s, StringComparison.Ordinal) || asm.StartsWith(s, StringComparison.Ordinal))
                    return true;
            foreach (var part in SkipTypeNameParts)
                if (t.Name.Contains(part)) return true;
            return false;
        }

        /// <summary>"&lt;MaxTorque&gt;k__BackingField" -> "MaxTorque", "m_enginePower" -> "m_enginePower".</summary>
        public static string CleanName(string name)
        {
            if (name.StartsWith("<", StringComparison.Ordinal))
            {
                int end = name.IndexOf('>');
                if (end > 1) return name.Substring(1, end - 1);
            }
            return name;
        }

        /// <summary>Splits "maxEngineRPM_2" into ["max", "engine", "rpm", "2"].</summary>
        public static List<string> Tokens(string name)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (!char.IsLetterOrDigit(c))
                {
                    if (sb.Length > 0) { list.Add(sb.ToString()); sb.Length = 0; }
                    continue;
                }
                if (sb.Length > 0)
                {
                    char p = name[i - 1];
                    bool boundary =
                        (char.IsUpper(c) && char.IsLower(p)) ||
                        (char.IsDigit(c) != char.IsDigit(p)) ||
                        (char.IsUpper(c) && char.IsUpper(p) && i + 1 < name.Length && char.IsLower(name[i + 1]));
                    if (boundary) { list.Add(sb.ToString()); sb.Length = 0; }
                }
                sb.Append(char.ToLowerInvariant(c));
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list;
        }

        public static string PathFrom(Transform root, Transform t)
        {
            if (t == root) return root.name;
            var parts = new List<string>();
            for (var cur = t; cur != null && cur != root; cur = cur.parent)
                parts.Add(cur.name);
            parts.Add(root.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }
    }
}
