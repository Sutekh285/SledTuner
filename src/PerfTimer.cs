using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Times runs from a standstill: it arms when the sled stops, starts when it moves, records the time to two
    /// speeds (0-50 and 0-100 km/h, or 0-30 and 0-60 mph), top speed and peak RPM, and keeps the best per sled,
    /// for Stock and Tuned separately.
    /// </summary>
    public class PerfTimer
    {
        public class Run
        {
            public string Sled, Mode; // Mode: "Stock" or "Tuned"
            public bool Mph;
            public float?[] Splits = new float?[2];
            public float Top, PeakRpm; // Top in the run's units
            public DateTime When;
        }

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const float StopKmh = 1.5f;

        public bool Mph;
        public readonly List<Run> History = new List<Run>(); // newest first

        enum State { Waiting, Armed, Running }
        State _state = State.Waiting;
        float _stillTime, _t, _top, _peakRpm;
        float?[] _splits = new float?[2];
        string _sled, _mode;
        bool _runMph;

        public bool Running { get { return _state == State.Running; } }
        public bool Armed { get { return _state == State.Armed; } }
        public float Elapsed { get { return _t; } }
        public Run LastFinished { get; private set; }
        public float LastFinishedAt { get; private set; } = -100f;

        public float[] Targets(bool mph) { return mph ? new[] { 30f, 60f } : new[] { 50f, 100f }; }
        public string Unit(bool mph) { return mph ? "mph" : "km/h"; }
        public static float ToUnits(float kmh, bool mph) { return mph ? kmh / 1.609344f : kmh; }

        /// <summary>Call every frame. kmh = sled speed, mode = "Stock" or "Tuned".</summary>
        public void Update(float kmh, float rpm, float dt, string sled, string mode)
        {
            switch (_state)
            {
                case State.Waiting:
                    _stillTime = kmh < StopKmh ? _stillTime + dt : 0f;
                    if (_stillTime >= 0.5f) _state = State.Armed;
                    break;

                case State.Armed:
                    if (kmh >= StopKmh)
                    {
                        _state = State.Running;
                        _t = 0f; _top = 0f; _peakRpm = 0f;
                        _splits = new float?[2];
                        _sled = sled; _mode = mode; _runMph = Mph;
                    }
                    break;

                case State.Running:
                    _t += dt;
                    float v = ToUnits(kmh, _runMph);
                    _top = Mathf.Max(_top, v);
                    _peakRpm = Mathf.Max(_peakRpm, rpm);
                    var targets = Targets(_runMph);
                    for (int i = 0; i < 2; i++)
                        if (_splits[i] == null && v >= targets[i]) _splits[i] = _t;

                    bool stopped = kmh < StopKmh;
                    bool slowing = _splits[0] != null && v < _top * 0.7f;
                    // Switching sled or Stock/Tuned mid-run spoils the comparison, so drop the run.
                    if (sled != _sled || mode != _mode) { _state = State.Waiting; _stillTime = 0f; break; }
                    if (stopped || slowing || _t > 45f || _splits[1] != null && _t > _splits[1].Value + 3f)
                    {
                        if (_splits[0] != null) Finish();
                        _state = stopped ? State.Armed : State.Waiting;
                        _stillTime = 0f;
                    }
                    break;
            }
        }

        void Finish()
        {
            var run = new Run { Sled = _sled, Mode = _mode, Mph = _runMph, Splits = _splits, Top = _top, PeakRpm = _peakRpm, When = DateTime.Now };
            History.Insert(0, run);
            if (History.Count > 30) History.RemoveAt(History.Count - 1);
            LastFinished = run;
            LastFinishedAt = Time.unscaledTime;
        }

        /// <summary>Best time to target i for this sled, mode and units (null if none yet).</summary>
        public float? Best(string sled, string mode, bool mph, int i)
        {
            float? best = null;
            foreach (var r in History)
                if (r.Sled == sled && r.Mode == mode && r.Mph == mph && r.Splits[i] != null && (best == null || r.Splits[i] < best))
                    best = r.Splits[i];
            return best;
        }

        public float BestTop(string sled, string mode, bool mph)
        {
            return History.Where(r => r.Sled == sled && r.Mode == mode && r.Mph == mph).Select(r => r.Top).DefaultIfEmpty(0f).Max();
        }

        public void Clear()
        {
            History.Clear();
            LastFinished = null;
        }

        public string Describe(Run r)
        {
            var t = Targets(r.Mph);
            string u = Unit(r.Mph);
            var bits = new List<string>();
            for (int i = 0; i < 2; i++)
                bits.Add("0-" + t[i].ToString("0", Inv) + " " + (r.Splits[i] != null ? r.Splits[i].Value.ToString("0.00", Inv) + " s" : "-"));
            bits.Add("top " + r.Top.ToString("0", Inv) + " " + u);
            if (r.PeakRpm > 0f) bits.Add(r.PeakRpm.ToString("0", Inv) + " rpm");
            return string.Join("   ", bits.ToArray());
        }
    }
}
