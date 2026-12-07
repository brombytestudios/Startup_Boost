// Buendel-Cache, Teil 3: Bindung an Unity und Harmony.
// Viele Mods tragen grosse Asset-Buendel mit LZMA-Packung (ein einziger Strom) in ihrer DLL und laden sie mit
// AssetBundle.LoadFromStream/LoadFromMemory. Unity entpackt so ein Buendel bei jedem Start ganz, auf einem Kern.
// Beim ersten Laden legt dieser Teil im Hintergrund eine LZ4-Kopie an (Unity: RecompressAssetBundleAsync) und laedt ab dem
// naechsten Start diese Kopie mit AssetBundle.LoadFromFile. Inhalt und Namen der Assets bleiben gleich, nur die Packart
// der Datei aendert sich. Bei allem Unerwarteten laedt das Original wie ohne dieses Plugin.
//
// Herkunft: eigener Prototyp Tools\BundleCache vom 05.12.2026 (Messung in Docs\Ladezeit.md). Drei Regeln stammen als Idee
// aus BundleCacheFix.cs von ValPerfPatcher (github.com/skatefast29/ValPerfPatcher, MIT, Copyright (c) 2026 BarryWhite):
// Aufrufe mit crc != 0 bleiben unberuehrt, lange unbenutzte Kopien werden geloescht, die Blockliste wird auf LZMA geprueft.
// Es wurde kein Quelltext uebernommen; siehe NOTICE.txt.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Senfdeckel.StartupBoost
{
    public sealed class BundleCacheOptions
    {
        public string Dir;
        public int MinKilobytes = 1024;
        public int MaxParallel = 2;
        public int MaxAgeDays = 14;
        public int MaxCacheMegabytes = 4096;
        public int ReserveMegabytes = 2048;
    }

    public static class BundleCache
    {
        // Was der Prefix dem Postfix mitgibt: Stoppuhr um das Laden durch das Original.
        public sealed class Call
        {
            public long Start;
            public long Bytes;
            public bool Lzma;
            public string Label;
            public string Why;
        }

        sealed class Job
        {
            public string Key;
            public string Label;
            public long Bytes;
            public AssetBundleRecompressOperation Op;
            public Stopwatch Watch;
        }

        const string HarmonyId = "___senfdeckel.startupboost.bundles";

        static volatile bool active;
        static ManualLogSource log;
        static Harmony harmony;
        static BundleStore store;
        static BundleSession session;
        static BundleSettings settings;
        static readonly List<Job> Running = new List<Job>();
        static readonly Dictionary<string, Job> Waiting = new Dictionary<string, Job>();
        static Stopwatch convertWatch;

        static int hits, lzmaLoads, otherLoads, queued, converted, failed, warnings;
        static long hitBytes, lzmaBytes, convertedSourceBytes, convertedCopyBytes;
        static double hitMs, lzmaMs, otherMs, ownMs;
        static bool spaceWarned, doneLogged;

        public static bool Active { get { return active; } }
        public static int Hits { get { return hits; } }
        public static int Queued { get { return queued; } }
        public static int Failed { get { return failed; } }
        public static int LzmaLoads { get { return lzmaLoads; } }
        public static int OtherLoads { get { return otherLoads; } }
        public static int Pending { get { return Running.Count + Waiting.Count; } }
        public static BundleStore Store { get { return store; } }

        public static void Install(ManualLogSource l, BundleCacheOptions o) { Install(l, o, null); }

        static string ReadUnityVersion() { return Application.unityVersion; }

        // unityVersion nur fuer den Offline-Test: ausserhalb von Unity laesst sich Application.unityVersion nicht lesen.
        public static void Install(ManualLogSource l, BundleCacheOptions o, string unityVersion)
        {
            log = l;
            if (active) return;
            try
            {
                Type ab = typeof(AssetBundle);
                Type[][] sigs =
                {
                    new Type[] { typeof(Stream) },
                    new Type[] { typeof(Stream), typeof(uint) },
                    new Type[] { typeof(Stream), typeof(uint), typeof(uint) },
                    new Type[] { typeof(byte[]) },
                    new Type[] { typeof(byte[]), typeof(uint) }
                };
                string[] names = { "LoadFromStream", "LoadFromStream", "LoadFromStream", "LoadFromMemory", "LoadFromMemory" };
                string[] prefixes = { "StreamPrefix", "StreamCrcPrefix", "StreamCrcPrefix", "MemoryPrefix", "MemoryCrcPrefix" };
                MethodInfo[] targets = new MethodInfo[sigs.Length];
                for (int i = 0; i < sigs.Length; i++)
                {
                    targets[i] = ab.GetMethod(names[i], BindingFlags.Public | BindingFlags.Static, null, sigs[i], null);
                    if (targets[i] == null) throw new MissingMethodException("AssetBundle." + names[i] + " mit " + sigs[i].Length + " Argumenten fehlt");
                }
                if (ab.GetMethod("RecompressAssetBundleAsync", BindingFlags.Public | BindingFlags.Static) == null)
                    throw new MissingMethodException("AssetBundle.RecompressAssetBundleAsync fehlt");
                if (ab.GetMethod("LoadFromFile", BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(string) }, null) == null)
                    throw new MissingMethodException("AssetBundle.LoadFromFile(string) fehlt");

                store = new BundleStore(o.Dir);
                store.Prepare();
                DateTime now = DateTime.UtcNow;
                BundleStore.CleanupResult c = store.CleanUp(now, o.MaxAgeDays, (long)Math.Max(0, o.MaxCacheMegabytes) * 1048576L);
                settings = new BundleSettings();
                settings.MinBytes = (long)Math.Max(64, o.MinKilobytes) * 1024L;
                settings.MaxParallel = Math.Max(1, Math.Min(8, o.MaxParallel));
                settings.ReserveBytes = (long)Math.Max(0, o.ReserveMegabytes) * 1048576L;
                settings.UnityVersion = unityVersion ?? ReadUnityVersion();
                session = new BundleSession(store, settings, now);

                harmony = new Harmony(HarmonyId);
                HarmonyMethod post = new HarmonyMethod(typeof(BundleCache), "Postfix");
                try
                {
                    for (int i = 0; i < targets.Length; i++)
                        harmony.Patch(targets[i], prefix: new HarmonyMethod(typeof(BundleCache), prefixes[i]), postfix: post);
                }
                catch (Exception)
                {
                    try { harmony.UnpatchSelf(); } catch (Exception) { }
                    throw;
                }
                active = true;
                log.LogInfo("Buendel-Cache aktiv: " + store.Dir + ", " + c.Kept + " Kopien (" + Mb(c.KeptBytes) + " MB)" +
                            (c.Expired + c.OverLimit + c.Leftovers > 0 ? "; aufgeraeumt: " + c.Expired + " alt, " + c.OverLimit + " ueber der Obergrenze, " +
                             c.Leftovers + " Reste (" + Mb(c.FreedBytes) + " MB frei)" : "") +
                            (c.Failed > 0 ? "; " + c.Failed + " Dateien liessen sich nicht loeschen" : "") + ".");
            }
            catch (Exception e)
            {
                active = false;
                if (log != null) log.LogWarning("Buendel-Cache nicht aktiv: " + e.Message);
            }
        }

        public static bool StreamPrefix(Stream __0, ref AssetBundle __result, out Call __state)
        {
            return Handle(active ? ByteSource.From(__0) : null, 0u, ref __result, out __state);
        }

        public static bool StreamCrcPrefix(Stream __0, uint __1, ref AssetBundle __result, out Call __state)
        {
            return Handle(active ? ByteSource.From(__0) : null, __1, ref __result, out __state);
        }

        public static bool MemoryPrefix(byte[] __0, ref AssetBundle __result, out Call __state)
        {
            return Handle(active ? ByteSource.From(__0) : null, 0u, ref __result, out __state);
        }

        public static bool MemoryCrcPrefix(byte[] __0, uint __1, ref AssetBundle __result, out Call __state)
        {
            return Handle(active ? ByteSource.From(__0) : null, __1, ref __result, out __state);
        }

        // Laeuft auch, wenn der Prefix die Kopie geliefert hat (dann ist __state null).
        public static void Postfix(Call __state)
        {
            if (__state == null) return;
            try
            {
                double ms = (Stopwatch.GetTimestamp() - __state.Start) * 1000.0 / Stopwatch.Frequency;
                if (__state.Lzma)
                {
                    lzmaLoads++; lzmaMs += ms; lzmaBytes += __state.Bytes;
                    log.LogInfo("Buendel-Cache: LZMA normal geladen: " + __state.Label + ", " + Mb(__state.Bytes) + " MB in " + (long)ms + " ms (" + __state.Why + ").");
                }
                else { otherLoads++; otherMs += ms; }
            }
            catch (Exception) { }
        }

        // true = das Original laedt. Wirft nie.
        static bool Handle(ByteSource src, uint crc, ref AssetBundle result, out Call state)
        {
            state = null;
            if (src == null) return true;
            long t0 = Stopwatch.GetTimestamp();
            Call call = new Call();
            try
            {
                Tick();
                BundleDecision d = session.Decide(src, crc);
                call.Bytes = d.Bytes;
                call.Lzma = d.Lzma;
                if (!d.Lzma) return true;
                call.Label = Caller();
                call.Why = d.Note;
                switch (d.Action)
                {
                    case BundleAction.UseCopy:
                    {
                        long t1 = Stopwatch.GetTimestamp();
                        AssetBundle b = LoadCopy(store.CopyPath(d.Key));
                        if (b != null)
                        {
                            session.CopyLoaded(d.Key);
                            double ms = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
                            hits++; hitMs += ms; hitBytes += d.Bytes;
                            log.LogDebug("Buendel-Cache: aus der Kopie: " + call.Label + ", " + Mb(d.Bytes) + " MB LZMA in " + (long)ms + " ms.");
                            result = b;
                            call = null;
                            return false;
                        }
                        bool dropped = session.CopyFailed(d.Key);
                        call.Why = dropped ? "Kopie liess sich nicht laden und ist verworfen" : "Buendel ist schon geladen";
                        if (dropped) Warn("Kopie " + d.Key + " (" + call.Label + ") liess sich nicht laden; sie wird beim naechsten Start neu angelegt.");
                        return true;
                    }
                    case BundleAction.Convert:
                    {
                        store.WriteSource(d.Key, src);
                        Job j = new Job();
                        j.Key = d.Key; j.Label = call.Label; j.Bytes = d.Bytes;
                        Waiting[d.Key] = j;
                        session.Enqueue(d.Key);
                        queued++;
                        doneLogged = false;
                        if (convertWatch == null) convertWatch = Stopwatch.StartNew();
                        call.Why = "erste Begegnung, LZ4-Kopie wird im Hintergrund angelegt";
                        Tick();
                        return true;
                    }
                    case BundleAction.PassNoSpace:
                        if (!spaceWarned)
                        {
                            spaceWarned = true;
                            Warn("Zu wenig freier Platz fuer LZ4-Kopien in " + store.Dir + "; die Buendel laden wie bisher.");
                        }
                        return true;
                    default:
                        if (call.Why == null) call.Why = d.Action.ToString();
                        return true;
                }
            }
            catch (Exception e)
            {
                Warn("Uebersprungen: " + e.GetType().Name + ": " + e.Message);
                if (call != null && call.Why == null) call.Why = "Fehler";
                return true;
            }
            finally
            {
                try { src.Restore(); } catch (Exception) { }
                long t2 = Stopwatch.GetTimestamp();
                ownMs += (t2 - t0) * 1000.0 / Stopwatch.Frequency;
                if (call != null) { call.Start = t2; if (call.Label == null) call.Label = "?"; if (call.Why == null) call.Why = "-"; }
                state = call;
            }
        }

        // Eigene kleine Methoden fuer die Unity-Aufrufe: fehlt einer, scheitert nur dieser Aufruf (abgefangen), nicht Handle.
        static AssetBundle LoadCopy(string path) { return AssetBundle.LoadFromFile(path); }

        static AssetBundleRecompressOperation StartOp(string source, string target)
        {
            return AssetBundle.RecompressAssetBundleAsync(source, target, BuildCompression.LZ4Runtime, 0, UnityEngine.ThreadPriority.Low);
        }

        // Fertige Auftraege abschliessen und wartende starten. Vom Plugin in jedem Frame und bei jedem Ladeaufruf gerufen.
        public static void Tick()
        {
            if (!active || (Running.Count == 0 && Waiting.Count == 0)) return;
            try { Pump(); }
            catch (Exception e) { Warn("Umpacken: " + e.GetType().Name + ": " + e.Message); }
        }

        static void Pump()
        {
            for (int i = Running.Count - 1; i >= 0; i--)
            {
                Job j = Running[i];
                string why;
                try
                {
                    if (!j.Op.isDone) continue;
                    if (j.Op.success) why = store.Promote(j.Key, DateTime.UtcNow);
                    else { why = j.Op.result + ": " + j.Op.humanReadableResult; store.Discard(j.Key); }
                }
                catch (Exception e)
                {
                    // Ein Auftrag, der sich nicht abfragen laesst, darf die anderen und das Laden nicht aufhalten.
                    why = e.GetType().Name + ": " + e.Message;
                }
                Running.RemoveAt(i);
                session.Finished();
                if (why == null)
                {
                    long copyBytes = 0;
                    try { copyBytes = new FileInfo(store.CopyPath(j.Key)).Length; } catch (Exception) { }
                    converted++; convertedSourceBytes += j.Bytes; convertedCopyBytes += copyBytes;
                    log.LogInfo("Buendel-Cache: LZ4-Kopie fertig: " + j.Label + ", " + Mb(j.Bytes) + " MB LZMA -> " + Mb(copyBytes) + " MB in " +
                                (j.Watch.ElapsedMilliseconds / 1000) + " s.");
                }
                else
                {
                    failed++;
                    Warn("Umpacken gescheitert: " + j.Label + " (" + why + "); das Buendel laedt weiter wie bisher.");
                }
            }
            string key;
            while ((key = session.NextToStart()) != null)
            {
                Job j;
                if (!Waiting.TryGetValue(key, out j)) { session.Finished(); continue; }
                Waiting.Remove(key);
                try
                {
                    j.Watch = Stopwatch.StartNew();
                    j.Op = StartOp(store.SourcePath(key), store.TempPath(key));
                    if (j.Op == null) throw new InvalidOperationException("kein Auftrag von Unity");
                    Running.Add(j);
                }
                catch (Exception e)
                {
                    session.Finished();
                    session.Abandon(key);
                    failed++;
                    Warn("Umpacken nicht gestartet: " + j.Label + " (" + e.GetType().Name + ": " + e.Message + ").");
                }
            }
            if (queued > 0 && !doneLogged && Running.Count == 0 && Waiting.Count == 0)
            {
                doneLogged = true;
                log.LogInfo("Buendel-Cache: Umpacken fertig, " + converted + " Kopien (" + Mb(convertedSourceBytes) + " MB LZMA -> " + Mb(convertedCopyBytes) +
                            " MB) in " + (convertWatch != null ? convertWatch.ElapsedMilliseconds / 1000 : 0) + " s" +
                            (failed > 0 ? ", " + failed + " gescheitert" : "") + ". Ab dem naechsten Start laden sie aus dem Cache.");
            }
        }

        public static void LogStats(string when)
        {
            if (!active || log == null) return;
            log.LogInfo("Buendel-Cache (" + when + "): " + hits + " aus dem Cache in " + (long)hitMs + " ms (" + Mb(hitBytes) + " MB LZMA nicht entpackt); " +
                        lzmaLoads + " LZMA normal in " + (long)lzmaMs + " ms (" + Mb(lzmaBytes) + " MB); " + otherLoads + " andere in " + (long)otherMs +
                        " ms; umpacken: " + queued + " vorgemerkt, " + converted + " fertig, " + failed + " gescheitert, " + Pending +
                        " offen; eigener Aufwand " + (long)ownMs + " ms.");
        }

        public static void LogQuit()
        {
            if (!active || log == null) return;
            LogStats("Spielende");
            if (Pending > 0)
                log.LogInfo("Buendel-Cache: " + Pending + " Buendel waren noch nicht umgepackt; sie kommen beim naechsten Start wieder an die Reihe.");
        }

        static long Mb(long bytes) { return (bytes + 524288) / 1048576; }

        static void Warn(string text)
        {
            warnings++;
            if (log == null || warnings > 20) return;
            log.LogWarning("Buendel-Cache: " + text + (warnings == 20 ? " (weitere Warnungen werden nicht mehr gezeigt)" : ""));
        }

        // Name der Assembly, die das Buendel laedt (nur fuers Log).
        static string Caller()
        {
            try
            {
                StackTrace st = new StackTrace(2, false);
                Assembly self = typeof(BundleCache).Assembly;
                string fallback = null;
                for (int i = 0; i < st.FrameCount; i++)
                {
                    MethodBase m = st.GetFrame(i).GetMethod();
                    if (m == null || m.DeclaringType == null) continue;
                    Assembly a = m.DeclaringType.Assembly;
                    if (a == self) continue;
                    string n = a.GetName().Name;
                    if (n.StartsWith("UnityEngine", StringComparison.Ordinal) || n == "0Harmony" || n == "mscorlib" || n == "netstandard" ||
                        n.StartsWith("MonoMod", StringComparison.Ordinal) || n.StartsWith("System", StringComparison.Ordinal)) continue;
                    if (n == "Jotunn" || n == "BepInEx") { if (fallback == null) fallback = n; continue; }
                    return n;
                }
                return fallback ?? "?";
            }
            catch (Exception) { return "?"; }
        }
    }
}
