// Startup Boost: verkuerzt den Start von Client und Server mit vielen Mods, ohne Werte oder Spielverhalten zu aendern.
// - Config Batch: BepInEx schreibt eine .cfg bei jedem Bind komplett neu (SaveOnConfigSet). Waehrend des Chainloaders
//   haelt das Plugin jedes ConfigFile.Save() zurueck und schreibt danach jede betroffene Datei genau einmal.
// - Type Name Cache: HarmonyX' AccessTools.TypeByName durchsucht bei jedem Aufruf alle Typen aller Assemblies (~50 ms).
//   Das Plugin beantwortet die Suche aus einem Verzeichnis mit derselben Reihenfolge wie das Original.
// - Bundle Cache (seit 1.1.0): LZMA-gepackte Asset-Buendel der Mods werden einmal nach LZ4 umgepackt und danach aus
//   BepInEx\cache\StartupBoost\bundles geladen (BundleCache.cs, BundleStore.cs, BundleFormat.cs).
// Befund und Messung: Docs\Ladezeit.md (PoV 7, 05.12.2026; Buendel-Cache 07.12.2026). Laedt als erstes Plugin (GUID mit
// "___"), hat keine Abhaengigkeiten, gehoert zu Server und Spielern.
// Gebaut mit csc (.NET Framework 4, C# 5): Tools\StartupBoost\Build-StartupBoost.ps1
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

[assembly: AssemblyTitle("StartupBoost")]
[assembly: AssemblyProduct("Startup Boost")]
[assembly: AssemblyCompany("Senfdeckel")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace Senfdeckel.StartupBoost
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class StartupBoostPlugin : BaseUnityPlugin
    {
        // "___" sortiert vor allen anderen GUIDs: der Chainloader laedt das Plugin zuerst.
        public const string PluginGuid = "___senfdeckel.startupboost";
        public const string PluginName = "Startup Boost";
        public const string PluginVersion = "1.1.0";

        void Awake()
        {
            // Die eigenen Eintraege in einem Zug schreiben statt bei jedem Bind.
            bool saveOnSet = Config.SaveOnConfigSet;
            Config.SaveOnConfigSet = false;
            ConfigEntry<bool> batch = Config.Bind("1 - Config Batch", "Enabled", true,
                "Config-Dateien waehrend des Spielstarts gesammelt schreiben (jede Datei einmal statt bei jedem Eintrag). " +
                "Werte aendern sich nicht. Wirkt ab dem naechsten Start.");
            ConfigEntry<bool> types = Config.Bind("2 - Type Name Cache", "Enabled", true,
                "Harmonys Typsuche (AccessTools.TypeByName) aus einem Verzeichnis beantworten statt jedes Mal alle Typen " +
                "zu durchsuchen. Gleiches Ergebnis wie das Original. Wirkt ab dem naechsten Start.");
            const string B = "3 - Bundle Cache";
            ConfigEntry<bool> bundles = Config.Bind(B, "Enabled", true,
                "LZMA-gepackte Asset-Buendel der Mods einmal nach LZ4 umpacken und danach aus dem Cache laden. Der erste Start " +
                "danach laedt wie bisher und packt im Hintergrund um, ab dem zweiten Start geht das Laden der Mods schneller. " +
                "Inhalt der Buendel bleibt gleich. Wirkt ab dem naechsten Start. Abschalten: false (der Cache-Ordner kann dann weg).");
            ConfigEntry<string> bundleDir = Config.Bind(B, "Cache folder", "",
                "Ordner fuer die LZ4-Kopien. Leer = BepInEx\\cache\\StartupBoost\\bundles im Spielordner. Braucht etwa 1,5 GB.");
            ConfigEntry<int> bundleMin = Config.Bind(B, "Minimum bundle size (KB)", 1024,
                new ConfigDescription("Kleinere Buendel bleiben unberuehrt (ihr Entpacken kostet kaum Zeit).", new AcceptableValueRange<int>(64, 1048576)));
            ConfigEntry<int> bundleJobs = Config.Bind(B, "Parallel conversions", 2,
                new ConfigDescription("Wie viele Buendel gleichzeitig im Hintergrund umgepackt werden. Mehr ist schneller fertig, braucht aber mehr " +
                                      "Arbeitsspeicher.", new AcceptableValueRange<int>(1, 8)));
            ConfigEntry<int> bundleDays = Config.Bind(B, "Delete unused after (days)", 14,
                new ConfigDescription("Kopien, die so viele Tage nicht geladen wurden (z. B. nach einem Mod-Update), werden beim Start geloescht. 0 = nie.",
                                      new AcceptableValueRange<int>(0, 3650)));
            ConfigEntry<int> bundleMax = Config.Bind(B, "Maximum cache size (MB)", 4096,
                new ConfigDescription("Obergrenze fuer den Cache-Ordner; darueber gehen beim Start die am laengsten unbenutzten Kopien. 0 = keine Grenze.",
                                      new AcceptableValueRange<int>(0, 1048576)));
            ConfigEntry<int> bundleFree = Config.Bind(B, "Keep free on drive (MB)", 2048,
                new ConfigDescription("Bleibt auf dem Laufwerk weniger frei, wird nichts umgepackt (die Buendel laden dann wie bisher).",
                                      new AcceptableValueRange<int>(0, 1048576)));
            try { Config.Save(); } catch (System.Exception) { }
            Config.SaveOnConfigSet = saveOnSet;

            Harmony h = new Harmony(PluginGuid);
            string cache = null;
            try { cache = System.IO.Path.Combine(Paths.CachePath, "StartupBoost"); } catch (System.Exception) { }
            if (cache != null) ConfigBatch.TempDir = cache;
            if (types.Value) TypeNameCache.Install(h, Logger);
            if (batch.Value) ConfigBatch.Install(h, Logger);
            if (bundles.Value)
            {
                BundleCacheOptions o = new BundleCacheOptions();
                string custom = (bundleDir.Value ?? "").Trim();
                o.Dir = custom.Length > 0 ? custom : (cache != null ? System.IO.Path.Combine(cache, "bundles") : null);
                o.MinKilobytes = bundleMin.Value;
                o.MaxParallel = bundleJobs.Value;
                o.MaxAgeDays = bundleDays.Value;
                o.MaxCacheMegabytes = bundleMax.Value;
                o.ReserveMegabytes = bundleFree.Value;
                if (o.Dir != null) BundleCache.Install(Logger, o);
                else Logger.LogWarning("Buendel-Cache nicht aktiv: kein Cache-Ordner.");
            }
            Logger.LogInfo(PluginName + " " + PluginVersion + ": Config Batch " + (ConfigBatch.Active ? "an" : "aus") +
                           ", Type Name Cache " + (TypeNameCache.Active ? "an" : "aus") +
                           ", Bundle Cache " + (BundleCache.Active ? "an" : "aus") + ".");
        }

        // Spaetestens im ersten Frame nach dem Chainloader schreiben (falls die Logzeile ausblieb).
        void Start()
        {
            ConfigBatch.Flush("erster Frame");
            TypeNameCache.LogStats("Start");
            BundleCache.LogStats("erster Frame");
        }

        // Umpack-Auftraege abschliessen und nachstarten; ohne Auftraege nur ein Vergleich.
        void Update()
        {
            BundleCache.Tick();
        }

        void OnApplicationQuit()
        {
            ConfigBatch.Flush("Spielende");
            BundleCache.LogQuit();
        }
    }
}
