using System;
using System.IO;
using System.Reflection;
using HarmonyLib;

namespace SledTuner
{
    /// <summary>
    /// Fixes the game's built-in mod.io browser failing every install with
    /// "IOException: The parameter is incorrect".
    ///
    /// mod.io's BaseDataStorage builds both install paths with a trailing backslash
    /// (".../Temp/123_456\" and ".../mods/123_456\") and passes them to Directory.Move. Windows rejects a folder
    /// rename whose path ends in a separator (MoveFile returns ERROR_INVALID_PARAMETER, 87), so the extracted mod
    /// is left stuck in Temp. Trimming the trailing separator makes the move work, and also makes mod.io's
    /// Path.GetDirectoryName check look at the real parent folder ("mods") as intended.
    /// </summary>
    internal static class ModioInstallFix
    {
        const string TypeName = "Modio.FileIO.BaseDataStorage";
        const string MethodName = "MoveTempInstallToCorrectLocation";

        /// <summary>Installs the patch. Returns a line for the log.</summary>
        public static string Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                Type t = FindType();
                if (t == null) return "mod.io install fix: mod.io not found in this game version, skipped.";

                MethodInfo m = AccessTools.Method(t, MethodName);
                if (m == null) return "mod.io install fix: " + MethodName + " not found, skipped.";

                var ps = m.GetParameters();
                if (ps.Length != 3 || ps[1].ParameterType != typeof(string) || ps[2].ParameterType != typeof(string))
                    return "mod.io install fix: " + MethodName + " has changed shape, skipped.";

                harmony.Patch(m, prefix: new HarmonyMethod(typeof(ModioInstallFix), nameof(Prefix)));
                return "mod.io install fix active (trailing-slash folder move).";
            }
            catch (Exception e)
            {
                return "mod.io install fix failed to install: " + e.Message;
            }
        }

        static Type FindType()
        {
            Type t = AccessTools.TypeByName(TypeName);
            if (t != null) return t;
            try { return Assembly.Load("Modio")?.GetType(TypeName); }
            catch { return null; }
        }

        // __1/__2 are Harmony's by-index arguments (installDirectoryPath, temporaryDirectoryPath), so the patch
        // doesn't depend on parameter names.
        static void Prefix(ref string __1, ref string __2)
        {
            __1 = Trim(__1);
            __2 = Trim(__2);
        }

        static string Trim(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            string t = p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // Keep a drive root like "C:\" intact.
            return t.Length == 0 || t.EndsWith(":") ? p : t;
        }
    }
}
