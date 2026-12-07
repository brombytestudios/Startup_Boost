// Buendel-Cache, Teil 1: Lesen des UnityFS-Kopfs und Schluessel. Ohne Unity und BepInEx, damit es offline pruefbar ist.
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Senfdeckel.StartupBoost
{
    // Lesender Zugriff auf die Daten eines Buendels: byte[] oder Stream. Ein Stream steht danach wieder am Anfang.
    public sealed class ByteSource
    {
        readonly byte[] data;
        readonly Stream stream;
        readonly long length;

        ByteSource(byte[] bytes) { data = bytes; length = bytes.LongLength; }
        ByteSource(Stream s) { stream = s; length = s.Length; }

        // null: Daten lassen sich nicht gefahrlos lesen (dann laedt das Original unveraendert).
        public static ByteSource From(byte[] bytes) { return bytes == null ? null : new ByteSource(bytes); }

        // Nur Streams, die am Anfang stehen und sich zuruecksetzen lassen (Ressourcen-Streams der Mods sind so).
        public static ByteSource From(Stream s)
        {
            if (s == null || !s.CanSeek || !s.CanRead) return null;
            if (s.Position != 0) return null;
            return new ByteSource(s);
        }

        public long Length { get { return length; } }

        public byte[] Read(long offset, int count)
        {
            if (offset < 0 || count < 0 || offset + count > length) throw new InvalidDataException("Lesen ausserhalb der Daten");
            byte[] b = new byte[count];
            if (data != null) { Array.Copy(data, offset, b, 0L, (long)count); return b; }
            stream.Position = offset;
            int got = 0;
            while (got < count)
            {
                int r = stream.Read(b, got, count - got);
                if (r <= 0) throw new EndOfStreamException("Stream kuerzer als seine Laenge");
                got += r;
            }
            return b;
        }

        public void CopyTo(Stream target)
        {
            if (data != null) { target.Write(data, 0, data.Length); return; }
            stream.Position = 0;
            byte[] buf = new byte[1 << 20];
            long left = length;
            while (left > 0)
            {
                int r = stream.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (r <= 0) throw new EndOfStreamException("Stream kuerzer als seine Laenge");
                target.Write(buf, 0, r);
                left -= r;
            }
        }

        public void Restore() { if (stream != null) stream.Position = 0; }
    }

    public sealed class BundleInfo
    {
        public bool IsUnityFs;      // Kopf "UnityFS"
        public bool HasLzma;        // mindestens ein Datenblock (oder die Blockliste) ist LZMA-gepackt
        public uint FormatVersion;
        public string UnityVersion = "";
        public long TotalSize;      // Dateigroesse laut Kopf
        public uint Flags;
        public int Blocks;
        public int LzmaBlocks;
        public string Problem;      // null = Kopf und Blockliste gelesen
    }

    public static class BundleFormat
    {
        const long MaxInfoBytes = 64L << 20;
        public const int HeadBytes = 64 * 1024;
        public const int TailBytes = 256 * 1024;
        public const int SampleBytes = 32 * 1024;
        public const int Samples = 8;
        // Geht in den Schluessel ein: aendert sich das Verfahren oder die Zielpackart, gelten alte Kopien nicht mehr.
        public const string KeyScheme = "sb1-lz4runtime";

        static uint BE32(byte[] b, int o) { return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3]; }

        static string CStr(byte[] b, ref int o)
        {
            int s = o;
            while (o < b.Length && b[o] != 0) o++;
            if (o >= b.Length) throw new InvalidDataException("Kopf ohne Ende der Zeichenkette");
            string r = Encoding.ASCII.GetString(b, s, o - s);
            o++;
            return r;
        }

        // Kopf und Blockliste lesen. Wirft nicht; bei allem Unerwarteten steht der Grund in Problem und HasLzma ist false.
        public static BundleInfo Inspect(ByteSource src)
        {
            BundleInfo r = new BundleInfo();
            try
            {
                long len = src.Length;
                if (len < 48) { r.Problem = "zu kurz"; return r; }
                byte[] h = src.Read(0, (int)Math.Min(len, 512));
                if (h[0] != 'U' || h[1] != 'n' || h[2] != 'i' || h[3] != 't' || h[4] != 'y' || h[5] != 'F' || h[6] != 'S' || h[7] != 0)
                {
                    r.Problem = "kein UnityFS";
                    return r;
                }
                r.IsUnityFs = true;
                int o = 8;
                r.FormatVersion = BE32(h, o); o += 4;
                CStr(h, ref o);
                r.UnityVersion = CStr(h, ref o);
                if (o + 20 > h.Length) { r.Problem = "Kopf unvollstaendig"; return r; }
                r.TotalSize = ((long)BE32(h, o) << 32) | BE32(h, o + 4); o += 8;
                long cbi = BE32(h, o); o += 4;
                long ubi = BE32(h, o); o += 4;
                r.Flags = BE32(h, o); o += 4;
                if (r.FormatVersion >= 7) o = (o + 15) / 16 * 16;
                if (cbi <= 0 || ubi < 20 || cbi > MaxInfoBytes || ubi > MaxInfoBytes || cbi > len) { r.Problem = "Blockliste unplausibel"; return r; }
                long at = (r.Flags & 0x80) != 0 ? len - cbi : o;
                if (at < 0 || at + cbi > len) { r.Problem = "Blockliste ausserhalb der Daten"; return r; }
                int packing = (int)(r.Flags & 0x3F);
                if (packing == 1) { r.HasLzma = true; r.LzmaBlocks = 1; return r; }   // Blockliste selbst LZMA
                if (packing != 0 && packing != 2 && packing != 3) { r.Problem = "Blockliste Packart " + packing; return r; }
                byte[] raw = src.Read(at, (int)cbi);
                byte[] bi = packing == 0 ? raw : Lz4Block(raw, (int)ubi);
                if (bi.Length < 20) { r.Problem = "Blockliste zu kurz"; return r; }
                long n = BE32(bi, 16);
                if (n > (bi.Length - 20) / 10) { r.Problem = "Blockzahl unplausibel"; return r; }
                int lzma = 0;
                for (int i = 0; i < (int)n; i++)
                {
                    int fl = (bi[20 + i * 10 + 8] << 8) | bi[20 + i * 10 + 9];
                    if ((fl & 0x3F) == 1) lzma++;
                }
                r.Blocks = (int)n;
                r.LzmaBlocks = lzma;
                r.HasLzma = lzma > 0;
            }
            catch (Exception e)
            {
                r.HasLzma = false;
                r.Problem = e.GetType().Name + ": " + e.Message;
            }
            finally
            {
                try { src.Restore(); } catch (Exception) { }
            }
            return r;
        }

        // LZ4-Block entpacken (nur fuer die kleine Blockliste). Prueft alle Grenzen und wirft bei kaputten Daten.
        public static byte[] Lz4Block(byte[] src, int outLen)
        {
            if (outLen < 0) throw new InvalidDataException("LZ4: Laenge");
            byte[] dst = new byte[outLen];
            int s = 0, e = src.Length, d = 0;
            while (s < e)
            {
                int tok = src[s++];
                int lit = tok >> 4;
                if (lit == 15)
                {
                    int b;
                    do { if (s >= e) throw new InvalidDataException("LZ4: Ende in der Laenge"); b = src[s++]; lit += b; } while (b == 255);
                }
                if (lit > e - s || lit > outLen - d) throw new InvalidDataException("LZ4: Literale ueber das Ende");
                Buffer.BlockCopy(src, s, dst, d, lit); s += lit; d += lit;
                if (s >= e) break;
                if (e - s < 2) throw new InvalidDataException("LZ4: Ende im Versatz");
                int ofs = src[s] | (src[s + 1] << 8); s += 2;
                int ml = tok & 15;
                if (ml == 15)
                {
                    int b;
                    do { if (s >= e) throw new InvalidDataException("LZ4: Ende in der Laenge"); b = src[s++]; ml += b; } while (b == 255);
                }
                ml += 4;
                if (ofs <= 0 || ofs > d || ml > outLen - d) throw new InvalidDataException("LZ4: Verweis ausserhalb");
                for (int i = 0; i < ml; i++) { dst[d] = dst[d - ofs]; d++; }
            }
            if (d != outLen) throw new InvalidDataException("LZ4: " + d + " statt " + outLen + " Byte");
            return dst;
        }

        static ulong Mix(ulong h, byte[] b)
        {
            for (int i = 0; i < b.Length; i++) { h ^= b[i]; h *= 1099511628211UL; }
            return h;
        }

        // Schluessel = Laenge + FNV-1a (64 Bit) ueber Verfahren, Unity-Version, Laenge, Anfang, acht Stichproben und Ende.
        // Ein LZMA-Buendel ist ein einziger gepackter Strom: aendert sich der Inhalt, aendern sich auch alle Bytes danach,
        // also auch das Ende. Ein Mod-Update ergibt damit einen neuen Schluessel und wird neu umgepackt.
        public static string Key(ByteSource src, string unityVersion)
        {
            long len = src.Length;
            ulong h = 14695981039346656037UL;
            h = Mix(h, Encoding.UTF8.GetBytes(KeyScheme + "|" + (unityVersion ?? "") + "|" + len.ToString(CultureInfo.InvariantCulture)));
            try
            {
                if (len <= (long)HeadBytes + TailBytes + (long)Samples * SampleBytes)
                {
                    h = Mix(h, src.Read(0, (int)len));
                }
                else
                {
                    h = Mix(h, src.Read(0, HeadBytes));
                    long midLen = len - HeadBytes - TailBytes;
                    for (int i = 0; i < Samples; i++)
                    {
                        long off = HeadBytes + (midLen - SampleBytes) * i / (Samples - 1);
                        h = Mix(h, src.Read(off, SampleBytes));
                    }
                    h = Mix(h, src.Read(len - TailBytes, TailBytes));
                }
            }
            finally
            {
                src.Restore();
            }
            return len.ToString("x", CultureInfo.InvariantCulture) + "-" + h.ToString("x16", CultureInfo.InvariantCulture);
        }
    }
}
