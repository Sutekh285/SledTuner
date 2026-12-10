using System;
using System.Collections.Generic;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Spares carried in the tunnel bag, and timed trailside repairs (wear and tear stage 3).
    ///   - Loadout: how many of each spare you want to carry. The garage fills the bag up to it (free); out on the trail
    ///     each repair uses one. Spares weigh something, added to the sled.
    ///   - Trailside (stopped, tool roll needed): drive belt, spark plugs, turbo seals. Each takes a while; moving cancels.
    ///   - Garage only: engine, shocks, a blown turbo. "In the garage" = a sled freshly spawned from the game's garage,
    ///     for a couple of minutes and while it's still near where it spawned (the game has no garage flag).
    /// Saved per sled in the Wear keys of the sled's .cfg.
    /// </summary>
    public class SpareKit
    {
        public enum Kind { Tools, Belt, Plugs, Seals }
        public static readonly Kind[] All = { Kind.Tools, Kind.Belt, Kind.Plugs, Kind.Seals };

        public static string Name(Kind k)
        {
            switch (k)
            {
                case Kind.Tools: return "Tool roll";
                case Kind.Belt: return "Spare belt";
                case Kind.Plugs: return "Spark plug set";
                default: return "Turbo seal kit";
            }
        }

        public static float Kg(Kind k)
        {
            switch (k)
            {
                case Kind.Tools: return 3f;
                case Kind.Belt: return 2f;
                case Kind.Plugs: return 0.5f;
                default: return 1f;
            }
        }

        public static int Max(Kind k) { return k == Kind.Tools ? 1 : k == Kind.Plugs ? 3 : 2; }

        /// <summary>Seconds a trailside job takes.</summary>
        public static float JobSeconds(WearTracker.Part p)
        {
            return p == WearTracker.Part.Belt ? 30f : p == WearTracker.Part.Plugs ? 15f : 45f;
        }

        /// <summary>The spare a trailside job uses, or null when that part is garage-only.</summary>
        public static Kind? SpareFor(WearTracker.Part p)
        {
            if (p == WearTracker.Part.Belt) return Kind.Belt;
            if (p == WearTracker.Part.Plugs) return Kind.Plugs;
            if (p == WearTracker.Part.Turbo) return Kind.Seals;
            return null;
        }

        /// <summary>A seal kit brings a worn (not blown) turbo back to this much.</summary>
        public const float SealsRestore = 0.6f;

        readonly int[] _have = new int[4], _carry = new int[4];

        public int Have(Kind k) { return _have[(int)k]; }
        public int Carry(Kind k) { return _carry[(int)k]; }
        public void SetCarry(Kind k, int n) { _carry[(int)k] = Mathf.Clamp(n, 0, Max(k)); }

        public float TotalKg
        {
            get { float kg = 0f; foreach (var k in All) kg += _have[(int)k] * Kg(k); return kg; }
        }

        /// <summary>The garage fills the bag up to the loadout. Returns true if anything was added.</summary>
        public bool Restock()
        {
            bool any = false;
            foreach (var k in All)
                if (_have[(int)k] != _carry[(int)k]) { _have[(int)k] = _carry[(int)k]; any = true; }
            return any;
        }

        public void Use(Kind k) { if (_have[(int)k] > 0) _have[(int)k]--; }

        // ---- garage ---------------------------------------------------------------------
        const float GarageSeconds = 120f, GarageMetres = 40f;
        float _garageAt = -999f;
        Vector3 _garageSpot;

        /// <summary>A sled just came out of the game's garage (or the TESTING button).</summary>
        public void EnterGarage(Vector3 at) { _garageAt = Time.unscaledTime; _garageSpot = at; }

        public bool InGarage(Vector3 now)
        {
            return Time.unscaledTime - _garageAt < GarageSeconds && Vector3.Distance(now, _garageSpot) < GarageMetres;
        }

        public float GarageSecondsLeft { get { return Mathf.Max(0f, GarageSeconds - (Time.unscaledTime - _garageAt)); } }

        // ---- trailside job ------------------------------------------------------------------
        public WearTracker.Part? Job { get; private set; }
        public float JobLeft { get; private set; }

        public void StartJob(WearTracker.Part p) { Job = p; JobLeft = JobSeconds(p); }
        public void CancelJob() { Job = null; JobLeft = 0f; }

        /// <summary>Counts the job down. Returns the part when it's done.</summary>
        public WearTracker.Part? Tick(float dt)
        {
            if (Job == null) return null;
            JobLeft -= dt;
            if (JobLeft > 0f) return null;
            var done = Job;
            CancelJob();
            return done;
        }

        // ---- saving -----------------------------------------------------------------------
        public void Load(IDictionary<string, float> saved)
        {
            foreach (var k in All)
            {
                float v;
                // A sled seen for the first time carries tools, a belt and a plug set.
                int def = k == Kind.Seals ? 0 : 1;
                _carry[(int)k] = Mathf.Clamp(saved.TryGetValue("WearCarry" + k, out v) ? Mathf.RoundToInt(v) : def, 0, Max(k));
                _have[(int)k] = Mathf.Clamp(saved.TryGetValue("WearSpare" + k, out v) ? Mathf.RoundToInt(v) : _carry[(int)k], 0, Max(k));
            }
            CancelJob();
        }

        public void Save(IDictionary<string, float> into)
        {
            foreach (var k in All)
            {
                into["WearCarry" + k] = _carry[(int)k];
                into["WearSpare" + k] = _have[(int)k];
            }
        }

        public string Summary()
        {
            var parts = new List<string>();
            foreach (var k in All) parts.Add(Name(k).ToLowerInvariant() + " " + _have[(int)k] + "/" + _carry[(int)k]);
            return "Spares: " + string.Join(", ", parts.ToArray()) + " (" + TotalKg.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " kg)";
        }
    }
}
