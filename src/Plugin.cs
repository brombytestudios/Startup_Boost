// Startup Boost: verkuerzt den Start von Client und Server mit vielen Mods, ohne Werte oder Spielverhalten zu aendern.
// - Config Batch: BepInEx schreibt eine .cfg bei jedem Bind komplett neu (SaveOnConfigSet). Waehrend des Chainloaders
//   haelt das Plugin jedes ConfigFile.Save() zurueck und schreibt danach jede betroffene Datei genau einmal.
// - Type Name Cache: HarmonyX' AccessTools.TypeByName durchsucht bei jedem Aufruf alle Typen aller Assemblies (~50 ms).
//   Das Plugin beantwortet die Suche aus einem Verzeichnis mit derselben Reihenfolge wie das Original.
// Befund und Messung: Docs\Ladezeit.md (PoV 7, 05.12.2026). Entscheidung des Nutzers 05.12.2026: beide Teile, kein
// Bundle Cache. Laedt als erstes Plugin (GUID mit "___"), hat keine Abhaengigkeiten, gehoert zu Server und Spielern.
// Gebaut mit csc (.NET Framework 4, C# 5): Tools\StartupBoost\Build-StartupBoost.ps1
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

[assembly: AssemblyTitle("StartupBoost")]
[assembly: AssemblyProduct("Startup Boost")]
[assembly: AssemblyCompany("Senfdeckel")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace Senfdeckel.StartupBoost
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class StartupBoostPlugin : BaseUnityPlugin
    {
        // "___" sortiert vor allen anderen GUIDs: der Chainloader laedt das Plugin zuerst.
        public const string PluginGuid = "___senfdeckel.startupboost";
        public const string PluginName = "Startup Boost";
        public const string PluginVersion = "1.0.0";

        void Awake()
        {
            ConfigEntry<bool> batch = Config.Bind("1 - Config Batch", "Enabled", true,
                "Config-Dateien waehrend des Spielstarts gesammelt schreiben (jede Datei einmal statt bei jedem Eintrag). " +
                "Werte aendern sich nicht. Wirkt ab dem naechsten Start.");
            ConfigEntry<bool> types = Config.Bind("2 - Type Name Cache", "Enabled", true,
                "Harmonys Typsuche (AccessTools.TypeByName) aus einem Verzeichnis beantworten statt jedes Mal alle Typen " +
                "zu durchsuchen. Gleiches Ergebnis wie das Original. Wirkt ab dem naechsten Start.");

            Harmony h = new Harmony(PluginGuid);
            try { ConfigBatch.TempDir = System.IO.Path.Combine(Paths.CachePath, "StartupBoost"); } catch (System.Exception) { }
            if (types.Value) TypeNameCache.Install(h, Logger);
            if (batch.Value) ConfigBatch.Install(h, Logger);
            Logger.LogInfo(PluginName + " " + PluginVersion + ": Config Batch " + (ConfigBatch.Active ? "an" : "aus") +
                           ", Type Name Cache " + (TypeNameCache.Active ? "an" : "aus") + ".");
        }

        // Spaetestens im ersten Frame nach dem Chainloader schreiben (falls die Logzeile ausblieb).
        void Start()
        {
            ConfigBatch.Flush("erster Frame");
            TypeNameCache.LogStats("Start");
        }

        void OnApplicationQuit()
        {
            ConfigBatch.Flush("Spielende");
        }
    }
}
