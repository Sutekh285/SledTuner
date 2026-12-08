using System;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Smoke and steam for wear and tear, built in code (no new assets): one particle system on the sled's engine.
    ///   - leaking turbo seals: a thin grey trail while pulling
    ///   - blown turbo: a big grey-blue cloud when it goes, then heavy smoke while running
    ///   - overheating (over 90%): white steam
    ///   - snapped belt: one puff of dark, burnt smoke
    /// The material is the game's URP particle shader with a soft round texture made here; if that shader isn't in the
    /// build, a see-through game particle material is copied and given the same soft texture. The game's own smoke
    /// materials aren't used: they are flipbook sheets and drew as squares. If nothing works, no smoke (logged once).
    /// </summary>
    public class WearSmoke
    {
        readonly Action<string> _log;
        GameObject _go;
        ParticleSystem _ps;
        static Material _mat;
        static string _matFrom = "";

        static readonly Color Grey = new Color(0.55f, 0.55f, 0.58f, 0.55f);
        static readonly Color Blue = new Color(0.42f, 0.45f, 0.55f, 0.75f);
        static readonly Color Steam = new Color(0.95f, 0.95f, 0.97f, 0.45f);
        static readonly Color Burnt = new Color(0.15f, 0.14f, 0.13f, 0.85f);

        float _blownCloud; // seconds of the big cloud left after the turbo blows

        public WearSmoke(Action<string> log) { _log = log; }

        public bool Working { get { return _ps != null; } }

        /// <summary>Puts the smoke on the sled: at anchor (the engine sound object) if there is one, else the sled body.</summary>
        public void Attach(Transform anchor, Transform body)
        {
            Detach();
            try
            {
                var mat = Material();
                if (mat == null) return;
                _go = new GameObject("SledTuner Wear Smoke");
                var parent = anchor != null ? anchor : body;
                _go.transform.SetParent(parent, false);
                _go.transform.localPosition = anchor != null ? Vector3.up * 0.3f : new Vector3(0f, 0.8f, 0.6f);
                _ps = _go.AddComponent<ParticleSystem>();
                _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

                var main = _ps.main;
                main.simulationSpace = ParticleSystemSimulationSpace.World; // the smoke trails behind the sled
                main.startLifetime = new ParticleSystem.MinMaxCurve(1.6f, 3f);
                main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 1.6f);
                main.startSize = new ParticleSystem.MinMaxCurve(0.5f, 0.9f);
                main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
                main.gravityModifier = -0.06f;                              // drifts up
                main.maxParticles = 400;
                main.playOnAwake = false;

                var shape = _ps.shape;
                shape.shapeType = ParticleSystemShapeType.Cone;
                shape.angle = 20f;
                shape.radius = 0.15f;
                shape.rotation = new Vector3(-90f, 0f, 0f);                  // point up

                var size = _ps.sizeOverLifetime;
                size.enabled = true;
                size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0.6f, 1f, 2.6f));

                var col = _ps.colorOverLifetime;
                col.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                          new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.12f), new GradientAlphaKey(0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
                col.color = g;

                var emission = _ps.emission;
                emission.rateOverTime = 0f;

                var r = _go.GetComponent<ParticleSystemRenderer>();
                r.sharedMaterial = mat;
                r.renderMode = ParticleSystemRenderMode.Billboard;
                r.sortingFudge = -10f;
                _ps.Play();
            }
            catch (Exception ex)
            {
                _log("Wear smoke: couldn't set up the smoke (" + ex.Message + "), wear works without it.");
                Detach();
            }
        }

        public void Detach()
        {
            if (_go != null) UnityEngine.Object.Destroy(_go);
            _go = null;
            _ps = null;
            _blownCloud = 0f;
        }

        /// <summary>Every frame. load 0..1 = how hard the engine is pulling. Nothing shows with the engine off.</summary>
        public void Update(float dt, bool running, float load, bool sealsLeaking, bool turboBlown, float heat)
        {
            if (_ps == null) return;
            try
            {
                float rate = 0f;
                Color c = Grey;
                if (running)
                {
                    if (_blownCloud > 0f) { _blownCloud -= dt; rate = 70f; c = Blue; }
                    else if (turboBlown) { rate = 10f + 25f * load; c = Blue; }
                    else if (sealsLeaking) { rate = 2f + 8f * load; c = Grey; }
                    if (heat > 0.9f)
                    {
                        float steam = (heat - 0.9f) / 0.1f * 18f;
                        if (steam > rate) { rate = steam; c = Steam; }
                    }
                }
                var main = _ps.main;
                main.startColor = c;
                var emission = _ps.emission;
                emission.rateOverTime = rate;
            }
            catch { /* sled torn down mid-frame */ }
        }

        /// <summary>The moment something breaks: a big cloud for a blown turbo, a dark puff for a snapped belt.</summary>
        public void Burst(WearTracker.Part p)
        {
            if (_ps == null) return;
            try
            {
                if (p == WearTracker.Part.Turbo)
                {
                    _blownCloud = 4f;
                    Emit(60, Blue, 1.6f);
                }
                else if (p == WearTracker.Part.Belt) Emit(35, Burnt, 1.2f);
            }
            catch { }
        }

        void Emit(int count, Color color, float sizeMult)
        {
            var e = new ParticleSystem.EmitParams { startColor = color, startSize = 0.9f * sizeMult, applyShapeToPosition = true };
            _ps.Emit(e, count);
        }

        // ---- material ------------------------------------------------------------------------
        Material Material()
        {
            if (_mat) return _mat;                 // Unity-null check: rebuilt if it was ever unloaded, retried per sled
            _mat = null;
            try
            {
                // The game's own smoke materials are flipbook sheets or glows (they drew as squares), so the soft dot
                // made here is always the texture.
                var tex = SoftDot();
                var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                // 1. The game's URP particle shader with our own soft dot.
                if (shader != null)
                {
                    _mat = new Material(shader) { name = "SledTuner Smoke" };
                    if (_mat.HasProperty("_BaseMap")) _mat.SetTexture("_BaseMap", tex);
                    _mat.mainTexture = tex;
                    // Transparent, alpha blended, no depth write.
                    SetF("_Surface", 1f); SetF("_Blend", 0f);
                    SetF("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    SetF("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    SetF("_ZWrite", 0f);
                    _mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    _mat.SetOverrideTag("RenderType", "Transparent");
                    _mat.renderQueue = 3000;
                    if (_mat.HasProperty("_BaseColor")) _mat.SetColor("_BaseColor", Color.white);
                    _matFrom = "URP particle shader";
                }
                // 2. A copy of one of the game's see-through particle materials, with its texture swapped for the dot.
                else
                {
                    foreach (var r in UnityEngine.Object.FindObjectsByType<ParticleSystemRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    {
                        if (r == null || r.sharedMaterial == null || r.name.StartsWith("SledTuner", StringComparison.Ordinal)) continue;
                        if (r.sharedMaterial.renderQueue < 3000) continue;   // opaque: would draw solid squares
                        _mat = new Material(r.sharedMaterial) { name = "SledTuner Smoke" };
                        if (_mat.HasProperty("_BaseMap")) _mat.SetTexture("_BaseMap", tex);
                        _mat.mainTexture = tex;
                        _matFrom = "copy of '" + r.sharedMaterial.name + "' with a soft dot";
                        break;
                    }
                }
                if (_mat != null)
                {
                    _mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    if (_mat.mainTexture != null && _mat.mainTexture.name == "SledTuner Smoke Dot") _mat.mainTexture.hideFlags = HideFlags.DontUnloadUnusedAsset;
                }
            }
            catch (Exception ex) { _mat = null; _log("Wear smoke: no material (" + ex.Message + ")."); }
            _log(_mat != null ? "Wear smoke: ready, material " + _matFrom + "." : "Wear smoke: no particle material found, breakdowns won't smoke.");
            return _mat;
        }

        void SetF(string prop, float v) { if (_mat.HasProperty(prop)) _mat.SetFloat(prop, v); }

        /// <summary>A soft white dot that fades to clear at the edge.</summary>
        static Texture2D SoftDot()
        {
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "SledTuner Smoke Dot" };
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(1f - d);
                    a = a * a * (3f - 2f * a); // smooth edge
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return tex;
        }
    }
}
