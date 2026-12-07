// Offline-Test fuer Startup Boost (.NET Framework 4, x64). Aufruf ueber Build-StartupBoost.ps1 -Test.
// Argumente: <StartupBoost.dll> <BepInEx-core> <Arbeitsordner> <Ordner mit Assemblies fuer den Typtest>...
// Teil 1 Config Batch: dieselben Ablaeufe ohne und mit Buendelung, danach muessen alle Dateien bytegleich sein.
// Teil 2 Type Name Cache: viele Namen gegen das echte AccessTools.TypeByName (vor dem Patch) und gegen dessen Logik
// (nach dem Patch), auch nachgeladene und dynamische Assemblies.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;

static class Program
{
    static string pluginDll, coreDir, work;
    static readonly List<string> asmDirs = new List<string>();
    static readonly Dictionary<string, string> byFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static int ok, bad;

    static int Main(string[] args)
    {
        if (args.Length < 3) { Console.WriteLine("Aufruf: <dll> <core> <work> [asmDirs...]"); return 2; }
        pluginDll = Path.GetFullPath(args[0]);
        coreDir = Path.GetFullPath(args[1]);
        work = Path.GetFullPath(args[2]);
        for (int i = 3; i < args.Length; i++) asmDirs.Add(Path.GetFullPath(args[i]));
        foreach (string d in new[] { coreDir, Path.GetDirectoryName(pluginDll) }.Concat(asmDirs))
            foreach (string f in Directory.GetFiles(d, "*.dll", SearchOption.AllDirectories))
            {
                string n = Path.GetFileNameWithoutExtension(f);
                if (!byFileName.ContainsKey(n)) byFileName[n] = f;
            }
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        try { Tests.Run(); }
        catch (Exception e) { Console.WriteLine("Ausnahme: " + e); bad++; }
        Console.WriteLine("Faelle: " + ok + " richtig, " + bad + " FALSCH");
        return bad == 0 ? 0 : 1;
    }

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        string n = new AssemblyName(e.Name).Name;
        // Laufzeit-Assemblies von Unity nicht in .NET Framework laden
        if (n == "mscorlib" || n == "netstandard" || n.StartsWith("System", StringComparison.Ordinal)) return null;
        string f;
        if (byFileName.TryGetValue(n, out f)) { try { return Assembly.LoadFrom(f); } catch (Exception) { } }
        return null;
    }

    internal static string Plugin { get { return pluginDll; } }
    internal static string Work { get { return work; } }
    internal static List<string> AsmDirs { get { return asmDirs; } }

    internal static void Check(bool cond, string what)
    {
        if (cond) ok++; else bad++;
        Console.WriteLine((cond ? "ok      " : "FALSCH  ") + what);
    }
}

enum Farbe { Rot, Gruen, Blau }

static class Tests
{
    static readonly BepInEx.BepInPlugin Meta = new BepInEx.BepInPlugin("test.startupboost", "Startup Boost Test", "1.2.3");

    internal static void Run()
    {
        // Wie im Spiel: BepInEx-Pfade setzen (ConfigFile..cctor legt CoreConfig unter Paths.BepInExConfigPath an)
        string game = Path.Combine(Program.Work, "spiel");
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "config"));
        MethodInfo set = typeof(BepInEx.Paths).GetMethod("SetExecutablePath", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        set.Invoke(null, new object[] { Path.Combine(game, "valheim.exe"), null, null, null });
        Console.WriteLine("BepInEx-Pfade: " + BepInEx.Paths.BepInExConfigPath);
        ConfigTests();
        BundleTests.Run();
        TypeTests();
    }

    // ---------------- Config Batch ----------------
    static void ConfigTests()
    {
        string refDir = Path.Combine(Program.Work, "ref"), batDir = Path.Combine(Program.Work, "batch");
        foreach (string d in new[] { refDir, batDir }) { if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); }
        Seed(refDir); Seed(batDir);
        // s8: vorhandene Datei, die genau dem entspricht, was die Mod beim Start wieder schreibt (Normalfall beim Spieler)
        foreach (string d in new[] { refDir, batDir })
        {
            BepInEx.Configuration.ConfigFile s8 = new BepInEx.Configuration.ConfigFile(Path.Combine(d, "s8-unveraendert.cfg"), true, Meta);
            Bind8(s8);
            File.SetLastWriteTimeUtc(Path.Combine(d, "s8-unveraendert.cfg"), Old);
        }

        Dictionary<string, string> refVals = Scenarios(refDir, false);

        HarmonyLib.Harmony h = new HarmonyLib.Harmony("test.startupboost.cfg");
        BepInEx.Logging.ManualLogSource src = BepInEx.Logging.Logger.CreateLogSource("Test");
        Senfdeckel.StartupBoost.ConfigBatch.Install(h, src);
        Program.Check(Senfdeckel.StartupBoost.ConfigBatch.Active, "Config Batch aktiv nach Install");

        Dictionary<string, string> batVals = Scenarios(batDir, true);
        Program.Check(Senfdeckel.StartupBoost.ConfigBatch.Held > 50, "Speichervorgaenge zurueckgehalten: " + Senfdeckel.StartupBoost.ConfigBatch.Held);
        Program.Check(!File.Exists(Path.Combine(batDir, "s1-neu.cfg")), "s1: neue Datei waehrend der Buendelung noch nicht geschrieben");
        Program.Check(File.ReadAllText(Path.Combine(batDir, "s2-vorhanden.cfg")) == SeedText, "s2: vorhandene Datei waehrend der Buendelung unveraendert");

        // Datei-Waechter wie bei den Mods (z. B. Jotunn ConfigFileWatcher, ValheimCuisine)
        List<string> events = new List<string>();
        FileSystemWatcher w = new FileSystemWatcher(batDir, "*.cfg");
        w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
        FileSystemEventHandler h1 = delegate (object o, FileSystemEventArgs a) { lock (events) events.Add(a.Name); };
        w.Changed += h1; w.Created += h1;
        w.EnableRaisingEvents = true;

        // Ende wie im Spiel: die Logzeile des Chainloaders
        src.LogMessage("Chainloader startup complete");
        Program.Check(!Senfdeckel.StartupBoost.ConfigBatch.Active, "Buendelung endet mit 'Chainloader startup complete'");
        Program.Check(Senfdeckel.StartupBoost.ConfigBatch.FlushFailures == 0, "keine Fehler beim Schreiben");
        Thread.Sleep(500);
        w.EnableRaisingEvents = false;
        string[] ev; lock (events) ev = events.Distinct().OrderBy(x => x).ToArray();
        Program.Check(File.GetLastWriteTimeUtc(Path.Combine(batDir, "s8-unveraendert.cfg")) == Old, "s8: unveraenderte Datei wird nicht neu geschrieben (Aenderungszeit bleibt)");
        Program.Check(!ev.Contains("s8-unveraendert.cfg"), "s8: Datei-Waechter sieht kein Ereignis (Ereignisse: " + string.Join(", ", ev) + ")");
        Program.Check(ev.Contains("s1-neu.cfg"), "s1: neue Datei wird geschrieben und vom Waechter gesehen");
        Program.Check(Senfdeckel.StartupBoost.ConfigBatch.UnchangedFiles >= 1, "unveraendert gezaehlt: " + Senfdeckel.StartupBoost.ConfigBatch.UnchangedFiles +
                      " (Vergleich moeglich: " + Senfdeckel.StartupBoost.ConfigBatch.CanCompare + ", letzter Fehler: " + Senfdeckel.StartupBoost.ConfigBatch.LastCompareError + ")");
        Program.Check(Directory.Exists(Senfdeckel.StartupBoost.ConfigBatch.TempDir) && Directory.GetFiles(Senfdeckel.StartupBoost.ConfigBatch.TempDir).Length == 0, "keine Zwischendateien uebrig");

        foreach (string f in Directory.GetFiles(refDir).Select(Path.GetFileName).OrderBy(x => x))
        {
            string b = Path.Combine(batDir, f);
            bool same = File.Exists(b) && File.ReadAllBytes(b).SequenceEqual(File.ReadAllBytes(Path.Combine(refDir, f)));
            Program.Check(same, "Datei bytegleich mit/ohne Buendelung: " + f + (same ? "" : Diff(Path.Combine(refDir, f), b)));
        }
        Program.Check(Directory.GetFiles(batDir).Length == Directory.GetFiles(refDir).Length, "gleiche Dateien: " + Directory.GetFiles(refDir).Length);
        foreach (KeyValuePair<string, string> kv in refVals)
        {
            string v;
            batVals.TryGetValue(kv.Key, out v);
            Program.Check(v == kv.Value, "Wert gleich: " + kv.Key + " = " + kv.Value + (v == kv.Value ? "" : " (mit Buendelung: " + v + ")"));
        }

        // Nach dem Ende: jedes Speichern sofort
        string p = Path.Combine(batDir, "s1-neu.cfg");
        BepInEx.Configuration.ConfigFile cf = new BepInEx.Configuration.ConfigFile(p, false, Meta);
        BepInEx.Configuration.ConfigEntry<int> e = cf.Bind("Allgemein", "Zahl", 5, "x");
        e.Value = 777;
        Program.Check(File.ReadAllText(p).Contains("Zahl = 777"), "nach dem Ende: Wert setzen schreibt sofort (Hugin's-Desk-Weg)");
        cf.SaveOnConfigSet = false;
        e.Value = 778;
        Program.Check(!File.ReadAllText(p).Contains("Zahl = 778"), "nach dem Ende: SaveOnConfigSet=false haelt wie im Original zurueck");
        cf.Save();
        Program.Check(File.ReadAllText(p).Contains("Zahl = 778"), "nach dem Ende: Save() schreibt sofort (SeneaL-Weg)");
        string p7 = Path.Combine(batDir, "s7-spaet.cfg");
        BepInEx.Configuration.ConfigFile c7 = new BepInEx.Configuration.ConfigFile(p7, true, Meta);
        c7.Bind("A", "B", true, "x");
        Program.Check(File.Exists(p7) && File.ReadAllText(p7).Contains("B = true"), "nach dem Ende: neue Datei sofort angelegt");
        int before = Senfdeckel.StartupBoost.ConfigBatch.FlushedFiles;
        Senfdeckel.StartupBoost.ConfigBatch.Flush("zweimal");
        Program.Check(Senfdeckel.StartupBoost.ConfigBatch.FlushedFiles == before, "zweites Flush tut nichts");
    }

    const string SeedText =
        "## Settings file was created by plugin Startup Boost Test v1.2.3\n## Plugin GUID: test.startupboost\n\n" +
        "[Allgemein]\n\n# Setting type: Int32\n# Default value: 5\nZahl = 9\n\n" +
        "[Alt]\n\n## verwaister Eintrag einer frueheren Version\nVerwaist = hallo welt\n";

    static readonly DateTime Old = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    static void Bind8(BepInEx.Configuration.ConfigFile c)
    {
        for (int i = 0; i < 25; i++)
        {
            c.Bind("Teil " + (i % 3), "Wert" + i, i * 3, "Zahl");
            c.Bind("Teil " + (i % 3), "An" + i, i % 2 == 1, "Schalter");
        }
    }

    static void Seed(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "s2-vorhanden.cfg"), SeedText, new UTF8Encoding(false));
    }

    // Typische Ablaeufe beim Start. Ergebnis: Werte, die eine Mod danach im Speicher sieht.
    static Dictionary<string, string> Scenarios(string dir, bool batch)
    {
        Dictionary<string, string> vals = new Dictionary<string, string>();

        // s1: neue Datei, viele Binds (wie OdinArchitect), einige Werte gesetzt
        BepInEx.Configuration.ConfigFile s1 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s1-neu.cfg"), true, Meta);
        for (int i = 0; i < 40; i++)
        {
            string sec = "Abschnitt " + (i % 4);
            s1.Bind(sec, "Ganz" + i, i, new BepInEx.Configuration.ConfigDescription("Zahl " + i, new BepInEx.Configuration.AcceptableValueRange<int>(0, 100)));
            s1.Bind(sec, "Schalter" + i, i % 2 == 0, "Schalter mit \"Anfuehrung\" und Umlaut ae");
            s1.Bind(sec, "Text" + i, "Wert " + i + " = ; # [x]", "Text");
            s1.Bind(sec, "Komma" + i, 0.1f * i, "float");
            s1.Bind(sec, "Farbe" + i, (Farbe)(i % 3), "enum");
        }
        s1.Bind("Liste", "Auswahl", "b", new BepInEx.Configuration.ConfigDescription("Liste", new BepInEx.Configuration.AcceptableValueList<string>("a", "b", "c")));
        ((BepInEx.Configuration.ConfigEntry<int>)s1[new BepInEx.Configuration.ConfigDefinition("Abschnitt 1", "Ganz5")]).Value = 55;
        ((BepInEx.Configuration.ConfigEntry<string>)s1[new BepInEx.Configuration.ConfigDefinition("Abschnitt 2", "Text6")]).Value = "neu";

        // s2: vorhandene Datei mit Wert und verwaistem Eintrag, Plugin-Art (saveOnInit = false)
        BepInEx.Configuration.ConfigFile s2 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s2-vorhanden.cfg"), false, Meta);
        BepInEx.Configuration.ConfigEntry<int> zahl = s2.Bind("Allgemein", "Zahl", 5, "x");
        s2.Bind("Allgemein", "Neu", "neu", "neuer Eintrag");
        vals["s2.Zahl"] = zahl.Value.ToString();
        // Muster "SaveOnConfigSet aus, binden, einmal Save" (wie es Mods empfohlen wird)
        s2.SaveOnConfigSet = false;
        for (int i = 0; i < 10; i++) s2.Bind("Viele", "E" + i, i, "x");
        s2.Save();
        s2.SaveOnConfigSet = true;

        // s3: Wert setzen, dann Reload waehrend des Starts (z. B. FileSystemWatcher-Muster)
        BepInEx.Configuration.ConfigFile s3 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s3-reload.cfg"), true, Meta);
        BepInEx.Configuration.ConfigEntry<int> a = s3.Bind("R", "A", 1, "x");
        a.Value = 42;
        s3.Reload();
        vals["s3.A nach Reload"] = a.Value.ToString();
        s3.Bind("R", "B", 2, "x");

        // s4: zwei ConfigFile auf derselben Datei; der zweite liest die Datei im Konstruktor
        string p4 = Path.Combine(dir, "s4-zwei.cfg");
        BepInEx.Configuration.ConfigFile c1 = new BepInEx.Configuration.ConfigFile(p4, true, Meta);
        c1.Bind("Z", "X", 1, "x");
        BepInEx.Configuration.ConfigFile c2 = new BepInEx.Configuration.ConfigFile(p4, true, Meta);
        BepInEx.Configuration.ConfigEntry<int> x2 = c2.Bind("Z", "X", 7, "x");
        vals["s4.X in c2"] = x2.Value.ToString();
        c2.Bind("Z", "Y", 2, "x");
        c1.Bind("Z", "W", 3, "x");
        vals["s4.c1 Eintraege"] = c1.Count.ToString();

        // s5: Speichern aus einem anderen Thread
        BepInEx.Configuration.ConfigFile s5 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s5-thread.cfg"), true, Meta);
        Thread t = new Thread(delegate () { for (int i = 0; i < 20; i++) s5.Bind("T", "K" + i, i, "x"); });
        t.Start(); t.Join();

        // s8: vorhandene, unveraenderte Datei wie beim normalen Start (Plugin-Art, saveOnInit = false)
        BepInEx.Configuration.ConfigFile s8 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s8-unveraendert.cfg"), false, Meta);
        Bind8(s8);

        // s6: eine Datei, die gar nicht gespeichert werden soll (SaveOnConfigSet aus, kein Save)
        BepInEx.Configuration.ConfigFile s6 = new BepInEx.Configuration.ConfigFile(Path.Combine(dir, "s6-nie.cfg"), false, Meta);
        s6.SaveOnConfigSet = false;
        s6.Bind("N", "N", 1, "x");
        return vals;
    }

    static string Diff(string a, string b)
    {
        if (!File.Exists(b)) return " (fehlt)";
        string[] x = File.ReadAllLines(a), y = File.ReadAllLines(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            string l1 = i < x.Length ? x[i] : "<Ende>", l2 = i < y.Length ? y[i] : "<Ende>";
            if (l1 != l2) return " (Zeile " + (i + 1) + ": '" + l1 + "' / '" + l2 + "')";
        }
        return " (Zeilenenden?)";
    }

    // ---------------- Type Name Cache ----------------
    static Type OriginalLogic(string name)
    {
        Type t = Type.GetType(name, false);
        if (t == null) t = HarmonyLib.AccessTools.AllTypes().FirstOrDefault(x => x.FullName == name);
        if (t == null) t = HarmonyLib.AccessTools.AllTypes().FirstOrDefault(x => x.Name == name);
        return t;
    }

    static string Show(Type t) { return t == null ? "null" : t.AssemblyQualifiedName; }

    static void TypeTests()
    {
        // Assemblies laden, eine fuer den Nachlade-Test zurueckhalten
        List<string> files = new List<string>();
        foreach (string d in Program.AsmDirs)
            files.AddRange(Directory.GetFiles(d, "*.dll", SearchOption.AllDirectories)
                .Where(f => { string n = Path.GetFileName(f); return !n.StartsWith("System", StringComparison.OrdinalIgnoreCase) && n != "mscorlib.dll" && n != "netstandard.dll"; }));
        string late = files.FirstOrDefault(f => Path.GetFileName(f).Equals("PoVRespawn.dll", StringComparison.OrdinalIgnoreCase))
                      ?? files.LastOrDefault();
        int loaded = 0;
        foreach (string f in files)
        {
            if (f == late) continue;
            try { Assembly.LoadFrom(f); loaded++; } catch (Exception) { }
        }
        Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
        Console.WriteLine("Typtest: " + loaded + " Dateien geladen, " + all.Length + " Assemblies, zurueckgehalten: " + Path.GetFileName(late));

        // Namen sammeln (Reihenfolge wie das Original)
        List<Type> types = new List<Type>();
        foreach (Assembly a in HarmonyLib.AccessTools.AllAssemblies())
        {
            try { types.AddRange(HarmonyLib.AccessTools.GetTypesFromAssembly(a)); } catch (Exception) { }
        }
        Console.WriteLine("Typtest: " + types.Count + " Typen");
        Random rnd = new Random(1234);
        List<string> names = new List<string>();
        Dictionary<string, int> nameCount = new Dictionary<string, int>();
        Dictionary<string, int> fullCount = new Dictionary<string, int>();
        foreach (Type t in types)
        {
            int c;
            nameCount.TryGetValue(t.Name, out c); nameCount[t.Name] = c + 1;
            if (t.FullName != null) { fullCount.TryGetValue(t.FullName, out c); fullCount[t.FullName] = c + 1; }
        }
        for (int i = 0; i < 300; i++) { Type t = types[rnd.Next(types.Count)]; if (t.FullName != null) names.Add(t.FullName); }
        for (int i = 0; i < 300; i++) names.Add(types[rnd.Next(types.Count)].Name);
        names.AddRange(nameCount.Where(kv => kv.Value > 1).Select(kv => kv.Key).OrderBy(x => rnd.Next()).Take(150));
        names.AddRange(fullCount.Where(kv => kv.Value > 1).Select(kv => kv.Key).OrderBy(x => rnd.Next()).Take(60));
        // einzelne Unity-Typen lassen sich unter .NET Framework nicht vollstaendig laden (Schnittstellen mit Rumpf)
        names.AddRange(types.Where(t => Try(() => t.IsNested && t.FullName != null)).Select(t => t.FullName).OrderBy(x => rnd.Next()).Take(30));
        names.AddRange(types.Where(t => Try(() => t.IsGenericTypeDefinition && t.FullName != null)).Select(t => t.FullName).OrderBy(x => rnd.Next()).Take(20));
        names.AddRange(new[] { "System.String", "System.Collections.Generic.List`1", "HarmonyLib.AccessTools", "AccessTools", "ItemDrop", "Player",
                               "ZNet", "ObjectDB", "Jotunn.Main", "Gibt.Es.Nicht", "NichtVorhanden123", "string", "Int32", "List`1",
                               "System.Int32, mscorlib", "UnityEngine.GameObject", "GameObject", "Senfdeckel.StartupBoost.TypeIndex" });
        names = names.Distinct().ToList();
        Console.WriteLine("Typtest: " + names.Count + " Namen (davon " + nameCount.Count(kv => kv.Value > 1) + " mehrdeutige Kurznamen vorhanden)");

        // Erwartung: das echte, ungepatchte AccessTools.TypeByName
        Stopwatch sw = Stopwatch.StartNew();
        Dictionary<string, Type> expected = new Dictionary<string, Type>();
        foreach (string n in names) expected[n] = HarmonyLib.AccessTools.TypeByName(n);
        double origMs = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine("Original: " + names.Count + " Aufrufe in " + (long)origMs + " ms");

        // a) reines Verzeichnis
        Senfdeckel.StartupBoost.TypeIndex idx = new Senfdeckel.StartupBoost.TypeIndex();
        idx.AddNewAssemblies(AppDomain.CurrentDomain.GetAssemblies());
        int wrong = 0, deferred = 0, hit = 0;
        foreach (string n in names)
        {
            Type got = Type.GetType(n, false) ?? idx.Find(n);
            if (got == null) { deferred++; continue; }
            hit++;
            if (got != expected[n]) { wrong++; Console.WriteLine("   abweichend: " + n + " -> " + Show(got) + " statt " + Show(expected[n])); }
        }
        Program.Check(wrong == 0, "Verzeichnis = Original fuer " + hit + " Treffer (" + deferred + " ans Original, " + idx.TypeCount + " Typen, dynamisch " + idx.DynamicCount + ", ohne Typen " + idx.FailedCount + ")");

        // b) gepatchtes AccessTools.TypeByName
        HarmonyLib.Harmony h = new HarmonyLib.Harmony("test.startupboost.types");
        Senfdeckel.StartupBoost.TypeNameCache.Install(h, BepInEx.Logging.Logger.CreateLogSource("TypeTest"));
        Program.Check(Senfdeckel.StartupBoost.TypeNameCache.Active, "Type Name Cache aktiv nach Install");
        sw = Stopwatch.StartNew();
        wrong = 0;
        foreach (string n in names)
        {
            Type got = HarmonyLib.AccessTools.TypeByName(n);
            if (got != expected[n]) { wrong++; Console.WriteLine("   abweichend (Patch): " + n + " -> " + Show(got) + " statt " + Show(expected[n])); }
        }
        double cacheMs = sw.Elapsed.TotalMilliseconds;
        Program.Check(wrong == 0, "gepatchtes TypeByName = Original fuer alle " + names.Count + " Namen (" + (long)cacheMs + " ms statt " + (long)origMs +
                                  " ms; " + Senfdeckel.StartupBoost.TypeNameCache.Hits + " Verzeichnis, " + Senfdeckel.StartupBoost.TypeNameCache.Misses + " Original)");
        Program.Check(Senfdeckel.StartupBoost.TypeNameCache.Hits > names.Count / 2, "die meisten Aufrufe aus dem Verzeichnis");

        // c) nachgeladene Assembly
        if (late != null)
        {
            Assembly la = null;
            try { la = Assembly.LoadFrom(late); } catch (Exception ex) { Console.WriteLine("   nachladen: " + ex.Message); }
            if (la != null)
            {
                Type[] lt;
                try { lt = la.GetTypes(); } catch (ReflectionTypeLoadException ex) { lt = ex.Types.Where(x => x != null).ToArray(); }
                int lw = 0, ln = 0;
                foreach (Type t in lt.Take(40))
                {
                    if (t.FullName == null) continue;
                    ln++;
                    Type got = HarmonyLib.AccessTools.TypeByName(t.FullName);
                    if (got != OriginalLogic(t.FullName)) lw++;
                }
                Program.Check(ln > 0 && lw == 0, "nachgeladene Assembly " + la.GetName().Name + ": " + ln + " Typen gleich wie Original");
            }
        }

        // d) dynamische Assembly mit globalem Typ "AccessTools" (FullName-Treffer dort, Kurzname-Treffer bei HarmonyLib)
        AssemblyBuilder ab = AppDomain.CurrentDomain.DefineDynamicAssembly(new AssemblyName("SenfdeckelDynTest"), AssemblyBuilderAccess.Run);
        ModuleBuilder mb = ab.DefineDynamicModule("SenfdeckelDynTest");
        mb.DefineType("AccessTools", TypeAttributes.Public).CreateType();
        mb.DefineType("Senfdeckel.DynTest.Erst", TypeAttributes.Public).CreateType();
        foreach (string n in new[] { "AccessTools", "Senfdeckel.DynTest.Erst", "ItemDrop", "List`1", "Int32" })
        {
            Type exp = Safe(() => OriginalLogic(n)), got = Safe(() => HarmonyLib.AccessTools.TypeByName(n));
            Program.Check(got == exp, "mit dynamischer Assembly: " + n + " -> " + Show(got));
        }
        mb.DefineType("Senfdeckel.DynTest.Spaeter", TypeAttributes.Public).CreateType();
        {
            string n = "Senfdeckel.DynTest.Spaeter";
            Type exp = Safe(() => OriginalLogic(n)), got = Safe(() => HarmonyLib.AccessTools.TypeByName(n));
            Program.Check(got == exp, "spaeter erzeugter dynamischer Typ: " + n + " -> " + Show(got));
        }
    }

    static bool Try(Func<bool> f) { try { return f(); } catch (Exception) { return false; } }

    static Type Safe(Func<Type> f)
    {
        try { return f(); } catch (Exception e) { Console.WriteLine("   Ausnahme: " + e.GetType().Name + ": " + e.Message); return typeof(Exception); }
    }
}
