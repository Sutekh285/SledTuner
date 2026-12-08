using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Wear and tear, stage 1 (no sudden breakdowns yet): each wearing part has a condition from 100% (new) to 0%, worn by
    /// how the sled is ridden, and the sled gets weaker as parts wear (power loss, belt slip, misfires, soft shocks).
    ///
    /// Only signals that survive game updates are used: RPM (the game's own get_Rpm), the sled's speed and vertical speed
    /// (its Rigidbody) and the clutch band. Throttle isn't read: in the game, held throttle shows up as high RPM.
    ///   - Engine: hours at high RPM, faster when hot or tuned above stock.
    ///   - Drive belt: revving hard while barely moving (launches, stuck in deep snow), faster when hot or tuned.
    ///   - Spark plugs: idling and lugging in the clutch band (rich, cold running fouls plugs).
    ///   - Shocks: hard landings.
    ///   - Turbo (only on a sled with one): time on boost, faster when hot.
    /// Heat (not saved) rises with RPM and falls with airflow (speed) and idling; above 80% it speeds up wear, above 90% the
    /// engine pulls power back until it cools.
    /// </summary>
    public class WearTracker
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public enum Part { Engine, Belt, Plugs, Shocks, Turbo }
        public static readonly Part[] All = { Part.Engine, Part.Belt, Part.Plugs, Part.Shocks, Part.Turbo };

        public static string Name(Part p)
        {
            switch (p)
            {
                case Part.Engine: return "Engine";
                case Part.Belt: return "Drive belt";
                case Part.Plugs: return "Spark plugs";
                case Part.Shocks: return "Shocks";
                default: return "Turbo";
            }
        }

        // Hours of "full abuse" to wear a part from 100% to 0% at wear speed x1. Riding normally wears far slower.
        const float EngineHours = 6f, BeltHours = 0.75f, PlugHours = 1.5f, TurboHours = 4f;
        const float ShockLandings = 250f;          // hard (8 m/s) landings
        const float HardLanding = 6f;              // m/s down at touchdown before a landing counts

        readonly float[] _health = { 1f, 1f, 1f, 1f, 1f };
        float _heat, _fall, _misfireLeft, _slipLeft, _nextHintCheck;
        readonly System.Random _rng = new System.Random();
        readonly Action<string> _hint;
        readonly Action<Part> _broke;
        readonly HashSet<string> _hinted = new HashSet<string>();

        /// <param name="hint">Small warnings as parts wear.</param>
        /// <param name="broke">A breakdown just happened (Turbo = blown turbo, Belt = snapped belt).</param>
        public WearTracker(Action<string> hint, Action<Part> broke) { _hint = hint; _broke = broke; }

        // ---- breakdowns (stage 2) -------------------------------------------------------------
        /// <summary>The turbo has blown: no boost, power below stock, heavy smoke. Fixed by replacing the turbo.</summary>
        public bool TurboBlown { get; private set; }
        /// <summary>The belt has snapped: no drive at all, the engine just revs. Fixed by replacing the belt.</summary>
        public bool BeltSnapped { get; private set; }
        /// <summary>Turbo seals leaking: a worn turbo (under 25%) smokes lightly before it blows.</summary>
        public bool SealsLeaking { get { return HasTurbo && !TurboBlown && Health(Part.Turbo) < 0.25f; } }
        /// <summary>How hard the engine pulled last frame, 0..1 (for the smoke).</summary>
        public float EngineLoad { get; private set; }

        /// <summary>Breaks a part now (TESTING buttons, and the chance-based breakdowns while riding).</summary>
        public void Break(Part p)
        {
            if (p == Part.Turbo && HasTurbo && !TurboBlown) { TurboBlown = true; _health[(int)Part.Turbo] = 0f; _broke(p); }
            else if (p == Part.Belt && !BeltSnapped) { BeltSnapped = true; _health[(int)Part.Belt] = 0f; _slipLeft = 0f; _broke(p); }
        }

        /// <summary>Condition 0..1 (1 = new).</summary>
        public float Health(Part p) { return _health[(int)p]; }
        public float Heat { get { return _heat; } }
        public bool Misfiring { get { return _misfireLeft > 0f; } }
        public bool Slipping { get { return _slipLeft > 0f; } }
        /// <summary>Kilometres ridden on this sled since the mod started tracking it.</summary>
        public float Km { get; private set; }
        /// <summary>Misfires and belt slips so far (for the log).</summary>
        public int Misfires, Slips;

        /// <summary>Set by the mod from the build: wear goes faster the further a sled is tuned past stock.</summary>
        public float TuneFactor = 1f;
        public bool HasTurbo;
        public float Speed = 1f; // the Wear speed setting

        // ---- saving (per sled, in the sled's .cfg) ----------------------------------------
        public void Load(IDictionary<string, float> saved)
        {
            foreach (var p in All)
            {
                float v;
                _health[(int)p] = saved.TryGetValue("Wear" + p, out v) ? Mathf.Clamp01(v / 100f) : 1f;
            }
            float km;
            Km = saved.TryGetValue("WearKm", out km) ? Mathf.Max(0f, km) : 0f;
            _heat = 0f; _misfireLeft = _slipLeft = 0f;
            float flag;
            TurboBlown = saved.TryGetValue("WearTurboBlown", out flag) && flag > 0.5f;
            BeltSnapped = saved.TryGetValue("WearBeltSnapped", out flag) && flag > 0.5f;
            _hinted.Clear();
            foreach (var p in All) if (Health(p) < 0.5f) _hinted.Add(p + "50");
            foreach (var p in All) if (Health(p) < 0.25f) _hinted.Add(p + "25");
        }

        public void Save(IDictionary<string, float> into)
        {
            foreach (var p in All) into["Wear" + p] = Mathf.Round(_health[(int)p] * 1000f) / 10f;
            into["WearKm"] = Mathf.Round(Km * 10f) / 10f;
            into["WearTurboBlown"] = TurboBlown ? 1f : 0f;
            into["WearBeltSnapped"] = BeltSnapped ? 1f : 0f;
        }

        /// <summary>For testing: sets a part's condition directly (0..1). Warnings fire again as it crosses 50% and 25%.</summary>
        public void SetHealth(Part p, float v)
        {
            v = Mathf.Clamp01(v);
            _health[(int)p] = v;
            if (v >= 0.5f) _hinted.Remove(p + "50");
            if (v >= 0.25f) _hinted.Remove(p + "25");
            // Dragging a broken part back up past where it can break counts as fixing it.
            if (p == Part.Turbo && v >= 0.25f) TurboBlown = false;
            if (p == Part.Belt && v >= 0.2f) BeltSnapped = false;
        }

        /// <summary>For testing: sets engine heat directly (0..1).</summary>
        public void SetHeat(float v) { _heat = Mathf.Clamp01(v); }

        public void Repair(Part p)
        {
            _health[(int)p] = 1f;
            _hinted.Remove(p + "50"); _hinted.Remove(p + "25");
            if (p == Part.Plugs) _misfireLeft = 0f;
            if (p == Part.Belt) { _slipLeft = 0f; BeltSnapped = false; }
            if (p == Part.Turbo) TurboBlown = false;
        }

        // ---- riding -----------------------------------------------------------------------
        /// <summary>
        /// Advances wear by one frame. Returns true when a misfire or belt slip starts or ends, so the caller can
        /// apply the change straight away instead of at its next once-a-second update.
        /// </summary>
        public bool Update(float dt, float rpm, float clutchMin, float clutchMax, Vector3 velocity)
        {
            if (dt <= 0f || dt > 0.5f) return false;
            bool wasMisfire = Misfiring, wasSlip = Slipping;
            float speed = new Vector2(velocity.x, velocity.z).magnitude; // m/s along the ground
            float hours = dt / 3600f * Speed;
            Km += speed * dt / 1000f;

            bool running = rpm > 500f;
            float high = Mathf.InverseLerp(6500f, 8500f, rpm);                 // 0 below 6500, 1 at the cap
            float load = Mathf.InverseLerp(clutchMax, 8500f, rpm);             // how hard the engine is pulling
            EngineLoad = running ? load : 0f;

            // Heat: builds with revs, cooled by airflow and by idling.
            float heating = running ? load * load * 0.012f * TuneFactor : 0f;
            // Full revs settle near 60% heat at speed on a stock sled (more when tuned) and overheat in about two
            // minutes when barely moving (trenching in deep snow).
            float cooling = (0.004f + Mathf.Clamp01(speed / 25f) * 0.016f) * _heat + (rpm < clutchMin ? 0.004f : 0f);
            _heat = Mathf.Clamp01(_heat + (heating - cooling) * dt);
            float hot = 1f + Mathf.Max(0f, _heat - 0.8f) * 10f;                // up to x3 when fully hot

            // Engine: high RPM time.
            Wear(Part.Engine, hours / EngineHours * high * hot * TuneFactor * TuneFactor);

            // Drive belt: lots of revs, little ground speed (hard launches, spinning in deep snow).
            float stuck = 1f - Mathf.Clamp01(speed / 8f);
            Wear(Part.Belt, hours / BeltHours * load * stuck * hot * TuneFactor);

            // Spark plugs: idling, and lugging in the clutch band (bogging).
            float idle = running && rpm < clutchMin ? 0.25f : 0f;
            float lug = running && rpm >= clutchMin && rpm < clutchMax + 600f && speed < 6f ? 1f : 0f;
            Wear(Part.Plugs, hours / PlugHours * (idle + lug));

            // Turbo: time on boost, worse when hot.
            if (HasTurbo) Wear(Part.Turbo, hours / TurboHours * load * hot * TuneFactor);

            // Shocks: a landing is falling fast and then stopping within a few tenths of a second (the suspension spreads
            // the stop over several physics steps). The remembered fall speed fades fast, so riding down a slope and
            // levelling out slowly doesn't count.
            _fall = Mathf.Max(_fall - 25f * dt, -velocity.y);
            if (velocity.y > -1.5f && _fall > HardLanding)
            {
                float impact = _fall / 8f;                                      // 1 = an 8 m/s landing
                Wear(Part.Shocks, impact * impact / ShockLandings * Speed);
                _fall = 0f;
            }

            // Misfires: worn plugs cut power in short stutters, more often as they wear, only while pulling.
            if (_misfireLeft > 0f) _misfireLeft -= dt;
            else
            {
                float plugs = Health(Part.Plugs);
                float perSecond = plugs < 0.5f ? (0.5f - plugs) * 8f : 0f;      // up to 4 a second at 0%
                if (running && rpm > clutchMin && Roll(perSecond * dt)) { _misfireLeft = 0.08f + (float)_rng.NextDouble() * 0.18f; Misfires++; }
            }

            // Belt slip: a worn belt lets go under hard pulls for a moment.
            if (_slipLeft > 0f) _slipLeft -= dt;
            else if (!BeltSnapped)
            {
                float belt = Health(Part.Belt);
                float perSecond = belt < 0.5f ? (0.5f - belt) * 2f * load : 0f;
                if (Roll(perSecond * dt)) { _slipLeft = 0.3f + (float)_rng.NextDouble() * 0.5f; Slips++; }
            }

            // Breakdowns are a surprise: a chance every second, only once a part is badly worn, higher under load and heat.
            //   turbo under 25%: about 30-40 s of hard running at 0% before it blows (leaking seals smoke first)
            //   belt under 20%: about a minute of hard pulls at 0% before it snaps
            float heatRisk = 1f + _heat;
            float turbo = Health(Part.Turbo), beltH = Health(Part.Belt);
            if (HasTurbo && !TurboBlown && turbo < 0.25f && Roll((0.25f - turbo) / 0.25f * 0.02f * load * heatRisk * dt))
                Break(Part.Turbo);
            if (!BeltSnapped && beltH < 0.2f && Roll((0.2f - beltH) / 0.2f * 0.015f * load * heatRisk * dt))
                Break(Part.Belt);

            HintCheck();
            return wasMisfire != Misfiring || wasSlip != Slipping;
        }

        void Wear(Part p, float amount)
        {
            if (amount <= 0f) return;
            int i = (int)p;
            _health[i] = Mathf.Max(0f, _health[i] - amount);
        }

        bool Roll(float chance) { return chance > 0f && _rng.NextDouble() < chance; }

        /// <summary>Small hints, once each, when a part gets to half and to a quarter.</summary>
        void HintCheck()
        {
            float now = Time.unscaledTime;
            if (now < _nextHintCheck) return;
            _nextHintCheck = now + 2f;
            foreach (var p in All)
            {
                if (p == Part.Turbo && !HasTurbo) continue;
                // Already broken: the BREAKDOWN message said it all, no "could blow / could snap" warning after it.
                if ((p == Part.Turbo && TurboBlown) || (p == Part.Belt && BeltSnapped)) { _hinted.Add(p + "25"); _hinted.Add(p + "50"); continue; }
                float h = Health(p);
                if (h < 0.25f && _hinted.Add(p + "25")) { _hinted.Add(p + "50"); _hint(Symptom(p, true)); return; }
                if (h < 0.5f && _hinted.Add(p + "50")) { _hint(Symptom(p, false)); return; }
            }
            if (_heat > 0.9f && _hinted.Add("heat")) _hint("Engine running hot, power cut back. Ease off or get some air through it.");
            if (_heat < 0.6f) _hinted.Remove("heat");
        }

        public static string Symptom(Part p, bool bad)
        {
            switch (p)
            {
                case Part.Engine: return bad ? "Engine is tired, down on power." : "Engine is starting to lose a bit of power.";
                case Part.Belt: return bad ? "Drive belt is slipping a lot and could snap." : "Drive belt is worn, it may slip on hard pulls.";
                case Part.Plugs: return bad ? "Spark plugs are fouled, it's misfiring." : "Spark plugs are getting dirty, the odd misfire.";
                case Part.Shocks: return bad ? "Shocks are blown out, it bottoms out easily." : "Shocks are getting soft.";
                default: return bad ? "Turbo seals are leaking (smoke), boost is weak and it could blow." : "Turbo is losing some boost.";
            }
        }

        // ---- what the wear does -------------------------------------------------------------
        /// <summary>Multiplier on the engine's power values (1 = no loss).</summary>
        public float PowerMult(float turboShare)
        {
            float m = 0.85f + 0.15f * Health(Part.Engine);                     // up to -15% from a tired engine
            if (TurboBlown) m *= (1f - Mathf.Clamp01(turboShare)) * 0.85f;     // all the turbo's power gone, and then some
            else if (HasTurbo) m *= 1f - Mathf.Clamp01(turboShare) * 0.6f * (1f - Health(Part.Turbo));
            if (BeltSnapped) return 0.02f;                                     // nothing reaches the track
            m *= 0.92f + 0.08f * Health(Part.Belt);                            // a glazed belt loses a little drive
            if (_heat > 0.9f) m *= 1f - (_heat - 0.9f) * 3f;                   // down to 70% when fully hot
            if (_misfireLeft > 0f) m *= 0.45f;
            if (_slipLeft > 0f) m *= 0.55f;
            return Mathf.Max(0.1f, m);
        }

        /// <summary>How rough the engine sounds, 0..1: dirty plugs (from 50%) and a worn-out engine (from 25%).</summary>
        public float Roughness
        {
            get
            {
                float plugs = Health(Part.Plugs), engine = Health(Part.Engine);
                float r = plugs < 0.5f ? (0.5f - plugs) / 0.5f : 0f;
                if (engine < 0.25f) r = Mathf.Max(r, (0.25f - engine) / 0.25f * 0.6f);
                if (TurboBlown) r = Mathf.Max(r, 0.4f);
                return Mathf.Clamp01(r);
            }
        }

        /// <summary>Multiplier on suspension values: worn shocks go soft.</summary>
        public float SuspensionMult { get { return 0.65f + 0.35f * Health(Part.Shocks); } }

        /// <summary>RPM added to the clutch band: a worn belt grabs later (revs flare before it pulls).</summary>
        /// A snapped belt never grabs: the band moves past the 8500 rpm the engine can reach.
        public float ClutchLateRpm
        {
            get { return BeltSnapped ? 6000f : (1f - Health(Part.Belt)) * 700f + (_slipLeft > 0f ? 900f : 0f); }
        }

        /// <summary>Multiplier on the boost the gauge shows.</summary>
        public float BoostMult { get { return TurboBlown ? 0f : HasTurbo ? 0.4f + 0.6f * Health(Part.Turbo) : 1f; } }

        /// <summary>One line for the log.</summary>
        public string Summary()
        {
            var parts = new List<string>();
            foreach (var p in All)
                if (p != Part.Turbo || HasTurbo)
                    parts.Add(Name(p).ToLowerInvariant() + " " + Mathf.RoundToInt(Health(p) * 100f) + "%");
            if (TurboBlown) parts.Add("TURBO BLOWN");
            if (BeltSnapped) parts.Add("BELT SNAPPED");
            return "Wear: " + string.Join(", ", parts.ToArray()) + ", " + Km.ToString("0.0", Inv) + " km";
        }
    }
}
