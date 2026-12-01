using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// A boost gauge that looks like the sled's own HUD. The game builds each brand's speedometer (Ski-Doo, Lynx,
    /// Polaris, Arctic Cat, ...) from a prefab and keeps its RPM gauge in HudController.rpmMeter (a Meter2). This
    /// copies that RPM gauge into the same HUD and drives the copy with boost: Meter2.SetValue moves the fill or
    /// needle, and the mod writes the psi number itself. If anything is missing it reports Broken and the mod
    /// falls back to its own drawn gauge.
    /// </summary>
    public class BrandGauge
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        readonly Action<string> _msg, _warn;

        // Game types and members, found once.
        Type _hudType, _meterType;
        FieldInfo _rpmField, _vehicleField, _mMax, _mHigh, _mDelta, _mRound, _mLabel, _mRetro, _mNeedle;
        MethodInfo _setValue, _setUnit;
        bool _resolved;

        // Live objects.
        UnityEngine.Object _hud;
        Component _src;          // the game's RPM gauge (Meter2)
        GameObject _clone;
        Component _cloneMeter;   // Meter2 on the copy
        Component _label;        // TextMeshProUGUI on the copy
        PropertyInfo _labelText;
        Canvas _canvas;
        float _nextFind, _srcMax, _srcHigh, _lastMax = -1f, _shown;
        string _lastText;

        public bool Broken { get; private set; }
        /// <summary>True while the game's HUD has an RPM gauge to copy (otherwise the mod draws its own gauge).</summary>
        public bool UsingHud { get { return !Broken && _src != null && _src; } }
        public bool Showing { get; private set; }
        public string Brand { get; private set; } = "";

        /// <summary>Size relative to the game's RPM gauge (1 = same size).</summary>
        public float Scale = 0.75f;
        /// <summary>Screen-pixel offset from the game's RPM gauge (y up). NaN = default spot.</summary>
        public float OffX = float.NaN, OffY = float.NaN;
        public bool Moved;

        Rect _screenRect; // where the copy is on screen, in GUI coordinates (y down)
        const int WindowId = 0x51ED9;

        public BrandGauge(Action<string> msg, Action<string> warn) { _msg = msg; _warn = warn; }

        /// <summary>Call every frame from OnUpdate. Returns true when the HUD-style gauge is on screen.</summary>
        public bool Update(bool show, float psi, float dialMax)
        {
            if (Broken) return false;
            try { return Showing = DoUpdate(show, psi, dialMax); }
            catch (Exception ex) { Fail("update", ex); return false; }
        }

        bool DoUpdate(bool show, float psi, float dialMax)
        {
            if (!show) { Hide(); return false; }
            if (!Resolve()) return false;

            // Find the HUD (it can be rebuilt between levels) and its current RPM gauge.
            if (_hud == null || !_hud)
            {
                if (Time.unscaledTime < _nextFind) return false;
                _nextFind = Time.unscaledTime + 1f;
#pragma warning disable CS0618
                _hud = UnityEngine.Object.FindObjectOfType(_hudType);
#pragma warning restore CS0618
                if (_hud == null) return false;
            }
            var src = _rpmField.GetValue(_hud) as Component;
            if (src == null || !src) { Hide(); return false; }
            if (src != _src || _clone == null || !_clone) Build(src);
            if (_clone == null) return false;

            // Follow the game's gauge: hidden when it is (menus, fuel-only HUD, photo mode, ...).
            bool visible = _src.gameObject.activeInHierarchy;
            if (_clone.activeSelf != visible) _clone.SetActive(visible);
            if (!visible) return false;

            Place();

            if (Mathf.Abs(dialMax - _lastMax) > 0.01f) SetRange(dialMax);
            _shown = Mathf.Lerp(_shown, Mathf.Max(0f, psi), 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
            _setValue.Invoke(_cloneMeter, new object[] { _shown });
            if (_label != null && _labelText != null)
            {
                string t = _shown.ToString("0.0", Inv);
                if (t != _lastText) { _labelText.SetValue(_label, t, null); _lastText = t; }
            }
            return true;
        }

        bool Resolve()
        {
            if (_resolved) return true;
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            _hudType = asm?.GetType("HudController");
            _meterType = asm?.GetType("Meter2");
            if (_hudType == null || _meterType == null) { Fail("HudController or Meter2 not found in the game", null); return false; }
            _rpmField = _hudType.GetField("rpmMeter", All);
            _vehicleField = _hudType.GetFields(All).FirstOrDefault(f => f.FieldType.Name == "VehicleScriptableObject");
            _mMax = _meterType.GetField("maxValue", All);
            _mHigh = _meterType.GetField("highValue", All);
            _mDelta = _meterType.GetField("labelUpdateDeltaTime", All);
            _mRound = _meterType.GetField("roundToHundred", All);
            _mLabel = _meterType.GetField("label", All);
            _mRetro = _meterType.GetField("retroSpeedMeter", All);
            _mNeedle = _meterType.GetField("needle", All);
            _setValue = _meterType.GetMethod("SetValue", All, null, new[] { typeof(float) }, null);
            _setUnit = _meterType.GetMethod("SetUnit", All, null, new[] { typeof(string) }, null);
            if (_rpmField == null || _setValue == null || _mMax == null || _mHigh == null)
            {
                Fail("the game's RPM gauge fields were not found", null);
                return false;
            }
            _resolved = true;
            return true;
        }

        void Build(Component src)
        {
            Destroy();
            _src = src;
            Brand = ReadBrand();

            _clone = UnityEngine.Object.Instantiate(src.gameObject, src.transform.parent);
            _clone.name = "SledTuner Boost";
            _cloneMeter = _clone.GetComponent(_meterType);
            _canvas = src.GetComponentInParent<Canvas>();

            _srcMax = (float)_mMax.GetValue(src);
            _srcHigh = (float)_mHigh.GetValue(src);
            // The mod writes the number itself (one decimal); stop the gauge rounding or overwriting it.
            _mDelta?.SetValue(_cloneMeter, 1e9f);
            _mRound?.SetValue(_cloneMeter, false);
            _label = _mLabel?.GetValue(_cloneMeter) as Component;
            _labelText = _label?.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
            _setUnit?.Invoke(_cloneMeter, new object[] { "psi" });

            // Any other text that says RPM becomes BOOST psi (the number label is handled above).
            var texts = new StringBuilder();
            foreach (var c in _clone.GetComponentsInChildren<Component>(true))
            {
                if (c == null || !IsText(c.GetType()) || c == _label) continue;
                var p = c.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
                string s = p?.GetValue(c, null) as string;
                texts.Append(" [" + c.name + ": '" + s + "']");
                if (s != null && s.IndexOf("rpm", StringComparison.OrdinalIgnoreCase) >= 0) p.SetValue(c, "BOOST psi", null);
            }

            _lastMax = -1f;
            _lastText = null;
            _shown = 0f;
            _screenRect = default(Rect);

            var rt = (RectTransform)src.transform;
            _msg("Boost gauge: copied the game's RPM gauge '" + src.name + "' (brand " + (Brand == "" ? "default" : Brand) +
                     ", max " + _srcMax.ToString("0", Inv) + ", high " + _srcHigh.ToString("0", Inv) +
                     ", needle " + (_mRetro?.GetValue(src) != null || _mNeedle?.GetValue(src) != null ? "yes" : "no") +
                     ", number label " + (_label != null ? "yes" : "no") +
                     ", canvas " + (_canvas != null ? _canvas.renderMode.ToString() : "none") +
                     ", size " + rt.rect.width.ToString("0", Inv) + "x" + rt.rect.height.ToString("0", Inv) + ")");
            _msg("Boost gauge: parts " + Describe(_clone.transform, 0));
            if (texts.Length > 0) _msg("Boost gauge: texts" + texts);
        }

        static bool IsText(Type t)
        {
            for (; t != null; t = t.BaseType) if (t.Name == "TMP_Text" || t.Name == "Text") return true;
            return false;
        }

        static string Describe(Transform t, int depth)
        {
            var comps = t.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name);
            var sb = new StringBuilder(t.name + "(" + string.Join(",", comps.ToArray()) + ")");
            if (depth < 3 && t.childCount > 0)
            {
                sb.Append("{");
                for (int i = 0; i < t.childCount; i++) sb.Append((i > 0 ? " " : "") + Describe(t.GetChild(i), depth + 1));
                sb.Append("}");
            }
            return sb.ToString();
        }

        string ReadBrand()
        {
            try
            {
                var vehicle = _vehicleField?.GetValue(_hud);
                var style = vehicle?.GetType().GetField("displayBrandStyle", All)?.GetValue(vehicle);
                var name = style?.GetType().GetField("brandName", All)?.GetValue(style) as string;
                return string.IsNullOrEmpty(name) ? ((style as UnityEngine.Object)?.name ?? "") : name;
            }
            catch { return ""; }
        }

        /// <summary>Points the copy's scale at the boost range, keeping the game's red-zone proportion.</summary>
        void SetRange(float dialMax)
        {
            _lastMax = dialMax;
            _mMax.SetValue(_cloneMeter, dialMax);
            float high = _srcMax > 0f ? dialMax * Mathf.Clamp01(_srcHigh / _srcMax) : dialMax;
            _mHigh.SetValue(_cloneMeter, high > 0f ? high : dialMax);
            foreach (var f in new[] { _mRetro, _mNeedle })
            {
                var needle = f?.GetValue(_cloneMeter);
                needle?.GetType().GetField("maxValue", All)?.SetValue(needle, dialMax);
            }
        }

        Camera Cam { get { return _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera; } }

        void Place()
        {
            var srcRt = (RectTransform)_src.transform;
            var rt = (RectTransform)_clone.transform;
            rt.localScale = srcRt.localScale * Scale;
            rt.localRotation = srcRt.localRotation;

            var cam = Cam;
            Rect srcScreen = ScreenRect(srcRt, cam);
            if (float.IsNaN(OffX) || float.IsNaN(OffY))
            {
                // Default: just above the game's RPM gauge.
                OffX = 0f;
                OffY = srcScreen.height * (0.5f + Scale * 0.5f) + 8f;
            }
            Vector2 srcCenter = RectTransformUtility.WorldToScreenPoint(cam, srcRt.TransformPoint(srcRt.rect.center));
            Vector2 want = srcCenter + new Vector2(OffX, OffY);
            var parent = rt.parent as RectTransform;
            Vector3 world;
            if (parent != null && RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, want, cam, out world))
            {
                // Move so the copy's centre (not its pivot) lands on the wanted point.
                Vector3 centerNow = rt.TransformPoint(rt.rect.center);
                rt.position += world - centerNow;
            }
            _screenRect = ScreenRect(rt, cam);
        }

        static Rect ScreenRect(RectTransform rt, Camera cam)
        {
            var c = new Vector3[4];
            rt.GetWorldCorners(c);
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var w in c)
            {
                Vector2 s = RectTransformUtility.WorldToScreenPoint(cam, w);
                x0 = Mathf.Min(x0, s.x); x1 = Mathf.Max(x1, s.x);
                y0 = Mathf.Min(y0, s.y); y1 = Mathf.Max(y1, s.y);
            }
            return new Rect(x0, Screen.height - y1, x1 - x0, y1 - y0); // GUI coordinates (y down)
        }

        /// <summary>Call from OnGUI while the F8 panel is open: lets the player drag the gauge.</summary>
        public void DrawDragHandle()
        {
            if (!Showing || _screenRect.width < 4f) return;
            var r = _screenRect;
            var moved = GUI.Window(WindowId, r, id => GUI.DragWindow(), "", GUIStyle.none);
            float dx = moved.x - r.x, dy = moved.y - r.y;
            if (dx != 0f || dy != 0f)
            {
                OffX += dx; OffY -= dy; // screen y points up
                _screenRect.x += dx; _screenRect.y += dy;
                Moved = true;
            }
        }

        public void ResetPosition() { OffX = OffY = float.NaN; }

        void Hide()
        {
            Showing = false;
            if (_clone != null && _clone && _clone.activeSelf) _clone.SetActive(false);
        }

        void Destroy()
        {
            if (_clone != null && _clone) UnityEngine.Object.Destroy(_clone);
            _clone = null; _cloneMeter = null; _label = null; _labelText = null; _src = null;
        }

        void Fail(string where, Exception ex)
        {
            Broken = true;
            Showing = false;
            _warn("Boost gauge: can't use the sled's own HUD style (" + where + (ex != null ? ": " + ex.Message : "") +
                         "). Using the mod's own gauge instead.");
            try { Destroy(); } catch { }
        }
    }
}
