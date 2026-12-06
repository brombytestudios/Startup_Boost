// Config Batch: haelt waehrend des Chainloaders jedes ConfigFile.Save() zurueck und schreibt danach jede betroffene Datei
// hoechstens einmal (nur wenn sich ihr Inhalt aendert), in der Reihenfolge ihres letzten Speicherwunschs (zwei ConfigFile-Objekte auf derselben Datei: der letzte
// gewinnt wie im Original). Gespeichert wird immer der aktuelle Stand im Speicher; Werte, Defaults, verwaiste Eintraege und
// Sync bleiben gleich, nur der Zeitpunkt des Schreibens aendert sich.
// Liest eine Mod ihre Datei waehrend des Chainloaders neu ein (ConfigFile.Reload), wird diese Datei vorher geschrieben,
// damit Reload denselben Stand sieht wie ohne Buendelung.
// Ende: Logzeile "Chainloader startup complete", spaetestens Start() im ersten Frame oder Spielende. Danach geht jedes
// Save() sofort durch (Einstellungen im Spiel, Hugin's Desk, SeneaL usw.).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace Senfdeckel.StartupBoost
{
    public static class ConfigBatch
    {
        static volatile bool batching;
        static bool installed;
        [ThreadStatic] static bool passThrough;
        static readonly object Gate = new object();
        static readonly Dictionary<ConfigFile, long> Dirty = new Dictionary<ConfigFile, long>();
        static long seq;
        static int held, reloadSaves, flushedFiles, flushFailures;
        static ManualLogSource log;

        public static bool Active { get { return batching; } }
        public static int Held { get { return held; } }
        public static int ReloadSaves { get { return reloadSaves; } }
        public static int FlushedFiles { get { return flushedFiles; } }
        public static int FlushFailures { get { return flushFailures; } }

        public static void Install(Harmony h, ManualLogSource l)
        {
            log = l;
            if (installed) return;
            try
            {
                MethodInfo save = AccessTools.Method(typeof(ConfigFile), "Save", Type.EmptyTypes);
                MethodInfo reload = AccessTools.Method(typeof(ConfigFile), "Reload", Type.EmptyTypes);
                ConstructorInfo ctor = AccessTools.Constructor(typeof(ConfigFile), new Type[] { typeof(string), typeof(bool), typeof(BepInEx.BepInPlugin) });
                if (save == null || reload == null || ctor == null) throw new MissingMethodException("ConfigFile.Save/Reload/.ctor fehlt");
                h.Patch(save, prefix: new HarmonyMethod(typeof(ConfigBatch), "SavePrefix"));
                h.Patch(reload, prefix: new HarmonyMethod(typeof(ConfigBatch), "ReloadPrefix"));
                h.Patch(ctor, prefix: new HarmonyMethod(typeof(ConfigBatch), "CtorPrefix"));
                Logger.Listeners.Add(new DoneListener());
                installed = true;
                batching = true;
            }
            catch (Exception e)
            {
                batching = false;
                if (log != null) log.LogWarning("Config Batch nicht aktiv: " + e.Message);
            }
        }

        public static bool SavePrefix(ConfigFile __instance)
        {
            if (!batching || passThrough || __instance == null) return true;
            lock (Gate)
            {
                if (!batching) return true;
                Dirty[__instance] = ++seq;
                held++;
            }
            return false;
        }

        public static void ReloadPrefix(ConfigFile __instance)
        {
            if (!batching || __instance == null) return;
            SavePathNow(__instance.ConfigFilePath);
        }

        // Ein neues ConfigFile liest eine vorhandene Datei sofort ein: zurueckgehaltene Staende derselben Datei vorher schreiben.
        public static void CtorPrefix(string configPath)
        {
            if (!batching || string.IsNullOrEmpty(configPath)) return;
            string full;
            try { full = System.IO.Path.GetFullPath(configPath); }
            catch (Exception) { return; }
            SavePathNow(full);
        }

        static void SavePathNow(string path)
        {
            List<KeyValuePair<ConfigFile, long>> same = new List<KeyValuePair<ConfigFile, long>>();
            lock (Gate)
            {
                if (!batching || Dirty.Count == 0) return;
                foreach (KeyValuePair<ConfigFile, long> kv in Dirty)
                    if (SamePath(kv.Key.ConfigFilePath, path)) same.Add(kv);
                foreach (KeyValuePair<ConfigFile, long> kv in same) Dirty.Remove(kv.Key);
            }
            same.Sort(BySeq);
            foreach (KeyValuePair<ConfigFile, long> kv in same) { if (SaveNow(kv.Key)) reloadSaves++; }
        }

        public static void Flush(string why)
        {
            List<KeyValuePair<ConfigFile, long>> files;
            int n;
            lock (Gate)
            {
                if (!batching) return;
                batching = false;
                files = new List<KeyValuePair<ConfigFile, long>>(Dirty);
                Dirty.Clear();
                n = held;
            }
            files.Sort(BySeq);
            Stopwatch sw = Stopwatch.StartNew();
            int u0 = unchangedFiles;
            foreach (KeyValuePair<ConfigFile, long> kv in files)
            {
                if (SaveNow(kv.Key)) flushedFiles++;
                else flushFailures++;
            }
            int same = unchangedFiles - u0;
            if (log != null)
                log.LogInfo("Config Batch (" + why + "): " + n + " Speichervorgaenge zusammengefasst, " + flushedFiles +
                            " Dateien in " + sw.ElapsedMilliseconds + " ms geprueft, davon " + (flushedFiles - same) +
                            " geschrieben und " + same + " unveraendert" +
                            (reloadSaves > 0 ? ", " + reloadSaves + " vorab (Reload/neues ConfigFile)" : "") +
                            (flushFailures > 0 ? ", " + flushFailures + " Fehler" : "") + ". Ab jetzt speichert jede Datei sofort.");
        }

        // Schreibt den aktuellen Stand, aber nur wenn er sich von der Datei unterscheidet. Den Inhalt erzeugt das echte
        // ConfigFile.Save() in eine Zwischendatei (Pfad kurz umgestellt, unter BepInEx' eigener Sperre _ioLock, die auch
        // Save/Reload/Bind nehmen). So sehen die Datei-Waechter der Mods bei unveraenderten Dateien keinen Schreibvorgang -
        // wie ohne Buendelung, wo die Mods ihre Datei vor dem Anlegen ihres Waechters schreiben.
        static readonly FieldInfo PathField = AccessTools.Field(typeof(ConfigFile), "<ConfigFilePath>k__BackingField");
        static readonly FieldInfo LockField = AccessTools.Field(typeof(ConfigFile), "_ioLock");
        static string tempDir = Path.Combine(Path.GetTempPath(), "SenfdeckelStartupBoost");
        static int unchangedFiles;

        public static string TempDir { get { return tempDir; } set { if (!string.IsNullOrEmpty(value)) tempDir = value; } }
        public static int UnchangedFiles { get { return unchangedFiles; } }
        static string lastCompareError;
        public static string LastCompareError { get { return lastCompareError; } }
        public static bool CanCompare { get { return PathField != null && LockField != null; } }

        static bool SaveNow(ConfigFile f)
        {
            bool prev = passThrough;
            passThrough = true;
            try
            {
                object gate = LockField != null ? LockField.GetValue(f) : null;
                if (PathField == null || gate == null) { f.Save(); return true; }
                string real = f.ConfigFilePath;
                Directory.CreateDirectory(tempDir);
                string tmp = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ".cfg");
                try
                {
                    lock (gate)
                    {
                        PathField.SetValue(f, tmp);
                        try { f.Save(); }
                        finally { PathField.SetValue(f, real); }
                        byte[] neu = File.ReadAllBytes(tmp);
                        if (File.Exists(real) && SameBytes(File.ReadAllBytes(real), neu)) unchangedFiles++;
                        else
                        {
                            string dir = Path.GetDirectoryName(real);
                            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                            File.WriteAllBytes(real, neu);
                        }
                    }
                }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { } }
                return true;
            }
            catch (Exception e)
            {
                Exception inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                lastCompareError = inner.GetType().Name + ": " + inner.Message;
                if (log != null) log.LogWarning("Config Batch: Vergleich fehlgeschlagen, speichere direkt: " + f.ConfigFilePath + ": " + lastCompareError);
                try { f.Save(); return true; }
                catch (Exception e2)
                {
                    if (log != null) log.LogWarning("Config Batch: Speichern fehlgeschlagen: " + f.ConfigFilePath + ": " + e2.Message);
                    return false;
                }
            }
            finally { passThrough = prev; }
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static int BySeq(KeyValuePair<ConfigFile, long> a, KeyValuePair<ConfigFile, long> b) { return a.Value.CompareTo(b.Value); }

        static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        sealed class DoneListener : ILogListener
        {
            public void LogEvent(object sender, LogEventArgs e)
            {
                if (!batching || e == null || e.Data == null) return;
                try
                {
                    string m = e.Data.ToString();
                    if (m.StartsWith("Chainloader startup complete", StringComparison.Ordinal)) Flush("Chainloader fertig");
                }
                catch (Exception) { }
            }

            public void Dispose() { }
        }
    }
}
