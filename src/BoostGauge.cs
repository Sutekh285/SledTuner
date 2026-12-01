using System.Globalization;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// A round boost gauge drawn on screen. The dial is drawn into a texture once; the needle is a thin bar rotated
    /// around the dial's centre each frame. Drag it while the F8 panel is open to move it.
    /// </summary>
    public class BoostGauge
    {
        const int TexSize = 256;
        const float Sweep = 270f; // degrees, from -135 (zero) to +135 (full)
        const int WindowId = 0x51ED8;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Color Yellow = new Color(1f, 0.93f, 0.1f);

        Texture2D _dial, _needle, _hub;
        GUIStyle _value, _unit, _number;
        float _shown; // smoothed needle value, psi

        public float X = -1f, Y = -1f; // top-left on screen; -1 = default spot
        public float Size = 190f;
        public bool Moved; // true after the player dragged it (so the mod saves the spot)

        /// <summary>Draws the gauge. psi = current boost, maxPsi = top of the dial. canMove = the F8 panel is open.</summary>
        public void Draw(float psi, float maxPsi, bool canMove)
        {
            Ensure();
            if (X < 0f || Y < 0f || X > Screen.width - 40f || Y > Screen.height - 40f)
            {
                X = Screen.width - Size - 30f;
                Y = Screen.height * 0.45f - Size / 2f;
            }

            _shown = Mathf.Lerp(_shown, psi, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
            var rect = new Rect(X, Y, Size, Size);

            if (canMove)
            {
                var moved = GUI.Window(WindowId, rect, id => { Face(new Rect(0, 0, Size, Size), maxPsi); GUI.DragWindow(); }, "", GUIStyle.none);
                if (moved.x != X || moved.y != Y) { X = moved.x; Y = moved.y; Moved = true; }
            }
            else
            {
                Face(rect, maxPsi);
            }
        }

        void Face(Rect r, float maxPsi)
        {
            GUI.DrawTexture(r, _dial);
            float cx = r.x + r.width / 2f, cy = r.y + r.height / 2f, rad = r.width / 2f;

            // Numbers around the dial
            for (int i = 0; i <= 4; i++)
            {
                float f = i / 4f;
                float a = (-Sweep / 2f + f * Sweep) * Mathf.Deg2Rad;
                float nr = rad * 0.58f;
                var p = new Vector2(cx + Mathf.Sin(a) * nr, cy - Mathf.Cos(a) * nr);
                GUI.Label(new Rect(p.x - 20f, p.y - 10f, 40f, 20f), (maxPsi * f).ToString("0", Inv), _number);
            }

            // Needle
            float frac = maxPsi > 0f ? Mathf.Clamp01(_shown / maxPsi) : 0f;
            float angle = -Sweep / 2f + frac * Sweep;
            var saved = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, new Vector2(cx, cy));
            float len = rad * 0.80f, w = Mathf.Max(3f, rad * 0.035f);
            GUI.DrawTexture(new Rect(cx - w / 2f, cy - len, w, len + rad * 0.12f), _needle);
            GUI.matrix = saved;
            float hub = rad * 0.16f;
            GUI.DrawTexture(new Rect(cx - hub / 2f, cy - hub / 2f, hub, hub), _hub);

            // Readout
            GUI.Label(new Rect(r.x, cy + rad * 0.22f, r.width, 26f), Mathf.Max(0f, _shown).ToString("0.0", Inv), _value);
            GUI.Label(new Rect(r.x, cy + rad * 0.22f + 24f, r.width, 16f), "BOOST  psi", _unit);
        }

        void Ensure()
        {
            if (_dial != null) return;

            _value = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 20, fontStyle = FontStyle.Bold };
            _value.normal.textColor = Color.white;
            _unit = new GUIStyle(_value) { fontSize = 10 };
            _unit.normal.textColor = Yellow;
            _number = new GUIStyle(_value) { fontSize = 11, fontStyle = FontStyle.Normal };
            _number.normal.textColor = new Color(0.85f, 0.85f, 0.85f);

            _needle = Solid(new Color(1f, 0.25f, 0.15f));
            _hub = Disc(32, new Color(0.2f, 0.2f, 0.22f), Yellow);
            _dial = MakeDial();
        }

        static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        static Texture2D Disc(int size, Color fill, Color rim)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            float c = (size - 1) / 2f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    Color col = d <= c - 3f ? fill : d <= c ? rim : Color.clear;
                    col.a *= Mathf.Clamp01(c + 0.5f - d);
                    t.SetPixel(x, y, col);
                }
            t.Apply();
            return t;
        }

        static Texture2D MakeDial()
        {
            int n = TexSize;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            float c = (n - 1) / 2f, R = c;
            var face = new Color(0.07f, 0.07f, 0.09f, 0.88f);
            var rim = new Color(0.35f, 0.35f, 0.38f, 1f);
            var track = new Color(0.22f, 0.22f, 0.25f, 1f);
            var red = new Color(0.85f, 0.15f, 0.1f, 1f);
            var tick = new Color(0.95f, 0.95f, 0.95f, 1f);

            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - c, dy = y - c; // texture y points up
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    if (d > R) { t.SetPixel(x, y, Color.clear); continue; }

                    Color col = d > R - 5f ? rim : face;
                    float a = Mathf.Atan2(dx, dy) * Mathf.Rad2Deg; // 0 = straight up, clockwise positive
                    if (Mathf.Abs(a) <= Sweep / 2f)
                    {
                        float f = (a + Sweep / 2f) / Sweep;
                        // Coloured band
                        if (d >= R * 0.80f && d <= R * 0.88f) col = f >= 0.85f ? red : track;
                        // Ticks: big every 10%, small every 5%
                        float big = Mathf.Abs(f * 10f - Mathf.Round(f * 10f)) / 10f * Sweep * Mathf.Deg2Rad * d;
                        float small = Mathf.Abs(f * 20f - Mathf.Round(f * 20f)) / 20f * Sweep * Mathf.Deg2Rad * d;
                        if (big < 1.4f && d >= R * 0.72f && d <= R * 0.88f) col = tick;
                        else if (small < 1.0f && d >= R * 0.78f && d <= R * 0.88f) col = new Color(0.7f, 0.7f, 0.7f, 1f);
                    }
                    col.a *= Mathf.Clamp01(R + 0.5f - d); // soft outer edge
                    t.SetPixel(x, y, col);
                }
            t.Apply();
            return t;
        }
    }
}
