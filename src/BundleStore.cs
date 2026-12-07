// Buendel-Cache, Teil 2: Ablage auf der Platte und die Entscheidung je Ladeaufruf. Ohne Unity und BepInEx (offline pruefbar).
// Dateien im Cache-Ordner je Schluessel:
//   <key>.lz4bundle  fertige LZ4-Kopie          <key>.used  Marke "zuletzt benutzt" (Aenderungszeit zaehlt)
//   <key>.src        LZMA-Quelle fuers Umpacken <key>.tmp   Ausgabe des Umpackens, wird nach Pruefung umbenannt
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Senfdeckel.StartupBoost
{
    public sealed class BundleStore
    {
        public const string CopyExt = ".lz4bundle";
        public const string SourceExt = ".src";
        public const string TempExt = ".tmp";
        public const string UsedExt = ".used";

        readonly string dir;

        public BundleStore(string directory) { dir = Path.GetFullPath(directory); }

        public string Dir { get { return dir; } }
        public string CopyPath(string key) { return Path.Combine(dir, key + CopyExt); }
        public string SourcePath(string key) { return Path.Combine(dir, key + SourceExt); }
        public string TempPath(string key) { return Path.Combine(dir, key + TempExt); }
        public string UsedPath(string key) { return Path.Combine(dir, key + UsedExt); }

        public void Prepare() { Directory.CreateDirectory(dir); }

        public sealed class Entry
        {
            public string Key;
            public long Bytes;
            public DateTime LastUsedUtc;
        }

        public sealed class CleanupResult
        {
            public int Leftovers, Expired, OverLimit, Kept, Failed;
            public long KeptBytes, FreedBytes;
        }

        // Welche Kopien gehen: erst alle, die laenger als maxAgeDays unbenutzt sind; reicht das nicht fuer die Obergrenze,
        // dann die am laengsten unbenutzten. 0 oder weniger schaltet die jeweilige Regel ab.
        public static List<Entry> PlanRemoval(List<Entry> entries, DateTime nowUtc, int maxAgeDays, long maxTotalBytes, out int expired)
        {
            List<Entry> remove = new List<Entry>();
            List<Entry> keep = new List<Entry>();
            foreach (Entry e in entries)
            {
                if (maxAgeDays > 0 && (nowUtc - e.LastUsedUtc).TotalDays > maxAgeDays) remove.Add(e);
                else keep.Add(e);
            }
            expired = remove.Count;
            if (maxTotalBytes > 0)
            {
                long total = 0;
                foreach (Entry e in keep) total += e.Bytes;
                keep.Sort(delegate(Entry a, Entry b)
                {
                    int c = a.LastUsedUtc.CompareTo(b.LastUsedUtc);
                    return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
                });
                int i = 0;
                while (total > maxTotalBytes && i < keep.Count)
                {
                    remove.Add(keep[i]);
                    total -= keep[i].Bytes;
                    i++;
                }
            }
            return remove;
        }

        public List<Entry> List()
        {
            List<Entry> list = new List<Entry>();
            if (!Directory.Exists(dir)) return list;
            foreach (string f in Directory.GetFiles(dir, "*" + CopyExt))
            {
                try
                {
                    FileInfo fi = new FileInfo(f);
                    Entry e = new Entry();
                    e.Key = Path.GetFileNameWithoutExtension(f);
                    e.Bytes = fi.Length;
                    e.LastUsedUtc = fi.LastWriteTimeUtc;
                    string used = UsedPath(e.Key);
                    if (File.Exists(used))
                    {
                        DateTime u = File.GetLastWriteTimeUtc(used);
                        if (u > e.LastUsedUtc) e.LastUsedUtc = u;
                    }
                    list.Add(e);
                }
                catch (Exception) { }
            }
            return list;
        }

        // Beim Spielstart: Reste eines abgebrochenen Umpackens weg, alte und ueberzaehlige Kopien weg. Wirft nicht.
        public CleanupResult CleanUp(DateTime nowUtc, int maxAgeDays, long maxTotalBytes)
        {
            CleanupResult r = new CleanupResult();
            if (!Directory.Exists(dir)) return r;
            foreach (string pattern in new string[] { "*" + SourceExt, "*" + TempExt })
            {
                foreach (string f in Directory.GetFiles(dir, pattern))
                {
                    try { long n = new FileInfo(f).Length; File.Delete(f); r.Leftovers++; r.FreedBytes += n; }
                    catch (Exception) { r.Failed++; }
                }
            }
            List<Entry> all = List();
            int expired;
            List<Entry> remove = PlanRemoval(all, nowUtc, maxAgeDays, maxTotalBytes, out expired);
            HashSet<string> gone = new HashSet<string>();
            for (int i = 0; i < remove.Count; i++)
            {
                Entry e = remove[i];
                try
                {
                    File.Delete(CopyPath(e.Key));
                    gone.Add(e.Key);
                    r.FreedBytes += e.Bytes;
                    if (i < expired) r.Expired++; else r.OverLimit++;
                }
                catch (Exception) { r.Failed++; }
            }
            foreach (Entry e in all)
            {
                if (gone.Contains(e.Key)) continue;
                r.Kept++;
                r.KeptBytes += e.Bytes;
            }
            // Marken ohne Kopie
            foreach (string f in Directory.GetFiles(dir, "*" + UsedExt))
            {
                try { if (!File.Exists(CopyPath(Path.GetFileNameWithoutExtension(f)))) File.Delete(f); }
                catch (Exception) { }
            }
            return r;
        }

        public bool HasCopy(string key)
        {
            try { return File.Exists(CopyPath(key)); } catch (Exception) { return false; }
        }

        // null = brauchbar: UnityFS, Groesse laut Kopf = Dateigroesse (also vollstaendig), kein LZMA-Block mehr.
        public static string CheckFile(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    BundleInfo info = BundleFormat.Inspect(ByteSource.From(fs));
                    if (!info.IsUnityFs) return "kein UnityFS";
                    if (info.Problem != null) return info.Problem;
                    if (info.HasLzma) return "enthaelt noch LZMA";
                    if (info.TotalSize != len) return "Groesse " + len + " statt " + info.TotalSize;
                    if (info.Blocks <= 0) return "keine Bloecke";
                    return null;
                }
            }
            catch (Exception e) { return e.GetType().Name + ": " + e.Message; }
        }

        public void MarkUsed(string key, DateTime nowUtc)
        {
            try { File.WriteAllText(UsedPath(key), nowUtc.ToString("o", CultureInfo.InvariantCulture)); }
            catch (Exception) { }
        }

        // Freier Platz auf dem Laufwerk des Cache-Ordners; -1 = unbekannt (z. B. Netzpfad).
        public long FreeBytes()
        {
            try
            {
                string root = Path.GetPathRoot(dir);
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return -1;
                return new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception) { return -1; }
        }

        // Bedarf beim Umpacken: die Quelle noch einmal und die LZ4-Kopie (gemessen etwa das 1,5-Fache), dazu die Reserve.
        public static bool EnoughSpace(long freeBytes, long sourceBytes, long reserveBytes)
        {
            if (freeBytes < 0) return true;
            return freeBytes >= sourceBytes * 3 + reserveBytes;
        }

        public void WriteSource(string key, ByteSource src)
        {
            string p = SourcePath(key);
            try
            {
                using (FileStream fs = new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    src.CopyTo(fs);
            }
            catch (Exception)
            {
                try { File.Delete(p); } catch (Exception) { }
                throw;
            }
            finally
            {
                try { src.Restore(); } catch (Exception) { }
            }
        }

        // Fertige Ausgabe pruefen und zur Kopie machen. null = gut, sonst der Grund (Ausgabe und Quelle sind dann weg).
        public string Promote(string key, DateTime nowUtc)
        {
            string tmp = TempPath(key), copy = CopyPath(key);
            string why = null;
            try
            {
                if (!File.Exists(tmp)) why = "Ausgabe fehlt";
                else why = CheckFile(tmp);
                if (why == null)
                {
                    if (File.Exists(copy)) File.Delete(copy);
                    File.Move(tmp, copy);
                    MarkUsed(key, nowUtc);
                }
            }
            catch (Exception e) { why = e.GetType().Name + ": " + e.Message; }
            Discard(key);
            return why;
        }

        public void Discard(string key)
        {
            try { File.Delete(SourcePath(key)); } catch (Exception) { }
            try { File.Delete(TempPath(key)); } catch (Exception) { }
        }

        public bool DropCopy(string key)
        {
            try { File.Delete(CopyPath(key)); File.Delete(UsedPath(key)); return !File.Exists(CopyPath(key)); }
            catch (Exception) { return false; }
        }
    }

    public enum BundleAction
    {
        PassSmall,      // unter der Mindestgroesse
        PassOther,      // kein UnityFS oder schon LZ4/ungepackt
        PassCrc,        // Aufrufer verlangt eine CRC-Pruefung: nichts ersetzen
        PassBusy,       // Umpacken laeuft schon, ist in dieser Sitzung gescheitert, oder die Kopie war unbrauchbar
        PassNoSpace,    // zu wenig Platz auf dem Laufwerk
        UseCopy,        // LZ4-Kopie laden
        Convert         // normal laden und im Hintergrund umpacken
    }

    public sealed class BundleDecision
    {
        public BundleAction Action;
        public string Key;
        public bool Lzma;
        public long Bytes;
        public string Note;
    }

    public sealed class BundleSettings
    {
        public long MinBytes = 1024L * 1024;
        public int MaxParallel = 2;
        public long ReserveBytes = 2048L * 1024 * 1024;
        public string UnityVersion = "";
    }

    // Zustand einer Spielsitzung: was schon gesehen, geladen oder verworfen wurde, und die Warteschlange zum Umpacken.
    public sealed class BundleSession
    {
        readonly BundleStore store;
        readonly BundleSettings set;
        readonly DateTime nowUtc;
        readonly HashSet<string> seen = new HashSet<string>();
        readonly HashSet<string> bad = new HashSet<string>();
        readonly HashSet<string> good = new HashSet<string>();
        readonly HashSet<string> loaded = new HashSet<string>();
        readonly Queue<string> waiting = new Queue<string>();
        int running;

        public BundleSession(BundleStore store, BundleSettings settings, DateTime nowUtc)
        {
            this.store = store;
            set = settings;
            this.nowUtc = nowUtc;
        }

        public int Running { get { return running; } }
        public int Waiting { get { return waiting.Count; } }

        // Wirft nicht. Der Stream in src steht danach wieder am Anfang.
        public BundleDecision Decide(ByteSource src, uint crc)
        {
            BundleDecision d = new BundleDecision();
            d.Action = BundleAction.PassOther;
            try
            {
                d.Bytes = src.Length;
                if (d.Bytes < set.MinBytes) { d.Action = BundleAction.PassSmall; return d; }
                BundleInfo info = BundleFormat.Inspect(src);
                if (!info.IsUnityFs || !info.HasLzma) return d;
                d.Lzma = true;
                if (crc != 0) { d.Action = BundleAction.PassCrc; d.Note = "CRC verlangt"; return d; }
                string key = BundleFormat.Key(src, set.UnityVersion);
                d.Key = key;
                if (bad.Contains(key)) { d.Action = BundleAction.PassBusy; d.Note = "Kopie in dieser Sitzung unbrauchbar"; return d; }
                if (store.HasCopy(key))
                {
                    if (good.Contains(key)) { d.Action = BundleAction.UseCopy; return d; }
                    string why = BundleStore.CheckFile(store.CopyPath(key));
                    if (why == null)
                    {
                        good.Add(key);
                        store.MarkUsed(key, nowUtc);
                        d.Action = BundleAction.UseCopy;
                        return d;
                    }
                    d.Note = "Kopie verworfen (" + why + ")";
                    if (!store.DropCopy(key)) { bad.Add(key); d.Action = BundleAction.PassBusy; return d; }
                }
                if (!seen.Add(key)) { d.Action = BundleAction.PassBusy; if (d.Note == null) d.Note = "Umpacken laeuft oder ist gescheitert"; return d; }
                if (!BundleStore.EnoughSpace(store.FreeBytes(), d.Bytes, set.ReserveBytes))
                {
                    d.Action = BundleAction.PassNoSpace;
                    d.Note = "zu wenig Platz auf dem Laufwerk";
                    return d;
                }
                d.Action = BundleAction.Convert;
                return d;
            }
            catch (Exception e)
            {
                d.Action = d.Lzma ? BundleAction.PassBusy : BundleAction.PassOther;
                d.Note = e.GetType().Name + ": " + e.Message;
                return d;
            }
            finally
            {
                try { src.Restore(); } catch (Exception) { }
            }
        }

        public void CopyLoaded(string key) { loaded.Add(key); }

        // Die Kopie liess sich nicht laden. Ist dasselbe Buendel in dieser Sitzung schon geladen (aus der Kopie oder, vor dem
        // Umpacken, durch das Original), liegt es nicht an der Kopie: Die Mod laedt es doppelt, das scheitert auch ohne
        // Cache. Sonst wird die Kopie verworfen. true = verworfen.
        public bool CopyFailed(string key)
        {
            if (loaded.Contains(key) || seen.Contains(key)) return false;
            good.Remove(key);
            bad.Add(key);
            store.DropCopy(key);
            return true;
        }

        public void Enqueue(string key) { waiting.Enqueue(key); }

        // Naechster Schluessel, der jetzt umgepackt werden darf, oder null.
        public string NextToStart()
        {
            if (running >= Math.Max(1, set.MaxParallel) || waiting.Count == 0) return null;
            running++;
            return waiting.Dequeue();
        }

        public void Finished() { if (running > 0) running--; }

        // Umpacken liess sich nicht einmal starten: Quelle weg, in dieser Sitzung kein neuer Versuch.
        public void Abandon(string key) { store.Discard(key); }
    }
}
