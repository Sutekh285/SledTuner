using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(SledTuner.SledTunerMod), "Sled Tuner", "0.6.7", "SledTuner")]
[assembly: MelonGame]

namespace SledTuner
{
    public class SledTunerMod : MelonMod
    {
        enum Tab { Parts, Sliders, Changes, Timer }

        const int WindowId = 0x51ED7;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- state ------------------------------------------------------------
        string _dataDir;
        List<PartCategory> _catalog = new List<PartCategory>();
        bool _open;
        Tab _tab = Tab.Parts;
        Rect _win = new Rect(40, 40, 580, 300);
        Vector2 _scroll;
        bool _showAdvanced;
        bool _keepApplied = true;
        float _nextEnforce, _nextAutoScan, _saveAt = -1f;
        string _status = "";
        CursorLockMode _prevLock;
        bool _prevVisible;

        readonly List<Rigidbody> _candidates = new List<Rigidbody>();
        int _candidateIndex;
        Rigidbody _sledBody;
        VehicleInfo _vehicle;
        string _sledName;
        float _originalMass;
        readonly Dictionary<int, float> _stockMass = new Dictionary<int, float>(); // first-seen mass per rigidbody
        List<TunableStat> _stats = new List<TunableStat>();
        TuneProfile _profile = new TuneProfile();

        // Part sounds (turbo and exhaust). Can be switched off; errors in it never stop the tuning.
        SledAudio _audio;
        bool _soundOn = true;

        // F9: flip between stock and your build while riding.
        bool _stockMode;
        PerfTimer.Run _loggedRun;
        float _toastUntil = -1f;
        string _toast = "";

        // Performance timer and boost gauge.
        readonly PerfTimer _timer = new PerfTimer();
        readonly BoostGauge _gauge = new BoostGauge();
        BrandGauge _brand;
        readonly ClutchTuner _clutch = new ClutchTuner();
        bool _timerOn = true, _gaugeOn = true, _gaugeHud = true;
        float _gaugeScale = 1f; // size slider, 0.5-1.5

        // Fuel: the sled's own fuelUsageMultiplier, scaled by fuel parts.
        Component _fuelCtrl;
        FieldInfo _fuelUsage, _fuelEnabled;
        float _fuelStock = 1f, _fuelWritten = float.NaN, _fuelLogged = float.NaN; // _fuelWritten: what we last set, to spot the game changing it

        // ---- styles (created lazily inside OnGUI) -----------------------------
        bool _stylesReady;
        GUIStyle _window, _rich, _small, _big, _header, _button, _onButton, _tabButton, _stockButton, _section, _banner;
        Texture2D _barBg, _barFill;

        static readonly Color Yellow = new Color(1f, 0.93f, 0.1f);

        // ---- MelonLoader hooks -----------------------------------------------
        public override void OnInitializeMelon()
        {
            _dataDir = Path.Combine(Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserData"), "SledTuner");
            Directory.CreateDirectory(_dataDir);
            _catalog = PartsCatalog.LoadOrCreate(_dataDir, msg => LoggerInstance.Warning(msg));
            _audio = new SledAudio(msg => LoggerInstance.Msg(msg));
            _brand = new BrandGauge(msg => LoggerInstance.Msg(msg), msg => LoggerInstance.Warning(msg));
            LoadSettings();
            LoggerInstance.Msg("Sled Tuner loaded with " + _catalog.Sum(c => c.Parts.Count - 1) +
                               " parts. Press F8 in game to open the tuning panel.");
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            SaveIfPending();
            ClearSled();
            _nextAutoScan = 0f;
        }

        public override void OnUpdate()
        {
            float now = Time.unscaledTime;

            if (_sledBody == null)
            {
                if (_sledName != null) { SaveIfPending(); ClearSled(); }
                if (now >= _nextAutoScan)
                {
                    _nextAutoScan = now + 3f;
                    FindSled(false);
                }
            }
            else
            {
                if (_keepApplied && now >= _nextEnforce)
                {
                    _nextEnforce = now + 1f;
                    ApplyAll();
                }
                _audio.Update(Time.deltaTime);
                if (_timerOn)
                {
                    float kmh = _sledBody.linearVelocity.magnitude * 3.6f;
                    _timer.Update(kmh, _audio.Rpm, Time.deltaTime, _sledName, _stockMode ? "Stock" : "Tuned");
                    if (_timer.LastFinished != null && _timer.LastFinished != _loggedRun)
                    {
                        _loggedRun = _timer.LastFinished;
                        LoggerInstance.Msg("Timer: " + _loggedRun.Mode + " " + _loggedRun.Sled + ": " + _timer.Describe(_loggedRun));
                    }
                }
            }

            UpdateBrandGauge();

            if (_saveAt > 0f && now >= _saveAt) SaveIfPending();

            if (_open)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        public override void OnGUI()
        {
            FlushBuildLog();
            var e = Event.current;
            if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F8)
            {
                SetOpen(!_open);
                e.Use();
            }
            if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F9)
            {
                // With the panel open, wait for the next layout pass (the panel changes size).
                if (_open) Defer(ToggleStockMode); else ToggleStockMode();
                e.Use();
            }

            EnsureStyles();
            DrawOverlays();
            if (!_open) return;

            _win.width = Mathf.Min(580f, Screen.width - 20f);
            _win = GUILayout.Window(WindowId, _win, DrawWindow, "SLED TUNER", _window);
        }

        public override void OnApplicationQuit()
        {
            SaveIfPending();
        }

        // ---- the build math -----------------------------------------------------
        Part FittedPart(PartCategory cat)
        {
            string name;
            if (_profile.Parts.TryGetValue(cat.Name, out name))
                foreach (var p in cat.Parts)
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return cat.Parts[0]; // stock
        }

        PartTotals Totals()
        {
            var t = new PartTotals();
            foreach (var cat in _catalog) t.Add(FittedPart(cat));
            return t;
        }

        float StockHp { get { return Mathf.Max(1f, _profile.StockHp); } }

        float TunedHp(PartTotals t)
        {
            return Mathf.Max(10f, StockHp + t.Hp + _profile.ExtraHp);
        }

        float StockRpm { get { return Mathf.Max(100f, _profile.StockRpm); } }

        /// <summary>Stock RPM + part RPM gains, then scaled by the Top speed / RPM slider.</summary>
        float TunedRpm(PartTotals t)
        {
            return Mathf.Max(500f, (StockRpm + t.Rpm) * _profile.Get(StatCategory.TopSpeed));
        }

        /// <summary>
        /// Final multiplier for a category. Power comes from horsepower (tuned hp / stock hp);
        /// the others are slider value plus any part percentages.
        /// </summary>
        float CategoryMult(StatCategory c, PartTotals t)
        {
            switch (c)
            {
                case StatCategory.Power: return TunedHp(t) / StockHp;
                case StatCategory.Grip: return _profile.Get(c) * (1f + t.GripPct / 100f);
                case StatCategory.Steering: return _profile.Get(c) * (1f + t.SteerPct / 100f);
                case StatCategory.Suspension: return _profile.Get(c) * (1f + t.SuspPct / 100f);
                case StatCategory.TopSpeed: return TunedRpm(t) / StockRpm * (1f + t.SpeedPct / 100f);
                default: return _profile.Get(c);
            }
        }

        float EffectiveMult(TunableStat s, PartTotals t)
        {
            float o;
            return _profile.Overrides.TryGetValue(s.Key, out o) ? o : CategoryMult(s.Category, t);
        }

        float TunedMass(PartTotals t)
        {
            return Mathf.Max(20f, _originalMass * _profile.WeightMult + t.Kg);
        }

        // ---- sled discovery ---------------------------------------------------
        void FindSled(bool userAsked)
        {
            _candidates.Clear();
            var cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;

            // One candidate per root object: its heaviest non-kinematic rigidbody.
            var byRoot = new Dictionary<Transform, Rigidbody>();
            foreach (var rb in UnityEngine.Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
            {
                if (rb == null || rb.isKinematic || !rb.gameObject.activeInHierarchy) continue;
                var root = rb.transform.root;
                Rigidbody existing;
                if (!byRoot.TryGetValue(root, out existing) || rb.mass > existing.mass)
                    byRoot[root] = rb;
            }

            // Cheap score first, then scan the best few. Only objects with an engine (power values)
            // count as sleds, so walking around on foot doesn't pick up trees or level objects.
            var ranked = byRoot.Values
                .Select(rb => new { rb, score = QuickScore(rb, camPos) })
                .OrderByDescending(x => x.score)
                .Take(8)
                .Select(x =>
                {
                    var root = x.rb.transform.root.gameObject;
                    var st = StatScanner.Scan(root);
                    bool isSled = VehicleInfo.Find(root) != null || st.Any(s => s.Category == StatCategory.Power);
                    return new { x.rb, isSled, hasController = HasSledController(root), score = x.score + 10f * Math.Min(20, st.Count) };
                })
                .Where(x => x.isSled)
                .OrderByDescending(x => x.score)
                .ToList();

            // Sledders' real sleds carry a SnowmobileController script. When the game has that script,
            // only objects with it count, even when you're on foot and no sled is nearby; level objects
            // that merely reference sled data are dropped.
            if (GameHasSledController() || ranked.Any(x => x.hasController))
                ranked = ranked.Where(x => x.hasController).ToList();

            foreach (var x in ranked) _candidates.Add(x.rb);

            if (_candidates.Count == 0)
            {
                if (userAsked) _status = "No sled found. Get on a sled, then press Find sled.";
                return;
            }
            SelectCandidate(0);
        }

        static bool? _gameHasSledController;

        /// <summary>True when the game's code defines a SnowmobileController script (checked once).</summary>
        static bool GameHasSledController()
        {
            if (_gameHasSledController.HasValue) return _gameHasSledController.Value;
            bool found = false;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "Assembly-CSharp") continue;
                try { found = asm.GetType("SnowmobileController", false) != null; } catch { }
                break;
            }
            _gameHasSledController = found;
            return found;
        }

        static bool HasSledController(GameObject root)
        {
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && mb.GetType().Name.StartsWith("SnowmobileController", StringComparison.Ordinal))
                    return true;
            return false;
        }

        static float QuickScore(Rigidbody rb, Vector3 camPos)
        {
            float s = 0f;
            string n = (rb.transform.root.name + " " + rb.name).ToLowerInvariant();
            foreach (var kw in new[] { "sled", "snowmobile", "snowmachine", "vehicle", "player", "machine" })
                if (n.Contains(kw)) s += 100f;
            if (rb.mass >= 50f) s += 30f;
            s -= Vector3.Distance(rb.position, camPos) * 0.5f;
            return s;
        }

        void SelectCandidate(int index)
        {
            if (_candidates.Count == 0) return;
            SaveIfPending();
            RestoreAll();

            _candidateIndex = ((index % _candidates.Count) + _candidates.Count) % _candidates.Count;
            var rb = _candidates[_candidateIndex];
            if (rb == null) { _status = "That object is gone. Press Rescan."; return; }

            var root = rb.transform.root.gameObject;
            _sledBody = rb;
            // Every sled's object is called "Snowmobile(Clone)", so use the model's real name when the game has one.
            _vehicle = VehicleInfo.Find(root);
            _sledName = _vehicle != null && !string.IsNullOrEmpty(_vehicle.DisplayName)
                ? _vehicle.DisplayName.Trim()
                : root.name.Replace("(Clone)", "").Trim();
            float stockMass;
            if (!_stockMass.TryGetValue(rb.GetInstanceID(), out stockMass))
                _stockMass[rb.GetInstanceID()] = stockMass = rb.mass;
            _originalMass = stockMass;
            _stats = StatScanner.Scan(root);
            // The rev limiter is a hidden copy of the sled's maxRpm made at spawn; find it by its value.
            if (_vehicle != null && _vehicle.MaxRpm > 0f)
                _stats.AddRange(StatScanner.FindMirrors(root, _vehicle.MaxRpm, StatCategory.TopSpeed, "rev limiter"));

            _profile = TuneProfile.Load(TuneProfile.FileFor(_dataDir, _sledName));
            if (_profile.StockHp <= 0f)
                _profile.StockHp = _vehicle != null && _vehicle.HorsePower > 0f ? _vehicle.HorsePower : PartsCatalog.GuessStockHp(_sledName);
            if (_profile.StockRpm <= 0f)
                _profile.StockRpm = _vehicle != null && _vehicle.MaxRpm > 0f ? _vehicle.MaxRpm : PartsCatalog.GuessStockRpm(_sledName);
            _audio.Attach(root, _vehicle);
            FindFuel(root);
            LoggerInstance.Msg(_clutch.Attach(root));
            ApplyAll();

            _status = _stats.Count > 0
                ? "Found " + _stats.Count + " tunable values on " + _sledName + "."
                : "Found " + _sledName + " but no tunable values. Use 'Dump fields' and send me the file.";
            LoggerInstance.Msg(_status);
        }

        void ClearSled()
        {
            // Put shared preset assets back to stock so a sled spawned later starts clean.
            RestoreAll();
            _audio.Detach();
            _clutch.Detach();
            _fuelCtrl = null;
            _fuelUsage = _fuelEnabled = null;
            _stockMode = false; // the next sled starts with its build on
            _lastBuildLog = null;
            _pendingBuildLog = null;
            _sledBody = null;
            _vehicle = null;
            _sledName = null;
            _stats = new List<TunableStat>();
            _profile = new TuneProfile();
        }

        // ---- applying values ---------------------------------------------------
        void ApplyAll()
        {
            if (_sledBody == null) return;
            // F9 stock mode: everything at stock until you switch back. Your build stays saved.
            if (_stockMode) { RestoreAll(); return; }
            var t = Totals();
            foreach (var s in _stats)
                if (s.Alive) s.Set(s.Original * EffectiveMult(s, t));
            _sledBody.mass = TunedMass(t);
            _clutch.Apply(t.Engage + _profile.ClutchEngage, t.HookupPct + _profile.ClutchHookup, t.FeatherPct + _profile.ClutchFeather);
            LogBuild(t);
            SetFuel(FuelMult(t));
            if (_soundOn) _audio.Apply(t.Turbo, t.LoudPct);
            else _audio.Restore();
        }

        string _lastBuildLog;

        /// <summary>Logs the build when it changes, so power can be compared from the log.</summary>
        void LogBuild(PartTotals t)
        {
            var fitted = _catalog.Select(FittedPart).Where(p => !p.IsStock).Select(p => p.Name).ToArray();
            string line = "Build on " + _sledName + ": " + StockHp.ToString("0", Inv) + " -> " + TunedHp(t).ToString("0", Inv) + " hp, " +
                          StockRpm.ToString("0", Inv) + " -> " + TunedRpm(t).ToString("0", Inv) + " rpm, " +
                          _originalMass.ToString("0", Inv) + " -> " + TunedMass(t).ToString("0", Inv) + " kg, " +
                          _clutch.Summary() + "; parts: " +
                          (fitted.Length > 0 ? string.Join(", ", fitted) : "all stock");
            if (line == _lastBuildLog) { _pendingBuildLog = null; return; }
            // While a slider is being dragged, wait and log only the value it's let go at.
            if (GUIUtility.hotControl != 0) { _pendingBuildLog = line; return; }
            _pendingBuildLog = null;
            _lastBuildLog = line;
            LoggerInstance.Msg(line);
        }

        string _pendingBuildLog;

        /// <summary>Writes the build line held back during a slider drag, once the mouse is released.</summary>
        void FlushBuildLog()
        {
            if (_pendingBuildLog == null || GUIUtility.hotControl != 0) return;
            string line = _pendingBuildLog;
            _pendingBuildLog = null;
            if (line == _lastBuildLog) return;
            _lastBuildLog = line;
            LoggerInstance.Msg(line);
        }

        void RestoreAll()
        {
            foreach (var s in _stats)
                if (s.Alive) s.Set(s.Original);
            if (_sledBody != null) _sledBody.mass = _originalMass;
            _clutch.Restore();
            SetFuel(1f);
            _audio.Restore();
        }

        void ToggleStockMode()
        {
            if (_sledBody == null) return;
            _stockMode = !_stockMode;
            ApplyAll();
            var t = Totals();
            _toast = _stockMode
                ? "<color=#66CCFF><b>STOCK</b></color>   " + StockHp.ToString("0", Inv) + " hp, " + StockRpm.ToString("0", Inv) + " rpm   <size=11><color=#AAAAAA>F9 for your build</color></size>"
                : "<color=#FFED1A><b>TUNED</b></color>   " + TunedHp(t).ToString("0", Inv) + " hp, " + TunedRpm(t).ToString("0", Inv) + " rpm   <size=11><color=#AAAAAA>F9 for stock</color></size>";
            _toastUntil = Time.unscaledTime + 2.5f;
            LoggerInstance.Msg("Switched to " + (_stockMode ? "stock" : "tuned") + " (F9).");
        }

        // ---- fuel ------------------------------------------------------------------
        /// <summary>Finds the sled's fuelUsageMultiplier (how fast fuel burns) and its fuel on/off switch.</summary>
        void FindFuel(GameObject root)
        {
            _fuelCtrl = null; _fuelUsage = _fuelEnabled = null;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null || mb.GetType().Name != "SnowmobileController") continue;
                var f = mb.GetType().GetField("fuelUsageMultiplier", all);
                if (f == null || f.FieldType != typeof(float)) continue;
                _fuelCtrl = mb;
                _fuelUsage = f;
                _fuelEnabled = mb.GetType().GetField("enableFuelConsumption", all);
                if (_fuelEnabled != null && _fuelEnabled.FieldType != typeof(bool)) _fuelEnabled = null;
                _fuelStock = (float)f.GetValue(mb);
                _fuelLogged = _fuelStock; // log again only when parts change it
                _fuelWritten = _fuelStock; // as found = stock (FindFuel runs after RestoreAll, so nothing of ours is on it)
                break;
            }
            LoggerInstance.Msg(_fuelUsage != null
                ? "Fuel: fuelUsageMultiplier stock " + _fuelStock.ToString("0.###", Inv) + ", fuel use " + (FuelUseOn() ? "on" : "off in this mode")
                : "Fuel: fuelUsageMultiplier not found, fuel parts won't change anything.");
        }

        /// <summary>Fuel burned per second compared with stock: more with turbos, less with a bigger tank.</summary>
        static float FuelMult(PartTotals t)
        {
            return Mathf.Max(0.05f, (1f + t.FuelPct / 100f) / Mathf.Max(0.05f, 1f + t.TankPct / 100f));
        }

        void SetFuel(float mult)
        {
            if (_fuelCtrl == null || _fuelUsage == null) return;
            try
            {
                // The game's FuelManager sets this value itself when fuel settings or the game mode change
                // (it's 0 while fuel is off). If it's no longer what we last wrote, the game's new value is the stock one.
                float cur = (float)_fuelUsage.GetValue(_fuelCtrl);
                if (Math.Abs(cur - _fuelWritten) > 1e-6f)
                {
                    if (Math.Abs(cur - _fuelStock) > 1e-6f)
                        LoggerInstance.Msg("Fuel: game set fuelUsageMultiplier to " + cur.ToString("0.###", Inv) + " (was " +
                                           _fuelStock.ToString("0.###", Inv) + "), using that as stock.");
                    _fuelStock = cur;
                }
                _fuelWritten = _fuelStock * mult;
                _fuelUsage.SetValue(_fuelCtrl, _fuelWritten);
                if (Math.Abs(_fuelWritten - _fuelLogged) > 1e-4f)
                {
                    _fuelLogged = _fuelWritten;
                    LoggerInstance.Msg("Fuel: fuelUsageMultiplier set to " + _fuelWritten.ToString("0.###", Inv) + " (stock " +
                                       _fuelStock.ToString("0.###", Inv) + " x" + mult.ToString("0.###", Inv) +
                                       (mult > 1.001f ? ", burns faster" : mult < 0.999f ? ", a tank lasts longer" : ", same as stock") +
                                       (FuelUseOn() ? "" : "; fuel use is off in this mode") + ")");
                }
            }
            catch (Exception ex) { LoggerInstance.Warning("Could not set fuel use: " + ex.Message); _fuelUsage = null; }
        }

        bool FuelUseOn()
        {
            try { return _fuelEnabled == null || _fuelCtrl == null || (bool)_fuelEnabled.GetValue(_fuelCtrl); }
            catch { return true; }
        }

        // ---- boost gauge -------------------------------------------------------------
        /// <summary>Peak boost on the gauge: a stock turbo makes about 9 psi, the upgrade parts more.</summary>
        float PeakPsi(int turboLevel)
        {
            if (_audio.StockTurbo) return turboLevel >= 2 ? 15f : turboLevel == 1 ? 11f : 9f;
            return turboLevel >= 2 ? 14f : turboLevel == 1 ? 9f : 0f;
        }

        /// <summary>Should a boost gauge show now? Gives the current psi and the top of the scale.</summary>
        bool BoostNow(out float psi, out float dialMax)
        {
            psi = dialMax = 0f;
            if (_sledBody == null || !_gaugeOn || _audio.Broken) return false;
            float peak = PeakPsi(_stockMode ? 0 : Totals().Turbo);
            if (peak <= 0f) return false;
            psi = _audio.Boost * peak;
            dialMax = Mathf.Ceil((peak + 3f) / 5f) * 5f;
            return true;
        }

        /// <summary>The HUD-style gauge is a copy of the game's RPM gauge, so it is updated here (once per frame).</summary>
        void UpdateBrandGauge()
        {
            float psi, dialMax;
            bool show = BoostNow(out psi, out dialMax) && _gaugeHud;
            _brand.Scale = 0.75f * _gaugeScale;
            _brand.Update(show, psi, dialMax);
        }

        // ---- overlays (shown even when the panel is closed) -------------------------
        void DrawOverlays()
        {
            if (_sledBody == null) return;
            float now = Time.unscaledTime;

            // Boost gauge, for sleds with a turbo (stock or fitted): the sled's own HUD style when the game has one,
            // otherwise the mod's drawn gauge.
            float psi, dialMax;
            if (BoostNow(out psi, out dialMax))
            {
                if (_gaugeHud && _brand.UsingHud)
                {
                    _brand.Draw(_open);
                }
                else
                {
                    _gauge.Size = 150f * _gaugeScale;
                    _gauge.Draw(psi, dialMax, _open);
                }
            }
            if (_gauge.Moved || _brand.Moved) { _gauge.Moved = _brand.Moved = false; _settingsSaveAt = now + 1f; }
            if (_settingsSaveAt > 0f && now >= _settingsSaveAt) { _settingsSaveAt = -1f; SaveSettings(); }

            // Top-centre banner: F9 switch, timer running, or the last result.
            string text = null;
            if (now < _toastUntil) text = _toast;
            else if (_timerOn && _timer.Running && _timer.Elapsed > 0.2f)
            {
                float v = PerfTimer.ToUnits(_sledBody.linearVelocity.magnitude * 3.6f, _timer.Mph);
                text = "<color=#FFED1A><b>TIMING</b></color>   " + _timer.Elapsed.ToString("0.0", Inv) + " s   " +
                       v.ToString("0", Inv) + " " + _timer.Unit(_timer.Mph);
            }
            else if (_timerOn && _timer.LastFinished != null && now - _timer.LastFinishedAt < 8f)
            {
                var r = _timer.LastFinished;
                var b = _timer.Best(r.Sled, r.Mode, r.Mph, 1);
                text = "<color=" + (r.Mode == "Stock" ? "#66CCFF" : "#FFED1A") + "><b>" + r.Mode.ToUpperInvariant() + "</b></color>   " +
                       _timer.Describe(r) +
                       (b != null && r.Splits[1] != null ? "   <size=11><color=#AAAAAA>best " + b.Value.ToString("0.00", Inv) + " s</color></size>" : "");
            }
            else if (_stockMode) text = "<color=#66CCFF><b>STOCK</b></color>  <size=11><color=#AAAAAA>F9 for your build</color></size>";

            if (text != null)
            {
                var size = _banner.CalcSize(new GUIContent(text));
                float w = Mathf.Min(Screen.width - 20f, size.x + 30f);
                GUI.Label(new Rect((Screen.width - w) / 2f, 14f, w, 30f), text, _banner);
            }
        }

        // ---- settings for every sled (UserData/SledTuner/settings.cfg) -------------------
        float _settingsSaveAt = -1f;

        void LoadSettings()
        {
            try
            {
                string path = Path.Combine(_dataDir, "settings.cfg");
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path))
                {
                    var kv = line.Split('=');
                    if (kv.Length != 2) continue;
                    string k = kv[0].Trim().ToLowerInvariant(), v = kv[1].Trim();
                    float f;
                    bool isNum = float.TryParse(v, NumberStyles.Float, Inv, out f);
                    switch (k)
                    {
                        case "partsounds": _soundOn = v != "0"; break;
                        case "boostgauge": _gaugeOn = v != "0"; break;
                        case "timer": _timerOn = v != "0"; break;
                        case "units": _timer.Mph = v.Equals("mph", StringComparison.OrdinalIgnoreCase); break;
                        case "gaugex": if (isNum) _gauge.X = f; break;
                        case "gaugey": if (isNum) _gauge.Y = f; break;
                        case "gaugehud": _gaugeHud = v != "0"; break;
                        case "gaugesize": if (isNum) _gaugeScale = Mathf.Clamp(f, 0.5f, 1.5f); break;
                        case "hudgaugex": if (isNum) _brand.OffX = f; break;
                        case "hudgaugey": if (isNum) _brand.OffY = f; break;
                    }
                }
            }
            catch (Exception ex) { LoggerInstance.Warning("Could not read settings.cfg: " + ex.Message); }
        }

        void SaveSettings()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("PartSounds=" + (_soundOn ? "1" : "0"));
                sb.AppendLine("BoostGauge=" + (_gaugeOn ? "1" : "0"));
                sb.AppendLine("Timer=" + (_timerOn ? "1" : "0"));
                sb.AppendLine("Units=" + (_timer.Mph ? "mph" : "kmh"));
                sb.AppendLine("GaugeX=" + _gauge.X.ToString("0", Inv));
                sb.AppendLine("GaugeY=" + _gauge.Y.ToString("0", Inv));
                sb.AppendLine("GaugeHud=" + (_gaugeHud ? "1" : "0"));
                sb.AppendLine("GaugeSize=" + _gaugeScale.ToString("0.00", Inv));
                if (!float.IsNaN(_brand.OffX) && !float.IsNaN(_brand.OffY))
                {
                    sb.AppendLine("HudGaugeX=" + _brand.OffX.ToString("0", Inv));
                    sb.AppendLine("HudGaugeY=" + _brand.OffY.ToString("0", Inv));
                }
                File.WriteAllText(Path.Combine(_dataDir, "settings.cfg"), sb.ToString());
            }
            catch (Exception ex) { LoggerInstance.Warning("Could not save settings.cfg: " + ex.Message); }
        }

        void Changed()
        {
            ApplyAll();
            _saveAt = Time.unscaledTime + 1.5f;
        }

        void SaveIfPending()
        {
            if (_saveAt < 0f || _sledName == null) { _saveAt = -1f; return; }
            _saveAt = -1f;
            try { _profile.Save(TuneProfile.FileFor(_dataDir, _sledName)); }
            catch (Exception ex) { LoggerInstance.Warning("Could not save settings: " + ex.Message); }
        }

        /// <summary>Sets the whole build: listed categories get that part (by position in the list), the rest go stock.</summary>
        void ApplyPreset(string name, Dictionary<string, int> picks)
        {
            _profile.Parts.Clear();
            _profile.ExtraHp = 0f;
            foreach (var cat in _catalog)
            {
                int idx;
                if (picks.TryGetValue(cat.Name, out idx) && idx > 0 && idx < cat.Parts.Count)
                    _profile.Parts[cat.Name] = cat.Parts[idx].Name;
            }
            Changed();
            _status = "Build set: " + name;
        }

        static Dictionary<string, int> Picks(params object[] pairs)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) d[(string)pairs[i]] = (int)pairs[i + 1];
            return d;
        }

        void SetOpen(bool open)
        {
            if (open == _open) return;
            _open = open;
            if (open)
            {
                _prevLock = Cursor.lockState;
                _prevVisible = Cursor.visible;
                if (_sledBody == null) FindSled(false);
            }
            else
            {
                Cursor.lockState = _prevLock;
                Cursor.visible = _prevVisible;
                SaveIfPending();
            }
        }

        // ---- UI ----------------------------------------------------------------
        // Anything that changes how many controls are drawn (tabs, foldouts, rescans) must wait for the
        // next Layout pass, or Unity's IMGUI throws "Getting control N's position" errors.
        readonly List<Action> _deferred = new List<Action>();
        void Defer(Action a) { _deferred.Add(a); }

        void DrawWindow(int id)
        {
            if (Event.current.type == EventType.Layout && _deferred.Count > 0)
            {
                var run = _deferred.ToArray();
                _deferred.Clear();
                foreach (var a in run) a();
            }

            GUILayout.BeginHorizontal();
            GUILayout.Label("F8 to hide  ·  drag the title bar to move", _small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("CLOSE", _button, GUILayout.Width(70))) SetOpen(false);
            GUILayout.EndHorizontal();

            if (_sledBody == null)
            {
                GUILayout.Space(8);
                GUILayout.Label("No sled found yet. Get on a sled, then press Find sled.", _rich);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Find sled", _button)) Defer(() => FindSled(true));
                if (GUILayout.Button("Dump scene info", _button)) DumpFields();
                GUILayout.EndHorizontal();
                DrawStatus();
                GUI.DragWindow(new Rect(0, 0, 10000, 24));
                return;
            }

            var totals = Totals();
            DrawBuildHeader(totals);

            // Tabs
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Parts", _tab == Tab.Parts ? _onButton : _tabButton)) Defer(() => _tab = Tab.Parts);
            if (GUILayout.Button("Sliders", _tab == Tab.Sliders ? _onButton : _tabButton)) Defer(() => _tab = Tab.Sliders);
            if (GUILayout.Button("What's changing", _tab == Tab.Changes ? _onButton : _tabButton)) Defer(() => _tab = Tab.Changes);
            if (GUILayout.Button("Timer & gauge", _tab == Tab.Timer ? _onButton : _tabButton)) Defer(() => _tab = Tab.Timer);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#AAAAAA>Wrong sled? (" + (_candidateIndex + 1) + "/" + _candidates.Count + ")</color>", _small);
            if (GUILayout.Button("< Prev", _button, GUILayout.Width(60))) Defer(() => SelectCandidate(_candidateIndex - 1));
            if (GUILayout.Button("Next >", _button, GUILayout.Width(60))) Defer(() => SelectCandidate(_candidateIndex + 1));
            if (GUILayout.Button("Rescan", _button, GUILayout.Width(60))) Defer(() => FindSled(true));
            GUILayout.EndHorizontal();
            GUILayout.Space(4);

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Clamp(Screen.height - 330f, 200f, 480f)));
            switch (_tab)
            {
                case Tab.Parts: DrawPartsTab(totals); break;
                case Tab.Sliders: DrawSlidersTab(totals); break;
                case Tab.Changes: DrawChanges(totals); break;
                case Tab.Timer: DrawTimerTab(); break;
            }
            GUILayout.EndScrollView();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset all to stock", _button))
            {
                Defer(() =>
                {
                    _profile.ResetAll();
                    Changed();
                    _status = "Everything back to stock.";
                });
            }
            if (GUILayout.Button("Dump fields", _button)) DumpFields();
            GUILayout.EndHorizontal();
            GUILayout.Label("<color=#AAAAAA>Parts apply right away and save for each sled.</color>", _small);
            DrawStatus();

            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }

        void DrawBuildHeader(PartTotals t)
        {
            float stock = StockHp, tuned = TunedHp(t), mass = TunedMass(t);
            float stockRpm = StockRpm, tunedRpm = TunedRpm(t);

            GUILayout.BeginHorizontal();
            GUILayout.Label("<size=16><b>" + _sledName + "</b></size>", _rich);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_stockMode ? "STOCK  (F9)" : "TUNED  (F9)", _stockMode ? _stockButton : _onButton, GUILayout.Width(110)))
                Defer(ToggleStockMode);
            GUILayout.EndHorizontal();
            if (_stockMode)
                GUILayout.Label("<color=#66CCFF>Stock mode: the sled is running stock right now. Your build is kept; press F9 to switch back.</color>", _small);

            // Stock ratings (what "stock" means for this sled), adjustable
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#AAAAAA>stock rating</color>  " + stock.ToString("0", Inv) + " hp", _small, GUILayout.ExpandWidth(false));
            if (GUILayout.Button("-5", _button, GUILayout.Width(32))) { _profile.StockHp = Mathf.Max(5f, stock - 5f); Changed(); }
            if (GUILayout.Button("+5", _button, GUILayout.Width(32))) { _profile.StockHp = stock + 5f; Changed(); }
            GUILayout.Space(12);
            GUILayout.Label(stockRpm.ToString("0", Inv) + " rpm", _small, GUILayout.ExpandWidth(false));
            if (GUILayout.Button("-50", _button, GUILayout.Width(38))) { _profile.StockRpm = Mathf.Max(1000f, stockRpm - 50f); Changed(); }
            if (GUILayout.Button("+50", _button, GUILayout.Width(38))) { _profile.StockRpm = stockRpm + 50f; Changed(); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // If the game has no matching values, say so instead of showing gains that do nothing.
            bool hasPower = Found(StatCategory.Power), hasRpm = Found(StatCategory.TopSpeed);
            string hpPart = hasPower
                ? "<color=#AAAAAA>Horsepower</color>  " + stock.ToString("0", Inv) + " → <color=#FFED1A><b>" + tuned.ToString("0", Inv) + " hp</b></color>" +
                  "  <size=11>" + HpDelta(tuned - stock) + "</size>"
                : "<color=#AAAAAA>Horsepower</color>  " + stock.ToString("0", Inv) + " → <color=#888888>" + tuned.ToString("0", Inv) +
                  " hp</color>  <size=11><color=#FF8866>not found in game</color></size>";
            string rpmPart = hasRpm
                ? "<color=#AAAAAA>RPM</color>  " + stockRpm.ToString("0", Inv) + " → <color=#FFED1A><b>" + tunedRpm.ToString("0", Inv) + " rpm</b></color>" +
                  "  <size=11>" + Delta(tunedRpm - stockRpm, "rpm") + "</size>"
                : "<color=#AAAAAA>RPM</color>  " + stockRpm.ToString("0", Inv) + " → <color=#888888>" + tunedRpm.ToString("0", Inv) +
                  " rpm</color>  <size=11><color=#FF8866>not found in game</color></size>";
            GUILayout.Label(hpPart + "      " + rpmPart, _big);
            GUILayout.Label(
                "<color=#AAAAAA>Weight</color>  " + _originalMass.ToString("0", Inv) + " → <b>" + mass.ToString("0", Inv) + " kg</b>" +
                "      <color=#AAAAAA>hp/100kg</color>  <b>" + (tuned / mass * 100f).ToString("0.0", Inv) + "</b>", _big);

            // Power bar: full at 2.5x stock horsepower
            Rect r = GUILayoutUtility.GetRect(10f, 8f, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(r, _barBg);
            float frac = Mathf.Clamp01(tuned / (stock * 2.5f));
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * frac, r.height), _barFill);

            var fitted = _catalog.Select(FittedPart).Where(p => !p.IsStock).Select(p => p.Name).ToList();
            if (_profile.ExtraHp != 0f) fitted.Add("extra power " + HpPlain(_profile.ExtraHp));
            GUILayout.Label("<color=#AAAAAA>Fitted: " + (fitted.Count > 0 ? string.Join(", ", fitted.ToArray()) : "all stock") + "</color>", _small);

            // Fuel, only when a part changes it.
            if (t.FuelPct != 0f || t.TankPct != 0f)
            {
                float fm = FuelMult(t);
                string fuel = "<color=#AAAAAA>Fuel</color>  " +
                              (t.TankPct != 0f ? "tank " + (t.TankPct > 0 ? "+" : "") + t.TankPct.ToString("0", Inv) + "%   " : "") +
                              (t.FuelPct != 0f ? "use " + (t.FuelPct > 0 ? "+" : "") + t.FuelPct.ToString("0", Inv) + "%   " : "") +
                              "<color=#AAAAAA>a tank lasts</color> <b>x" + (1f / fm).ToString("0.00", Inv) + "</b>";
                if (_fuelUsage == null) fuel += "  <size=11><color=#FF8866>not found in game</color></size>";
                else if (!FuelUseOn()) fuel += "  <size=11><color=#AAAAAA>(fuel use is switched off in this game mode)</color></size>";
                GUILayout.Label(fuel, _small);
            }

            // Handling categories the game doesn't seem to have; hidden when everything was found.
            var missing = new List<string>();
            if (!Found(StatCategory.Grip)) missing.Add("grip");
            if (!Found(StatCategory.Steering)) missing.Add("steering");
            if (!Found(StatCategory.Suspension)) missing.Add("suspension");
            if (missing.Count > 0)
                GUILayout.Label("<color=#FF8866>Not found in game: " + string.Join(", ", missing.ToArray()) +
                                ". Upgrades for these won't change the sled. Press Dump fields and send the file to check.</color>", _small);
            GUILayout.Space(4);
        }

        bool Found(StatCategory c)
        {
            foreach (var s in _stats)
                if (s.Category == c) return true;
            return false;
        }

        void DrawPartsTab(PartTotals t)
        {
            // Extra power, in horsepower
            GUILayout.Label("<color=#FFED1A><b>EXTRA POWER</b></color>", _rich);
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Space(8);
            float extra = GUILayout.HorizontalSlider(_profile.ExtraHp, -50f, 300f, GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            extra = Mathf.Round(extra / 5f) * 5f;
            GUILayout.Label("<b>" + HpDelta(extra) + "</b>", _rich, GUILayout.Width(80));
            if (GUILayout.Button("0 hp", _button, GUILayout.Width(50))) extra = 0f;
            GUILayout.EndHorizontal();
            if (Math.Abs(extra - _profile.ExtraHp) > 0.01f) { _profile.ExtraHp = extra; Changed(); }
            GUILayout.Label("<color=#AAAAAA>Added on top of your parts. The mod turns horsepower into the game's own engine values (x" +
                            CategoryMult(StatCategory.Power, t).ToString("0.00", Inv) + " right now).</color>", _small);
            GUILayout.Space(8);

            // Builds
            GUILayout.Label("<color=#FFED1A><b>BUILDS</b></color>  <color=#AAAAAA>one click sets every part</color>", _rich);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Stock", _button)) ApplyPreset("Stock", Picks());
            if (GUILayout.Button("Bolt-ons", _button))
                ApplyPreset("Bolt-ons", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2));
            if (GUILayout.Button("Handling", _button))
                ApplyPreset("Handling", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2, "Track", 1, "Skis", 1, "Shocks", 2));
            if (GUILayout.Button("Turbo", _button))
                ApplyPreset("Turbo", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2, "Tune / Turbo", 2, "Shocks", 1,
                                           "Fuel Tank", 1));
            if (GUILayout.Button("Full build", _button))
                ApplyPreset("Full build", Picks("Exhaust", 2, "Intake", 2, "Reeds", 1, "Clutch", 3, "Tune / Turbo", 3,
                                                "Track", 1, "Skis", 1, "Shocks", 3, "Fuel Tank", 2));
            GUILayout.EndHorizontal();
            GUILayout.Space(6);

            // Parts in sections (Engine, Handling, Fuel), two buttons per row
            float half = (_win.width - 60f) / 2f;
            string section = null;
            foreach (var cat in _catalog)
            {
                if (cat.Section != section)
                {
                    section = cat.Section;
                    GUILayout.Space(8);
                    GUILayout.Label("<b>" + (section ?? "Other").ToUpperInvariant() + "</b>", _section);
                    Rect line = GUILayoutUtility.GetRect(10f, 2f, GUILayout.ExpandWidth(true));
                    GUI.DrawTexture(line, _barFill);
                    GUILayout.Space(2);
                }
                var fitted = FittedPart(cat);
                GUILayout.Label("<color=#FFED1A><b>" + cat.Name + "</b></color>   " + (fitted.IsStock ? "Stock" : fitted.Name), _header);
                for (int i = 0; i < cat.Parts.Count; i += 2)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = i; j < Math.Min(i + 2, cat.Parts.Count); j++)
                    {
                        var p = cat.Parts[j];
                        string label = p.IsStock ? "Stock " + cat.Name.ToLowerInvariant() : p.ButtonLabel();
                        if (GUILayout.Button(label, p == fitted ? _onButton : _button, GUILayout.Width(half)) && p != fitted)
                        {
                            if (p.IsStock) _profile.Parts.Remove(cat.Name);
                            else _profile.Parts[cat.Name] = p.Name;
                            Changed();
                            _status = cat.Name + ": " + (p.IsStock ? "stock" : p.Name);
                        }
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.Space(4);
            }
        }

        void DrawSlidersTab(PartTotals t)
        {
            GUILayout.Label("<color=#AAAAAA>Power is set in horsepower on the Parts tab (x" +
                            CategoryMult(StatCategory.Power, t).ToString("0.00", Inv) + "). Parts with grip/steer/susp/speed bonuses stack on top of these sliders.</color>", _small);
            GUILayout.Space(4);

            foreach (var c in Categories.All)
            {
                if (c == StatCategory.Power) continue;
                int count = _stats.Count(s => s.Category == c);
                float total = CategoryMult(c, t);
                if (c == StatCategory.TopSpeed && count > 0)
                {
                    float v0 = _profile.Get(c);
                    string rpmLabel = "Top speed / RPM\n<size=10><color=#AAAAAA>" + count + " value" + (count == 1 ? "" : "s") +
                                      ", " + TunedRpm(t).ToString("0", Inv) + " rpm with parts</color></size>";
                    if (MultSlider(rpmLabel, ref v0, 0.25f, 4f)) { _profile.Mult[c] = v0; Changed(); }
                    continue;
                }
                string label = Categories.Label(c) + (count == 0
                    ? "\n<size=10><color=#888888>nothing found</color></size>"
                    : "\n<size=10><color=#AAAAAA>" + count + " value" + (count == 1 ? "" : "s") + ", with parts x" + total.ToString("0.00", Inv) + "</color></size>");
                float v = _profile.Get(c);
                if (MultSlider(label, ref v, 0.25f, 4f)) { _profile.Mult[c] = v; Changed(); }
            }

            float w = _profile.WeightMult;
            string wLabel = "Weight\n<size=10><color=#AAAAAA>" + _originalMass.ToString("0", Inv) + " → " +
                            TunedMass(t).ToString("0", Inv) + " kg with parts</color></size>";
            if (MultSlider(wLabel, ref w, 0.5f, 1.5f)) { _profile.WeightMult = w; Changed(); }

            DrawClutchSliders(t);

            _keepApplied = GUILayout.Toggle(_keepApplied, " Keep re-applying every second (in case the game resets values)");
            bool sound = GUILayout.Toggle(_soundOn, " Part sounds (turbo sounds, louder or quieter exhaust)");
            if (sound != _soundOn) { _soundOn = sound; SaveSettings(); Changed(); }
            if (!string.IsNullOrEmpty(_audio.Status))
                GUILayout.Label("<color=" + (_audio.Broken ? "#FF8866" : "#AAAAAA") + ">" + _audio.Status + "</color>", _small);
            GUILayout.Space(6);

            bool adv = GUILayout.Toggle(_showAdvanced, (_showAdvanced ? "[-] " : "[+] ") +
                                        "<color=#FFED1A><b>ADVANCED</b></color>  (tune individual values)", _header);
            if (adv != _showAdvanced) Defer(() => _showAdvanced = adv);
            if (_showAdvanced) DrawAdvanced(t);
        }

        /// <summary>Clutch sliders. They add to the clutch parts' effects (see ClutchTuner for what the game does).</summary>
        void DrawClutchSliders(PartTotals t)
        {
            GUILayout.Space(6);
            GUILayout.Label("<color=#FFED1A><b>CLUTCH</b></color>", _rich);
            if (!_clutch.Found)
            {
                GUILayout.Label("<color=#888888>The clutch wasn't found on this sled, so these do nothing.</color>", _small);
                return;
            }
            GUILayout.Label("<color=#AAAAAA>Now: grabs at " + _clutch.Min.ToString("0", Inv) + " rpm, locked at " +
                            _clutch.Max.ToString("0", Inv) + " rpm (stock " + _clutch.StockMin.ToString("0", Inv) + "-" +
                            _clutch.StockMax.ToString("0", Inv) + "). Grabbing sooner and faster-climbing revs put power down sooner; " +
                            "power doesn't rise with RPM in this game.</color>", _small);

            float e = _profile.ClutchEngage;
            if (ValueSlider("Engagement\n<size=10><color=#AAAAAA>parts " + Signed0(t.Engage) + " rpm</color></size>",
                            ref e, -1500f, 1500f, 50f, Signed0(e) + " rpm")) { _profile.ClutchEngage = e; Changed(); }
            if (_clutch.HasSens && _clutch.StockSens > 0f)
            {
                float h = _profile.ClutchHookup;
                if (ValueSlider("Hook-up (rev climb)\n<size=10><color=#AAAAAA>parts " + Signed0(t.HookupPct) + "%</color></size>",
                                ref h, -50f, 200f, 5f, Signed0(h) + "%")) { _profile.ClutchHookup = h; Changed(); }
            }
            if (_clutch.HasFeather)
            {
                float f = _profile.ClutchFeather;
                if (ValueSlider("Light-throttle pull\n<size=10><color=#AAAAAA>parts " + Signed0(t.FeatherPct) + "%, now " +
                                Mathf.RoundToInt(_clutch.Feather * 100f) + "%</color></size>",
                                ref f, -10f, 60f, 5f, Signed0(f) + "%")) { _profile.ClutchFeather = f; Changed(); }
            }
        }

        static string Signed0(float v) { return (v > 0f ? "+" : "") + v.ToString("0", Inv); }

        /// <summary>A slider for a plain number, snapped to step, with a 0 button.</summary>
        bool ValueSlider(string label, ref float value, float min, float max, float step, string shown)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _rich, GUILayout.Width(170));
            GUILayout.BeginVertical();
            GUILayout.Space(8);
            float nv = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            nv = Mathf.Round(nv / step) * step;
            GUILayout.Label("<b>" + shown + "</b>", _rich, GUILayout.Width(110));
            if (GUILayout.Button("0", _button, GUILayout.Width(32))) nv = 0f;
            GUILayout.EndHorizontal();

            if (Math.Abs(nv - value) > 0.0001f) { value = nv; return true; }
            return false;
        }

        void DrawChanges(PartTotals t)
        {
            bool any = false;
            if (_clutch.Changed && !_stockMode)
            {
                any = true;
                GUILayout.Label("<color=#FFED1A>Clutch</color>  SnowmobileController.clutchRpmMin / Max:  " + Num(_clutch.StockMin) + "-" +
                                Num(_clutch.StockMax) + " → <b>" + Num(_clutch.Min) + "-" + Num(_clutch.Max) + "</b> rpm", _small);
                if (Math.Abs(_clutch.Sens - _clutch.StockSens) > 1e-5f && _clutch.StockSens > 0f)
                    GUILayout.Label("<color=#FFED1A>Clutch</color>  SnowmobileController.rpmSensitivity:  " + Num(_clutch.StockSens) +
                                    " → <b>" + Num(_clutch.Sens) + "</b>  " + Pct(_clutch.Sens / _clutch.StockSens), _small);
                if (Math.Abs(_clutch.Feather - _clutch.StockFeather) > 1e-4f)
                    GUILayout.Label("<color=#FFED1A>Clutch</color>  SnowmobileController.minThrottleOnClutchEngagement:  " +
                                    Num(_clutch.StockFeather) + " → <b>" + Num(_clutch.Feather) + "</b>", _small);
            }
            foreach (var c in Categories.All)
            {
                foreach (var s in _stats.Where(x => x.Category == c))
                {
                    float m = EffectiveMult(s, t);
                    if (Math.Abs(m - 1f) < 0.0001f) continue;
                    any = true;
                    GUILayout.Label(
                        "<color=#FFED1A>" + Categories.Short(c) + "</color>  " + s.Label + ":  " +
                        Num(s.Original) + " → <b>" + Num(s.Original * m) + "</b>  " + Pct(m), _small);
                }
            }
            float mass = TunedMass(t);
            if (Math.Abs(mass - _originalMass) > 0.01f)
            {
                any = true;
                GUILayout.Label("<color=#FFED1A>Weight</color>  Rigidbody.mass:  " + Num(_originalMass) + " → <b>" +
                                Num(mass) + "</b>  " + Pct(mass / _originalMass), _small);
            }
            float fuelMult = FuelMult(t);
            if (Math.Abs(fuelMult - 1f) > 0.0001f && _fuelUsage != null)
            {
                any = true;
                GUILayout.Label("<color=#FFED1A>Fuel</color>  SnowmobileController.fuelUsageMultiplier:  " + Num(_fuelStock) + " → <b>" +
                                Num(_fuelStock * fuelMult) + "</b>  " + Pct(fuelMult), _small);
            }
            if (_stockMode)
                GUILayout.Label("<color=#66CCFF>Stock mode is on (F9), so none of this is applied right now.</color>", _small);
            if (_soundOn && !string.IsNullOrEmpty(_audio.Status))
            {
                any = true;
                GUILayout.Label("<color=#FFED1A>Sound</color>  " + _audio.Status, _small);
            }
            if (!any) GUILayout.Label("<color=#888888>Nothing changed. The sled is stock.</color>", _small);
        }

        void DrawTimerTab()
        {
            GUILayout.Label("<color=#FFED1A><b>STOCK / TUNED</b></color>", _rich);
            GUILayout.Label("<color=#AAAAAA>Press <b>F9</b> while riding to switch this sled between stock and your build. Use it with the timer to compare.</color>", _small);
            GUILayout.Space(6);

            GUILayout.Label("<color=#FFED1A><b>PERFORMANCE TIMER</b></color>", _rich);
            GUILayout.Label("<color=#AAAAAA>Stop, then go: the timer starts when the sled moves, and shows the result at the top of the screen.</color>", _small);
            GUILayout.BeginHorizontal();
            bool timerOn = GUILayout.Toggle(_timerOn, " Timer on");
            if (timerOn != _timerOn) { _timerOn = timerOn; SaveSettings(); }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("km/h", !_timer.Mph ? _onButton : _button, GUILayout.Width(60))) { _timer.Mph = false; SaveSettings(); }
            if (GUILayout.Button("mph", _timer.Mph ? _onButton : _button, GUILayout.Width(60))) { _timer.Mph = true; SaveSettings(); }
            if (GUILayout.Button("Clear times", _button, GUILayout.Width(100))) Defer(() => _timer.Clear());
            GUILayout.EndHorizontal();
            string state = !_timerOn ? "off" : _timer.Running ? "timing..." : _timer.Armed ? "ready - go!" : "stop the sled to get ready";
            GUILayout.Label("<color=#AAAAAA>Timer: " + state + "</color>", _small);

            // Best times on this sled, stock vs tuned
            bool mph = _timer.Mph;
            var targets = _timer.Targets(mph);
            string u = _timer.Unit(mph);
            GUILayout.Label("<b>Best on " + _sledName + "</b>", _rich);
            foreach (var mode in new[] { "Stock", "Tuned" })
            {
                var bits = new List<string>();
                for (int i = 0; i < 2; i++)
                {
                    var b = _timer.Best(_sledName, mode, mph, i);
                    bits.Add("0-" + targets[i].ToString("0", Inv) + " " + (b != null ? b.Value.ToString("0.00", Inv) + " s" : "-"));
                }
                float top = _timer.BestTop(_sledName, mode, mph);
                bits.Add("top " + (top > 0f ? top.ToString("0", Inv) + " " + u : "-"));
                GUILayout.Label("<color=" + (mode == "Stock" ? "#66CCFF" : "#FFED1A") + ">" + mode + "</color>   " +
                                string.Join("    ", bits.ToArray()), _small);
            }

            var runs = _timer.History.Where(r => r.Sled == _sledName).Take(8).ToList();
            if (runs.Count > 0)
            {
                GUILayout.Space(4);
                GUILayout.Label("<b>Recent runs</b>", _rich);
                foreach (var r in runs)
                    GUILayout.Label("<color=#888888>" + r.When.ToString("HH:mm:ss", Inv) + "</color>  <color=" +
                                    (r.Mode == "Stock" ? "#66CCFF" : "#FFED1A") + ">" + r.Mode + "</color>   " + _timer.Describe(r), _small);
            }
            GUILayout.Space(8);

            GUILayout.Label("<color=#FFED1A><b>BOOST GAUGE</b></color>", _rich);
            GUILayout.Label("<color=#AAAAAA>Shows on sleds with a turbo (stock or fitted). Drag it to move it while this panel is open. " +
                            "Boost comes from the game's turbo; psi is scaled to the turbo part (stock turbo about 9 psi, Big Turbo Kit about 14-15).</color>", _small);
            GUILayout.BeginHorizontal();
            bool gaugeOn = GUILayout.Toggle(_gaugeOn, " Boost gauge on");
            if (gaugeOn != _gaugeOn) { _gaugeOn = gaugeOn; SaveSettings(); }
            GUILayout.Space(16);
            bool gaugeHud = GUILayout.Toggle(_gaugeHud, " Match the sled's HUD");
            if (gaugeHud != _gaugeHud) { _gaugeHud = gaugeHud; SaveSettings(); }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Reset position", _button, GUILayout.Width(120))) { _gauge.X = _gauge.Y = -1f; _brand.ResetPosition(); SaveSettings(); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Size", GUILayout.Width(40));
            float scale = GUILayout.HorizontalSlider(_gaugeScale, 0.5f, 1.5f);
            GUILayout.Label(Mathf.RoundToInt(_gaugeScale * 100f) + "%", GUILayout.Width(45));
            GUILayout.EndHorizontal();
            if (Mathf.Abs(scale - _gaugeScale) > 0.001f) { _gaugeScale = Mathf.Round(scale * 20f) / 20f; _settingsSaveAt = Time.unscaledTime + 1f; }
            if (_gaugeHud)
                GUILayout.Label("<color=#AAAAAA>" + (_brand.UsingHud
                    ? "Style: matches the sled's HUD" + (_brand.Brand != "" ? " (" + _brand.Brand + ", " + _brand.StyleName + ")" : " (" + _brand.StyleName + ")") + "."
                    : _brand.Broken ? "Style: the mod's own gauge (the sled's HUD couldn't be read; see the log)."
                    : "Style: the mod's own gauge until the game's HUD shows.") + "</color>", _small);
            int level = _stockMode ? 0 : Totals().Turbo;
            GUILayout.Label("<color=#AAAAAA>" + (PeakPsi(level) > 0f
                ? "Boost now: " + (_audio.Boost * PeakPsi(level)).ToString("0.0", Inv) + " psi (peak " + PeakPsi(level).ToString("0", Inv) + ")"
                : "No turbo on this sled right now, so the gauge is hidden.") + "</color>", _small);
        }

        void DrawAdvanced(PartTotals t)
        {
            if (_stats.Count == 0)
            {
                GUILayout.Label("<color=#888888>No values found on this sled.</color>", _small);
                return;
            }
            GUILayout.Label("<color=#AAAAAA>Tick a value to give it its own multiplier instead of its category (parts and horsepower stop affecting it).</color>", _small);
            foreach (var s in _stats)
            {
                float o;
                bool custom = _profile.Overrides.TryGetValue(s.Key, out o);
                GUILayout.BeginHorizontal();
                bool nowCustom = GUILayout.Toggle(custom, "", GUILayout.Width(18));
                GUILayout.Label(s.Label + "  <color=#888888>[" + Categories.Short(s.Category) + ", stock " + Num(s.Original) + "]</color>", _small);
                GUILayout.EndHorizontal();

                if (nowCustom != custom)
                {
                    var stat = s;
                    float start = CategoryMult(s.Category, t);
                    Defer(() =>
                    {
                        if (nowCustom) _profile.Overrides[stat.Key] = start;
                        else _profile.Overrides.Remove(stat.Key);
                        Changed();
                    });
                }
                if (custom)
                {
                    float v = _profile.Overrides[s.Key];
                    if (MultSlider("   value: " + Num(s.Original * v), ref v, 0f, 5f))
                    {
                        _profile.Overrides[s.Key] = v;
                        Changed();
                    }
                }
            }
        }

        bool MultSlider(string label, ref float value, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _rich, GUILayout.Width(170));
            GUILayout.BeginVertical();
            GUILayout.Space(8);
            float nv = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            nv = Mathf.Round(nv * 100f) / 100f;
            GUILayout.Label(Pct(nv), _rich, GUILayout.Width(110));
            if (GUILayout.Button("1x", _button, GUILayout.Width(32))) nv = 1f;
            GUILayout.EndHorizontal();

            if (Math.Abs(nv - value) > 0.0001f) { value = nv; return true; }
            return false;
        }

        void DrawStatus()
        {
            if (!string.IsNullOrEmpty(_status))
                GUILayout.Label("<color=#AAAAAA>" + _status + "</color>", _small);
        }

        static string Num(float v)
        {
            return Math.Abs(v) >= 100f ? v.ToString("0", Inv) : v.ToString("0.###", Inv);
        }

        static string HpPlain(float hp)
        {
            return (hp > 0 ? "+" : "") + hp.ToString("0", Inv) + " hp";
        }

        static string HpDelta(float hp)
        {
            return Delta(hp, "hp");
        }

        /// <summary>"+250 rpm" in yellow, "-5 hp" in blue, "+0 rpm" in grey.</summary>
        static string Delta(float v, string unit)
        {
            string color = v > 0.5f ? "#FFED1A" : v < -0.5f ? "#66CCFF" : "#AAAAAA";
            return "<color=" + color + ">" + (v > 0 ? "+" : "") + v.ToString("0", Inv) + " " + unit + "</color>";
        }

        static string Pct(float mult)
        {
            int p = Mathf.RoundToInt((mult - 1f) * 100f);
            string color = p > 0 ? "#FFED1A" : p < 0 ? "#66CCFF" : "#AAAAAA";
            return "<color=" + color + ">x" + mult.ToString("0.00", Inv) + " (" + (p > 0 ? "+" : "") + p + "%)</color>";
        }

        void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            var bg = Tex(new Color(0.09f, 0.09f, 0.11f, 0.97f));
            var btn = Tex(new Color(0.16f, 0.16f, 0.19f, 1f));
            var btnHover = Tex(new Color(0.24f, 0.24f, 0.28f, 1f));
            var yellow = Tex(Yellow);
            _barBg = Tex(new Color(0.16f, 0.16f, 0.19f, 1f));
            _barFill = yellow;

            _window = new GUIStyle(GUI.skin.window);
            _window.normal.background = bg;
            _window.onNormal.background = bg;
            _window.normal.textColor = Yellow;
            _window.onNormal.textColor = Yellow;
            _window.fontStyle = FontStyle.Bold;
            _window.fontSize = 15;
            _window.padding = new RectOffset(12, 12, 28, 10);

            _rich = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            _rich.normal.textColor = Color.white;

            _small = new GUIStyle(_rich) { fontSize = 11 };
            _big = new GUIStyle(_rich) { fontSize = 13 };

            _header = new GUIStyle(GUI.skin.label) { richText = true, fontSize = 13 };
            _header.normal.textColor = Color.white;
            _header.margin = new RectOffset(4, 4, 8, 2);

            _button = new GUIStyle(GUI.skin.button) { richText = true, fontStyle = FontStyle.Bold, fontSize = 11, wordWrap = true };
            _button.normal.background = btn;
            _button.hover.background = btnHover;
            _button.active.background = btnHover;
            _button.normal.textColor = Color.white;
            _button.hover.textColor = Yellow;
            _button.active.textColor = Yellow;

            _onButton = new GUIStyle(_button);
            _onButton.normal.background = yellow;
            _onButton.hover.background = yellow;
            _onButton.active.background = yellow;
            _onButton.normal.textColor = Color.black;
            _onButton.hover.textColor = Color.black;
            _onButton.active.textColor = Color.black;

            _tabButton = new GUIStyle(_button) { fontSize = 12 };

            var blue = Tex(new Color(0.4f, 0.8f, 1f));
            _stockButton = new GUIStyle(_onButton);
            _stockButton.normal.background = blue;
            _stockButton.hover.background = blue;
            _stockButton.active.background = blue;

            _section = new GUIStyle(_rich) { fontSize = 14, margin = new RectOffset(4, 4, 6, 0) };
            _section.normal.textColor = Yellow;

            _banner = new GUIStyle(_rich) { fontSize = 15, alignment = TextAnchor.MiddleCenter, wordWrap = false, padding = new RectOffset(12, 12, 4, 4) };
            _banner.normal.background = Tex(new Color(0.07f, 0.07f, 0.09f, 0.85f));
        }

        static Texture2D Tex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        // ---- diagnostics --------------------------------------------------------
        /// <summary>
        /// Writes every script and number on the sled (and nearby physics objects) to a text file.
        /// If the tuner misses something, send this file over so the keyword lists can be fixed.
        /// </summary>
        void DumpFields()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("Sled Tuner field dump  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                sb.AppendLine("Unity " + Application.unityVersion);
                sb.AppendLine();

                sb.AppendLine("== Sled candidates (best first) ==");
                for (int i = 0; i < _candidates.Count; i++)
                {
                    var rb = _candidates[i];
                    if (rb == null) continue;
                    sb.AppendLine((i == _candidateIndex && _sledBody != null ? " * " : "   ") +
                                  rb.transform.root.name + "  (rigidbody on '" + rb.name + "', mass " + rb.mass.ToString("0.##", Inv) + ")");
                }
                sb.AppendLine();

                if (_sledBody != null)
                {
                    var tuned = new HashSet<string>(_stats.Select(s => s.Key));
                    var root = _sledBody.transform.root.gameObject;
                    sb.AppendLine("== Components on " + root.name + " ==");
                    sb.AppendLine("Rigidbody '" + _sledBody.name + "': stock mass " + _originalMass.ToString("0.##", Inv) +
                                  ", centerOfMass " + _sledBody.centerOfMass.ToString());
                    if (_vehicle != null)
                        sb.AppendLine("Vehicle asset '" + _vehicle.Asset.name + "': displayName " + _vehicle.DisplayName +
                                      ", horsePower " + _vehicle.HorsePower.ToString("0.##", Inv) +
                                      ", maxRpm " + _vehicle.MaxRpm.ToString("0", Inv));
                    else
                        sb.AppendLine("Vehicle asset: not found");
                    foreach (var s in _stats.Where(x => x.Label.EndsWith("rev limiter")))
                        sb.AppendLine("Rev limiter: " + s.Key + " = " + s.Read().ToString("0", Inv) + " (stock " + s.Original.ToString("0", Inv) + ")");
                    foreach (var comp in root.GetComponentsInChildren<Component>(true))
                    {
                        if (comp == null) continue;
                        var type = comp.GetType();
                        string path = StatScanner.PathFrom(root.transform, comp.transform);
                        sb.AppendLine();
                        sb.AppendLine("[" + path + "]  " + type.FullName + "  (" + type.Assembly.GetName().Name + ")");
                        if (comp is MonoBehaviour && !StatScanner.ShouldSkipType(type))
                            DumpObject(sb, comp, type, path + "/" + type.Name, "    ", tuned, 0);
                    }
                }

                string file = Path.Combine(_dataDir, "dump_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv) + ".txt");
                File.WriteAllText(file, sb.ToString());
                _status = "Saved " + file;
                LoggerInstance.Msg("Field dump written to " + file);
            }
            catch (Exception ex)
            {
                _status = "Dump failed: " + ex.Message;
                LoggerInstance.Error("Dump failed: " + ex);
            }
        }

        static void DumpObject(StringBuilder sb, object target, Type type, string keyPrefix, string indent, HashSet<string> tuned, int depth)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
            {
                foreach (var f in t.GetFields(flags))
                {
                    var ft = f.FieldType;
                    bool simple = ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft == typeof(Vector3) || ft == typeof(Vector2);
                    string clean = StatScanner.CleanName(f.Name);
                    object val;
                    try { val = f.GetValue(target); } catch { continue; }

                    if (simple)
                    {
                        string key = keyPrefix + "." + clean;
                        string mark = tuned.Contains(key) ? "   <-- TUNED" : "";
                        string saved = StatScanner.IsSavedSetting(f) ? "" : "  (runtime)";
                        sb.AppendLine(indent + ft.Name + " " + clean + " = " + FormatVal(val) + saved + mark);
                    }
                    else if (depth < 2 && val != null && ft.IsClass && !typeof(UnityEngine.Object).IsAssignableFrom(ft) &&
                             !ft.IsArray && !ft.IsGenericType && ft.IsDefined(typeof(SerializableAttribute), false))
                    {
                        sb.AppendLine(indent + ft.Name + " " + clean + ":");
                        DumpObject(sb, val, ft, keyPrefix + "." + clean, indent + "    ", tuned, depth + 1);
                    }
                    else
                    {
                        sb.AppendLine(indent + ft.Name + " " + clean);
                    }
                }
            }
        }

        static string FormatVal(object v)
        {
            if (v == null) return "null";
            if (v is float) return ((float)v).ToString("0.####", Inv);
            if (v is double) return ((double)v).ToString("0.####", Inv);
            return Convert.ToString(v, Inv);
        }
    }
}
