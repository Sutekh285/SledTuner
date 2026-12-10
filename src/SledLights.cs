using System;
using System.Reflection;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Light upgrades, code only (no new models):
    ///   - Headlight: brightness, reach, beam width and aim of the sled's own headlight. The game's HeadLight script holds a
    ///     normal Unity spot Light; its values are scaled after every script's Update. The game may rewrite them (fading the
    ///     light on and off); a value that isn't the one we wrote is taken as the game's new stock value.
    ///   - Helmet light: a spot light on the rider's head bone (no visible lamp), on whenever the headlight is on.
    ///     It points where the headlight points when it's made, then turns with the rider's head.
    /// F9 stock mode puts the headlight back to stock and turns the helmet light off.
    /// </summary>
    public class SledLights
    {
        readonly Action<string> _log;

        Light _head;              // the game's headlight
        Component _ctrl;          // SnowmobileController, for isHeadlightOn
        FieldInfo _isOn;
        Transform _sled;

        // The game's own values (stock), and what we last wrote (to spot the game changing them).
        float _baseI, _baseRange, _baseAngle, _baseInner;
        Quaternion _baseRot;
        float _wroteI = float.NaN, _wroteRange = float.NaN, _wroteAngle = float.NaN, _wroteInner = float.NaN;
        Quaternion _wroteRot;
        bool _wroteRotSet;

        Transform _headBone;
        GameObject _helmetGo;
        Light _helmet;
        string _headFrom = "";

        public SledLights(Action<string> log) { _log = log; }

        public bool HasHeadlight { get { return _head != null; } }
        public bool HasHead { get { return _headBone != null; } }
        public bool HelmetOn { get { return _helmet != null && _helmet.enabled; } }
        public float StockRange { get { return _baseRange; } }

        /// <summary>Which way the sled faces (the headlight's direction, level with the sled), or zero without a headlight.</summary>
        public Vector3 HeadlightForward
        {
            get
            {
                if (_head == null || !_head) return Vector3.zero;
                Vector3 up = _sled != null ? _sled.up : Vector3.up;
                Vector3 f = Vector3.ProjectOnPlane(_head.transform.forward, up);
                return f.sqrMagnitude > 0.01f ? f.normalized : Vector3.zero;
            }
        }
        public float StockAngle { get { return _baseAngle; } }

        public void Attach(GameObject root, Transform sledBody)
        {
            Detach();
            _sled = sledBody;
            try
            {
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    var t = mb.GetType();
                    if (_head == null && t.Name == "HeadLight")
                        foreach (var f in t.GetFields(all))
                            if (f.FieldType == typeof(Light)) { _head = f.GetValue(mb) as Light; if (_head != null) break; }
                    if (_ctrl == null && t.Name == "SnowmobileController")
                    {
                        var f = t.GetField("isHeadlightOn", all);
                        if (f != null && f.FieldType == typeof(bool)) { _ctrl = mb; _isOn = f; }
                    }
                }
                // No HeadLight script: the brightest spot light on the sled.
                if (_head == null)
                    foreach (var l in root.GetComponentsInChildren<Light>(true))
                        if (l.type == LightType.Spot && (_head == null || l.intensity > _head.intensity)) _head = l;
                if (_head != null) TakeStock();

                FindHeadBone(root);
                _log("Lights: headlight " + (_head != null
                         ? "'" + _head.name + "' (intensity " + F(_baseI) + ", range " + F(_baseRange) + " m, angle " + F(_baseAngle) + ")"
                         : "not found") +
                     ", switch " + (_isOn != null ? "found" : "not found") +
                     ", rider head " + (_headBone != null ? "'" + _headBone.name + "' (" + _headFrom + ")" : "not found (no helmet light)") + ".");
            }
            catch (Exception ex) { _log("Lights: couldn't read the sled's lights (" + ex.Message + ")."); }
        }

        void TakeStock()
        {
            _baseI = _head.intensity;
            _baseRange = _head.range;
            _baseAngle = _head.spotAngle;
            _baseInner = _head.innerSpotAngle;
            _baseRot = _head.transform.localRotation;
        }

        /// <summary>The rider's head: a humanoid Animator's head bone on the sled, else a bone called "head", else the nearest
        /// humanoid rider in the scene (in case the rider isn't part of the sled's object).</summary>
        void FindHeadBone(GameObject root)
        {
            foreach (var a in root.GetComponentsInChildren<Animator>(true))
                if (a != null && a.isHuman)
                {
                    var h = a.GetBoneTransform(HumanBodyBones.Head);
                    if (h != null) { _headBone = h; _headFrom = "rider's head bone"; return; }
                }
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if ((n == "head" || n.EndsWith(":head") || n.EndsWith(" head") || n.EndsWith("_head")) && !n.Contains("light"))
                { _headBone = t; _headFrom = "bone named head"; return; }
            }
            if (_sled == null) return;
            float best = 4f;
            foreach (var a in UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsSortMode.None))
            {
                if (a == null || !a.isHuman) continue;
                var h = a.GetBoneTransform(HumanBodyBones.Head);
                if (h == null) continue;
                float d = Vector3.Distance(h.position, _sled.position);
                if (d < best) { best = d; _headBone = h; _headFrom = "nearest rider, " + F(d) + " m from the sled"; }
            }
        }

        public void Detach()
        {
            try { Restore(); } catch { }
            if (_helmetGo != null) UnityEngine.Object.Destroy(_helmetGo);
            _helmetGo = null; _helmet = null;
            _head = null; _ctrl = null; _isOn = null; _headBone = null; _sled = null;
            _wroteI = _wroteRange = _wroteAngle = _wroteInner = float.NaN;
            _wroteRotSet = false;
        }

        /// <summary>The headlight back to the game's values (stock mode, detach).</summary>
        void Restore()
        {
            if (_head == null) return;
            Pick();
            _head.intensity = _baseI; _head.range = _baseRange; _head.spotAngle = _baseAngle; _head.innerSpotAngle = _baseInner;
            _head.transform.localRotation = _baseRot;
            _wroteI = _baseI; _wroteRange = _baseRange; _wroteAngle = _baseAngle; _wroteInner = _baseInner;
            _wroteRot = _baseRot; _wroteRotSet = true;
        }

        /// <summary>Takes any value the game changed since our last write as its new stock value.</summary>
        void Pick()
        {
            if (!Same(_head.intensity, _wroteI)) _baseI = _head.intensity;
            if (!Same(_head.range, _wroteRange)) _baseRange = _head.range;
            if (!Same(_head.spotAngle, _wroteAngle)) _baseAngle = _head.spotAngle;
            if (!Same(_head.innerSpotAngle, _wroteInner)) _baseInner = _head.innerSpotAngle;
            var rot = _head.transform.localRotation;
            if (!_wroteRotSet || Quaternion.Angle(rot, _wroteRot) > 0.01f) _baseRot = rot;
        }

        static bool Same(float a, float b) { return !float.IsNaN(b) && Math.Abs(a - b) < 0.0005f; }

        bool HeadlightOn()
        {
            if (_ctrl != null && _isOn != null)
            {
                try { return (bool)_isOn.GetValue(_ctrl); } catch { }
            }
            return _head != null && _head.enabled && _head.gameObject.activeInHierarchy && _head.intensity > 0.01f;
        }

        /// <summary>
        /// After every script's Update. bright/reach/width are multipliers (1 = stock), aim in degrees (+ = up).
        /// helmet: the helmet light is fitted; its own multipliers are on top of a light a bit softer than the headlight.
        /// </summary>
        public void LateUpdate(bool stock, float bright, float reach, float width, float aim,
                               bool helmet, float hBright, float hReach, float hWidth)
        {
            try
            {
                if (_head != null && _head)
                {
                    if (stock) Restore();
                    else
                    {
                        Pick();
                        _head.intensity = _wroteI = _baseI * bright;
                        _head.range = _wroteRange = _baseRange * reach;
                        _head.spotAngle = _wroteAngle = Mathf.Clamp(_baseAngle * width, 1f, 179f);
                        _head.innerSpotAngle = _wroteInner = Mathf.Min(_baseInner * width, _wroteAngle);
                        _wroteRot = _baseRot * Quaternion.Euler(-aim, 0f, 0f);
                        _head.transform.localRotation = _wroteRot;
                        _wroteRotSet = true;
                    }
                }
                UpdateHelmet(!stock && helmet, hBright, hReach, hWidth);
            }
            catch (Exception ex)
            {
                _log("Lights: switched off after an error (" + ex.Message + ").");
                Detach();
            }
        }

        void UpdateHelmet(bool fitted, float bright, float reach, float width)
        {
            if (!fitted || _headBone == null)
            {
                if (_helmet != null) _helmet.enabled = false;
                return;
            }
            if (_helmet == null) MakeHelmet();
            if (_helmet == null) return;
            // Follows the headlight switch (and its fade). Without a headlight: always on.
            float i = _head != null ? _baseI : 20f;
            bool on = _head == null || HeadlightOn();
            _helmet.enabled = on && i > 0.01f;
            _helmet.intensity = i * 0.6f * bright;
            _helmet.range = (_head != null ? _baseRange : 40f) * 0.7f * reach;
            _helmet.spotAngle = Mathf.Clamp(30f * width, 5f, 120f);
            _helmet.innerSpotAngle = _helmet.spotAngle * 0.6f;
        }

        void MakeHelmet()
        {
            _helmetGo = new GameObject("SledTuner Helmet Light");
            _helmetGo.transform.SetParent(_headBone, false);
            _helmetGo.transform.localPosition = Vector3.zero;
            // Point where the sled's headlight points (or straight ahead), a little down; it then turns with the head.
            Vector3 fwd = _head != null ? _head.transform.forward : _sled != null ? _sled.forward : _headBone.forward;
            Vector3 up = _sled != null ? _sled.up : Vector3.up;
            var want = Quaternion.LookRotation(Vector3.ProjectOnPlane(fwd, up).normalized, up) * Quaternion.Euler(6f, 0f, 0f);
            _helmetGo.transform.rotation = want;
            _helmetGo.transform.position = _headBone.position + want * new Vector3(0f, 0.12f, 0.12f); // helmet top-front
            _helmet = _helmetGo.AddComponent<Light>();
            _helmet.type = LightType.Spot;
            _helmet.shadows = LightShadows.None;
            _helmet.color = _head != null ? _head.color : new Color(1f, 0.97f, 0.9f);
            _helmet.renderMode = LightRenderMode.ForcePixel;
            _log("Lights: helmet light fitted on '" + _headBone.name + "'.");
        }

        static string F(float v) { return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
    }
}
