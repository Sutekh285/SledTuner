using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// The sled's clutch, on SnowmobileController (names not obfuscated). What the game does with these, from its
    /// UpdateSimulation code:
    ///   drive to the track = Lerp(minThrottleOnClutchEngagement, 1, throttle) x InverseLerp(clutchRpmMin, clutchRpmMax, rpm)
    ///   rpm moves toward its target by Lerp(rpm, target, rpmSensitivity) each physics step.
    /// So the clutch starts to grab at clutchRpmMin and is fully locked at clutchRpmMax. Engine power doesn't depend on RPM
    /// in this game, so grabbing sooner (lower) means a quicker launch, and faster-climbing revs (rpmSensitivity) hook up
    /// sooner. These values are kept out of the Top speed / RPM scaling and tuned here instead.
    /// </summary>
    public class ClutchTuner
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Lowest the clutch may start to grab (idle is 1100 rpm), and the smallest grab-to-lock band.</summary>
        const float MinEngage = 1500f, MinBand = 100f;

        // True stock values per controller, so a rescan never treats an already-tuned value as stock.
        static readonly Dictionary<int, float[]> Stock = new Dictionary<int, float[]>();

        Component _ctrl;
        FieldInfo _min, _max, _sens, _feather;
        float _min0, _max0, _sens0, _feather0;

        public bool Found { get { return _ctrl != null && _min != null && _max != null; } }

        /// <summary>The values set now (equal to stock when nothing is applied).</summary>
        public float Min { get; private set; }
        public float Max { get; private set; }
        public float Sens { get; private set; }
        public float Feather { get; private set; }

        public float StockMin { get { return _min0; } }
        public float StockMax { get { return _max0; } }
        public float StockSens { get { return _sens0; } }
        public float StockFeather { get { return _feather0; } }
        public bool HasSens { get { return _sens != null; } }
        public bool HasFeather { get { return _feather != null; } }

        /// <summary>Finds the clutch on a sled. Returns a line for the log.</summary>
        public string Attach(GameObject root)
        {
            Detach();
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb.GetType().Name != "SnowmobileController") continue;
                var type = mb.GetType();
                var min = Field(type, "clutchRpmMin");
                var max = Field(type, "clutchRpmMax");
                if (min == null || max == null) continue;
                _ctrl = mb;
                _min = min; _max = max;
                _sens = Field(type, "rpmSensitivity");
                _feather = Field(type, "minThrottleOnClutchEngagement");
                // The game strips property info, so look up the getter method itself.
                _rpmGetter = type.GetMethod("get_Rpm", All, null, Type.EmptyTypes, null);
                break;
            }
            if (!Found) return "Clutch: clutchRpmMin/clutchRpmMax not found on this sled, clutch tuning won't change anything.";

            int id = _ctrl.GetInstanceID();
            float[] s;
            if (!Stock.TryGetValue(id, out s))
                Stock[id] = s = new[] { Read(_min, 3800f), Read(_max, 4300f), Read(_sens, 0f), Read(_feather, 0f) };
            _min0 = s[0]; _max0 = s[1]; _sens0 = s[2]; _feather0 = s[3];
            Min = _min0; Max = _max0; Sens = _sens0; Feather = _feather0;
            return "Clutch: grabs at " + _min0.ToString("0", Inv) + " rpm, locked at " + _max0.ToString("0", Inv) +
                   " rpm, rev climb (rpmSensitivity) " + (_sens != null ? _sens0.ToString("0.###", Inv) : "not found") +
                   ", light-throttle drive " + (_feather != null ? Pct(_feather0) : "not found") + ".";
        }

        public void Detach()
        {
            _ctrl = null;
            _min = _max = _sens = _feather = null;
            _rpmGetter = null;
        }

        MethodInfo _rpmGetter;

        /// <summary>The engine's RPM right now (from the game's get_Rpm), or -1 when it can't be read.</summary>
        public float ReadRpm()
        {
            if (_rpmGetter == null || !_ctrl) return -1f;
            try { return Convert.ToSingle(_rpmGetter.Invoke(_ctrl, null)); }
            catch { _rpmGetter = null; return -1f; }
        }

        /// <summary>
        /// engageRpm moves the whole grab-to-lock band (negative = grabs sooner). hookupPct speeds up how fast revs climb.
        /// featherPts adds percentage points of drive at light throttle.
        /// </summary>
        /// wearLateRpm (wear and tear: a worn or slipping belt) moves the band later on the sled but is left out of
        /// Min/Max and the summary, so the build line in the log doesn't change with every slip.
        public void Apply(float engageRpm, float hookupPct, float featherPts, float wearLateRpm = 0f)
        {
            if (!Found || !_ctrl) return;
            Min = Mathf.Max(MinEngage, _min0 + engageRpm);
            Max = Mathf.Max(Min + MinBand, _max0 + engageRpm);
            Sens = _sens0 > 0f ? Mathf.Clamp(_sens0 * (1f + hookupPct / 100f), 0.001f, 0.95f) : _sens0;
            Feather = Mathf.Clamp01(_feather0 + featherPts / 100f);
            Write(_min, Min + wearLateRpm); Write(_max, Max + wearLateRpm);
            if (_sens != null && _sens0 > 0f) Write(_sens, Sens);
            if (_feather != null) Write(_feather, Feather);
        }

        public void Restore()
        {
            if (!Found || !_ctrl) return;
            Apply(0f, 0f, 0f);
        }

        public bool Changed
        {
            get
            {
                return Found && (Math.Abs(Min - _min0) > 0.5f || Math.Abs(Max - _max0) > 0.5f ||
                                 Math.Abs(Sens - _sens0) > 1e-5f || Math.Abs(Feather - _feather0) > 1e-4f);
            }
        }

        /// <summary>"3800-4300 -> 3300-3800 rpm, rev climb x1.25, light throttle 10% -> 20%" for the build log.</summary>
        public string Summary()
        {
            if (!Found) return "clutch not found";
            if (!Changed) return "clutch stock (" + _min0.ToString("0", Inv) + "-" + _max0.ToString("0", Inv) + " rpm)";
            var s = "clutch " + _min0.ToString("0", Inv) + "-" + _max0.ToString("0", Inv) + " -> " +
                    Min.ToString("0", Inv) + "-" + Max.ToString("0", Inv) + " rpm";
            if (_sens0 > 0f && Math.Abs(Sens - _sens0) > 1e-5f) s += ", rev climb x" + (Sens / _sens0).ToString("0.00", Inv);
            if (Math.Abs(Feather - _feather0) > 1e-4f) s += ", light throttle " + Pct(_feather0) + " -> " + Pct(Feather);
            return s;
        }

        static string Pct(float v) { return Mathf.RoundToInt(v * 100f) + "%"; }

        static FieldInfo Field(Type t, string name)
        {
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            {
                var f = c.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null && f.FieldType == typeof(float)) return f;
            }
            return null;
        }

        float Read(FieldInfo f, float def)
        {
            if (f == null) return def;
            try { return (float)f.GetValue(_ctrl); } catch { return def; }
        }

        void Write(FieldInfo f, float v)
        {
            try { f.SetValue(_ctrl, v); } catch { /* sled torn down mid-write */ }
        }
    }
}
