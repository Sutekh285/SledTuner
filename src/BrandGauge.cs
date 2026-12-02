using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// A boost gauge styled after the sled's own HUD. The game builds each brand's speedometer (Ski-Doo, Lynx,
    /// Polaris, Arctic Cat, ...) from a prefab and keeps its RPM gauge in HudController.rpmMeter (a Meter2). The mod
    /// doesn't copy that gauge (copies were laggy and their numbers hard to read); it reads its look once (fill colour,
    /// arc direction and length, segments, needle, text colour) and draws its own simple gauge in that style, sized
    /// and placed relative to the game's RPM gauge. If anything is missing it reports Broken and the mod falls back
    /// to its plain round gauge.
    /// </summary>
    public class BrandGauge
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const int WindowId = 0x51ED9;

        enum Shape { Arc, Bar, Needle }

        readonly Action<string> _msg, _warn;

        // Game types and members, found once.
        Type _hudType, _meterType;
        FieldInfo _rpmField, _vehicleField;
        bool _resolved;

        // Live objects.
        UnityEngine.Object _hud;
        Component _src; // the game's RPM gauge (Meter2)
        Canvas _canvas;
        float _nextFind, _shown;

        // The look, read from the game's gauge.
        Shape _shape = Shape.Arc;
        float _a0 = -135f, _a1 = 135f; // arc start and end, degrees clockwise from straight up
        int _steps;                    // segments (0 = smooth)
        Color _fill = Color.white, _track = new Color(1f, 1f, 1f, 0.18f), _text = Color.white;

        // Placement, in screen pixels.
        Rect _srcScreen, _screenRect; // GUI coordinates (y down)
        bool _visible;

        Texture2D _px;
        GUIStyle _num, _label;
        int _numSize = -1;

        public bool Broken { get; private set; }
        public bool Showing { get; private set; }
        /// <summary>True while the game's HUD has an RPM gauge to follow (otherwise the mod draws its plain gauge).</summary>
        public bool UsingHud { get { return !Broken && _src != null && _src; } }
        public string Brand { get; private set; } = "";
        public string StyleName { get { return "LED bar"; } }
        /// <summary>The shape of the game's RPM gauge (for the log; the mod always draws an LED bar).</summary>
        string GameShape { get { return _shape == Shape.Needle ? "needle" : _shape == Shape.Bar ? "bar" : _steps > 0 ? "segmented arc" : "arc"; } }

        /// <summary>Size relative to the game's RPM gauge (1 = same size).</summary>
        public float Scale = 0.75f;
        /// <summary>Screen-pixel offset of the centre from the game's RPM gauge centre (y up). NaN = default spot.</summary>
        public float OffX = float.NaN, OffY = float.NaN;
        public bool Moved;

        float _psi, _max = 15f;

        public BrandGauge(Action<string> msg, Action<string> warn) { _msg = msg; _warn = warn; }

        /// <summary>Call every frame from OnUpdate: follows the game's RPM gauge. Returns true when this gauge shows.</summary>
        public bool Update(bool show, float psi, float dialMax)
        {
            if (Broken) return false;
            try { return Showing = DoUpdate(show, psi, dialMax); }
            catch (Exception ex) { Fail("update", ex); return false; }
        }

        bool DoUpdate(bool show, float psi, float dialMax)
        {
            _psi = Mathf.Max(0f, psi);
            _max = dialMax > 0f ? dialMax : 15f;
            if (!show || !Resolve()) return false;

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
            if (src == null || !src) { _src = null; return false; }
            if (src != _src) ReadStyle(src);

            // Hidden whenever the game hides its whole HUD (menus, photo mode, ...).
            var hudGo = (_hud as Component)?.gameObject;
            bool hudOn = hudGo != null && hudGo.activeInHierarchy && (_canvas == null || (_canvas.enabled && _canvas.gameObject.activeInHierarchy));
            _visible = hudOn;
            if (!hudOn) return false;

            // If the HUD shows but its RPM gauge doesn't (hidden or off screen), the bar goes in its own corner spot.
            Rect rpm = Rect.zero;
            bool follow = _src.gameObject.activeInHierarchy;
            if (follow)
            {
                var cam = _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
                rpm = ScreenRect((RectTransform)_src.transform, cam);
                follow = rpm.width >= 20f && rpm.height >= 20f && rpm.xMax > 0f && rpm.x < Screen.width && rpm.yMax > 0f && rpm.y < Screen.height;
            }
            ReportPlacement(follow, rpm);
            if (!follow)
            {
                float fw = Screen.height * 0.22f * (Scale / 0.75f), fh = fw * 0.33f;
                if (float.IsNaN(_freeX)) { _freeX = Screen.width - fw - 40f; _freeY = Screen.height * 0.62f; }
                _screenRect = new Rect(_freeX, _freeY, fw, fh);
                return true;
            }
            _srcScreen = rpm;
            // LED bar: about as wide as the RPM gauge at the default size, a third as tall as it is wide.
            float w = _srcScreen.width * Scale * 1.3f, h = w * 0.33f;
            if (float.IsNaN(OffX) || float.IsNaN(OffY))
            {
                // Default: just above the game's RPM gauge (screen y points up).
                OffX = 0f;
                OffY = _srcScreen.height * 0.5f + h * 0.5f + 8f;
            }
            _screenRect = new Rect(_srcScreen.center.x + OffX - w / 2f, _srcScreen.center.y - OffY - h / 2f, w, h);
            return true;
        }

        // Corner spot used when the game's RPM gauge isn't on screen (GUI coordinates; NaN = default).
        float _freeX = float.NaN, _freeY = float.NaN;
        bool _following;
        int _placementLogged = -1; // 0 = logged corner, 1 = logged following, -1 = nothing yet for this gauge

        /// <summary>Logs once per sled whether the bar follows the RPM gauge or sits in its corner spot, and why.</summary>
        void ReportPlacement(bool follow, Rect src)
        {
            _following = follow;
            int state = follow ? 1 : 0;
            if (state == _placementLogged) return;
            _placementLogged = state;
            string brand = Brand == "" ? "default" : Brand;
            if (follow)
                _msg("Boost gauge: on screen above the RPM gauge (" + brand + ", RPM gauge at " + src.x.ToString("0", Inv) + "," +
                     src.y.ToString("0", Inv) + " size " + src.width.ToString("0", Inv) + "x" + src.height.ToString("0", Inv) + ").");
            else
                _msg("Boost gauge: the " + brand + " HUD's RPM gauge is " + (_src.gameObject.activeInHierarchy
                     ? "off screen or too small (" + src.x.ToString("0", Inv) + "," + src.y.ToString("0", Inv) + " size " +
                       src.width.ToString("0", Inv) + "x" + src.height.ToString("0", Inv) + ")"
                     : "hidden") + ", so the boost bar is in the bottom-right corner instead.");
        }

        bool Resolve()
        {
            if (_resolved) return true;
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            _hudType = asm?.GetType("HudController");
            _meterType = asm?.GetType("Meter2");
            _rpmField = _hudType?.GetField("rpmMeter", All);
            _vehicleField = _hudType?.GetFields(All).FirstOrDefault(f => f.FieldType.Name == "VehicleScriptableObject");
            if (_rpmField == null || _meterType == null) { Fail("the game's HUD or RPM gauge was not found", null); return false; }
            _resolved = true;
            return true;
        }

        // ---- reading the game's look -----------------------------------------------------------------------

        void ReadStyle(Component src)
        {
            _src = src;
            _placementLogged = -1;
            _canvas = src.GetComponentInParent<Canvas>();
            Brand = ReadBrand();

            var fillImg = (Get(src, "fill") ?? Get(src, "gaugeFill")) as Component;
            bool needle = Get(src, "retroSpeedMeter") != null || Get(src, "needle") != null;
            float zero = GetF(src, "zeroFill", 0f), full = GetF(src, "maxFill", 1f);
            _steps = (int)(Get(src, "fillSteps") ?? 0);
            if (_steps > 40) _steps = 0;

            // Fill colour: the image tint times the sprite's own colour (the art is often white and tinted, or coloured).
            _fill = Color.white;
            string method = "none";
            if (fillImg != null)
            {
                _fill = ImageColor(fillImg);
                method = Prop(fillImg, "fillMethod")?.ToString() ?? "?";
            }
            if (Lum(_fill) < 0.12f) _fill = Color.white;
            _fill.a = 1f;

            // Track: the gauge's other images (its background art), else a dim version of the fill.
            Color bg = Color.clear; float n = 0f;
            foreach (var c in src.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c == fillImg || c.GetType().Name != "Image") continue;
                var col = ImageColor(c);
                if (col.a < 0.05f) continue;
                bg += col; n++;
            }
            _track = n > 0f ? bg / n : _fill;
            if (Mathf.Abs(Lum(_track) - Lum(_fill)) < 0.15f || n == 0f) _track = Color.Lerp(_fill, Color.black, 0.65f);
            _track.a = 0.55f;

            // Text colour from the gauge's number.
            var label = Get(src, "label") as Component;
            var tc = label != null ? Prop(label, "color") : null;
            _text = tc is Color ? (Color)tc : Color.white;
            if (_text.a < 0.3f) _text.a = 1f;

            // Shape and arc from the fill image's settings.
            _shape = needle && fillImg == null ? Shape.Needle : Shape.Arc;
            _a0 = -135f; _a1 = 135f;
            if (fillImg != null && method == "Radial360")
            {
                int origin = Convert.ToInt32(Prop(fillImg, "fillOrigin") ?? 0);
                bool cw = (bool)(Prop(fillImg, "fillClockwise") ?? true);
                float baseA = origin == 0 ? 180f : origin == 1 ? 90f : origin == 2 ? 0f : 270f; // bottom, right, top, left
                float dir = cw ? 1f : -1f;
                _a0 = baseA + dir * zero * 360f;
                _a1 = baseA + dir * full * 360f;
                if (Mathf.Abs(_a1 - _a0) < 30f) { _a0 = -135f; _a1 = 135f; }
            }
            else if (fillImg != null && (method == "Horizontal" || method == "Vertical"))
            {
                _shape = Shape.Bar;
            }

            _numSize = -1;
            _msg("Boost gauge: following the game's RPM gauge '" + src.name + "' (brand " + (Brand == "" ? "default" : Brand) +
                 ", style " + GameShape + ", fill " + method + " " + Hex(_fill) + ", track " + Hex(_track) + ", text " + Hex(_text) +
                 ", arc " + _a0.ToString("0", Inv) + " to " + _a1.ToString("0", Inv) + ", steps " + _steps +
                 ", canvas " + (_canvas != null ? _canvas.renderMode.ToString() : "none") + "), drawn as an LED bar");
        }

        static object Get(object o, string field)
        {
            try { return o.GetType().GetField(field, All)?.GetValue(o); } catch { return null; }
        }

        static float GetF(object o, string field, float def)
        {
            var v = Get(o, field);
            return v is float ? (float)v : def;
        }

        static object Prop(object o, string name)
        {
            try { return o.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)?.GetValue(o, null); } catch { return null; }
        }

        static Color ImageColor(Component img)
        {
            var tint = Prop(img, "color");
            Color c = tint is Color ? (Color)tint : Color.white;
            var sprite = Prop(img, "sprite") as Sprite;
            if (sprite != null)
            {
                var sc = SpriteColor(sprite);
                if (sc.HasValue) c *= sc.Value;
            }
            return c;
        }

        /// <summary>Average colour of a sprite's visible pixels (game textures aren't readable, so copy via the GPU).</summary>
        static Color? SpriteColor(Sprite s)
        {
            RenderTexture rt = null, prev = RenderTexture.active;
            Texture2D tmp = null;
            try
            {
                var tex = s.texture;
                if (tex == null) return null;
                var r = s.textureRect;
                int w = Mathf.Max(1, (int)r.width), h = Mathf.Max(1, (int)r.height);
                rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                tmp = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tmp.ReadPixels(new Rect(r.x, r.y, w, h), 0, 0);
                tmp.Apply();
                var px = tmp.GetPixels32();
                double cr = 0, cg = 0, cb = 0, ca = 0;
                int stepPx = Math.Max(1, px.Length / 20000);
                for (int i = 0; i < px.Length; i += stepPx)
                {
                    float a = px[i].a / 255f;
                    if (a < 0.5f) continue;
                    cr += px[i].r * a; cg += px[i].g * a; cb += px[i].b * a; ca += a;
                }
                if (ca <= 0) return null;
                return new Color((float)(cr / ca / 255.0), (float)(cg / ca / 255.0), (float)(cb / ca / 255.0), 1f);
            }
            catch { return null; }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (tmp != null) UnityEngine.Object.Destroy(tmp);
            }
        }

        static float Lum(Color c) { return 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b; }
        static string Hex(Color c) { return "#" + ColorUtility.ToHtmlStringRGB(c); }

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

        // ---- drawing (OnGUI) ------------------------------------------------------------------------------

        /// <summary>Call from OnGUI. Draws the gauge; with canMove (F8 panel open) it can be dragged.</summary>
        public void Draw(bool canMove)
        {
            if (!Showing || !_visible || _screenRect.width < 8f) return;
            try
            {
                if (Event.current.type == EventType.Repaint)
                {
                    // Light smoothing only, so the needle keeps up with the turbo.
                    _shown = Mathf.Lerp(_shown, _psi, 1f - Mathf.Exp(-25f * Time.unscaledDeltaTime));
                    Face(_screenRect);
                }
                if (canMove)
                {
                    var r = _screenRect;
                    var moved = GUI.Window(WindowId, r, id => GUI.DragWindow(), "", GUIStyle.none);
                    float dx = moved.x - r.x, dy = moved.y - r.y;
                    if ((dx != 0f || dy != 0f) && !_following)
                    {
                        // Corner spot: moves for this session only.
                        _freeX += dx; _freeY += dy;
                        _screenRect.x += dx; _screenRect.y += dy;
                    }
                    else if (dx != 0f || dy != 0f)
                    {
                        OffX += dx; OffY -= dy; // screen y points up
                        _screenRect.x += dx; _screenRect.y += dy;
                        Moved = true;
                    }
                }
            }
            catch (Exception ex) { Fail("draw", ex); }
        }

        const int Leds = 10, RedLeds = 2; // the last two segments are the red zone
        static readonly Color Shadow = new Color(0f, 0f, 0f, 0.55f),
                              RedOn = new Color(0.89f, 0.22f, 0.16f), RedOff = new Color(0.29f, 0.11f, 0.09f);

        /// <summary>
        /// The LED bar (style C): "BOOST" and the psi value on top and a row of segments that
        /// light up with boost, in the colours read from the sled's RPM gauge.
        /// </summary>
        void Face(Rect r)
        {
            Ensure(r);
            float frac = Mathf.Clamp01(_shown / _max);
            var saved = GUI.color;

            // No background panel (the owner found it ugly); a thin dark shadow under each segment and the text
            // keeps them readable over snow instead.
            float sh = Mathf.Max(1f, r.height * 0.025f);
            float pad = r.height * 0.17f;
            var head = new Rect(r.x + pad, r.y + r.height * 0.08f, r.width - pad * 2f, r.height * 0.4f);
            Shadowed(head, "BOOST", _label, _fill);
            Shadowed(head, _shown.ToString("0.0", Inv) + " psi", _num, _text);

            // Unlit segments use the gauge's track colour, or a dim fill when the track is too dark to see.
            var off = Lum(_track) < 0.1f ? Color.Lerp(_fill, Color.black, 0.72f) : new Color(_track.r, _track.g, _track.b, 1f);
            float ax = r.x + pad, aw = r.width - pad * 2f, ay = r.y + r.height * 0.54f, ah = r.height * 0.29f;
            float gap = aw * 0.025f, sw = (aw - gap * (Leds - 1)) / Leds;
            int lit = Mathf.RoundToInt(frac * Leds);
            for (int i = 0; i < Leds; i++)
            {
                bool red = i >= Leds - RedLeds, on = i < lit;
                var seg = new Rect(ax + i * (sw + gap), ay, sw, ah);
                Box(new Rect(seg.x - sh, seg.y - sh, seg.width + sh * 2f, seg.height + sh * 2f), Shadow);
                Box(seg, on ? (red ? RedOn : _fill) : (red ? RedOff : off));
            }
            GUI.color = saved;
        }

        void Box(Rect r, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(r, _px);
        }

        static void Shadowed(Rect r, string s, GUIStyle st, Color c)
        {
            // A dark outline keeps the number readable over snow.
            var keep = st.normal.textColor;
            st.normal.textColor = new Color(0f, 0f, 0f, 0.75f);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), s, st);
            st.normal.textColor = c;
            GUI.Label(r, s, st);
            st.normal.textColor = keep;
        }

        void Ensure(Rect r)
        {
            if (_px == null)
            {
                _px = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                _px.SetPixel(0, 0, Color.white);
                _px.Apply();
            }
            int size = Mathf.RoundToInt(r.height);
            if (_num != null && size == _numSize) return;
            _numSize = size;
            // Value on the right, "BOOST" on the left, both in the top row of the bar.
            _num = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontStyle = FontStyle.Bold, fontSize = Mathf.Clamp(Mathf.RoundToInt(size * 0.28f), 10, 40), clipping = TextClipping.Overflow, wordWrap = false };
            _label = new GUIStyle(_num) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Normal, fontSize = Mathf.Clamp(Mathf.RoundToInt(size * 0.21f), 9, 30) };
        }

        public void ResetPosition() { OffX = OffY = float.NaN; _freeX = _freeY = float.NaN; }

        void Fail(string where, Exception ex)
        {
            Broken = true;
            Showing = false;
            _warn("Boost gauge: can't use the sled's HUD style (" + where + (ex != null ? ": " + ex.Message : "") +
                  "). Using the mod's own gauge instead.");
        }
    }
}
