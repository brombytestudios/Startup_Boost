// Type Name Cache: beantwortet HarmonyX' AccessTools.TypeByName aus einem Verzeichnis.
// Das Original (HarmonyX 2.9, per IL geprueft): Type.GetType(name), sonst erster Typ aller Assemblies (AppDomain-Reihenfolge,
// ohne "Microsoft.VisualStudio*") mit FullName == name, sonst erster mit Name == name, sonst Warnung und null.
// Das Verzeichnis haelt fuer jeden FullName und jeden Name den ersten Typ in genau dieser Reihenfolge. Neue Assemblies
// kommen beim naechsten Aufruf dazu. Was nicht im Verzeichnis steht, geht an das Original (gleiche Warnung wie bisher).
// Vorsicht wie im Original-Verhalten: Gibt es dynamische Assemblies oder eine Assembly ohne lesbare Typen, entscheidet bei
// einem FullName-Fehlschlag das Original (ein spaeter erzeugter Typ koennte sonst uebersehen werden).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace Senfdeckel.StartupBoost
{
    public static class TypeNameCache
    {
        static readonly object Gate = new object();
        static readonly TypeIndex Index = new TypeIndex();
        static volatile bool active;
        static int hits, misses, refreshes, knownAssemblies = -1;
        static double refreshMs;
        static ManualLogSource log;

        public static bool Active { get { return active; } }
        public static int Hits { get { return hits; } }
        public static int Misses { get { return misses; } }
        public static TypeIndex IndexForTests { get { return Index; } }

        public static void Install(Harmony h, ManualLogSource l)
        {
            log = l;
            if (active) return;
            try
            {
                MethodInfo m = AccessTools.Method(typeof(AccessTools), "TypeByName", new Type[] { typeof(string) });
                if (m == null) throw new MissingMethodException("AccessTools.TypeByName(string) fehlt");
                h.Patch(m, prefix: new HarmonyMethod(typeof(TypeNameCache), "Prefix"));
                active = true;
            }
            catch (Exception e)
            {
                active = false;
                if (log != null) log.LogWarning("Type Name Cache nicht aktiv: " + e.Message);
            }
        }

        public static bool Prefix(string name, ref Type __result)
        {
            if (!active || string.IsNullOrEmpty(name)) return true;
            Type t;
            try { t = Type.GetType(name, false); }
            catch (Exception) { return true; } // das Original wirft dann selbst, wie bisher
            if (t != null) { __result = t; return false; }
            lock (Gate)
            {
                // Assemblies werden nie entladen: eine andere Anzahl heisst, es sind neue da (auch dynamische, fuer die
                // AppDomain.AssemblyLoad nicht ueberall feuert). Kostet je Aufruf nur das Array.
                Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
                if (all.Length != knownAssemblies)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    Index.AddNewAssemblies(all);
                    knownAssemblies = all.Length;
                    refreshes++;
                    refreshMs += sw.Elapsed.TotalMilliseconds;
                }
                t = Index.Find(name);
                if (t != null) { hits++; __result = t; return false; }
                misses++;
            }
            return true;
        }

        public static void LogStats(string when)
        {
            if (!active || log == null) return;
            lock (Gate)
            {
                log.LogInfo("Type Name Cache (" + when + "): " + hits + " aus dem Verzeichnis, " + misses + " an das Original; " +
                            Index.AssemblyCount + " Assemblies, " + Index.TypeCount + " Typen, " + refreshes + "x ergaenzt in " +
                            (long)refreshMs + " ms" + (Index.DeferNameOnly ? "; Kurzname-Treffer entscheidet das Original (" +
                            Index.DynamicCount + " dynamisch, " + Index.FailedCount + " ohne Typen)" : "") + ".");
            }
        }
    }

    // Reines Verzeichnis ohne Unity/BepInEx, damit es offline gegen das Original getestet werden kann.
    public sealed class TypeIndex
    {
        readonly Dictionary<string, Type> byFull = new Dictionary<string, Type>(StringComparer.Ordinal);
        readonly Dictionary<string, Type> byName = new Dictionary<string, Type>(StringComparer.Ordinal);
        readonly HashSet<Assembly> seen = new HashSet<Assembly>();
        int assemblies, types, dynamics, failed;

        public int AssemblyCount { get { return assemblies; } }
        public int TypeCount { get { return types; } }
        public int DynamicCount { get { return dynamics; } }
        public int FailedCount { get { return failed; } }
        public bool DeferNameOnly { get { return dynamics > 0 || failed > 0; } }

        public void AddNewAssemblies(Assembly[] all)
        {
            if (all == null) return;
            foreach (Assembly a in all)
            {
                if (a == null || !seen.Add(a)) continue;
                string fn;
                try { fn = a.FullName; }
                catch (Exception) { failed++; continue; }
                // wie AccessTools.AllAssemblies (kulturabhaengiges StartsWith wie dort)
                if (fn != null && fn.StartsWith("Microsoft.VisualStudio")) continue;
                bool dyn = false;
                try { dyn = a.IsDynamic; }
                catch (Exception) { }
                if (dyn) dynamics++;
                Type[] list;
                try { list = a.GetTypes(); }
                catch (ReflectionTypeLoadException e) { list = e.Types; }
                catch (Exception) { failed++; continue; }
                assemblies++;
                if (list == null) continue;
                foreach (Type x in list)
                {
                    if (x == null) continue;
                    types++;
                    string full = null, name = null;
                    try { full = x.FullName; name = x.Name; }
                    catch (Exception) { }
                    if (full != null && !byFull.ContainsKey(full)) byFull[full] = x;
                    if (name != null && !byName.ContainsKey(name)) byName[name] = x;
                }
            }
        }

        // null = nicht sicher, das Original soll entscheiden.
        public Type Find(string name)
        {
            Type t;
            if (byFull.TryGetValue(name, out t)) return t;
            if (DeferNameOnly) return null;
            if (byName.TryGetValue(name, out t)) return t;
            return null;
        }
    }
}
