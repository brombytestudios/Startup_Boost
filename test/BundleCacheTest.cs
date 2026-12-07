// Offline-Test fuer den Buendel-Cache von Startup Boost (Teile ohne Unity: BundleFormat, BundleStore, BundleSession).
// Kuenstliche UnityFS-Dateien decken das Format ab; dazu, wenn vorhanden, die echten Buendel aus den Mod-DLLs des
// Spielordners (Umgebungsvariable STARTUPBOOST_TEST_PLUGINS, gelesen mit Mono.Cecil, nichts wird geladen) und echte, von
// Unity umgepackte LZ4-Kopien aus dem Prototyp-Lauf vom 05.12.2026 (STARTUPBOOST_TEST_COPIES).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Senfdeckel.StartupBoost;

static class BundleTests
{
    const string Unity = "6000.0.85f2";

    internal static void Run()
    {
        Console.WriteLine("--- Buendel-Cache");
        Lz4Tests();
        InspectTests();
        KeyTests();
        StoreTests();
        SessionTests();
        RealBundles();
        RealCopies();
        HarmonyTests();
    }

    // ---------------- Einhaengen mit dem echten Harmony ----------------
    // Stellvertreter mit denselben Argumentlisten wie AssetBundle.LoadFromStream/LoadFromMemory. Ausserhalb von Unity
    // lassen sich die echten Methoden zwar patchen, ihr Original scheitert aber am fehlenden Unity-Kern.
    public static int FakeCalls;
    const System.Runtime.CompilerServices.MethodImplOptions NoInline = System.Runtime.CompilerServices.MethodImplOptions.NoInlining;
    [System.Runtime.CompilerServices.MethodImpl(NoInline)] public static UnityEngine.AssetBundle FakeStream(Stream stream) { FakeCalls++; return null; }
    [System.Runtime.CompilerServices.MethodImpl(NoInline)] public static UnityEngine.AssetBundle FakeStreamCrc(Stream stream, uint crc) { FakeCalls++; return null; }
    [System.Runtime.CompilerServices.MethodImpl(NoInline)] public static UnityEngine.AssetBundle FakeStreamCrc3(Stream stream, uint crc, uint managedReadBufferSize) { FakeCalls++; return null; }
    [System.Runtime.CompilerServices.MethodImpl(NoInline)] public static UnityEngine.AssetBundle FakeMemory(byte[] binary) { FakeCalls++; return null; }
    [System.Runtime.CompilerServices.MethodImpl(NoInline)] public static UnityEngine.AssetBundle FakeMemoryCrc(byte[] binary, uint crc) { FakeCalls++; return null; }

    // Die echte Methode ueber Reflection rufen: so geht der Aufruf sicher durch den Einsprung, den Harmony umleitet.
    static bool CallReal(string name, Type arg, object value)
    {
        try { typeof(UnityEngine.AssetBundle).GetMethod(name, new Type[] { arg }).Invoke(null, new object[] { value }); return false; }
        catch (Exception) { return true; }
    }

    static void HarmonyTests()
    {
        List<string> lines = new List<string>();
        BepInEx.Logging.ManualLogSource log = new BepInEx.Logging.ManualLogSource("bundletest");
        log.LogEvent += delegate(object s, BepInEx.Logging.LogEventArgs e) { lines.Add(e.Level + " " + e.Data); };
        BundleCacheOptions o = new BundleCacheOptions();
        o.Dir = FreshDir("harmony");
        o.MinKilobytes = 256; o.ReserveMegabytes = 0;
        BundleCache.Install(log, o, Unity);
        Program.Check(BundleCache.Active, "Harmony: Install haengt die fuenf echten AssetBundle-Methoden ein" + (BundleCache.Active ? "" : " (" + string.Join(" | ", lines.ToArray()) + ")"));
        if (!BundleCache.Active) return;
        BundleStore st = BundleCache.Store;

        HarmonyLib.Harmony h = new HarmonyLib.Harmony("test.bundles");
        HarmonyLib.HarmonyMethod post = new HarmonyLib.HarmonyMethod(typeof(BundleCache), "Postfix");
        string[] fakes = { "FakeStream", "FakeStreamCrc", "FakeStreamCrc3", "FakeMemory", "FakeMemoryCrc" };
        string[] prefixes = { "StreamPrefix", "StreamCrcPrefix", "StreamCrcPrefix", "MemoryPrefix", "MemoryCrcPrefix" };
        bool patched = true;
        for (int i = 0; i < fakes.Length; i++)
        {
            try { h.Patch(typeof(BundleTests).GetMethod(fakes[i]), prefix: new HarmonyLib.HarmonyMethod(typeof(BundleCache), prefixes[i]), postfix: post); }
            catch (Exception e) { patched = false; Console.WriteLine("         " + fakes[i] + ": " + e.Message); }
        }
        Program.Check(patched, "Harmony: Prefixe und Postfix passen auf alle fuenf Argumentlisten");
        if (!patched) return;

        byte[] lzma = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 41);
        byte[] lzmaB = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 42);
        byte[] lz4 = Make(8, 3, false, new int[] { 0x03 }, 300 * 1024, 43);

        // Kein LZMA: Original laeuft, wird als "andere" gezaehlt
        int other0 = BundleCache.OtherLoads, calls0 = FakeCalls;
        FakeStream(new MemoryStream(lz4));
        FakeMemory(new byte[100]);
        Program.Check(FakeCalls == calls0 + 2 && BundleCache.OtherLoads == other0 + 2, "Harmony: LZ4 und Kleines laufen durchs Original (Postfix zaehlt 2 andere)");

        // LZMA zum ersten Mal: Quelle wird geschrieben, das Umpacken laesst sich hier nicht starten (kein Unity) ->
        // Warnung, Quelle wieder weg, Original laedt trotzdem, Stream am Anfang
        MemoryStream ms = new MemoryStream(lzma);
        int failed0 = BundleCache.Failed, lz0 = BundleCache.LzmaLoads, q0 = BundleCache.Queued;
        calls0 = FakeCalls;
        FakeStream(ms);
        Program.Check(FakeCalls == calls0 + 1 && ms.Position == 0, "Harmony: LZMA beim ersten Mal -> Original laedt, Stream am Anfang");
        Program.Check(BundleCache.Queued == q0 + 1 && BundleCache.Failed == failed0 + 1 && BundleCache.Pending == 0, "Harmony: Umpacken vorgemerkt; Start scheitert ohne Unity sauber (kein offener Auftrag)");
        Program.Check(Directory.GetFiles(st.Dir).Length == 0, "Harmony: nach dem gescheiterten Start liegen keine Reste im Cache");
        Program.Check(BundleCache.LzmaLoads == lz0 + 1 && lines.Exists(delegate(string l) { return l.Contains("LZMA normal geladen: StartupBoostTest"); }),
                      "Harmony: Postfix misst das LZMA-Laden und nennt die ladende Assembly");

        // Dasselbe ueber byte[] und mit CRC
        calls0 = FakeCalls; q0 = BundleCache.Queued;
        FakeMemoryCrc(lzmaB, 77);
        FakeStreamCrc3(new MemoryStream(lzmaB), 77, 0);
        Program.Check(FakeCalls == calls0 + 2 && BundleCache.Queued == q0 && lines.Exists(delegate(string l) { return l.Contains("CRC verlangt"); }),
                      "Harmony: Aufrufe mit CRC bleiben unberuehrt");
        FakeMemory(lzmaB);
        FakeStreamCrc(new MemoryStream(lzmaB), 0);
        Program.Check(BundleCache.Queued == q0 + 1, "Harmony: byte[] ohne CRC wird vorgemerkt, der zweite Aufruf (crc = 0) nicht noch einmal");

        // Kopie liegt bereit: LoadFromFile gibt es hier nicht -> abgefangen, Original laedt
        byte[] lzmaC = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 44);
        File.WriteAllBytes(st.CopyPath(BundleFormat.Key(ByteSource.From(lzmaC), Unity)), lz4);
        calls0 = FakeCalls;
        int hits0 = BundleCache.Hits;
        UnityEngine.AssetBundle got = FakeMemory(lzmaC);
        // (object): der Vergleichsoperator von UnityEngine.Object braucht den Unity-Kern
        Program.Check(FakeCalls == calls0 + 1 && (object)got == null && BundleCache.Hits == hits0, "Harmony: laesst sich die Kopie nicht laden, laedt das Original");

        // Die echte Methode: unser Prefix laeuft, danach scheitert das Original am fehlenden Unity-Kern
        q0 = BundleCache.Queued;
        byte[] lzmaD = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 45);
        bool threw = CallReal("LoadFromMemory", typeof(byte[]), lzmaD);
        Program.Check(BundleCache.Queued == q0 + 1, "Harmony: Prefix laeuft in der echten AssetBundle.LoadFromMemory(byte[])" + (threw ? " (Original scheitert ohne Unity wie erwartet)" : ""));
        q0 = BundleCache.Queued;
        byte[] lzmaE = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 46);
        CallReal("LoadFromStream", typeof(Stream), new MemoryStream(lzmaE));
        Program.Check(BundleCache.Queued == q0 + 1, "Harmony: Prefix laeuft in der echten AssetBundle.LoadFromStream(Stream)");

        BundleCache.LogStats("Test");
        Program.Check(lines.Exists(delegate(string l) { return l.Contains("Buendel-Cache (Test):"); }), "Harmony: Bilanzzeile wird geschrieben");
        Console.WriteLine("         " + lines[lines.Count - 1]);
        h.UnpatchSelf();
    }

    // ---------------- Hilfen ----------------
    static void BE32(Stream s, long v) { s.WriteByte((byte)(v >> 24)); s.WriteByte((byte)(v >> 16)); s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    static void BE16(Stream s, int v) { s.WriteByte((byte)(v >> 8)); s.WriteByte((byte)v); }
    static void Ascii(Stream s, string t) { byte[] b = Encoding.ASCII.GetBytes(t); s.Write(b, 0, b.Length); s.WriteByte(0); }

    // LZ4-Block nur aus Literalen (gueltig, aber ungepackt)
    static byte[] Lz4Literals(byte[] raw)
    {
        MemoryStream m = new MemoryStream();
        int n = raw.Length;
        if (n < 15) m.WriteByte((byte)(n << 4));
        else
        {
            m.WriteByte(0xF0);
            int rest = n - 15;
            while (rest >= 255) { m.WriteByte(255); rest -= 255; }
            m.WriteByte((byte)rest);
        }
        m.Write(raw, 0, n);
        return m.ToArray();
    }

    // Kuenstliches UnityFS: infoPacking 0 = Blockliste ungepackt, 2/3 = LZ4, 1 = "LZMA" (Inhalt dann beliebig).
    internal static byte[] Make(uint version, int infoPacking, bool infoAtEnd, int[] blockFlags, int payload, int seed)
    {
        MemoryStream bi = new MemoryStream();
        bi.Write(new byte[16], 0, 16);
        BE32(bi, blockFlags.Length);
        foreach (int f in blockFlags) { BE32(bi, payload); BE32(bi, payload / blockFlags.Length); BE16(bi, f); }
        BE32(bi, 0);
        byte[] raw = bi.ToArray();
        byte[] packed = infoPacking == 0 || infoPacking == 1 ? raw : Lz4Literals(raw);

        MemoryStream m = new MemoryStream();
        Ascii(m, "UnityFS");
        BE32(m, version);
        Ascii(m, "5.x.x");
        Ascii(m, Unity);
        long sizeAt = m.Position;
        BE32(m, 0); BE32(m, 0);
        BE32(m, packed.Length);
        BE32(m, raw.Length);
        BE32(m, (uint)infoPacking | 0x40u | (infoAtEnd ? 0x80u : 0u));
        if (version >= 7) while (m.Position % 16 != 0) m.WriteByte(0);
        if (!infoAtEnd) m.Write(packed, 0, packed.Length);
        byte[] body = new byte[payload];
        new Random(seed).NextBytes(body);
        m.Write(body, 0, body.Length);
        if (infoAtEnd) m.Write(packed, 0, packed.Length);
        long total = m.Length;
        m.Position = sizeAt;
        BE32(m, total >> 32); BE32(m, total & 0xFFFFFFFFL);
        return m.ToArray();
    }

    static bool Throws(Action a)
    {
        try { a(); return false; } catch (InvalidDataException) { return true; }
    }

    sealed class NoSeek : MemoryStream
    {
        public NoSeek(byte[] b) : base(b) { }
        public override bool CanSeek { get { return false; } }
    }

    // ---------------- LZ4 ----------------
    static void Lz4Tests()
    {
        byte[] lit = Encoding.ASCII.GetBytes("Hallo Welt");
        Program.Check(Encoding.ASCII.GetString(BundleFormat.Lz4Block(Lz4Literals(lit), lit.Length)) == "Hallo Welt", "LZ4: nur Literale");
        // 4 Literale "abcd", Verweis 4 zurueck mit Laenge 8, dann 2 Literale "xy"
        byte[] withMatch = { 0x44, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 0x04, 0x00, 0x20, (byte)'x', (byte)'y' };
        Program.Check(Encoding.ASCII.GetString(BundleFormat.Lz4Block(withMatch, 14)) == "abcdabcdabcdxy", "LZ4: Verweis mit Ueberlappung");
        byte[] big = new byte[700];
        new Random(1).NextBytes(big);
        byte[] back = BundleFormat.Lz4Block(Lz4Literals(big), big.Length);
        bool same = true;
        for (int i = 0; i < big.Length; i++) if (big[i] != back[i]) same = false;
        Program.Check(same, "LZ4: lange Literalfolge (Laengen-Erweiterung)");
        Program.Check(Throws(delegate { BundleFormat.Lz4Block(withMatch, 13); }), "LZ4: falsche Ziellaenge wirft");
        Program.Check(Throws(delegate { BundleFormat.Lz4Block(new byte[] { 0x14, (byte)'a', 0x09, 0x00 }, 9); }), "LZ4: Verweis vor den Anfang wirft");
        Program.Check(Throws(delegate { BundleFormat.Lz4Block(new byte[] { 0xF0, 255 }, 400); }), "LZ4: abgeschnittene Laenge wirft");
        Program.Check(Throws(delegate { BundleFormat.Lz4Block(new byte[] { 0x50, (byte)'a' }, 5); }), "LZ4: Literale ueber das Ende werfen");
    }

    // ---------------- Kopf und Blockliste ----------------
    static void InspectTests()
    {
        byte[] a = Make(6, 3, false, new int[] { 0x41 }, 5000, 1);
        BundleInfo i = BundleFormat.Inspect(ByteSource.From(a));
        Program.Check(i.IsUnityFs && i.HasLzma && i.Blocks == 1 && i.LzmaBlocks == 1 && i.Problem == null, "Kopf: ein LZMA-Block wird erkannt");
        Program.Check(i.TotalSize == a.Length && i.UnityVersion == Unity && i.FormatVersion == 6, "Kopf: Groesse, Unity-Version und Formatversion gelesen");

        i = BundleFormat.Inspect(ByteSource.From(Make(8, 2, false, new int[] { 0x03, 0x03, 0x03 }, 9000, 2)));
        Program.Check(i.IsUnityFs && !i.HasLzma && i.Blocks == 3 && i.Problem == null, "Kopf: LZ4HC-Bloecke, Format 8 (Kopf auf 16 ausgerichtet) -> kein LZMA");

        i = BundleFormat.Inspect(ByteSource.From(Make(7, 0, true, new int[] { 0x02, 0x41 }, 4000, 3)));
        Program.Check(i.IsUnityFs && i.HasLzma && i.Blocks == 2 && i.LzmaBlocks == 1 && i.Problem == null, "Kopf: Blockliste am Ende, ungepackt, gemischt -> LZMA");

        i = BundleFormat.Inspect(ByteSource.From(Make(6, 3, false, new int[] { 0x00 }, 3000, 4)));
        Program.Check(i.IsUnityFs && !i.HasLzma && i.Problem == null, "Kopf: ungepackter Block -> kein LZMA");

        i = BundleFormat.Inspect(ByteSource.From(Make(6, 1, false, new int[] { 0x41 }, 3000, 5)));
        Program.Check(i.IsUnityFs && i.HasLzma, "Kopf: Blockliste selbst LZMA -> LZMA");

        byte[] web = Make(6, 3, false, new int[] { 0x41 }, 3000, 6);
        web[5] = (byte)'W'; web[6] = (byte)'e';
        i = BundleFormat.Inspect(ByteSource.From(web));
        Program.Check(!i.IsUnityFs && !i.HasLzma, "Kopf: anderes Format (kein UnityFS) bleibt unberuehrt");
        byte[] rnd = new byte[4096];
        new Random(7).NextBytes(rnd);
        Program.Check(!BundleFormat.Inspect(ByteSource.From(rnd)).IsUnityFs, "Kopf: Zufallsdaten bleiben unberuehrt");
        Program.Check(!BundleFormat.Inspect(ByteSource.From(new byte[10])).IsUnityFs, "Kopf: zu kurze Daten bleiben unberuehrt");

        byte[] cut = new byte[60];
        Array.Copy(a, cut, 60);
        i = BundleFormat.Inspect(ByteSource.From(cut));
        Program.Check(!i.HasLzma && i.Problem != null, "Kopf: abgeschnittene Datei -> kein LZMA, Grund: " + i.Problem);

        byte[] junk = Make(6, 3, false, new int[] { 0x41 }, 3000, 8);
        int infoAt = Array.IndexOf(junk, (byte)0xF0, 40);
        for (int k = infoAt; k < infoAt + 12; k++) junk[k] = 0xFF;
        i = BundleFormat.Inspect(ByteSource.From(junk));
        Program.Check(!i.HasLzma && i.Problem != null, "Kopf: kaputte Blockliste -> kein LZMA, keine Ausnahme, Grund: " + i.Problem);

        byte[] huge = Make(6, 3, false, new int[] { 0x41 }, 3000, 9);
        int o = 8 + 4 + 6 + Unity.Length + 1 + 8;
        huge[o] = 0x7F;
        i = BundleFormat.Inspect(ByteSource.From(huge));
        Program.Check(!i.HasLzma && i.Problem != null, "Kopf: unplausible Groesse der Blockliste -> kein LZMA, Grund: " + i.Problem);

        MemoryStream ms = new MemoryStream(a);
        ByteSource src = ByteSource.From(ms);
        i = BundleFormat.Inspect(src);
        Program.Check(i.HasLzma && ms.Position == 0, "Stream: gelesen und wieder am Anfang");
        ms.Position = 5;
        Program.Check(ByteSource.From(ms) == null, "Stream, der nicht am Anfang steht: unberuehrt");
        Program.Check(ByteSource.From(new NoSeek(a)) == null, "Stream ohne Seek: unberuehrt");
        Program.Check(ByteSource.From((Stream)null) == null && ByteSource.From((byte[])null) == null, "null: unberuehrt");
    }

    // ---------------- Schluessel ----------------
    static void KeyTests()
    {
        byte[] big = Make(6, 3, false, new int[] { 0x41 }, 3 * 1024 * 1024, 11);
        string k = BundleFormat.Key(ByteSource.From(big), Unity);
        MemoryStream ms = new MemoryStream(big);
        Program.Check(BundleFormat.Key(ByteSource.From(ms), Unity) == k && ms.Position == 0, "Schluessel: byte[] und Stream gleich, Stream wieder am Anfang");
        Program.Check(k.StartsWith(big.Length.ToString("x") + "-") && k.Length == big.Length.ToString("x").Length + 17, "Schluessel: Laenge + 16 Hex-Stellen: " + k);
        Program.Check(BundleFormat.Key(ByteSource.From(big), "6000.0.86f1") != k, "Schluessel: andere Unity-Version -> anderer Schluessel");
        byte[] c = (byte[])big.Clone(); c[100] ^= 1;
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != k, "Schluessel: Aenderung am Anfang");
        c = (byte[])big.Clone(); c[c.Length - 10] ^= 1;
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != k, "Schluessel: Aenderung am Ende");
        c = (byte[])big.Clone(); c[c.Length - BundleFormat.TailBytes + 5] ^= 1;
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != k, "Schluessel: Aenderung am Anfang des Endstuecks");
        c = (byte[])big.Clone(); c[BundleFormat.HeadBytes + 7] ^= 1;
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != k, "Schluessel: Aenderung in der ersten Stichprobe");
        c = new byte[big.Length + 1]; Array.Copy(big, c, big.Length);
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != k, "Schluessel: andere Laenge");
        byte[] small = Make(6, 3, false, new int[] { 0x41 }, 20000, 12);
        string ks = BundleFormat.Key(ByteSource.From(small), Unity);
        c = (byte[])small.Clone(); c[small.Length / 2] ^= 1;
        Program.Check(BundleFormat.Key(ByteSource.From(c), Unity) != ks, "Schluessel: kleine Datei wird ganz gelesen");
        Program.Check(BundleFormat.Key(ByteSource.From(big), Unity) == k, "Schluessel: wiederholbar");
    }

    // ---------------- Ablage ----------------
    static BundleStore.Entry E(string key, long mb, DateTime used)
    {
        BundleStore.Entry e = new BundleStore.Entry();
        e.Key = key; e.Bytes = mb * 1048576L; e.LastUsedUtc = used;
        return e;
    }

    static string Keys(List<BundleStore.Entry> l)
    {
        List<string> k = new List<string>();
        foreach (BundleStore.Entry e in l) k.Add(e.Key);
        return string.Join(",", k.ToArray());
    }

    static string FreshDir(string name)
    {
        string d = Path.Combine(Program.Work, "bundles", name);
        if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(d);
        return d;
    }

    static void StoreTests()
    {
        DateTime now = new DateTime(2026, 12, 7, 5, 0, 0, DateTimeKind.Utc);
        List<BundleStore.Entry> all = new List<BundleStore.Entry>();
        all.Add(E("a", 100, now.AddDays(-1)));
        all.Add(E("b", 200, now.AddDays(-20)));
        all.Add(E("c", 300, now.AddDays(-5)));
        all.Add(E("d", 400, now.AddDays(-3)));
        int expired;
        Program.Check(Keys(BundleStore.PlanRemoval(all, now, 14, 0, out expired)) == "b" && expired == 1, "Aufraeumen: nur die 20 Tage unbenutzte Kopie geht");
        Program.Check(Keys(BundleStore.PlanRemoval(all, now, 14, 600L * 1048576, out expired)) == "b,c" && expired == 1, "Aufraeumen: ueber der Obergrenze geht danach die am laengsten unbenutzte");
        Program.Check(Keys(BundleStore.PlanRemoval(all, now, 0, 450L * 1048576, out expired)) == "b,c,d" && expired == 0, "Aufraeumen: ohne Altersregel nur nach Obergrenze, aelteste zuerst");
        Program.Check(BundleStore.PlanRemoval(all, now, 0, 0, out expired).Count == 0, "Aufraeumen: beide Regeln aus -> nichts geht");
        Program.Check(BundleStore.PlanRemoval(all, now, 30, 2000L * 1048576, out expired).Count == 0, "Aufraeumen: alles frisch und unter der Grenze -> nichts geht");

        Program.Check(BundleStore.EnoughSpace(-1, 100, 1000), "Platz: unbekannt gilt als genug");
        Program.Check(BundleStore.EnoughSpace(1300, 100, 1000) && !BundleStore.EnoughSpace(1299, 100, 1000), "Platz: dreifache Quelle plus Reserve");

        string dir = FreshDir("store");
        BundleStore st = new BundleStore(dir);
        st.Prepare();
        byte[] lz4 = Make(8, 3, false, new int[] { 0x02, 0x02 }, 20000, 21);
        byte[] lzma = Make(6, 3, false, new int[] { 0x41 }, 20000, 22);
        string good = Path.Combine(dir, "probe-gut.bin"), bad1 = Path.Combine(dir, "probe-lzma.bin"), bad2 = Path.Combine(dir, "probe-kurz.bin");
        File.WriteAllBytes(good, lz4);
        File.WriteAllBytes(bad1, lzma);
        byte[] shortened = new byte[lz4.Length - 100];
        Array.Copy(lz4, shortened, shortened.Length);
        File.WriteAllBytes(bad2, shortened);
        Program.Check(BundleStore.CheckFile(good) == null, "Kopie pruefen: vollstaendige LZ4-Datei ist brauchbar");
        Program.Check(BundleStore.CheckFile(bad1) != null, "Kopie pruefen: Datei mit LZMA-Block faellt durch (" + BundleStore.CheckFile(bad1) + ")");
        Program.Check(BundleStore.CheckFile(bad2) != null, "Kopie pruefen: abgeschnittene Datei faellt durch (" + BundleStore.CheckFile(bad2) + ")");
        Program.Check(BundleStore.CheckFile(Path.Combine(dir, "gibt-es-nicht")) != null, "Kopie pruefen: fehlende Datei faellt durch");
        File.Delete(good); File.Delete(bad1); File.Delete(bad2);

        // Quelle schreiben: aus byte[] und aus Stream bytegleich, Stream danach am Anfang
        st.WriteSource("k1", ByteSource.From(lzma));
        MemoryStream ms = new MemoryStream(lzma);
        st.WriteSource("k2", ByteSource.From(ms));
        Program.Check(Same(File.ReadAllBytes(st.SourcePath("k1")), lzma) && Same(File.ReadAllBytes(st.SourcePath("k2")), lzma) && ms.Position == 0,
                      "Quelle schreiben: bytegleich aus byte[] und Stream");

        // Abschluss: gute Ausgabe wird Kopie, Quelle und Ausgabe sind weg, Marke liegt da
        File.WriteAllBytes(st.TempPath("k1"), lz4);
        string why = st.Promote("k1", now);
        Program.Check(why == null && File.Exists(st.CopyPath("k1")) && !File.Exists(st.SourcePath("k1")) && !File.Exists(st.TempPath("k1")) && File.Exists(st.UsedPath("k1")),
                      "Abschluss: gepruefte Ausgabe wird zur Kopie, Reste weg");
        File.WriteAllBytes(st.TempPath("k2"), lzma);
        why = st.Promote("k2", now);
        Program.Check(why != null && !File.Exists(st.CopyPath("k2")) && !File.Exists(st.SourcePath("k2")) && !File.Exists(st.TempPath("k2")),
                      "Abschluss: Ausgabe mit LZMA wird verworfen (" + why + ")");
        Program.Check(st.Promote("k3", now) != null, "Abschluss: fehlende Ausgabe meldet einen Grund");

        // Aufraeumen auf der Platte
        File.WriteAllBytes(st.CopyPath("alt"), lz4);
        File.SetLastWriteTimeUtc(st.CopyPath("alt"), now.AddDays(-40));
        File.WriteAllBytes(st.CopyPath("altbenutzt"), lz4);
        File.SetLastWriteTimeUtc(st.CopyPath("altbenutzt"), now.AddDays(-40));
        st.MarkUsed("altbenutzt", now);
        File.SetLastWriteTimeUtc(st.UsedPath("altbenutzt"), now.AddDays(-2));
        File.SetLastWriteTimeUtc(st.CopyPath("k1"), now.AddDays(-1));
        File.SetLastWriteTimeUtc(st.UsedPath("k1"), now.AddDays(-1));
        File.WriteAllBytes(st.SourcePath("rest"), new byte[10]);
        File.WriteAllBytes(st.TempPath("rest"), new byte[10]);
        File.WriteAllText(st.UsedPath("verwaist"), "x");
        BundleStore.CleanupResult r = st.CleanUp(now, 14, 0);
        Program.Check(r.Leftovers == 2 && r.Expired == 1 && r.Kept == 2 && r.Failed == 0, "Aufraeumen: 2 Reste und 1 alte Kopie weg, 2 bleiben (" +
                      r.Leftovers + "/" + r.Expired + "/" + r.Kept + ")");
        Program.Check(!File.Exists(st.CopyPath("alt")) && File.Exists(st.CopyPath("altbenutzt")) && File.Exists(st.CopyPath("k1")),
                      "Aufraeumen: die vor 2 Tagen benutzte alte Kopie bleibt (Marke zaehlt)");
        Program.Check(!File.Exists(st.SourcePath("rest")) && !File.Exists(st.TempPath("rest")) && !File.Exists(st.UsedPath("verwaist")),
                      "Aufraeumen: Reste und verwaiste Marke weg");
        r = st.CleanUp(now, 14, lz4.Length + 10);
        Program.Check(r.OverLimit == 1 && !File.Exists(st.CopyPath("altbenutzt")) && File.Exists(st.CopyPath("k1")), "Aufraeumen: Obergrenze nimmt die laenger unbenutzte Kopie");
        Program.Check(st.FreeBytes() > 0, "Platz: freier Platz des Laufwerks lesbar (" + (st.FreeBytes() >> 30) + " GB)");
        Program.Check(new BundleStore(@"\\server\freigabe\x").FreeBytes() == -1, "Platz: Netzpfad = unbekannt");
    }

    static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ---------------- Entscheidung je Ladeaufruf ----------------
    static void SessionTests()
    {
        DateTime now = DateTime.UtcNow;
        BundleSettings set = new BundleSettings();
        set.MinBytes = 256 * 1024; set.MaxParallel = 2; set.ReserveBytes = 0; set.UnityVersion = Unity;
        BundleStore st = new BundleStore(FreshDir("session"));
        st.Prepare();
        byte[] lzma = Make(6, 3, false, new int[] { 0x41 }, 300 * 1024, 31);
        byte[] lz4 = Make(8, 3, false, new int[] { 0x03 }, 300 * 1024, 32);
        byte[] tiny = Make(6, 3, false, new int[] { 0x41 }, 50 * 1024, 33);
        byte[] other = new byte[300 * 1024];
        new Random(34).NextBytes(other);

        BundleSession s = new BundleSession(st, set, now);
        BundleDecision d = s.Decide(ByteSource.From(tiny), 0);
        Program.Check(d.Action == BundleAction.PassSmall, "Entscheidung: unter der Mindestgroesse -> Original");
        d = s.Decide(ByteSource.From(lz4), 0);
        Program.Check(d.Action == BundleAction.PassOther && !d.Lzma, "Entscheidung: LZ4-Buendel -> Original");
        d = s.Decide(ByteSource.From(other), 0);
        Program.Check(d.Action == BundleAction.PassOther && !d.Lzma, "Entscheidung: kein Buendel -> Original");
        d = s.Decide(ByteSource.From(lzma), 12345);
        Program.Check(d.Action == BundleAction.PassCrc && d.Lzma && d.Key == null, "Entscheidung: LZMA mit CRC -> Original, kein Umpacken");
        MemoryStream ms = new MemoryStream(lzma);
        d = s.Decide(ByteSource.From(ms), 0);
        string key = d.Key;
        Program.Check(d.Action == BundleAction.Convert && d.Lzma && key != null && ms.Position == 0, "Entscheidung: LZMA zum ersten Mal -> umpacken, Stream am Anfang");
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.PassBusy && d.Key == key, "Entscheidung: dasselbe Buendel noch einmal -> kein zweiter Auftrag");

        // Umpacken nachstellen: Quelle schreiben, "Unity" liefert eine LZ4-Datei, Abschluss
        st.WriteSource(key, ByteSource.From(lzma));
        File.WriteAllBytes(st.TempPath(key), lz4);
        Program.Check(st.Promote(key, now) == null, "Entscheidung: Abschluss der nachgestellten Ausgabe");
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.UseCopy, "Entscheidung: gleiche Sitzung, Kopie inzwischen fertig -> Kopie");
        Program.Check(!s.CopyFailed(key) && st.HasCopy(key), "Kopie laedt nicht, weil das Original dasselbe Buendel in dieser Sitzung schon geladen hat: Kopie bleibt");

        s = new BundleSession(st, set, now.AddDays(3));
        File.SetLastWriteTimeUtc(st.UsedPath(key), now.AddDays(-9));
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.UseCopy && d.Key == key, "Entscheidung: naechste Sitzung -> Kopie");
        Program.Check(File.GetLastWriteTimeUtc(st.UsedPath(key)) > now.AddDays(-1), "Entscheidung: Marke 'zuletzt benutzt' wird erneuert");
        s.CopyLoaded(key);
        Program.Check(!s.CopyFailed(key) && st.HasCopy(key), "Kopie laedt beim zweiten Mal nicht (Buendel schon offen): Kopie bleibt");
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.UseCopy, "Entscheidung: danach weiter aus der Kopie");

        s = new BundleSession(st, set, now);
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(s.CopyFailed(key) && !st.HasCopy(key), "Kopie laedt gar nicht: verworfen");
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.PassBusy, "Entscheidung: nach verworfener Kopie in dieser Sitzung -> Original");
        s = new BundleSession(st, set, now);
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.Convert, "Entscheidung: naechste Sitzung packt neu um");

        // Kaputte Kopie auf der Platte (abgeschnitten): wird ersetzt
        byte[] cut = new byte[lz4.Length - 1000];
        Array.Copy(lz4, cut, cut.Length);
        File.WriteAllBytes(st.CopyPath(key), cut);
        s = new BundleSession(st, set, now);
        d = s.Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.Convert && !st.HasCopy(key) && d.Note != null, "Entscheidung: abgeschnittene Kopie -> weg und neu umpacken (" + d.Note + ")");

        // Anderer Inhalt, andere Unity-Version: eigener Schluessel
        byte[] lzma2 = (byte[])lzma.Clone(); lzma2[lzma2.Length - 3] ^= 0x55;
        Program.Check(s.Decide(ByteSource.From(lzma2), 0).Key != key, "Entscheidung: geaenderte Mod-Datei -> neuer Schluessel");
        BundleSettings set2 = new BundleSettings();
        set2.MinBytes = set.MinBytes; set2.ReserveBytes = 0; set2.UnityVersion = "2022.3.50f1";
        Program.Check(new BundleSession(st, set2, now).Decide(ByteSource.From(lzma), 0).Key != key, "Entscheidung: andere Unity-Version -> neuer Schluessel");

        // Zu wenig Platz
        BundleSettings set3 = new BundleSettings();
        set3.MinBytes = set.MinBytes; set3.ReserveBytes = long.MaxValue / 4; set3.UnityVersion = Unity;
        d = new BundleSession(new BundleStore(FreshDir("session-voll")), set3, now).Decide(ByteSource.From(lzma), 0);
        Program.Check(d.Action == BundleAction.PassNoSpace, "Entscheidung: zu wenig Platz -> Original, kein Umpacken");

        // Warteschlange: hoechstens zwei gleichzeitig
        s = new BundleSession(st, set, now);
        s.Enqueue("a"); s.Enqueue("b"); s.Enqueue("c");
        string n1 = s.NextToStart(), n2 = s.NextToStart(), n3 = s.NextToStart();
        Program.Check(n1 == "a" && n2 == "b" && n3 == null && s.Running == 2 && s.Waiting == 1, "Warteschlange: zwei laufen, der dritte wartet");
        s.Finished();
        Program.Check(s.NextToStart() == "c" && s.NextToStart() == null && s.Running == 2, "Warteschlange: nach einem fertigen startet der dritte");
        s.Finished(); s.Finished(); s.Finished();
        Program.Check(s.Running == 0 && s.NextToStart() == null, "Warteschlange: leer und nie unter null");
    }

    // ---------------- Echte Buendel aus den Mod-DLLs ----------------
    static void RealBundles()
    {
        string plugins = Environment.GetEnvironmentVariable("STARTUPBOOST_TEST_PLUGINS");
        if (string.IsNullOrEmpty(plugins) || !Directory.Exists(plugins)) { Console.WriteLine("hinweis  echte Buendel: kein Plugin-Ordner angegeben, Teil ausgelassen"); return; }
        BundleSettings set = new BundleSettings();
        set.UnityVersion = Unity; set.ReserveBytes = 0;
        BundleSession session = new BundleSession(new BundleStore(FreshDir("echt")), set, DateTime.UtcNow);
        int total = 0, lzma = 0, problems = 0, sizeWrong = 0, convert = 0, keyDiff = 0, notRestored = 0;
        long totalBytes = 0, lzmaBytes = 0, convertBytes = 0;
        Dictionary<string, string> keys = new Dictionary<string, string>();
        int dupKeys = 0;
        bool warfareLzma = false, warfareSeen = false;
        Stopwatch own = new Stopwatch();
        Mono.Cecil.ReaderParameters rp = new Mono.Cecil.ReaderParameters();
        foreach (string f in Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories))
        {
            Mono.Cecil.AssemblyDefinition asm;
            try { asm = Mono.Cecil.AssemblyDefinition.ReadAssembly(f, rp); } catch (Exception) { continue; }
            using (asm)
            {
                foreach (Mono.Cecil.Resource res in asm.MainModule.Resources)
                {
                    Mono.Cecil.EmbeddedResource er = res as Mono.Cecil.EmbeddedResource;
                    if (er == null) continue;
                    using (Stream s = er.GetResourceStream())
                    {
                        if (s.Length < 64) continue;
                        byte[] head = new byte[8];
                        s.Read(head, 0, 8);
                        s.Position = 0;
                        if (Encoding.ASCII.GetString(head, 0, 7) != "UnityFS") continue;
                        string name = Path.GetFileName(f) + " :: " + er.Name;
                        total++; totalBytes += s.Length;
                        own.Start();
                        BundleInfo info = BundleFormat.Inspect(ByteSource.From(s));
                        own.Stop();
                        if (info.Problem != null) { problems++; Console.WriteLine("         Problem " + name + ": " + info.Problem); }
                        if (info.TotalSize != s.Length) { sizeWrong++; Console.WriteLine("         Groesse " + name + ": Kopf " + info.TotalSize + ", Daten " + s.Length); }
                        if (s.Position != 0) notRestored++;
                        if (Path.GetFileName(f) == "Warfare.dll" && s.Length > 100L * 1048576) { warfareSeen = true; warfareLzma = info.HasLzma; }
                        if (!info.HasLzma) continue;
                        lzma++; lzmaBytes += s.Length;
                        own.Start();
                        BundleDecision d = session.Decide(ByteSource.From(s), 0);
                        own.Stop();
                        if (s.Position != 0) notRestored++;
                        if (d.Action == BundleAction.Convert) { convert++; convertBytes += s.Length; }
                        if (d.Key != null)
                        {
                            // Gleicher Schluessel bei einem zweiten Buendel ist nur richtig, wenn es bytegleich eingebettet ist.
                            if (keys.ContainsKey(d.Key)) { dupKeys++; Console.WriteLine("         gleicher Schluessel: " + name + " und " + keys[d.Key]); }
                            else keys[d.Key] = name;
                            if (s.Length <= 48L * 1048576)
                            {
                                byte[] all = new byte[s.Length];
                                int got = 0;
                                while (got < all.Length) { int r = s.Read(all, got, all.Length - got); if (r <= 0) break; got += r; }
                                s.Position = 0;
                                if (BundleFormat.Key(ByteSource.From(all), Unity) != d.Key) keyDiff++;
                            }
                        }
                    }
                }
            }
        }
        Console.WriteLine("         echte Buendel in " + plugins + ": " + total + " (" + (totalBytes >> 20) + " MB), davon LZMA " + lzma + " (" + (lzmaBytes >> 20) +
                          " MB); ab 1 MB zum Umpacken: " + convert + " (" + (convertBytes >> 20) + " MB); Lesen von Kopf und Schluessel: " + own.ElapsedMilliseconds + " ms");
        Program.Check(total > 0 && lzma > 0, "echte Buendel: " + total + " gefunden, " + lzma + " LZMA");
        Program.Check(problems == 0, "echte Buendel: Kopf und Blockliste bei allen lesbar");
        Program.Check(sizeWrong == 0, "echte Buendel: Groesse laut Kopf = Datenlaenge bei allen");
        Program.Check(notRestored == 0, "echte Buendel: Stream nach jedem Lesen wieder am Anfang");
        Program.Check(dupKeys == 0 && keys.Count == convert, "echte Buendel: " + keys.Count + " verschiedene Schluessel fuer " + convert + " Buendel ab 1 MB");
        Program.Check(keyDiff == 0, "echte Buendel: Schluessel aus Stream = Schluessel aus byte[] (bis 48 MB geprueft)");
        if (warfareSeen) Program.Check(warfareLzma, "echte Buendel: das grosse Warfare-Buendel ist LZMA");
    }

    // ---------------- Echte, von Unity umgepackte LZ4-Kopien (Prototyp-Lauf 05.12.2026) ----------------
    static void RealCopies()
    {
        string dir = Environment.GetEnvironmentVariable("STARTUPBOOST_TEST_COPIES");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { Console.WriteLine("hinweis  echte LZ4-Kopien: kein Ordner angegeben, Teil ausgelassen"); return; }
        int n = 0, ok = 0;
        long bytes = 0;
        foreach (string f in Directory.GetFiles(dir, "*.bundle"))
        {
            n++; bytes += new FileInfo(f).Length;
            string why = BundleStore.CheckFile(f);
            if (why == null) ok++; else Console.WriteLine("         " + Path.GetFileName(f) + ": " + why);
        }
        Program.Check(n > 0 && ok == n, "echte LZ4-Kopien aus Unitys Umpacken: " + ok + " von " + n + " gelten als brauchbar (" + (bytes >> 20) + " MB)");
    }
}
