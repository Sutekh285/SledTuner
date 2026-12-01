using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(SledTuner.SledTunerMod), "Sled Tuner", "0.4.1", "SledTuner")]
[assembly: MelonGame]

namespace SledTuner
{
    public class SledTunerMod : MelonMod
    {
        enum Tab { Parts, Sliders, Changes }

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

        // ---- styles (created lazily inside OnGUI) -----------------------------
        bool _stylesReady;
        GUIStyle _window, _rich, _small, _big, _header, _button, _onButton, _tabButton;
        Texture2D _barBg, _barFill;

        static readonly Color Yellow = new Color(1f, 0.93f, 0.1f);

        // ---- MelonLoader hooks -----------------------------------------------
        public override void OnInitializeMelon()
        {
            _dataDir = Path.Combine(Path.Combine(Path.GetDirectoryName(Application.dataPath), "UserData"), "SledTuner");
            Directory.CreateDirectory(_dataDir);
            _catalog = PartsCatalog.LoadOrCreate(_dataDir, msg => LoggerInstance.Warning(msg));
            _audio = new SledAudio(msg => LoggerInstance.Msg(msg));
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
                if (_soundOn) _audio.Update(Time.deltaTime);
            }

            if (_saveAt > 0f && now >= _saveAt) SaveIfPending();

            if (_open)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        public override void OnGUI()
        {
            var e = Event.current;
            if (e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.F8)
            {
                SetOpen(!_open);
                e.Use();
            }
            if (!_open) return;

            EnsureStyles();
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
            var t = Totals();
            foreach (var s in _stats)
                if (s.Alive) s.Set(s.Original * EffectiveMult(s, t));
            _sledBody.mass = TunedMass(t);
            if (_soundOn) _audio.Apply(t.Turbo, t.LoudPct);
            else _audio.Restore();
        }

        void RestoreAll()
        {
            foreach (var s in _stats)
                if (s.Alive) s.Set(s.Original);
            if (_sledBody != null) _sledBody.mass = _originalMass;
            _audio.Restore();
        }

        // Settings that apply to every sled (UserData/SledTuner/settings.cfg).
        void LoadSettings()
        {
            try
            {
                string path = Path.Combine(_dataDir, "settings.cfg");
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path))
                {
                    var kv = line.Split('=');
                    if (kv.Length == 2 && kv[0].Trim().Equals("PartSounds", StringComparison.OrdinalIgnoreCase))
                        _soundOn = kv[1].Trim() != "0";
                }
            }
            catch (Exception ex) { LoggerInstance.Warning("Could not read settings.cfg: " + ex.Message); }
        }

        void SaveSettings()
        {
            try { File.WriteAllText(Path.Combine(_dataDir, "settings.cfg"), "PartSounds=" + (_soundOn ? "1" : "0") + "\n"); }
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

            GUILayout.Label("<size=16><b>" + _sledName + "</b></size>", _rich);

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
                ApplyPreset("Turbo", Picks("Exhaust", 1, "Intake", 2, "Reeds", 1, "Clutch", 2, "Tune / Turbo", 2, "Shocks", 1));
            if (GUILayout.Button("Full build", _button))
                ApplyPreset("Full build", Picks("Exhaust", 2, "Intake", 2, "Reeds", 1, "Clutch", 3, "Tune / Turbo", 3,
                                                "Track", 1, "Skis", 1, "Shocks", 3));
            GUILayout.EndHorizontal();
            GUILayout.Space(6);

            // Parts, two buttons per row
            float half = (_win.width - 60f) / 2f;
            foreach (var cat in _catalog)
            {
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

        void DrawChanges(PartTotals t)
        {
            bool any = false;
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
            if (_soundOn && !string.IsNullOrEmpty(_audio.Status))
            {
                any = true;
                GUILayout.Label("<color=#FFED1A>Sound</color>  " + _audio.Status, _small);
            }
            if (!any) GUILayout.Label("<color=#888888>Nothing changed. The sled is stock.</color>", _small);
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
