using System.Buffers.Binary;
using System.Text;

namespace MucPlayground;

// The samples of a stream MUB that MUCPlayground left in another file: msPs 0103 (waves of a .o4w
// package), 0104 and 0105 (an OPL4 song's #pcm bank) and 0201 (a #mucomsx song's #pcm bank). The
// file says which they are; here they are put back and the file is the 0101, 0102 or 0200 it was.
// The same as MUCPlayground's mub-outside.js (docs/OPL4_STREAM_MUB.TXT 8 and 9, docs/MUCOMSX_STREAM_MUB.TXT 4.2).
public static class OutsideSamples
{
    readonly record struct Sound(int At, int Bytes);
    sealed class Piece { public int At, Length, From, Source, Bits; public uint Crc; public bool Repeats; }
    sealed class Need
    {
        public string Name, Version; public int Block, Size, Rest; public bool Package, Made; public byte Silence;
        public List<Piece> Pieces = new();
    }

    static readonly int[] Blocks = { 0x18, 0x20, 0x28, 0x38 };     // where the header says a block is (its size follows)
    const string Damaged = "The .mub is damaged: its list of the samples outside the file.";

    static int Int(byte[] d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at));
    static int Word(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    static string Latin(byte[] d, int at, int n) => Encoding.Latin1.GetString(d, at, n);

    // Whether some of the file's samples are outside it.
    public static bool Has(byte[] mub) => Opl4Mub.IsStream(mub) && Latin(mub, 4, 4) is "0103" or "0104" or "0105" or "0201";

    // The file with its samples, out of the files `open` gives by the names the MUB has for them
    // (null: not there). notice: which file lacks how many samples (those are silent), or "".
    // Null and an error for a damaged one.
    public static byte[] PutIn(byte[] mub, Func<string, Stream> open, out string notice, out string error)
    {
        notice = ""; error = null;
        List<string> said = new();
        for (int guard = 0; guard < 4 && Has(mub); guard++)
        {
            Need need = Read(mub);
            if (need == null) { error = Damaged; return null; }
            byte[] file = null;
            try
            {
                using Stream s = open?.Invoke(need.Name);
                if (s != null) { using MemoryStream m = new(); s.CopyTo(m); file = m.ToArray(); }
            }
            catch (IOException) { }
            mub = Fill(mub, need, file, out int missing);
            if (missing == 0) continue;
            string samples = missing == 1 ? "1 sample is" : $"{missing} samples are";
            string text = file == null ? $"{need.Name} not found: {samples} silent"
                : $"{need.Name} does not have {(missing == 1 ? "a sample" : $"{missing} samples")} of this song (silent)";
            if (!said.Contains(text)) said.Add(text);
        }
        notice = string.Join("; ", said);
        return mub;
    }

    static Need Read(byte[] mub)
    {
        string version = Latin(mub, 4, 4);
        (string magic, int block, string[] of) = version switch
        {
            "0103" => ("O4WR", 0x20, new[] { "0101", "0102" }),
            "0104" => ("ADPW", 0x20, new[] { "0101", "0102" }),
            "0105" => ("ADPR", 0x38, new[] { "0102", "0104" }),
            _ => ("PCMR", 0x38, new[] { "0200" }),
        };
        int start = Int(mub, block), length = Int(mub, block + 4);
        if (start <= 0 || length < 32 || (long)start + length > mub.Length || Latin(mub, start, 4) != magic || !of.Contains(Latin(mub, start + 4, 4))) return null;
        int size = Int(mub, start + 8), count = Word(mub, start + 0x0C), chars = Word(mub, start + 0x0E), inside = Int(mub, start + 0x10);
        bool made = version == "0104";
        int record = made ? 24 : 16, table = start + 32 + ((chars + 3) & ~3), rest = table + record * count;
        if (inside < 0 || (long)rest + inside != start + length || size < 0 || size > 0x200000) return null;
        Need need = new() { Name = Encoding.UTF8.GetString(mub, start + 32, chars), Version = Latin(mub, start + 4, 4), Block = block, Size = size, Rest = rest,
            Package = version == "0103", Made = made, Silence = (byte)(version == "0201" ? 0x80 : 0) };
        long end = 0, taken = 0;
        for (int p = table; p < rest; p += record)
        {
            Piece x = new() { At = Int(mub, p), Length = Int(mub, p + 4), From = Int(mub, p + 8), Crc = (uint)Int(mub, p + 12) };
            if (made) { x.Source = Int(mub, p + 16); x.Bits = mub[p + 20]; x.Repeats = mub[p + 21] != 0; }
            if (x.At < end || x.Length < 0 || (long)x.At + x.Length > size || (made && (x.Bits is not (8 or 12) || x.Source < 0 || x.Source > 0x40000))) return null;
            end = x.At + x.Length; taken += x.Length;
            need.Pieces.Add(x);
        }
        return inside + taken == size ? need : null;
    }

    // A sample is found where it was, or by its bytes anywhere in the file: samples added,
    // renumbered or taken out since do not matter, a sample changed or gone does.
    static byte[] Fill(byte[] mub, Need need, byte[] file, out int missing)
    {
        byte[] image = new byte[need.Size];
        Array.Fill(image, need.Silence);
        int done = 0, from = need.Rest;
        foreach (Piece p in need.Pieces.Append(new Piece { At = need.Size }))
        {
            Array.Copy(mub, from, image, done, p.At - done);
            from += p.At - done; done = p.At + p.Length;
        }
        List<Piece> left = new(need.Pieces);
        List<Sound> sounds = file == null ? null : need.Package ? WavesOf(file) : SamplesOf(file);
        if (sounds != null && need.Made)
        {
            bool Make(Piece p, int at)
            {
                byte[] w = WaveOf(file, at, p);
                if (w.Length != p.Length || Opl4Album.Crc32(w) != p.Crc) return false;
                w.CopyTo(image, p.At); return true;
            }
            left.RemoveAll(p => (p.From >= 0 && p.From < file.Length && Make(p, p.From))
                || sounds.Any(s => s.Bytes + Over >= p.Source && s.At != p.From && Make(p, s.At)));
        }
        else if (sounds != null)
        {
            bool Take(Piece p, int at)
            {
                if (at < 0 || (long)at + p.Length > file.Length || Opl4Album.Crc32(file.AsSpan(at, p.Length).ToArray()) != p.Crc) return false;
                Array.Copy(file, at, image, p.At, p.Length); return true;
            }
            left.RemoveAll(p => Take(p, p.From) || sounds.Any(s => p.Length <= s.Bytes && Take(p, s.At)));
        }
        missing = left.Count;
        return WithBlock(mub, need.Block, image, need.Version);
    }

    // The sound data of a package (.o4w).
    static List<Sound> WavesOf(byte[] pack)
    {
        if (pack.Length < 64 || Latin(pack, 0, 4) != "O4WV" || pack[5] is < 1 or > 3) return null;
        // (From format 2.00 on, a package of more than 128 instruments or samples, their number has two bytes.)
        int count = pack[5] >= 2 ? Word(pack, 6) : pack[7];
        int table = Int(pack, 0x14); List<Sound> o = new();
        if (table < 0 || (long)table + count * 64 > pack.Length) return null;
        for (int k = 0; k < count; k++)
        {
            int p = table + k * 64, at = Int(pack, p + 0x14), bytes = Int(pack, p + 0x18);
            if (at >= 0 && bytes >= 0 && (long)at + bytes <= pack.Length) o.Add(new(at, bytes));
        }
        return o;
    }

    // The samples of a PCM bank: MUCOM88's (32 entries of 32 bytes, the data from 400h) or "mda ".
    static List<Sound> SamplesOf(byte[] b)
    {
        List<Sound> o = new();
        if (b.Length > 6 && Latin(b, 0, 4) == "mda ")
        {
            int count = Word(b, 4) + 1, p = 6; List<(int st, int ed)> raw = new();
            for (int i = 0; i < count; i++)
            {
                int name = p;
                while (p < b.Length && b[p] != 0) p++;
                if (p + 8 > b.Length) return null;
                bool named = p > name; p += 2;
                int st = Word(b, p + 2), ed = Word(b, p + 4); p += 6;
                if (named || ed != 0) raw.Add((st, ed));
            }
            foreach (var (st, ed) in raw)
            {
                int from = p + st * 4, to = Math.Min(b.Length, p + (ed + 1) * 4);
                if (to > from) o.Add(new(from, to - from));
            }
            return o;
        }
        if (b.Length < 0x400) return null;
        for (int e = 0; e < 0x400; e += 32)
        {
            if (b[e] == 0) continue;
            int at = 0x400 + Word(b, e + 28) * 4, bytes = Math.Min((Word(b, e + 30) & ~3) + 4, b.Length - at);
            if (bytes > 0) o.Add(new(at, bytes));
        }
        return o;
    }

    // The wave the converter makes of a sample's ADPCM. (The driver plays a unit past a sample's
    // length: the bytes after it in the bank, 0 past the bank's end.)
    const int Over = 32;
    static byte[] WaveOf(byte[] bank, int at, Piece p)
    {
        Opl4Converter.RamWave w = Opl4Converter.AdpcmWave(bank, at, at + p.Source, p.Repeats, int.MaxValue);
        w.Bits = p.Bits;
        return Opl4Mub.SampleBlock(new() { w }, p.Bits, out _)[(Opl4Converter.MaxRamWaves * 12)..];
    }

    // The file with a block of it replaced (the blocks after it move).
    static byte[] WithBlock(byte[] file, int field, byte[] block, string version)
    {
        int at = Int(file, field), size = Int(file, field + 4), more = block.Length - size;
        byte[] o = new byte[file.Length + more];
        Array.Copy(file, o, at);
        block.CopyTo(o, at);
        Array.Copy(file, at + size, o, at + block.Length, file.Length - at - size);
        Encoding.Latin1.GetBytes(version).CopyTo(o, 4);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(field + 4), block.Length);
        foreach (int p in Blocks)
            if (p != field && Int(file, p) >= at + size) BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(p), Int(file, p) + more);
        return o;
    }
}
