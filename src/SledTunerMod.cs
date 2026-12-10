using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(SledTuner.SledTunerMod), "Sled Tuner", SledTuner.SledTunerMod.Version, "Sutekh285", "https://github.com/Sutekh285/SledTuner/releases")]
[assembly: MelonGame("Hanki Games", "Sledders")]

namespace SledTuner
{
    public class SledTunerMod : MelonMod
    {
        public const string Version = "1.3.1";

        enum Tab { Parts, Tuning, Wear, Lights, Timer, Settings }

        const int WindowId = 0x51ED7;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ---- state ------------------------------------------------------------
        string _dataDir;
        List<PartCategory> _catalog = new List<PartCategory>();
        bool _open;
        Tab _tab = Tab.Parts;
        Rect _win = new Rect(40, 40, 620, 300);
        Vector2 _scroll;
        bool _showAdvanced, _showChanges;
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
        readonly Dictionary<int, Vector3> _stockCom = new Dictionary<int, Vector3>(); // first-seen balance point per rigidbody
        Vector3 _originalCom;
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

        // Wear and tear (Settings switch, off by default). Condition is saved per sled in its .cfg.
        WearTracker _wear;
        WearSmoke _smoke;
        readonly SpareKit _spares = new SpareKit();
        int _lastRootId; // a different sled object = fresh out of the game's garage
        // Lights: headlight sliders and the helmet light, saved per sled.
        SledLights _lights;
        bool _wearOn;
        float _wearSpeed = 1f, _wearSaveAt, _wearLogAt;
        bool _timerOn = true, _gaugeOn = true, _gaugeHud = true;
        float _gaugeScale = 1f; // size slider, 0.5-1.5

        // Fuel: the sled's own fuelUsageMultiplier, scaled by fuel parts.
        Component _fuelCtrl;
        FieldInfo _fuelUsage, _fuelEnabled;
        float _fuelStock = 1f, _fuelWritten = float.NaN, _fuelLogged = float.NaN; // _fuelWritten: what we last set, to spot the game changing it

        // ---- styles (created lazily inside OnGUI) -----------------------------
        bool _stylesReady;
        GUIStyle _window, _rich, _small, _big, _header, _button, _onButton, _tabButton, _stockButton, _section, _banner;
        GUIStyle _strip, _stripTitle, _stripText, _badge, _badgeStock, _body, _card, _cardLabel, _cardBig, _tabOn, _tabOff, _footer;
        Texture2D _divider, _sectionLine;
        GUIStyle _partButton, _partButtonOn;
        const float StripHeight = 34f;
        Texture2D _barBg, _barFill, _barGood, _barMid, _barBad;

        static readonly Color Yellow = new Color(1f, 0.93f, 0.1f);

        // ---- MelonLoader hooks -----------------------------------------------
        public override void OnInitializeMelon()
        {
            _dataDir = Path.Combine(Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserData"), "SledTuner");
            Directory.CreateDirectory(_dataDir);
            _catalog = PartsCatalog.LoadOrCreate(_dataDir, msg => LoggerInstance.Warning(msg));
            _audio = new SledAudio(msg => LoggerInstance.Msg(msg), msg => { if (_debugLog) LoggerInstance.Msg(msg); });
            _brand = new BrandGauge(msg => LoggerInstance.Msg(msg), msg => LoggerInstance.Warning(msg));
            _wear = new WearTracker(ShowWearHint, OnBreakdown);
            _smoke = new WearSmoke(msg => LoggerInstance.Msg(msg));
            _lights = new SledLights(msg => LoggerInstance.Msg(msg));
            LoadSettings();
            LoggerInstance.Msg(ModioInstallFix.Apply(HarmonyInstance));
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
                UpdateWear(now);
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

        public override void OnLateUpdate()
        {
            // Misfire: engine sound RPM stumble (SetRough is 0 with part sounds off). Blown turbo: no boost to blow off.
            if (_sledBody != null) _audio.LateUpdate();
            // Lights after the game's own scripts, so our headlight values win.
            if (_sledBody != null)
            {
                var p = _profile;
                _lights.LateUpdate(_stockMode, p.LightBright, p.LightReach, p.LightWidth, p.LightAim,
                                   p.Helmet, p.HelmetBright, p.HelmetReach, p.HelmetWidth);
            }
        }

        public override void OnGUI()
        {
            FlushBuildLog();
            FlushLightsLog();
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

            _win.width = Mathf.Min(680f, Screen.width - 20f);
            _win = GUILayout.Window(WindowId, _win, DrawWindow, "", _window);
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
            // Spares in the tunnel bag weigh something too (wear and tear on).
            return Mathf.Max(20f, _originalMass * _profile.WeightMult + t.Kg + (_wearOn ? _spares.TotalKg : 0f));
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
                    return new { x.rb, isSled, remote = IsRemoteSled(root), hasController = HasSledController(root), score = x.score + 10f * Math.Min(20, st.Count) };
                })
                // Other players' sleds in multiplayer (SnowmobileControllerRemote) are never yours to tune.
                .Where(x => x.isSled && !x.remote)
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
            {
                if (mb == null) continue;
                string n = mb.GetType().Name;
                if (n.StartsWith("SnowmobileController", StringComparison.Ordinal) && n.IndexOf("Remote", StringComparison.Ordinal) < 0)
                    return true;
            }
            return false;
        }

        /// <summary>True for another player's sled in multiplayer: the game drives those with SnowmobileControllerRemote.</summary>
        static bool IsRemoteSled(GameObject root)
        {
            if (root.name.IndexOf("Remote", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && mb.GetType().Name.IndexOf("ControllerRemote", StringComparison.Ordinal) >= 0)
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
            Vector3 stockCom;
            if (!_stockCom.TryGetValue(rb.GetInstanceID(), out stockCom))
                _stockCom[rb.GetInstanceID()] = stockCom = rb.centerOfMass;
            _originalCom = stockCom;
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
            _lights.Attach(root, rb.transform);
            FindFuel(root);
            LoggerInstance.Msg(_clutch.Attach(root));
            _wear.Load(_profile.Wear);
            _spares.Load(_profile.Wear);
            // Picking a sled in the game's garage spawns a new sled object; a respawn moves the same one.
            if (root.GetInstanceID() != _lastRootId)
            {
                _lastRootId = root.GetInstanceID();
                _spares.EnterGarage(rb.position);
                if (_wearOn) { _spares.Restock(); _saveAt = Time.unscaledTime + 2f; }
                if (_wearOn) LoggerInstance.Msg("Garage: fresh sled, garage repairs open for 2 min near here. " + _spares.Summary());
            }
            _wearSaveAt = Time.unscaledTime + 10f;
            if (_wearOn) { SetWearInputs(Totals()); LoggerInstance.Msg(_wear.Summary()); AttachSmoke(); }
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
            _smoke.Detach();
            _lights.Detach();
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

        // ---- wear and tear -------------------------------------------------------
        /// <summary>Tells the wear model how hard this build is (tuned vs stock power) and whether it has a turbo.</summary>
        void SetWearInputs(PartTotals t)
        {
            _wear.Speed = _wearSpeed;
            _wear.TuneFactor = _stockMode ? 1f : Mathf.Clamp(TunedHp(t) / StockHp, 1f, 3f);
            _wear.HasTurbo = _audio.StockTurbo || (!_stockMode && t.Turbo > 0);
        }

        /// <summary>Share of the build's power that comes from a turbo (stock turbo counted as a quarter of stock power).</summary>
        float TurboShare(PartTotals t)
        {
            float turboHp = _audio.StockTurbo ? StockHp * 0.25f : 0f;
            foreach (var cat in _catalog)
            {
                var p = FittedPart(cat);
                if (p.Turbo > 0) turboHp += Mathf.Max(0f, p.Hp);
            }
            return Mathf.Clamp01(turboHp / TunedHp(t));
        }

        void UpdateWear(float now)
        {
            if (!_wearOn || _sledBody == null) { _audio.SetRough(0f, false); _audio.SetTurboBlown(false); return; }
            try
            {
                SetWearInputs(Totals());
                float rpm = _clutch.ReadRpm();
                if (rpm < 0f) rpm = _audio.Rpm;
                float cMin = _clutch.Found ? _clutch.StockMin : 3800f, cMax = _clutch.Found ? _clutch.StockMax : 4300f;
                // A misfire or belt slip starting or ending is applied straight away.
                if (_wear.Update(Time.deltaTime, rpm, cMin, cMax, _sledBody.linearVelocity) && !_stockMode) ApplyAll();
                // Sound: dirty plugs or a tired engine run rough, and misfires cut out (part sounds on, not in F9 stock).
                if (_soundOn && !_stockMode) _audio.SetRough(_wear.Roughness, _wear.Misfiring);
                else _audio.SetRough(0f, false);
                // A blown turbo makes no boost, so no blow-off either (with part sounds off too; not in F9 stock).
                _audio.SetTurboBlown(_wear.TurboBlown && !_stockMode);
                UpdateTrailFix(Time.deltaTime);
                // Smoke: leaking turbo seals, a blown turbo, steam when overheating.
                _smoke.Update(Time.deltaTime, rpm > 500f, _wear.EngineLoad, _wear.SealsLeaking, _wear.TurboBlown, _wear.Heat);
                if (now >= _wearSaveAt)
                {
                    _wearSaveAt = now + 15f;
                    if (_saveAt < 0f) _saveAt = now + 1f; // SaveIfPending stores the wear with the sled's file
                }
                if (now >= _wearLogAt)
                {
                    _wearLogAt = now + 30f;
                    if (_wear.Misfires > 0 || _wear.Slips > 0)
                    {
                        LoggerInstance.Msg("Wear: " + _wear.Misfires + " misfire(s), " + _wear.Slips + " belt slip(s) in the last 30 s, heat " +
                                           Mathf.RoundToInt(_wear.Heat * 100f) + "%. " + _wear.Summary());
                        _wear.Misfires = _wear.Slips = 0;
                    }
                }
            }
            catch (Exception ex) { LoggerInstance.Warning("Wear and tear switched off after an error: " + ex.Message); _wearOn = false; ApplyAll(); }
        }

        // ---- spares and trailside repairs ----------------------------------------------
        /// <summary>Counts a trailside job down while the sled stays put; moving cancels it (the spare isn't used).</summary>
        void UpdateTrailFix(float dt)
        {
            if (_spares.Job == null) return;
            var p = _spares.Job.Value;
            if (_sledBody.linearVelocity.magnitude > 1f)
            {
                _spares.CancelJob();
                _toast = "<color=#FF8866><b>REPAIR STOPPED</b></color>   The sled moved. Stop to start it again; the spare wasn't used.";
                _toastUntil = Time.unscaledTime + 4f;
                LoggerInstance.Msg("Trailside: " + WearTracker.Name(p).ToLowerInvariant() + " repair stopped (the sled moved).");
                return;
            }
            var done = _spares.Tick(dt);
            if (done == null)
            {
                _toast = "<color=#FFED1A><b>REPAIRING</b></color>   " + JobText(p) + "…  " + Mathf.CeilToInt(_spares.JobLeft) + " s";
                _toastUntil = Time.unscaledTime + 0.5f;
                return;
            }
            _spares.Use(SpareKit.SpareFor(p).Value);
            if (p == WearTracker.Part.Turbo)
                _wear.SetHealth(p, Mathf.Max(_wear.Health(p), SpareKit.SealsRestore));
            else _wear.Repair(p);
            Changed();
            _toast = "<color=#66DD66><b>FIXED</b></color>   " + JobDone(p);
            _toastUntil = Time.unscaledTime + 4f;
            LoggerInstance.Msg("Trailside: " + JobDone(p) + " " + _wear.Summary() + ". " + _spares.Summary());
        }

        static string JobText(WearTracker.Part p)
        {
            return p == WearTracker.Part.Belt ? "Changing the drive belt" : p == WearTracker.Part.Plugs ? "Changing the spark plugs" : "Fitting new turbo seals";
        }

        static string JobDone(WearTracker.Part p)
        {
            return p == WearTracker.Part.Belt ? "New drive belt on." : p == WearTracker.Part.Plugs ? "New spark plugs in."
                 : "New turbo seals fitted (turbo back to " + Mathf.RoundToInt(SpareKit.SealsRestore * 100f) + "%).";
        }

        /// <summary>Why a trailside fix can't start right now, or null if it can.</summary>
        string TrailFixBlocked(WearTracker.Part p, bool stopped)
        {
            var spare = SpareKit.SpareFor(p);
            if (spare == null || (p == WearTracker.Part.Turbo && _wear.TurboBlown)) return "garage only";
            float h = _wear.Health(p);
            bool snapped = p == WearTracker.Part.Belt && _wear.BeltSnapped;
            if (p == WearTracker.Part.Turbo ? h >= SpareKit.SealsRestore : h >= 0.995f && !snapped) return "";
            if (_spares.Job != null) return "busy";
            if (_spares.Have(SpareKit.Kind.Tools) == 0) return "no tools";
            if (_spares.Have(spare.Value) == 0) return "no spare";
            if (!stopped) return "stop first";
            return null;
        }

        void StartTrailFix(WearTracker.Part p)
        {
            _spares.StartJob(p);
            LoggerInstance.Msg("Trailside: " + JobText(p).ToLowerInvariant() + " (" + SpareKit.JobSeconds(p).ToString("0", Inv) + " s).");
        }

        void SetCarry(SpareKit.Kind k, int n)
        {
            _spares.SetCarry(k, n);
            if (_sledBody != null && _spares.InGarage(_sledBody.position)) _spares.Restock();
            Changed(); // weight
        }

        void AttachSmoke()
        {
            var eng = _audio.EngineObject;
            _smoke.Attach(eng != null ? eng.transform : null, _sledBody != null ? _sledBody.transform : null);
        }

        /// <summary>A part just broke while riding (or from the TESTING buttons).</summary>
        void OnBreakdown(WearTracker.Part p)
        {
            string msg = p == WearTracker.Part.Turbo
                ? "Turbo blown! No boost, and down on power. Replace the turbo."
                : "Drive belt snapped! No drive. Stop and replace the belt.";
            _toast = "<color=#FF4433><b>BREAKDOWN</b></color>   " + msg;
            _toastUntil = Time.unscaledTime + 7f;
            LoggerInstance.Msg("BREAKDOWN: " + msg + " (" + _wear.Summary() + ")");
            _smoke.Burst(p);
            if (p == WearTracker.Part.Turbo) _audio.BreakdownHiss();
            if (!_stockMode) ApplyAll();
            _saveAt = Time.unscaledTime + 1f;
        }

        void ShowWearHint(string msg)
        {
            _toast = "<color=#FF8866><b>WEAR</b></color>   " + msg;
            _toastUntil = Time.unscaledTime + 5f;
            LoggerInstance.Msg("Wear hint: " + msg + " (" + _wear.Summary() + ")");
        }

        // ---- applying values ---------------------------------------------------
        void ApplyAll()
        {
            if (_sledBody == null) return;
            // F9 stock mode: everything at stock until you switch back. Your build stays saved.
            if (_stockMode) { RestoreAll(); return; }
            var t = Totals();
            // Worn parts weaken the sled on top of the build (only with wear and tear on).
            float wearPower = _wearOn ? _wear.PowerMult(TurboShare(t)) : 1f;
            float wearSusp = _wearOn ? _wear.SuspensionMult : 1f;
            foreach (var s in _stats)
            {
                if (!s.Alive) continue;
                float m = EffectiveMult(s, t);
                if (s.Category == StatCategory.Power) m *= wearPower;
                else if (s.Category == StatCategory.Suspension) m *= wearSusp;
                s.Set(s.Original * m);
            }
            _sledBody.mass = TunedMass(t);
            SetBalance(t);
            _clutch.Apply(t.Engage + _profile.ClutchEngage, t.HookupPct + _profile.ClutchHookup, t.FeatherPct + _profile.ClutchFeather,
                          _wearOn ? _wear.ClutchLateRpm : 0f);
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

        // Spares and tools sit in the middle of the tunnel (where riders strap them), just behind the seat:
        // this far behind and above the sled's stock balance point.
        const float BagBack = 0.7f, BagUp = 0.3f;

        /// <summary>
        /// Spares are carried mid-tunnel, so their weight goes there: the balance point moves back by
        /// bag kg x distance / total kg (5.5 kg on a 238 kg sled: under 2 cm). Parts' weight stays spread evenly.
        /// </summary>
        void SetBalance(PartTotals t)
        {
            float bag = _wearOn ? _spares.TotalKg : 0f;
            if (bag <= 0f) { SetCom(_originalCom); return; }
            // Which way is back, in the body's own axes: opposite the headlight, else opposite the body's forward.
            Vector3 fwd = _lights.HeadlightForward;
            if (fwd == Vector3.zero) fwd = _sledBody.transform.forward;
            Vector3 back = _sledBody.transform.InverseTransformDirection(-fwd).normalized;
            Vector3 up = _sledBody.transform.InverseTransformDirection(_sledBody.transform.up);
            Vector3 bagPos = _originalCom + back * BagBack + up * BagUp;
            float rest = TunedMass(t) - bag;
            var com = (_originalCom * rest + bagPos * bag) / (rest + bag);
            SetCom(com);
            if (Math.Abs(bag - _loggedBag) > 0.01f)
            {
                _loggedBag = bag;
                LoggerInstance.Msg("Spares: " + bag.ToString("0.#", Inv) + " kg in the tunnel bag, balance point " +
                                   (Vector3.Dot(com - _originalCom, back) * 100f).ToString("0.#", Inv) + " cm further back.");
            }
        }

        float _loggedBag;

        void SetCom(Vector3 com)
        {
            if (_sledBody == null || (_sledBody.centerOfMass - com).sqrMagnitude < 1e-6f) return;
            _sledBody.centerOfMass = com;
        }

        void RestoreAll()
        {
            foreach (var s in _stats)
                if (s.Alive) s.Set(s.Original);
            if (_sledBody != null) { _sledBody.mass = _originalMass; SetCom(_originalCom); }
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
                ? "<color=#66CCFF><b>STOCK</b></color>   " + StockHp.ToString("0", Inv) + " hp, " + StockRpm.ToString("0", Inv) + " rpm   <size=11><color=#FFFFFF>F9 for your build</color></size>"
                : "<color=#FFED1A><b>TUNED</b></color>   " + TunedHp(t).ToString("0", Inv) + " hp, " + TunedRpm(t).ToString("0", Inv) + " rpm   <size=11><color=#FFFFFF>F9 for stock</color></size>";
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
            psi = _audio.Boost * peak * (_wearOn && !_stockMode ? _wear.BoostMult : 1f);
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
                       (b != null && r.Splits[1] != null ? "   <size=11><color=#FFFFFF>best " + b.Value.ToString("0.00", Inv) + " s</color></size>" : "");
            }
            else if (_stockMode) text = "<color=#66CCFF><b>STOCK</b></color>  <size=11><color=#FFFFFF>F9 for your build</color></size>";

            if (text != null)
            {
                var size = _banner.CalcSize(new GUIContent(text));
                float w = Mathf.Min(Screen.width - 20f, size.x + 30f);
                GUI.Label(new Rect((Screen.width - w) / 2f, 14f, w, 30f), text, _banner);
            }
        }

        // ---- settings for every sled (UserData/SledTuner/settings.cfg) -------------------
        float _settingsSaveAt = -1f;
        bool _debugLog;   // extra detail in the MelonLoader log, for bug reports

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
                        case "debuglog": _debugLog = v != "0"; break;
                        case "wear": _wearOn = v == "1"; break;
                        case "wearspeed": if (isNum) _wearSpeed = Mathf.Clamp(f, 0.25f, 3f); break;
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
                sb.AppendLine("DebugLog=" + (_debugLog ? "1" : "0"));
                sb.AppendLine("Wear=" + (_wearOn ? "1" : "0"));
                sb.AppendLine("WearSpeed=" + _wearSpeed.ToString("0.00", Inv));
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
            if (_wearOn) { _wear.Save(_profile.Wear); _spares.Save(_profile.Wear); }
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

            // Thin yellow outline around the panel.
            if (Event.current.type == EventType.Repaint)
            {
                float w = _win.width, h = _win.height;
                GUI.DrawTexture(new Rect(0, 0, w, 1), _barFill);
                GUI.DrawTexture(new Rect(0, h - 1, w, 1), _barFill);
                GUI.DrawTexture(new Rect(0, 0, 1, h), _barFill);
                GUI.DrawTexture(new Rect(w - 1, 0, 1, h), _barFill);
            }

            DrawStrip();
            GUILayout.BeginVertical(_body);

            if (_sledBody == null)
            {
                GUILayout.Space(4);
                GUILayout.Label("No sled found yet. Get on a sled, then press Find sled.", _rich);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Find sled", _button, GUILayout.Width(120))) Defer(() => FindSled(true));
                if (GUILayout.Button("Dump scene info", _button, GUILayout.Width(140))) DumpFields();
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                DrawStatus();
                GUILayout.EndVertical();
                GUI.DragWindow(new Rect(0, 0, 10000, StripHeight));
                return;
            }

            var totals = Totals();
            if (_tab == Tab.Parts) DrawStatCards(totals);
            DrawTabs();

            _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Clamp(Screen.height - (_tab == Tab.Parts ? 330f : 250f), 200f, 520f)));
            switch (_tab)
            {
                case Tab.Parts: DrawPartsTab(totals); break;
                case Tab.Tuning: DrawTuningTab(totals); break;
                case Tab.Wear: DrawWearTab(); break;
                case Tab.Lights: DrawLightsTab(); break;
                case Tab.Timer: DrawTimerTab(); break;
                case Tab.Settings: DrawSettingsTab(totals); break;
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            DrawFooter();
            GUI.DragWindow(new Rect(0, 0, 10000, StripHeight));
        }

        /// <summary>The yellow title strip: name, sled, TUNED/STOCK badge (same as F9) and close. Drag it to move the panel.</summary>
        void DrawStrip()
        {
            GUILayout.BeginHorizontal(_strip, GUILayout.Height(StripHeight));
            GUILayout.Label("SLED TUNER", _stripTitle);
            GUILayout.FlexibleSpace();
            if (_sledName != null) GUILayout.Label(_sledName, _stripText);
            if (_sledBody != null && GUILayout.Button(_stockMode ? "STOCK · F9" : "TUNED · F9", _stockMode ? _badgeStock : _badge))
                Defer(ToggleStockMode);
            if (GUILayout.Button("X", _badge, GUILayout.Width(26))) SetOpen(false);
            GUILayout.EndHorizontal();
        }

        /// <summary>Four cards with the build's key numbers, each against stock.</summary>
        void DrawStatCards(PartTotals t)
        {
            float stock = StockHp, tuned = TunedHp(t), mass = TunedMass(t);
            float cardW = (_win.width - 24f - 18f) / 4f;
            bool hasPower = Found(StatCategory.Power);

            GUILayout.BeginHorizontal();
            Card(cardW, "Horsepower",
                 hasPower ? Highlight(tuned.ToString("0", Inv), tuned - stock) : "<color=#FFFFFF>" + tuned.ToString("0", Inv) + "</color>",
                 hasPower ? "stock " + stock.ToString("0", Inv) + " · " + HpDelta(tuned - stock) : "<color=#FF8866>not found in game</color>");
            Card(cardW, "Weight", mass.ToString("0", Inv) + " kg",
                 "stock " + _originalMass.ToString("0", Inv) + " · " + Delta(mass - _originalMass, "kg"));
            Card(cardW, "hp per 100 kg", Highlight((tuned / mass * 100f).ToString("0.0", Inv), tuned / mass - stock / _originalMass),
                 "stock " + (stock / _originalMass * 100f).ToString("0.0", Inv));
            if (_clutch.Found)
                Card(cardW, "Clutch grabs", Highlight(_clutch.Min.ToString("0", Inv), _clutch.StockMin - _clutch.Min),
                     "stock " + _clutch.StockMin.ToString("0", Inv) + " rpm");
            else
            {
                float stockRpm = StockRpm, tunedRpm = TunedRpm(t);
                Card(cardW, "RPM", Highlight(tunedRpm.ToString("0", Inv), tunedRpm - stockRpm), "stock " + stockRpm.ToString("0", Inv));
            }
            GUILayout.EndHorizontal();

            if (_stockMode)
                GUILayout.Label("<color=#66CCFF>Running stock right now. Your build is kept; press F9 to switch back.</color>", _small);

            // Fuel, only when a part changes it.
            if (t.FuelPct != 0f || t.TankPct != 0f)
            {
                float fm = FuelMult(t);
                string fuel = "<color=#FFFFFF>Fuel</color>  " +
                              (t.TankPct != 0f ? "tank " + (t.TankPct > 0 ? "+" : "") + t.TankPct.ToString("0", Inv) + "%   " : "") +
                              (t.FuelPct != 0f ? "use " + (t.FuelPct > 0 ? "+" : "") + t.FuelPct.ToString("0", Inv) + "%   " : "") +
                              "<color=#FFFFFF>a tank lasts</color> <b>x" + (1f / fm).ToString("0.00", Inv) + "</b>";
                if (_fuelUsage == null) fuel += "  <color=#FF8866>not found in game</color>";
                else if (!FuelUseOn()) fuel += "  <color=#FFFFFF>(fuel use is off in this game mode)</color>";
                GUILayout.Label(fuel, _small);
            }

            // Handling categories the game doesn't seem to have; hidden when everything was found.
            var missing = new List<string>();
            if (!Found(StatCategory.Grip)) missing.Add("grip");
            if (!Found(StatCategory.Steering)) missing.Add("steering");
            if (!Found(StatCategory.Suspension)) missing.Add("suspension");
            if (missing.Count > 0)
                GUILayout.Label("<color=#FF8866>Not found in game: " + string.Join(", ", missing.ToArray()) +
                                ". Upgrades for these won't change the sled. Settings → Dump fields, and send the file to check.</color>", _small);
        }

        void Card(float width, string label, string big, string sub)
        {
            GUILayout.BeginVertical(_card, GUILayout.Width(width));
            GUILayout.Label(label, _cardLabel);
            GUILayout.Label(big, _cardBig);
            GUILayout.Label(sub, _cardLabel);
            GUILayout.EndVertical();
        }

        /// <summary>Yellow when better than stock, white otherwise.</summary>
        static string Highlight(string text, float gain)
        {
            return gain > 0.0001f ? "<color=#FFED1A>" + text + "</color>" : text;
        }

        void DrawTabs()
        {
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            TabButton("Parts", Tab.Parts);
            TabButton("Tuning", Tab.Tuning);
            TabButton("Wear", Tab.Wear);
            TabButton("Lights", Tab.Lights);
            TabButton("Timer", Tab.Timer);
            TabButton("Settings", Tab.Settings);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            Divider();
            GUILayout.Space(4);
        }

        void TabButton(string name, Tab tab)
        {
            bool on = _tab == tab;
            if (GUILayout.Button(name, on ? _tabOn : _tabOff) && !on) Defer(() => _tab = tab);
            if (on && Event.current.type == EventType.Repaint)
            {
                var r = GUILayoutUtility.GetLastRect();
                GUI.DrawTexture(new Rect(r.x, r.yMax - 2f, r.width, 2f), _barFill);
            }
        }

        void Divider()
        {
            var r = GUILayoutUtility.GetRect(10f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint) GUI.DrawTexture(r, _divider);
        }

        /// <summary>A yellow section heading with a thin line under it.</summary>
        void SectionHead(string title, bool line = false)
        {
            GUILayout.Label("<b>" + title + "</b>", _section);
            if (line)
            {
                var r = GUILayoutUtility.GetRect(10f, 2f, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) GUI.DrawTexture(r, _sectionLine);
                GUILayout.Space(2);
            }
        }

        void DrawFooter()
        {
            Divider();
            GUILayout.BeginHorizontal(_footer);
            GUILayout.Label("<color=#FFFFFF>" + (string.IsNullOrEmpty(_status) ? "Saved for this sled" : _status) + "</color>", _small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Reset to stock", _button, GUILayout.Width(120)))
            {
                Defer(() =>
                {
                    _profile.ResetAll();
                    Changed();
                    _status = "Everything back to stock.";
                });
            }
            GUILayout.EndHorizontal();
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
            SectionHead("EXTRA POWER");
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Space(8);
            float extra = GUILayout.HorizontalSlider(_profile.ExtraHp, -50f, 300f, GUILayout.ExpandWidth(true));
            GUILayout.EndVertical();
            extra = Mathf.Round(extra / 5f) * 5f;
            GUILayout.Label("<b>" + HpDelta(extra) + "</b>", _rich, GUILayout.Width(80));
            if (GUILayout.Button("0", _button, GUILayout.Width(36))) extra = 0f;
            GUILayout.EndHorizontal();
            if (Math.Abs(extra - _profile.ExtraHp) > 0.01f) { _profile.ExtraHp = extra; Changed(); }
            GUILayout.Label("<color=#FFFFFF>Added on top of your parts.</color>", _small);

            // Builds
            SectionHead("BUILDS");
            float inner = _win.width - 24f - 22f; // body padding and scrollbar
            var bw = GUILayout.Width((inner - 4 * 4f) / 5f);
            var bh = GUILayout.Height(34f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Stock", _partButton, bw, bh)) ApplyPreset("Stock", Picks());
            if (GUILayout.Button("Bolt-ons", _partButton, bw, bh))
                ApplyPreset("Bolt-ons", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2));
            if (GUILayout.Button("Handling", _partButton, bw, bh))
                ApplyPreset("Handling", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2, "Track", 1, "Skis", 1, "Shocks", 2));
            if (GUILayout.Button("Turbo", _partButton, bw, bh))
                ApplyPreset("Turbo", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2, "Tune / Turbo", 2, "Shocks", 1,
                                           "Fuel Tank", 1));
            if (GUILayout.Button("Full build", _partButton, bw, bh))
                ApplyPreset("Full build", Picks("Exhaust", 2, "Intake", 2, "Reeds", 1, "Clutch", 3, "Tune / Turbo", 3,
                                                "Track", 1, "Skis", 1, "Shocks", 3, "Fuel Tank", 2));
            GUILayout.EndHorizontal();

            // Parts in sections (Engine, Handling, Fuel). Every part button is the same size: four columns, and one
            // height for all of them (the tallest label's), so the grid lines up from part to part.
            const int Cols = 4;
            float w = (inner - (Cols - 1) * 4f) / Cols;
            float h = PartButtonHeight(w);
            string section = null;
            foreach (var cat in _catalog)
            {
                if (cat.Section != section)
                {
                    section = cat.Section;
                    GUILayout.Space(4);
                    SectionHead((section ?? "Other").ToUpperInvariant(), true);
                }
                var fitted = FittedPart(cat);
                GUILayout.Label("<b>" + cat.Name + "</b>  <color=#FFFFFF>· " + (fitted.IsStock ? "Stock" : fitted.Name) + "</color>", _header);
                int n = cat.Parts.Count;
                for (int i = 0; i < n; i += Cols)
                {
                    GUILayout.BeginHorizontal();
                    for (int j = i; j < Math.Min(i + Cols, n); j++)
                    {
                        var p = cat.Parts[j];
                        if (GUILayout.Button(PartLabel(p), p == fitted ? _partButtonOn : _partButton, GUILayout.Width(w), GUILayout.Height(h)) && p != fitted)
                        {
                            if (p.IsStock) _profile.Parts.Remove(cat.Name);
                            else _profile.Parts[cat.Name] = p.Name;
                            Changed();
                            _status = cat.Name + ": " + (p.IsStock ? "stock" : p.Name);
                        }
                    }
                    GUILayout.EndHorizontal();
                }
            }
            GUILayout.Space(4);
        }

        static string PartLabel(Part p)
        {
            if (p.IsStock) return "Stock";
            var fx = p.Effects();
            return p.Name + (fx.Count > 0 ? "\n<size=11>" + string.Join(", ", fx.ToArray()) + "</size>" : "");
        }

        float _partH = -1f, _partHWidth = -1f;

        /// <summary>One height for every part button: the tallest label at this width (worked out once per width).</summary>
        float PartButtonHeight(float w)
        {
            if (Math.Abs(w - _partHWidth) < 0.5f && _partH > 0f) return _partH;
            float h = 40f;
            foreach (var cat in _catalog)
                foreach (var p in cat.Parts)
                    h = Mathf.Max(h, _partButton.CalcHeight(new GUIContent(PartLabel(p)), w) + 6f);
            _partHWidth = w;
            _partH = h;
            return h;
        }

        void DrawTuningTab(PartTotals t)
        {
            SectionHead("HANDLING");
            GUILayout.Label("<color=#FFFFFF>Parts with grip, steering, suspension or speed bonuses stack on top of these. Power is set on the Parts tab.</color>", _small);
            foreach (var c in Categories.All)
            {
                if (c == StatCategory.Power) continue;
                int count = _stats.Count(s => s.Category == c);
                float total = CategoryMult(c, t);
                if (c == StatCategory.TopSpeed && count > 0)
                {
                    float v0 = _profile.Get(c);
                    string rpmLabel = "Top speed / RPM\n<size=10><color=#FFFFFF>" + TunedRpm(t).ToString("0", Inv) + " rpm with parts</color></size>";
                    if (MultSlider(rpmLabel, ref v0, 0.25f, 4f)) { _profile.Mult[c] = v0; Changed(); }
                    continue;
                }
                string label = Categories.Label(c) + (count == 0
                    ? "\n<size=10><color=#FFFFFF>not found in game</color></size>"
                    : "\n<size=10><color=#FFFFFF>with parts x" + total.ToString("0.00", Inv) + "</color></size>");
                float v = _profile.Get(c);
                if (MultSlider(label, ref v, 0.25f, 4f)) { _profile.Mult[c] = v; Changed(); }
            }

            float wm = _profile.WeightMult;
            string wLabel = "Weight\n<size=10><color=#FFFFFF>" + _originalMass.ToString("0", Inv) + " → " +
                            TunedMass(t).ToString("0", Inv) + " kg with parts</color></size>";
            if (MultSlider(wLabel, ref wm, 0.5f, 1.5f)) { _profile.WeightMult = wm; Changed(); }

            DrawClutchSliders(t);
            GUILayout.Space(8);

            bool adv = GUILayout.Toggle(_showAdvanced, (_showAdvanced ? "[-] " : "[+] ") +
                                        "<color=#FFED1A><b>ADVANCED</b></color>  <color=#FFFFFF>(tune single values)</color>", _header);
            if (adv != _showAdvanced) Defer(() => _showAdvanced = adv);
            if (_showAdvanced) DrawAdvanced(t);
        }

        /// <summary>Clutch sliders. They add to the clutch parts' effects (see ClutchTuner for what the game does).</summary>
        void DrawClutchSliders(PartTotals t)
        {
            GUILayout.Space(4);
            SectionHead("CLUTCH");
            if (!_clutch.Found)
            {
                GUILayout.Label("<color=#FFFFFF>The clutch wasn't found on this sled, so these do nothing.</color>", _small);
                return;
            }
            GUILayout.Label("<color=#FFFFFF>Now: grabs at " + _clutch.Min.ToString("0", Inv) + " rpm, locked at " +
                            _clutch.Max.ToString("0", Inv) + " rpm (stock " + _clutch.StockMin.ToString("0", Inv) + "-" +
                            _clutch.StockMax.ToString("0", Inv) + "). Grabbing sooner and faster-climbing revs put power down sooner; " +
                            "power doesn't rise with RPM in this game.</color>", _small);

            float e = _profile.ClutchEngage;
            if (ValueSlider("Engagement\n<size=10><color=#FFFFFF>parts " + Signed0(t.Engage) + " rpm</color></size>",
                            ref e, -1500f, 1500f, 50f, Signed0(e) + " rpm")) { _profile.ClutchEngage = e; Changed(); }
            if (_clutch.HasSens && _clutch.StockSens > 0f)
            {
                float h = _profile.ClutchHookup;
                if (ValueSlider("Hook-up (rev climb)\n<size=10><color=#FFFFFF>parts " + Signed0(t.HookupPct) + "%</color></size>",
                                ref h, -50f, 200f, 5f, Signed0(h) + "%")) { _profile.ClutchHookup = h; Changed(); }
            }
            if (_clutch.HasFeather)
            {
                float f = _profile.ClutchFeather;
                if (ValueSlider("Light-throttle pull\n<size=10><color=#FFFFFF>parts " + Signed0(t.FeatherPct) + "%, now " +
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
            if (!any) GUILayout.Label("<color=#FFFFFF>Nothing changed. The sled is stock.</color>", _small);
        }

        void DrawTimerTab()
        {
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            bool timerOn = GUILayout.Toggle(_timerOn, " Timer on");
            if (timerOn != _timerOn) { _timerOn = timerOn; SaveSettings(); }
            string state = !_timerOn ? "off" : _timer.Running ? "timing..." : _timer.Armed ? "ready, go!" : "stop the sled to get ready";
            GUILayout.Label("<color=#FFFFFF>" + state + "</color>", _small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("km/h", !_timer.Mph ? _onButton : _button, GUILayout.Width(56))) { _timer.Mph = false; SaveSettings(); }
            if (GUILayout.Button("mph", _timer.Mph ? _onButton : _button, GUILayout.Width(56))) { _timer.Mph = true; SaveSettings(); }
            if (GUILayout.Button("Clear times", _button, GUILayout.Width(96))) Defer(() => _timer.Clear());
            GUILayout.EndHorizontal();
            GUILayout.Label("<color=#FFFFFF>Stop, then go: the timer starts when the sled moves and shows the result at the top of the screen. " +
                            "Press F9 to compare stock and your build.</color>", _small);

            // Best times on this sled, stock vs tuned
            bool mph = _timer.Mph;
            var targets = _timer.Targets(mph);
            string u = _timer.Unit(mph);
            SectionHead("BEST ON " + _sledName.ToUpperInvariant());
            GUILayout.BeginHorizontal();
            GUILayout.Label("", _small, GUILayout.Width(70));
            for (int i = 0; i < 2; i++) GUILayout.Label("<color=#FFFFFF>0-" + targets[i].ToString("0", Inv) + "</color>", _small, GUILayout.Width(90));
            GUILayout.Label("<color=#FFFFFF>Top</color>", _small, GUILayout.Width(90));
            GUILayout.EndHorizontal();
            foreach (var mode in new[] { "Stock", "Tuned" })
            {
                string col = mode == "Stock" ? "#66CCFF" : "#FFED1A";
                GUILayout.BeginHorizontal();
                GUILayout.Label("<color=" + col + "><b>" + mode + "</b></color>", _rich, GUILayout.Width(70));
                for (int i = 0; i < 2; i++)
                {
                    var b = _timer.Best(_sledName, mode, mph, i);
                    GUILayout.Label(b != null ? b.Value.ToString("0.00", Inv) + " s" : "<color=#FFFFFF>-</color>", _rich, GUILayout.Width(90));
                }
                float top = _timer.BestTop(_sledName, mode, mph);
                GUILayout.Label(top > 0f ? top.ToString("0", Inv) + " " + u : "<color=#FFFFFF>-</color>", _rich, GUILayout.Width(90));
                GUILayout.EndHorizontal();
            }

            var runs = _timer.History.Where(r => r.Sled == _sledName).Take(8).ToList();
            SectionHead("RECENT RUNS");
            if (runs.Count == 0) GUILayout.Label("<color=#FFFFFF>No runs on this sled yet.</color>", _small);
            foreach (var r in runs)
                GUILayout.Label("<color=#FFFFFF>" + r.When.ToString("HH:mm:ss", Inv) + "</color>   <color=" +
                                (r.Mode == "Stock" ? "#66CCFF" : "#FFED1A") + ">" + r.Mode + "</color>   " + _timer.Describe(r), _small);
        }

        void SetWearOn(bool on)
        {
            if (on == _wearOn) return;
            if (!on) { _wear.Save(_profile.Wear); _spares.Save(_profile.Wear); } // kept for when it's switched back on
            _wearOn = on;
            if (on) { _wear.Load(_profile.Wear); _spares.Load(_profile.Wear); SetWearInputs(Totals()); if (_sledBody != null) AttachSmoke(); }
            else { _smoke.Detach(); _audio.SetRough(0f, false); _audio.SetTurboBlown(false); }
            SaveSettings();
            Changed();
            LoggerInstance.Msg("Wear and tear " + (on ? "on. " + _wear.Summary() : "off."));
        }

        void DrawWearTab()
        {
            SectionHead("WEAR AND TEAR");
            bool on = GUILayout.Toggle(_wearOn, " Wear and tear (parts wear out as you ride)");
            if (on != _wearOn) Defer(() => SetWearOn(on));
            GUILayout.Label("<color=#FFFFFF>Revving hard, launching, idling, hard landings and heat wear the engine, drive belt, " +
                            "spark plugs, shocks and turbo. Worn parts cost power, make the belt slip, misfire or go soft. " +
                            "Tuned sleds wear faster. Condition is saved per sled.</color>", _small);
            if (!_wearOn) return;
            if (_sledBody == null) { GUILayout.Label("Get on a sled to see its condition.", _small); return; }

            bool stopped = _sledBody.linearVelocity.magnitude < 1f;
            bool garage = _spares.InGarage(_sledBody.position);
            if (garage)
                GUILayout.Label("<color=#66DD66><b>IN THE GARAGE</b></color>  <color=#FFFFFF>Replace any part, and your spares are " +
                                "filled up. Open for " + Mathf.CeilToInt(_spares.GarageSecondsLeft) + " s more, or until you ride off.</color>", _small);
            else
                GUILayout.Label("<color=#FFED1A><b>ON THE TRAIL</b></color>  <color=#FFFFFF>Stop to fix the belt, plugs or turbo seals " +
                                "with your spares. The engine, shocks and a blown turbo need the garage: go to the game's garage and take " +
                                "the sled out again.</color>", _small);
            SectionHead("CONDITION · " + _sledName);
            foreach (var p in WearTracker.All)
            {
                if (p == WearTracker.Part.Turbo && !_wear.HasTurbo) continue;
                float h = _wear.Health(p);
                bool broken = (p == WearTracker.Part.Turbo && _wear.TurboBlown) || (p == WearTracker.Part.Belt && _wear.BeltSnapped);
                GUILayout.BeginHorizontal();
                GUILayout.Label("<b>" + WearTracker.Name(p) + "</b>", _rich, GUILayout.Width(110));
                HealthBar(h, 200f);
                GUILayout.Label(Mathf.RoundToInt(h * 100f) + "%", _rich, GUILayout.Width(45));
                var part = p;
                if (garage)
                {
                    GUI.enabled = stopped && (h < 0.995f || broken);
                    if (GUILayout.Button("Replace", _button, GUILayout.Width(110))) Defer(() => RepairWear(part));
                    GUI.enabled = true;
                }
                else if (_spares.Job == p)
                    GUILayout.Label("<color=#FFED1A>fixing… " + Mathf.CeilToInt(_spares.JobLeft) + " s</color>", _rich, GUILayout.Width(110));
                else
                {
                    string why = TrailFixBlocked(p, stopped);
                    if (why == "") GUILayout.Label("", GUILayout.Width(110));
                    else if (why == "garage only") GUILayout.Label("<color=#FFFFFF>garage only</color>", _rich, GUILayout.Width(110));
                    else
                    {
                        GUI.enabled = why == null;
                        if (GUILayout.Button(why ?? "Fix with spare", _button, GUILayout.Width(110))) Defer(() => StartTrailFix(part));
                        GUI.enabled = true;
                    }
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (broken)
                    GUILayout.Label("<color=#FF4433><b>" + (p == WearTracker.Part.Turbo ? "BLOWN: no boost, down on power." : "SNAPPED: no drive.") +
                                    "</b> " + (p == WearTracker.Part.Turbo ? "Needs a new turbo at the garage." : "Fit a spare belt or get it to the garage.") +
                                    "</color>", _small);
                else if (h < 0.5f) GUILayout.Label("<color=#FF8866>" + WearTracker.Symptom(p, h < 0.25f) + "</color>", _small);
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label("<b>Engine heat</b>", _rich, GUILayout.Width(110));
            HealthBar(1f - _wear.Heat, 200f, true);
            GUILayout.Label(Mathf.RoundToInt(_wear.Heat * 100f) + "%", _rich, GUILayout.Width(45));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (_wear.Heat > 0.9f) GUILayout.Label("<color=#FF8866>Overheating: power is cut back until it cools. Ride with some speed or let it idle.</color>", _small);

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#FFFFFF>" + _wear.Km.ToString("0.0", Inv) + " km on this sled" +
                            (stopped ? "" : "  ·  stop to work on it") + "</color>", _small);
            GUILayout.FlexibleSpace();
            GUI.enabled = stopped && garage;
            if (GUILayout.Button("Replace all", _button, GUILayout.Width(100)))
                Defer(() => { foreach (var p in WearTracker.All) RepairWear(p); });
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            // Spares in the tunnel bag: what you carry now, and how many the garage packs.
            SectionHead("SPARES IN THE TUNNEL BAG · " + _spares.TotalKg.ToString("0.#", Inv) + " kg");
            GUILayout.Label("<color=#FFFFFF>Set how many of each to carry; the garage packs the bag. Each trailside fix needs the tool " +
                            "roll and uses one spare. Spares add weight.</color>", _small);
            foreach (var k in SpareKit.All)
            {
                if (k == SpareKit.Kind.Seals && !_wear.HasTurbo) continue;
                GUILayout.BeginHorizontal();
                GUILayout.Label("<b>" + SpareKit.Name(k) + "</b>", _rich, GUILayout.Width(130));
                int have = _spares.Have(k), carry = _spares.Carry(k);
                GUILayout.Label((have == 0 ? "<color=#FF8866>" : "<color=#FFFFFF>") + "in bag " + have + "</color>", _rich, GUILayout.Width(70));
                GUILayout.Label("<color=#FFFFFF>pack</color>", _rich, GUILayout.Width(36));
                var kind = k;
                GUI.enabled = carry > 0;
                if (GUILayout.Button("−", _button, GUILayout.Width(28))) Defer(() => SetCarry(kind, carry - 1));
                GUI.enabled = true;
                GUILayout.Label("<b>" + carry + "</b>", _rich, GUILayout.Width(20));
                GUI.enabled = carry < SpareKit.Max(k);
                if (GUILayout.Button("+", _button, GUILayout.Width(28))) Defer(() => SetCarry(kind, carry + 1));
                GUI.enabled = true;
                GUILayout.Label("<color=#FFFFFF>" + SpareKit.Kg(k).ToString("0.#", Inv) + " kg each" +
                                (k == SpareKit.Kind.Tools ? "" : k == SpareKit.Kind.Seals
                                    ? ", " + SpareKit.JobSeconds(WearTracker.Part.Turbo).ToString("0", Inv) + " s, turbo to " + Mathf.RoundToInt(SpareKit.SealsRestore * 100f) + "%"
                                    : ", " + SpareKit.JobSeconds(k == SpareKit.Kind.Belt ? WearTracker.Part.Belt : WearTracker.Part.Plugs).ToString("0", Inv) + " s to fit") +
                                "</color>", _small);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            SectionHead("WEAR SPEED");
            float speed = _wearSpeed;
            if (ValueSlider("How fast parts wear", ref speed, 0.25f, 3f, 0.25f, "x" + speed.ToString("0.##", Inv)))
            {
                _wearSpeed = speed < 0.25f ? 1f : speed; // the slider's "0" button means back to normal (x1)
                _settingsSaveAt = Time.unscaledTime + 1f;
            }

            // Testing: set each part's condition and the heat directly, to try the effects without riding for hours.
            bool test = GUILayout.Toggle(_wearTest, (_wearTest ? "[-] " : "[+] ") + "<b>TESTING</b>  <color=#FFFFFF>(set condition directly)</color>", _header);
            if (test != _wearTest) Defer(() => _wearTest = test);
            if (!_wearTest) return;
            GUILayout.Label("<color=#FFFFFF>Drag a part down to try its effect: plugs under 50% misfire, the belt under 50% slips on hard " +
                            "pulls, heat over 90% cuts power. \"0\" sets it fully worn. Changes are saved like normal wear.</color>", _small);
            foreach (var p in WearTracker.All)
            {
                if (p == WearTracker.Part.Turbo && !_wear.HasTurbo) continue;
                float pct = Mathf.Round(_wear.Health(p) * 100f);
                if (ValueSlider(WearTracker.Name(p), ref pct, 0f, 100f, 5f, pct.ToString("0", Inv) + "%"))
                {
                    var part = p; float v = pct / 100f;
                    Defer(() => { _wear.SetHealth(part, v); Changed(); });
                }
            }
            float heatPct = Mathf.Round(_wear.Heat * 100f);
            if (ValueSlider("Engine heat", ref heatPct, 0f, 100f, 5f, heatPct.ToString("0", Inv) + "%"))
            {
                float v = heatPct / 100f;
                Defer(() => { _wear.SetHeat(v); Changed(); });
            }
            GUILayout.Label("<color=#FFFFFF>Now: " + (_wear.Misfiring ? "<color=#FF8866>misfiring</color>" : "no misfire") + ", " +
                            (_wear.Slipping ? "<color=#FF8866>belt slipping</color>" : "belt holding") +
                            (_wear.SealsLeaking ? ", <color=#FF8866>turbo seals leaking</color>" : "") + "</color>", _small);
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#FFFFFF>Breakdowns:</color>", _small, GUILayout.Width(90));
            GUI.enabled = _wear.HasTurbo && !_wear.TurboBlown;
            if (GUILayout.Button("Blow the turbo", _button, GUILayout.Width(130))) Defer(() => _wear.Break(WearTracker.Part.Turbo));
            GUI.enabled = !_wear.BeltSnapped;
            if (GUILayout.Button("Snap the belt", _button, GUILayout.Width(120))) Defer(() => _wear.Break(WearTracker.Part.Belt));
            GUI.enabled = true;
            if (GUILayout.Button("Garage visit", _button, GUILayout.Width(110)))
                Defer(() =>
                {
                    _spares.EnterGarage(_sledBody.position);
                    _spares.Restock();
                    Changed();
                    LoggerInstance.Msg("Garage: visit from TESTING. " + _spares.Summary());
                });
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Label("<color=#FFFFFF>Riding, a turbo under 25% (seals leaking, light smoke) or a belt under 20% can break at any " +
                            "moment under load. Drag one to 0% and ride hard to try it for real.</color>", _small);
        }

        bool _wearTest;

        // ---- lights tab ------------------------------------------------------------
        void DrawLightsTab()
        {
            var p = _profile;
            SectionHead("HEADLIGHT");
            if (!_lights.HasHeadlight)
                GUILayout.Label("<color=#FF8866>This sled's headlight wasn't found, so these sliders won't change anything.</color>", _small);
            else
                GUILayout.Label("<color=#FFFFFF>Stock beam: " + _lights.StockRange.ToString("0", Inv) + " m reach, " +
                                _lights.StockAngle.ToString("0", Inv) + "° wide. Turn the headlight on to see it.</color>", _small);
            if (PercentSlider("Brightness", ref p.LightBright, 0.25f, 3f)) LightsChanged();
            if (PercentSlider("Reach", ref p.LightReach, 0.5f, 3f)) LightsChanged();
            if (PercentSlider("Beam width", ref p.LightWidth, 0.5f, 2f)) LightsChanged();
            float aim = p.LightAim;
            if (ValueSlider("Aim\n<size=10><color=#FFFFFF>+ up, − down</color></size>", ref aim, -10f, 10f, 1f, Signed0(aim) + "°"))
            { p.LightAim = aim; LightsChanged(); }

            SectionHead("HELMET LIGHT");
            if (!_lights.HasHead)
                GUILayout.Label("<color=#FF8866>The rider's head wasn't found on this sled, so there's no helmet light.</color>", _small);
            bool helmet = GUILayout.Toggle(p.Helmet, " Helmet light (comes on with the headlight, turns with your head)");
            if (helmet != p.Helmet) Defer(() => { _profile.Helmet = helmet; LightsChanged(); }); // shows/hides its sliders
            if (p.Helmet)
            {
                if (PercentSlider("Brightness", ref p.HelmetBright, 0.25f, 3f)) LightsChanged();
                if (PercentSlider("Reach", ref p.HelmetReach, 0.5f, 3f)) LightsChanged();
                if (PercentSlider("Beam width", ref p.HelmetWidth, 0.5f, 2.5f)) LightsChanged();
            }
            if (_stockMode)
                GUILayout.Label("<color=#66CCFF>Running stock (F9): the headlight is stock and the helmet light is off.</color>", _small);

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Lights to stock", _button, GUILayout.Width(120))) Defer(() => { _profile.ResetLights(); LightsChanged(); });
            GUILayout.EndHorizontal();
        }

        /// <summary>A multiplier slider shown in percent (1 = 100%). Its "0" button means back to 100%.</summary>
        bool PercentSlider(string label, ref float mult, float min, float max)
        {
            float pct = Mathf.Round(mult * 100f);
            if (!ValueSlider(label, ref pct, min * 100f, max * 100f, 5f, pct.ToString("0", Inv) + "%")) return false;
            mult = pct <= 0f ? 1f : pct / 100f;
            return true;
        }

        string _lastLightsLog;

        void LightsChanged()
        {
            _saveAt = Time.unscaledTime + 1.5f;
            var p = _profile;
            string line = "Lights on " + _sledName + ": headlight brightness " + Pct100(p.LightBright) + ", reach " + Pct100(p.LightReach) +
                          ", width " + Pct100(p.LightWidth) + ", aim " + Signed0(p.LightAim) + "°; helmet light " +
                          (p.Helmet ? "on (brightness " + Pct100(p.HelmetBright) + ", reach " + Pct100(p.HelmetReach) + ", width " + Pct100(p.HelmetWidth) + ")" : "off");
            _pendingLightsLog = line;
        }

        string _pendingLightsLog;

        /// <summary>Logs the light settings once a slider is let go.</summary>
        void FlushLightsLog()
        {
            if (_pendingLightsLog == null || GUIUtility.hotControl != 0) return;
            if (_pendingLightsLog != _lastLightsLog) LoggerInstance.Msg(_pendingLightsLog);
            _lastLightsLog = _pendingLightsLog;
            _pendingLightsLog = null;
        }

        static string Pct100(float m) { return Mathf.RoundToInt(m * 100f) + "%"; }

        void RepairWear(WearTracker.Part p)
        {
            if (_spares.Job == p) _spares.CancelJob();
            _wear.Repair(p);
            Changed();
            LoggerInstance.Msg("Wear: replaced " + WearTracker.Name(p).ToLowerInvariant() + ". " + _wear.Summary());
        }

        /// <summary>A condition bar: green when good, orange from 50%, red under 25% (heat: reversed colours).</summary>
        void HealthBar(float v, float width, bool heat = false)
        {
            var r = GUILayoutUtility.GetRect(width, 12f, GUILayout.Width(width));
            if (Event.current.type != EventType.Repaint) return;
            r.y += 5f;
            GUI.DrawTexture(r, _barBg);
            var fill = v >= 0.5f ? _barGood : v >= 0.25f ? _barMid : _barBad;
            float shown = heat ? 1f - v : v;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(shown), r.height), fill);
        }

        void DrawSettingsTab(PartTotals t)
        {
            SectionHead("WEAR AND TEAR");
            bool wearOn = GUILayout.Toggle(_wearOn, " Wear and tear (see the Wear tab)");
            if (wearOn != _wearOn) Defer(() => SetWearOn(wearOn));

            SectionHead("SOUND");
            bool sound = GUILayout.Toggle(_soundOn, " Part sounds (turbo sounds, louder or quieter exhaust)");
            if (sound != _soundOn) { _soundOn = sound; SaveSettings(); Changed(); }
            if (!string.IsNullOrEmpty(_audio.Status))
                GUILayout.Label("<color=" + (_audio.Broken ? "#FF8866" : "#FFFFFF") + ">" + _audio.Status + "</color>", _small);

            SectionHead("BOOST GAUGE");
            GUILayout.Label("<color=#FFFFFF>Shows on sleds with a turbo (stock or fitted). Drag it to move it while this panel is open.</color>", _small);
            GUILayout.BeginHorizontal();
            bool gaugeOn = GUILayout.Toggle(_gaugeOn, " Boost gauge");
            if (gaugeOn != _gaugeOn) { _gaugeOn = gaugeOn; SaveSettings(); }
            GUILayout.Space(16);
            bool gaugeHud = GUILayout.Toggle(_gaugeHud, " Match the sled's HUD");
            if (gaugeHud != _gaugeHud) { _gaugeHud = gaugeHud; SaveSettings(); }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Reset position", _button, GUILayout.Width(120))) { _gauge.X = _gauge.Y = -1f; _brand.ResetPosition(); SaveSettings(); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Size", GUILayout.Width(40));
            GUILayout.BeginVertical();
            GUILayout.Space(8);
            float scale = GUILayout.HorizontalSlider(_gaugeScale, 0.5f, 1.5f);
            GUILayout.EndVertical();
            GUILayout.Label(Mathf.RoundToInt(_gaugeScale * 100f) + "%", GUILayout.Width(45));
            GUILayout.EndHorizontal();
            if (Mathf.Abs(scale - _gaugeScale) > 0.001f) { _gaugeScale = Mathf.Round(scale * 20f) / 20f; _settingsSaveAt = Time.unscaledTime + 1f; }
            if (_gaugeHud)
                GUILayout.Label("<color=#FFFFFF>" + (_brand.UsingHud
                    ? "Style: matches the sled's HUD" + (_brand.Brand != "" ? " (" + _brand.Brand + ")" : "") + "."
                    : _brand.Broken ? "Style: the mod's own gauge (the sled's HUD couldn't be read; see the log)."
                    : "Style: the mod's own gauge until the game's HUD shows.") + "</color>", _small);
            int level = _stockMode ? 0 : t.Turbo;
            GUILayout.Label("<color=#FFFFFF>" + (PeakPsi(level) > 0f
                ? "Boost now: " + (_audio.Boost * PeakPsi(level)).ToString("0.0", Inv) + " psi (peak " + PeakPsi(level).ToString("0", Inv) + ")"
                : "No turbo on this sled right now, so the gauge is hidden.") + "</color>", _small);

            SectionHead("STOCK RATING");
            GUILayout.Label("<color=#FFFFFF>What this sled makes stock. Power and RPM are scaled from these, so set them to match the real sled if you like.</color>", _small);
            float stock = StockHp, stockRpm = StockRpm;
            GUILayout.BeginHorizontal();
            GUILayout.Label(stock.ToString("0", Inv) + " hp", _rich, GUILayout.Width(70));
            if (GUILayout.Button("-5", _button, GUILayout.Width(36))) { _profile.StockHp = Mathf.Max(5f, stock - 5f); Changed(); }
            if (GUILayout.Button("+5", _button, GUILayout.Width(36))) { _profile.StockHp = stock + 5f; Changed(); }
            GUILayout.Space(20);
            GUILayout.Label(stockRpm.ToString("0", Inv) + " rpm", _rich, GUILayout.Width(80));
            if (GUILayout.Button("-50", _button, GUILayout.Width(40))) { _profile.StockRpm = Mathf.Max(1000f, stockRpm - 50f); Changed(); }
            if (GUILayout.Button("+50", _button, GUILayout.Width(40))) { _profile.StockRpm = stockRpm + 50f; Changed(); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            SectionHead("TROUBLESHOOTING");
            GUILayout.BeginHorizontal();
            GUILayout.Label("<color=#FFFFFF>Wrong sled? (" + (_candidateIndex + 1) + "/" + _candidates.Count + ")</color>", _small);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Prev", _button, GUILayout.Width(56))) Defer(() => SelectCandidate(_candidateIndex - 1));
            if (GUILayout.Button("Next", _button, GUILayout.Width(56))) Defer(() => SelectCandidate(_candidateIndex + 1));
            if (GUILayout.Button("Rescan", _button, GUILayout.Width(64))) Defer(() => FindSled(true));
            if (GUILayout.Button("Dump fields", _button, GUILayout.Width(96))) DumpFields();
            GUILayout.EndHorizontal();
            _keepApplied = GUILayout.Toggle(_keepApplied, " Keep re-applying every second (in case the game resets values)");
            bool dbg = GUILayout.Toggle(_debugLog, " Detailed log (extra sound and turbo lines in the MelonLoader log, for bug reports)");
            if (dbg != _debugLog) { _debugLog = dbg; SaveSettings(); }

            GUILayout.Space(6);
            bool ch = GUILayout.Toggle(_showChanges, (_showChanges ? "[-] " : "[+] ") +
                                       "<b>What's changing</b>  <color=#FFFFFF>(every game value the mod edits)</color>", _header);
            if (ch != _showChanges) Defer(() => _showChanges = ch);
            if (_showChanges) DrawChanges(t);

            GUILayout.Space(6);
            GUILayout.Label("<color=#FFFFFF>Sled Tuner " + Version + "</color>", _small);
        }

        void DrawAdvanced(PartTotals t)
        {
            if (_stats.Count == 0)
            {
                GUILayout.Label("<color=#FFFFFF>No values found on this sled.</color>", _small);
                return;
            }
            GUILayout.Label("<color=#FFFFFF>Tick a value to give it its own multiplier instead of its category (parts and horsepower stop affecting it).</color>", _small);
            foreach (var s in _stats)
            {
                float o;
                bool custom = _profile.Overrides.TryGetValue(s.Key, out o);
                GUILayout.BeginHorizontal();
                bool nowCustom = GUILayout.Toggle(custom, "", GUILayout.Width(18));
                GUILayout.Label(s.Label + "  <color=#FFFFFF>[" + Categories.Short(s.Category) + ", stock " + Num(s.Original) + "]</color>", _small);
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
                GUILayout.Label("<color=#FFFFFF>" + _status + "</color>", _small);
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
            string color = v > 0.5f ? "#FFED1A" : v < -0.5f ? "#66CCFF" : "#FFFFFF";
            return "<color=" + color + ">" + (v > 0 ? "+" : "") + v.ToString("0", Inv) + " " + unit + "</color>";
        }

        static string Pct(float mult)
        {
            int p = Mathf.RoundToInt((mult - 1f) * 100f);
            string color = p > 0 ? "#FFED1A" : p < 0 ? "#66CCFF" : "#FFFFFF";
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
            _barGood = Tex(new Color(0.36f, 0.8f, 0.36f));
            _barMid = Tex(new Color(1f, 0.6f, 0.15f));
            _barBad = Tex(new Color(1f, 0.33f, 0.27f));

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

            _header = new GUIStyle(GUI.skin.label) { richText = true, fontSize = 12 };
            _header.normal.textColor = Color.white;
            _header.margin = new RectOffset(4, 4, 8, 2);

            _button = new GUIStyle(GUI.skin.button) { richText = true, fontStyle = FontStyle.Bold, fontSize = 12, wordWrap = true, padding = new RectOffset(8, 8, 6, 6) };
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

            _section = new GUIStyle(_rich) { fontSize = 12, margin = new RectOffset(2, 4, 10, 3) };
            _section.normal.textColor = Yellow;

            _banner = new GUIStyle(_rich) { fontSize = 15, alignment = TextAnchor.MiddleCenter, wordWrap = false, padding = new RectOffset(12, 12, 4, 4) };

            // Panel look (0.7.0): yellow title strip, stat cards, underlined tabs.
            var ink = new Color(0.08f, 0.08f, 0.1f);
            var grey = Color.white; // all panel text is white (1.0.1): grey was hard to read on the grey cards
            _window.padding = new RectOffset(0, 0, 0, 0);
            _window.border = new RectOffset(0, 0, 0, 0);
            _divider = Tex(new Color(0.165f, 0.172f, 0.2f, 1f));
            _sectionLine = Tex(new Color(Yellow.r, Yellow.g, Yellow.b, 0.55f));

            _strip = new GUIStyle { padding = new RectOffset(12, 8, 6, 6), margin = new RectOffset(0, 0, 0, 0) };
            _strip.normal.background = yellow;
            _stripTitle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.BoldAndItalic, alignment = TextAnchor.MiddleLeft, fixedHeight = 22, wordWrap = false };
            _stripTitle.normal.textColor = ink;
            _stripText = new GUIStyle(_stripTitle) { fontSize = 13, fontStyle = FontStyle.Bold, margin = new RectOffset(4, 8, 4, 4) };

            _badge = new GUIStyle(GUI.skin.button) { fontSize = 11, fontStyle = FontStyle.Bold, fixedHeight = 22, padding = new RectOffset(9, 9, 3, 3), margin = new RectOffset(4, 0, 0, 0), alignment = TextAnchor.MiddleCenter };
            var inkTex = Tex(ink);
            var inkHover = Tex(new Color(0.22f, 0.22f, 0.26f));
            _badge.normal.background = inkTex; _badge.hover.background = inkHover; _badge.active.background = inkHover;
            _badge.normal.textColor = Yellow; _badge.hover.textColor = Yellow; _badge.active.textColor = Yellow;
            _badgeStock = new GUIStyle(_badge);
            _badgeStock.normal.background = blue; _badgeStock.hover.background = blue; _badgeStock.active.background = blue;
            _badgeStock.normal.textColor = ink; _badgeStock.hover.textColor = ink; _badgeStock.active.textColor = ink;

            _body = new GUIStyle { padding = new RectOffset(12, 12, 10, 4) };
            _card = new GUIStyle { padding = new RectOffset(10, 10, 6, 6), margin = new RectOffset(0, 6, 0, 4) };
            _card.normal.background = Tex(new Color(0.115f, 0.12f, 0.145f, 1f));
            _cardLabel = new GUIStyle(_small) { wordWrap = false, margin = new RectOffset(0, 0, 0, 0) };
            _cardLabel.normal.textColor = grey;
            _cardBig = new GUIStyle(_rich) { fontSize = 20, fontStyle = FontStyle.Bold, wordWrap = false, margin = new RectOffset(0, 0, 0, 0) };

            _tabOn = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, padding = new RectOffset(2, 2, 6, 7), margin = new RectOffset(0, 18, 0, 0) };
            _tabOn.normal.textColor = Color.white; _tabOn.hover.textColor = Color.white;
            _tabOff = new GUIStyle(_tabOn) { fontStyle = FontStyle.Normal };
            _tabOff.normal.textColor = grey; _tabOff.hover.textColor = Yellow;

            _footer = new GUIStyle { padding = new RectOffset(12, 12, 6, 8) };

            // Part buttons: bigger text, room for the name plus a line or two of effects.
            _partButton = new GUIStyle(_button) { fontSize = 12, padding = new RectOffset(8, 8, 6, 6), margin = new RectOffset(0, 4, 2, 2), alignment = TextAnchor.MiddleCenter, wordWrap = true, clipping = TextClipping.Overflow };
            _partButtonOn = new GUIStyle(_onButton) { fontSize = 12, padding = new RectOffset(8, 8, 6, 6), margin = new RectOffset(0, 4, 2, 2), alignment = TextAnchor.MiddleCenter, wordWrap = true, clipping = TextClipping.Overflow };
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
