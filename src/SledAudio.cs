using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// Part sounds. Turbo parts switch on the game's own turbo sounds; exhaust parts make the engine louder or quieter.
    /// Sledders plays sound through Wwise. Every call into it is wrapped so that if a game update breaks
    /// something here, sound effects switch off for that sled and the rest of the tuner keeps working.
    ///
    /// What the game does (Assembly-CSharp, checked against Sledders on Unity 6000.0.60):
    ///  - Only sleds whose VehicleScriptableObject has isTurboOn get a TurboSoundController (looked up at spawn
    ///    into a private field on SnowmobileControllerBase). The game then calls UpdateSound on it every frame,
    ///    which plays a blow-off event when you let off the throttle, sized by the RTPC "gp_turbo_pressure".
    ///  - The turbo whistle lives inside the engine sound and is picked by the Wwise switch "sw_IsTurbo".
    ///    Only some engine sound banks (ETEC 850 and Patriot 9R) contain a whistle.
    ///  - The local blow-off events are "evt_local_2stroke_turbo_release" and "evt_local_4stroke_turbo_release".
    /// </summary>
    public class SledAudio
    {
        const string ReleaseTwoStroke = "evt_local_2stroke_turbo_release";
        const string ReleaseFourStroke = "evt_local_4stroke_turbo_release";

        readonly Action<string> _log, _debug;   // _debug lines only show with DebugLog=1 in settings.cfg

        // The sled
        Component _base, _sledCtrl, _engineSound, _gameTurbo;
        GameObject _engineGo, _exhaustGo;
        FieldInfo _turboField;
        MethodInfo _rpmProp; // get_Rpm (the game strips property info, so look up the getter method)
        object _engineType;
        bool _stockTurbo, _fourStroke, _broken, _attached;

        // What we changed
        bool _hookedGameTurbo, _switchOn;
        readonly Dictionary<FieldInfo, float> _turboFieldsStock = new Dictionary<FieldInfo, float>();
        readonly HashSet<GameObject> _boosted = new HashSet<GameObject>();

        // Our own blow-off for sleds where the game's turbo script isn't available
        GameObject _ownEmitter;
        float _pressure, _throttleScale = 1f, _prevThrottle, _cooldown, _engineOnTime;
        bool _ownDriver, _loggedPost, _throttleSeen;
        int _blowOffs;

        // Last volume logged per emitter, so the once-a-second re-apply doesn't spam the log.
        readonly Dictionary<GameObject, float> _loggedVolume = new Dictionary<GameObject, float>();
        // Volumes that couldn't be set yet: a sled's sound emitter can still be starting up when it spawns.
        readonly Dictionary<GameObject, float> _pendingVolume = new Dictionary<GameObject, float>();
        float _retryAt;
        int _retries;

        // Current request
        int _turboLevel;
        float _loudPct;

        // Boost pressure: the game's own value when its turbo script runs, otherwise our estimate.
        FieldInfo _pressureField, _maxPressureField;
        float _rpm, _boost;

        public string Status = "";
        public bool Broken { get { return _broken; } }
        public bool StockTurbo { get { return _stockTurbo; } }
        /// <summary>Engine RPM as the game reports it (0 if unknown).</summary>
        public float Rpm { get { return _rpm; } }
        /// <summary>Turbo boost from 0 (none) to 1 (full).</summary>
        public float Boost { get { return _boost; } }

        public SledAudio(Action<string> log, Action<string> debug) { _log = log; _debug = debug; }

        // ---- public API (never throws) -----------------------------------------
        public void Attach(GameObject root, VehicleInfo vehicle)
        {
            Detach();
            _broken = false;
            Status = "";
            try { DoAttach(root, vehicle); _attached = true; }
            catch (Exception ex) { Fail("setting up", ex); }
        }

        /// <summary>Puts every sound back to stock and forgets the sled.</summary>
        public void Detach()
        {
            Restore();
            _base = _sledCtrl = _engineSound = _gameTurbo = null;
            _engineGo = _exhaustGo = null;
            _turboField = null;
            _rpmProp = null;
            _pressureField = _maxPressureField = null;
            _rpm = _boost = _pressure = 0f;
            _rough = 0f; _misfireNow = false; _roughWritten = 1f;
            _attached = false;
            _loggedVolume.Clear();
            _pendingVolume.Clear();
            _lastGamePressure = 0f;
            if (_ownEmitter != null) UnityEngine.Object.Destroy(_ownEmitter);
            _ownEmitter = null;
        }

        /// <summary>turboLevel: 0 none, 1 upgraded turbo, 2 big turbo. loudPct: engine volume change in percent.</summary>
        public void Apply(int turboLevel, float loudPct)
        {
            if (!_attached || _broken) return;
            _turboLevel = turboLevel;
            _loudPct = loudPct;
            try { DoApply(); }
            catch (Exception ex) { Fail("applying", ex); }
        }

        /// <summary>Every frame: reads RPM and boost, and plays our own blow-off when that's in use.</summary>
        public void Update(float dt)
        {
            if (!_attached || _broken) return;
            try { DoUpdate(dt); }
            catch (Exception ex) { Fail("reading boost", ex); }
        }

        public void Restore()
        {
            try { DoRestore(); }
            catch (Exception ex) { Fail("restoring", ex); }
            _turboLevel = 0;
            _loudPct = 0f;
        }

        void Fail(string what, Exception ex)
        {
            if (_broken) return;
            _broken = true;
            _ownDriver = false;
            Status = "Part sounds turned off for this sled (error while " + what + "). Tuning still works.";
            _log("Part sounds error while " + what + ": " + ex);
        }

        // ---- setup --------------------------------------------------------------
        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoAttach(GameObject root, VehicleInfo vehicle)
        {
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                switch (mb.GetType().Name)
                {
                    case "SnowmobileControllerBase": _base = mb; break;
                    case "SnowmobileController": _sledCtrl = mb; break;
                    case "EngineSoundControllerWwise": _engineSound = mb; break;
                    case "TurboSoundController": if (_gameTurbo == null) _gameTurbo = mb; break;
                }
            }

            if (_engineSound != null)
            {
                _engineGo = _engineSound.gameObject;
                var f = _engineSound.GetType().GetField("exhaustEmitterGo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null) _exhaustGo = f.GetValue(_engineSound) as GameObject;
            }
            if (_base != null)
                foreach (var f in _base.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (f.FieldType.Name == "TurboSoundController") { _turboField = f; break; }
            if (_sledCtrl != null)
                _rpmProp = _sledCtrl.GetType().GetMethod("get_Rpm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);

            if (vehicle != null && vehicle.Asset != null)
            {
                var at = vehicle.Asset.GetType();
                var turboOn = at.GetField("isTurboOn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var engType = at.GetField("engineAudioType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (turboOn != null) _stockTurbo = (bool)turboOn.GetValue(vehicle.Asset);
                if (engType != null) _engineType = engType.GetValue(vehicle.Asset);
            }
            if (_gameTurbo != null) FindPressureField(_gameTurbo.GetType());

            string eng = _engineType != null ? _engineType.ToString() : "";
            _fourStroke = eng.StartsWith("Ace", StringComparison.OrdinalIgnoreCase) || eng.StartsWith("Ctec4", StringComparison.OrdinalIgnoreCase);

            if (_engineGo == null) Status = "Engine sound not found on this sled, so part sounds are off.";
            _log("Part sounds: engine " + (eng.Length > 0 ? eng : "unknown") + (_fourStroke ? " (4-stroke)" : " (2-stroke)") +
                 ", stock turbo " + (_stockTurbo ? "yes" : "no") + ", game turbo script " + (_gameTurbo != null ? "found" : "not found") +
                 ", engine emitter " + (_engineGo != null ? "'" + _engineGo.name + "'" : "MISSING") +
                 ", exhaust emitter " + (_exhaustGo != null ? "'" + _exhaustGo.name + "'" : "none") +
                 ", rpm reading " + (_rpmProp != null ? "ok" : "missing") +
                 ", boost reading " + (_pressureField != null ? "game value" : "estimate"));
        }

        /// <summary>
        /// The game's boost is a hidden field on TurboSoundController. Its name is scrambled, but UpdateSound always
        /// does "boost / maxPressure", so find the field that's divided by maxPressure in that method's code.
        /// </summary>
        void FindPressureField(Type t)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _maxPressureField = t.GetField("maxPressure", all);
            var update = t.GetMethod("UpdateSound", all);
            if (_maxPressureField == null || update == null) return;
            var body = update.GetMethodBody();
            var il = body != null ? body.GetILAsByteArray() : null;
            if (il == null) return;
            // ldarg.0; ldfld <boost>; ldarg.0; ldfld maxPressure; div
            for (int i = 0; i + 12 < il.Length; i++)
            {
                if (il[i] != 0x02 || il[i + 1] != 0x7B || il[i + 6] != 0x02 || il[i + 7] != 0x7B || il[i + 12] != 0x5B) continue;
                try
                {
                    var b = t.Module.ResolveField(BitConverter.ToInt32(il, i + 8));
                    if (b != _maxPressureField) continue;
                    var a = t.Module.ResolveField(BitConverter.ToInt32(il, i + 2));
                    if (a != null && a.FieldType == typeof(float) && a.DeclaringType == t) { _pressureField = a; return; }
                }
                catch { }
            }
        }

        /// <summary>The game's turbo script that's running right now (stock turbo, or one we hooked up), if any.</summary>
        Component ActiveGameTurbo()
        {
            if (_turboField == null || _base == null) return null;
            return _turboField.GetValue(_base) as Component;
        }

        // ---- applying -------------------------------------------------------------
        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoApply()
        {
            if (_engineGo == null) return;
            var notes = new List<string>();

            // Exhaust: louder or quieter engine, same engine sound.
            float engineVol = Mathf.Clamp(1f + _loudPct / 100f, 0.1f, 3f);
            SetBusVolume(_engineGo, engineVol);
            if (_exhaustGo != null) SetBusVolume(_exhaustGo, engineVol);
            _roughWritten = engineVol; // so a misfire or rough running in progress is written again next frame
            if (Math.Abs(engineVol - 1f) > 0.001f)
                notes.Add("engine volume x" + engineVol.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));

            // Turbo
            float turboScale = TurboScale();
            if (_turboLevel <= 0)
            {
                UndoTurbo();
            }
            else if (_stockTurbo)
            {
                // Already turbo: the game drives it. Make the blow-off bigger.
                ScaleGameTurbo(turboScale);
                notes.Add((_turboLevel >= 2 ? "big turbo" : "upgraded turbo") + " blow-off x" + turboScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                if (!_switchOn)
                {
                    var r = AkUnitySoundEngine.SetSwitch("sw_IsTurbo", "True", _engineGo);
                    _debug("Part sounds: turbo whistle switch (sw_IsTurbo=True) on '" + _engineGo.name + "': " + r +
                         (r.ToString() == "AK_Success" ? " (accepted; only ETEC 850 and Patriot 9R engines have a whistle)" : " (NOT accepted)"));
                    _switchOn = true;
                }
                if (!_hookedGameTurbo && !_ownDriver) StartTurbo();
                if (_hookedGameTurbo) ScaleGameTurbo(turboScale);
                if (_ownDriver && _ownEmitter != null) SetBusVolume(_ownEmitter, turboScale);
                notes.Add((_turboLevel >= 2 ? "big turbo" : "turbo") + " sounds on" + (_hookedGameTurbo ? " (game's turbo)" : " (blow-off)"));
            }

            Status = notes.Count > 0 ? "Sound: " + string.Join(", ", notes.ToArray()) : "";
            if (_hookedGameTurbo || (_stockTurbo && _turboLevel > 0)) WatchGameTurbo();
        }

        float _lastGamePressure;

        /// <summary>
        /// When the game's own turbo script plays the blow-off we can't see it directly, but it sets
        /// gp_turbo_pressure on its emitter each time. Log when that value changes (checked once a second).
        /// </summary>
        void WatchGameTurbo()
        {
            Component turbo = _turboField != null && _base != null ? _turboField.GetValue(_base) as Component : null;
            if (turbo == null) turbo = _gameTurbo;
            if (turbo == null) return;
            float v;
            int type = 2; // RTPCValue_GameObject
            var r = AkUnitySoundEngine.GetRTPCValue("gp_turbo_pressure", turbo.gameObject, 0u, out v, ref type);
            if (r.ToString() != "AK_Success") return;
            if (Math.Abs(v - _lastGamePressure) > 0.01f && v > 0.01f)
                _debug("Part sounds: game turbo blow-off activity, gp_turbo_pressure = " + F(v));
            _lastGamePressure = v;
        }

        static string F(float v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }

        /// <summary>How much bigger the blow-off is. A stock-turbo sled starts at 1, so its parts go above it.</summary>
        float TurboScale()
        {
            if (_turboLevel <= 0) return 1f;
            if (_stockTurbo) return _turboLevel >= 2 ? 1.6f : 1.25f;
            return _turboLevel >= 2 ? 1.5f : 1f;
        }

        void StartTurbo()
        {
            // Best: the sled has the game's turbo script but didn't hook it up because it isn't a turbo model.
            if (_gameTurbo != null && _turboField != null && _gameTurbo.gameObject.activeInHierarchy &&
                _turboField.GetValue(_base) == null)
            {
                var init = _gameTurbo.GetType().GetMethod("Init", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (init != null && init.GetParameters().Length == 2 && _engineType != null)
                {
                    init.Invoke(_gameTurbo, new object[] { _engineType, true });
                    _turboField.SetValue(_base, _gameTurbo);
                    _hookedGameTurbo = true;
                    _debug("Part sounds: using the game's turbo script for blow-off.");
                    return;
                }
            }

            // Otherwise play the game's blow-off events ourselves.
            _ownEmitter = new GameObject("SledTuner Turbo");
            _ownEmitter.transform.SetParent(_engineGo.transform, false);
            _ownEmitter.AddComponent<AkGameObj>();
            _pressure = 0f;
            _throttleSeen = false;
            _engineOnTime = 0f;
            _blowOffs = 0;
            _ownDriver = true;
            _debug("Part sounds: playing blow-off with " + (_fourStroke ? ReleaseFourStroke : ReleaseTwoStroke) + ".");
        }

        void ScaleGameTurbo(float scale)
        {
            Component turbo = _turboField != null && _base != null ? _turboField.GetValue(_base) as Component : null;
            if (turbo == null) turbo = _gameTurbo;
            if (turbo == null) return;
            foreach (var name in new[] { "pressureReleaseVolume" })
            {
                var f = turbo.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f == null || f.FieldType != typeof(float)) continue;
                float stock;
                if (!_turboFieldsStock.TryGetValue(f, out stock)) _turboFieldsStock[f] = stock = (float)f.GetValue(turbo);
                if (Math.Abs((float)f.GetValue(turbo) - stock * scale) > 0.0001f)
                    _debug("Part sounds: game turbo " + name + " " + F(stock) + " -> " + F(stock * scale) + " (x" + F(scale) + ")");
                f.SetValue(turbo, stock * scale);
            }
            // If the turbo has its own emitter, make it louder too (not when it shares one with the engine).
            if (turbo.gameObject != _engineGo && turbo.gameObject != _exhaustGo) SetBusVolume(turbo.gameObject, scale);
        }

        void UndoTurbo()
        {
            if (_turboFieldsStock.Count > 0)
            {
                var turbo = _turboField != null ? _turboField.GetValue(_base) as Component : null;
                if (turbo == null) turbo = _gameTurbo;
                if (turbo != null)
                    foreach (var kv in _turboFieldsStock) kv.Key.SetValue(turbo, kv.Value);
                _turboFieldsStock.Clear();
                if (turbo != null && turbo.gameObject != _engineGo && turbo.gameObject != _exhaustGo) SetBusVolume(turbo.gameObject, 1f);
            }
            if (_hookedGameTurbo)
            {
                if (_turboField != null && _base != null) _turboField.SetValue(_base, null);
                var reset = _gameTurbo != null ? _gameTurbo.GetType().GetMethod("ResetPressure") : null;
                if (reset != null) reset.Invoke(_gameTurbo, null);
                _hookedGameTurbo = false;
            }
            if (_ownDriver)
            {
                _ownDriver = false;
                if (_ownEmitter != null) UnityEngine.Object.Destroy(_ownEmitter);
                _ownEmitter = null;
            }
            if (_switchOn)
            {
                if (_engineGo != null)
                {
                    var r = AkUnitySoundEngine.SetSwitch("sw_IsTurbo", "False", _engineGo);
                    _debug("Part sounds: turbo whistle switch back to False: " + r);
                }
                _switchOn = false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoRestore()
        {
            UndoTurbo();
            foreach (var go in _boosted)
                if (go != null) SetBusVolumeRaw(go, 1f);
            _boosted.Clear();
            Status = _broken ? Status : "";
        }

        // ---- boost, RPM and our own blow-off --------------------------------------------
        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoUpdate(float dt)
        {
            _rpm = _rpmProp != null && _sledCtrl != null ? Convert.ToSingle(_rpmProp.Invoke(_sledCtrl, null)) : 0f;
            RetryVolumes();
            if (_engineGo == null || dt <= 0f) return;
            float rpm = _rpmProp != null ? _rpm : 5000f;
            UpdateRough(rpm >= 100f);
            if (rpm < 100f) { _pressure = 0f; _boost = 0f; return; } // engine off

            // Throttle as the engine sound sees it (0..1, or 0..100 on some setups).
            float raw = 0f;
            int type = 2; // RTPCValue_GameObject
            var rr = AkUnitySoundEngine.GetRTPCValue("gp_throttle", _engineGo, 0u, out raw, ref type);
            if (raw > 1.5f) _throttleScale = 100f;
            float throttle = Mathf.Clamp01(raw / _throttleScale);

            // Make sure the throttle reading works, since our own blow-off depends on it. Only counted while the mod's own
            // blow-off is in use and the engine is revving well past idle, so sitting still with the engine running (or a
            // stock-turbo sled, which uses the game's blow-off) doesn't raise a false warning.
            float before = _engineOnTime;
            if (_ownDriver && rpm > 5000f) _engineOnTime += dt;
            if (!_throttleSeen && throttle >= 0.5f)
            {
                _throttleSeen = true;
                _debug("Part sounds: throttle reading works (gp_throttle raw " + F(raw) + ", scale 0-" + F(_throttleScale) + ", rpm " + F(rpm) + ")");
            }
            else if (!_throttleSeen && _engineOnTime > 30f && before <= 30f)
                _log("Part sounds: no throttle reading after 30 s of revving (last result " + rr + ", raw " + F(raw) +
                     "). The mod's own blow-off can't work without it.");

            // Boost builds with throttle and revs, a bit slower for the big turbo, and bleeds off quickly.
            float target = throttle * Mathf.Clamp01((rpm - 2500f) / 4000f);
            float rate = target > _pressure ? (_turboLevel >= 2 ? 0.9f : 1.4f) : 0.6f;
            _pressure = Mathf.MoveTowards(_pressure, target, rate * dt);
            _cooldown -= dt;

            // Boost for the gauge: the game's own value when its turbo script is running.
            var gameTurbo = ActiveGameTurbo();
            if (gameTurbo != null && _pressureField != null && _maxPressureField != null)
            {
                float max = (float)_maxPressureField.GetValue(gameTurbo);
                _boost = max > 0f ? Mathf.Clamp01((float)_pressureField.GetValue(gameTurbo) / max) : 0f;
            }
            else _boost = _pressure;

            if (!_ownDriver || _ownEmitter == null) { _prevThrottle = throttle; return; }

            // Snapping off the throttle with boost built up gives the "pssh".
            if (!_turboBlown && _prevThrottle >= 0.5f && throttle < 0.2f && _pressure > 0.3f && _cooldown <= 0f)
            {
                var pr = AkUnitySoundEngine.SetRTPCValue("gp_turbo_pressure", Mathf.Clamp01(_pressure) * 100f, _ownEmitter);
                string evt = _fourStroke ? ReleaseFourStroke : ReleaseTwoStroke;
                uint id = AkUnitySoundEngine.PostEvent(evt, _ownEmitter);
                _blowOffs++;
                // Log every blow-off for the first 20, then every 10th, so the log stays readable.
                if (_blowOffs <= 20 || _blowOffs % 10 == 0)
                    _debug("Part sounds: blow-off #" + _blowOffs + " (" + (_turboLevel >= 2 ? "big turbo" : "turbo") + "): " + evt +
                         (id != 0 ? " PLAYED (playing id " + id + ")" : " NOT played") +
                         ", boost " + F(_pressure * 100f) + "% (" + pr + "), rpm " + F(rpm) + ", volume x" + F(TurboScale()));
                if (id == 0 && !_loggedPost)
                {
                    _loggedPost = true;
                    _log("Part sounds: the game didn't play the blow-off sound (its sound bank may not be loaded).");
                }
                _pressure *= 0.2f;
                _cooldown = 0.5f;
            }
            _prevThrottle = throttle;
        }

        // ---- wear and tear: a rough-running engine ------------------------------------------
        // How strong it sounds (toned down 2026-12-07 after the owner found the first version a bit much):
        // engine/exhaust volume during a misfire, its engine-note RPM dip, and how deep rough running flutters.
        const float MisfireVolume = 0.3f, MisfireRpm = 0.85f, RoughDepth = 0.3f;
        float _rough, _roughVol = 1f, _roughWritten = 1f, _roughNext, _listenersAt;
        bool _misfireNow;
        AkAudioListener[] _listeners = new AkAudioListener[0];
        readonly System.Random _roughRng = new System.Random();

        /// <summary>
        /// Wear and tear sound. rough 0..1: the engine note keeps fluttering in volume (dirty plugs, tired engine).
        /// misfire: the engine and exhaust cut out almost completely and the engine's RPM sound stumbles.
        /// </summary>
        public void SetRough(float rough, bool misfire)
        {
            _rough = Mathf.Clamp01(rough);
            _misfireNow = misfire;
        }

        /// <summary>Every frame: engine/exhaust volume for roughness and misfires, on top of the exhaust part's volume.</summary>
        void UpdateRough(bool running)
        {
            float now = Time.unscaledTime;
            float target = 1f;
            if (running && _misfireNow) target = MisfireVolume;
            else if (running && _rough > 0f)
            {
                if (now >= _roughNext)
                {
                    _roughNext = now + 0.05f + (float)_roughRng.NextDouble() * 0.09f;
                    _roughVol = 1f - (float)_roughRng.NextDouble() * _rough * RoughDepth;
                }
                target = _roughVol;
            }
            float vol = Mathf.Clamp(1f + _loudPct / 100f, 0.1f, 3f) * target;
            if (Math.Abs(vol - _roughWritten) < 0.01f) return;
            _roughWritten = vol;
            if (now >= _listenersAt)
            {
                _listenersAt = now + 2f;
                _listeners = UnityEngine.Object.FindObjectsByType<AkAudioListener>(FindObjectsSortMode.None);
            }
            FastVolume(_engineGo, vol);
            FastVolume(_exhaustGo, vol);
        }

        /// <summary>The engine's sound object (wear smoke comes out here).</summary>
        public GameObject EngineObject { get { return _engineGo; } }

        /// <summary>Blown turbo: the game's turbo release at full pressure, a big hiss. Works with part sounds off too.</summary>
        public void BreakdownHiss()
        {
            if (!_attached || _broken || _engineGo == null) return;
            try { DoHiss(); }
            catch (Exception ex) { _log("Part sounds: blown-turbo hiss failed: " + ex.Message); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoHiss()
        {
            AkUnitySoundEngine.SetRTPCValue("gp_turbo_pressure", 100f, _engineGo);
            uint id = AkUnitySoundEngine.PostEvent(_fourStroke ? ReleaseFourStroke : ReleaseTwoStroke, _engineGo);
            _log("Part sounds: blown-turbo hiss " + (id != 0 ? "played" : "NOT played (sound bank not loaded?)") + ".");
        }

        bool _turboBlown, _loggedBlownDrain;

        /// <summary>Blown turbo: no boost builds, so there's no blow-off "pssh" or whistle until it's replaced.</summary>
        public void SetTurboBlown(bool blown)
        {
            if (blown && !_turboBlown) _loggedBlownDrain = false;
            _turboBlown = blown;
        }

        /// <summary>
        /// Called after every script's Update: during a misfire, pull the engine sound's RPM down so it stumbles;
        /// with a blown turbo, empty the game turbo's boost so its blow-off has nothing to release.
        /// </summary>
        public void LateUpdate()
        {
            if (!_attached || _broken || _engineGo == null) return;
            try
            {
                if (_turboBlown) DoDrainTurbo();
                if (_misfireNow && _rpm >= 100f) DoMisfireRpm();
            }
            catch (Exception ex) { Fail("misfire sound", ex); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoDrainTurbo()
        {
            _pressure = 0f; // the mod's own blow-off (turbo parts on a non-turbo sled)
            var turbo = ActiveGameTurbo();
            bool drained = turbo != null && _pressureField != null;
            if (drained) _pressureField.SetValue(turbo, 0f);
            if (!_loggedBlownDrain)
            {
                _loggedBlownDrain = true;
                _log("Part sounds: blown turbo, " + (drained ? "game turbo boost held at 0 (no blow-off)."
                     : turbo == null ? "no game turbo script, the mod's own blow-off is off."
                     : "game boost field not found, its blow-off may still play."));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DoMisfireRpm()
        {
            float raw; int type = 2;
            AkUnitySoundEngine.GetRTPCValue("gp_RPM", _engineGo, 0u, out raw, ref type);
            if (raw > 0f) AkUnitySoundEngine.SetRTPCValue("gp_RPM", raw * MisfireRpm, _engineGo);
        }

        /// <summary>Volume change without logging, for changes many times a second.</summary>
        void FastVolume(GameObject go, float volume)
        {
            if (go == null || go.GetComponent<AkGameObj>() == null) return;
            ulong emitter = AkUnitySoundEngine.GetAkGameObjectID(go);
            foreach (var listener in _listeners)
                if (listener != null)
                    AkUnitySoundEngine.SetGameObjectOutputBusVolume(emitter, listener.GetAkGameObjectID(), volume);
        }

        // ---- volume -----------------------------------------------------------------
        void SetBusVolume(GameObject go, float volume)
        {
            if (go == null) return;
            if (Math.Abs(volume - 1f) < 0.001f)
            {
                if (_boosted.Remove(go)) SetBusVolumeRaw(go, 1f);
                return;
            }
            _boosted.Add(go);
            SetBusVolumeRaw(go, volume);
        }

        /// <summary>Tries the volumes that failed again, twice a second for 15 s.</summary>
        void RetryVolumes()
        {
            if (_pendingVolume.Count == 0 || Time.unscaledTime < _retryAt) return;
            _retryAt = Time.unscaledTime + 0.5f;
            _retries++;
            foreach (var kv in new List<KeyValuePair<GameObject, float>>(_pendingVolume))
            {
                var go = kv.Key;
                if (go == null) { _pendingVolume.Remove(go); continue; }
                if (go.GetComponent<AkGameObj>() != null)
                {
                    _loggedVolume.Remove(go); // so the result is logged
                    SetBusVolumeRaw(go, kv.Value);
                }
                else if (_retries >= 30)
                {
                    _pendingVolume.Remove(go);
                    _log("Part sounds: gave up on the volume for '" + go.name + "', it never became a Wwise sound emitter.");
                }
            }
        }

        /// <summary>Scales how loud this sound emitter is for every listener (1 = normal). Logs when the value changes.</summary>
        void SetBusVolumeRaw(GameObject go, float volume)
        {
            float last;
            bool log = !_loggedVolume.TryGetValue(go, out last) || Math.Abs(last - volume) > 0.001f;
            if (go.GetComponent<AkGameObj>() == null)
            {
                if (log)
                {
                    _debug("Part sounds: can't set volume on '" + go.name + "' yet, it isn't a Wwise sound emitter. Trying again for 15 s.");
                    _loggedVolume[go] = volume;
                }
                if (!_pendingVolume.ContainsKey(go)) _retries = 0;
                _pendingVolume[go] = volume;
                return;
            }
            _pendingVolume.Remove(go);
            ulong emitter = AkUnitySoundEngine.GetAkGameObjectID(go);
            var results = new List<string>();
            foreach (var listener in UnityEngine.Object.FindObjectsByType<AkAudioListener>(FindObjectsSortMode.None))
                if (listener != null)
                    results.Add(listener.name + " " + AkUnitySoundEngine.SetGameObjectOutputBusVolume(emitter, listener.GetAkGameObjectID(), volume));
            if (log)
            {
                _loggedVolume[go] = volume;
                _debug("Part sounds: volume on '" + go.name + "' set to x" + F(volume) + " -> " +
                     (results.Count > 0 ? string.Join(", ", results.ToArray()) : "no audio listeners found, so nothing changed"));
            }
        }
    }
}
