using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SledTuner
{
    /// <summary>
    /// The sled's own stats asset in Sledders (VehicleScriptableObject): real name, horsepower and max RPM.
    /// The game copies some of these into hidden runtime values when the sled spawns, so the mod uses
    /// this to (a) show real stock ratings and (b) find those runtime copies, like the rev limiter.
    /// </summary>
    public class VehicleInfo
    {
        public ScriptableObject Asset;
        public string DisplayName;
        public float HorsePower;
        public float MaxRpm;

        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        public static VehicleInfo Find(GameObject root)
        {
            foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                for (var t = mb.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                {
                    foreach (var f in t.GetFields(All))
                    {
                        if (!f.FieldType.Name.Contains("VehicleScriptableObject")) continue;
                        ScriptableObject so;
                        try { so = f.GetValue(mb) as ScriptableObject; } catch { continue; }
                        if (so == null) continue;

                        return new VehicleInfo
                        {
                            Asset = so,
                            DisplayName = Read<string>(so, "displayName"),
                            HorsePower = Read<float>(so, "horsePower"),
                            MaxRpm = Read<float>(so, "maxRpm"),
                        };
                    }
                }
            }
            return null;
        }

        static T Read<T>(object o, string name)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, All);
                if (f != null && f.FieldType == typeof(T))
                {
                    try { return (T)f.GetValue(o); } catch { return default(T); }
                }
            }
            return default(T);
        }
    }
}
