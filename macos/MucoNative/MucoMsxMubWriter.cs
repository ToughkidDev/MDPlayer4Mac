using System.Buffers.Binary;
using System.Text;
using mucomDotNET.Common;
using mucomDotNET.Driver;
using musicDriverInterface;

namespace MDPlayer.MucoNative;

// Writes MUB files in the exact layout of the MucoMSX toolchain (muc2mub), the
// reference for MUC output, from the upstream compiler's MUB8 or paged score.
//
//  * Classic score: MUB8 with jump line 0, the DATA block's final SSG-count byte
//    (00), and MucoMSX's tag block.
//  * A score without any t/T command gets MucoMSX's default Timer-B value, 225
//    (the header tempo of a MUB8, the FA 26 n at the head of part A of a muPb).
//  * Extended score: muPb0100 with five chip descriptors and 55 parts of which the
//    first OPNA's 11 parts carry data. Numbered FM3 pages select 20 pages,
//    other numbered parts or a DATA size over 60,000 bytes select 110.
//    The wide layout always supplies a Timer B prefix. Smaller layouts
//    reuse the identical first write if present. Voices are instrument 0
//    and the ADPCM data (possibly empty) is PCM 0.
//
// The tag block is the '#' rows of the source's whole header, each ending in CRLF
// (blank and ';' comment rows are not tags), for muPb followed by
// "#driver mucomDotNET", then a NUL and MucoMSX's fixed reproducibility block (no
// hash is computed).
public static class MucoMsxMubWriter
{
    private const int LegacyDataLimit = 60000;   // MucoMSX DATA_LIMIT
    public const byte DefaultTempo = 0xe1;       // Timer-B of a score without t/T
    private static readonly byte[] Trailer = Encoding.ASCII.GetBytes(
        "\0#mucver 1.7d\r\n#mmlhash 00000000000000000000000000000000\r\n" +
        "#uuid e494355c-68d1-40bb-b836-07b23ae0fb8f\r\n\0\0\0\0");
    private static readonly byte[] DriverTag = Encoding.ASCII.GetBytes("#driver mucomDotNET\r\n");

    // Chip descriptors: OPNA x2, OPNB x2, OPM; only the first refers to instrument 0
    // and PCM 0. Each: index16, identify32, clock32, option32, heartbeat32 x2,
    // part count8, instrument refs (count8 + 16-bit ids), PCM refs (count8 + ids).
    private static readonly byte[] Chips = BuildChips();

    private static byte[] BuildChips()
    {
        var chips = new List<byte>();
        (int identify, int clock)[] defs = { (72, 7_987_200), (72, 7_987_200), (76, 8_000_000), (76, 8_000_000), (48, 3_579_545) };
        Span<byte> head = stackalloc byte[22];
        for (int i = 0; i < defs.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(head, (ushort)i);
            BinaryPrimitives.WriteInt32LittleEndian(head[2..], defs[i].identify);
            BinaryPrimitives.WriteInt32LittleEndian(head[6..], defs[i].clock);
            BinaryPrimitives.WriteInt32LittleEndian(head[10..], 0);
            BinaryPrimitives.WriteInt32LittleEndian(head[14..], 1);
            BinaryPrimitives.WriteInt32LittleEndian(head[18..], 0);
            chips.AddRange(head.ToArray());
            chips.Add(11);
            if (i == 0) chips.AddRange(new byte[] { 1, 0, 0, 1, 0, 0 });
            else chips.AddRange(new byte[] { 0, 0 });
        }
        return chips.ToArray();
    }

    // MucoMSX tag text (TAG_WALK): the initial header is the leading rows that are
    // blank, ';' comments (after spaces/tabs) or start with '#' in column 1, read to
    // its end. Only its '#' rows are tags, each written as the row text and CRLF;
    // blank and comment rows are left out. Rows end at CR, LF or CRLF.
    public static byte[] HeaderText(byte[] source)
    {
        var text = new List<byte>();
        int position = 0;
        while (position < source.Length)
        {
            int end = position;
            while (end < source.Length && source[end] != '\n' && source[end] != '\r') end++;
            int first = position;
            while (first < end && (source[first] == ' ' || source[first] == '\t')) first++;
            if (first < end && source[first] != ';')
            {
                if (source[position] != '#') break;
                text.AddRange(source.AsSpan(position, end - position).ToArray());
                text.Add((byte)'\r');
                text.Add((byte)'\n');
            }
            position = end;
            if (position < source.Length && source[position] == '\r') position++;
            if (position < source.Length && source[position] == '\n') position++;
        }
        return text.ToArray();
    }

    // Tag block of an extended (muPb/msPb) MUB.
    public static byte[] ExtendedTags(byte[] source) => HeaderText(source).Concat(DriverTag).Concat(Trailer).ToArray();

    public static bool IsMub8(byte[] mub) => mub != null && mub.Length >= 0x50
        && mub[0] == 'M' && mub[1] == 'U' && mub[2] == 'B' && mub[3] == '8';

    private static (byte[] data, byte[] pcm, uint pcmOffset) Sections(byte[] mub)
    {
        uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(mub.AsSpan(4));
        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(mub.AsSpan(8));
        uint pcmOffset = BinaryPrimitives.ReadUInt32LittleEndian(mub.AsSpan(20));
        uint pcmSize = BinaryPrimitives.ReadUInt32LittleEndian(mub.AsSpan(24));
        byte[] data = mub.AsSpan((int)dataOffset, (int)dataSize).ToArray();
        byte[] pcm = pcmSize == 0 ? Array.Empty<byte>() : mub.AsSpan((int)pcmOffset, (int)pcmSize).ToArray();
        return (data, pcm, pcmOffset);
    }

    // True when MucoMSX would leave the classic layout (wide retry).
    public static bool ExceedsLegacyData(byte[] mub8) =>
        BinaryPrimitives.ReadUInt32LittleEndian(mub8.AsSpan(8)) + 1 > LegacyDataLimit;

    public static byte[] Classic(byte[] mub8, byte[] source, bool noTempo = false)
    {
        var (data, pcm, pcmOffset) = Sections(mub8);
        if (noTempo && data.Length > 5) data[5] = DefaultTempo;
        byte[] tags = HeaderText(source).Concat(Trailer).ToArray();
        int dataSize = data.Length + 1;                    // final SSG-count byte
        int tagOffset = 0x50 + dataSize;
        byte[] result = new byte[tagOffset + tags.Length + pcm.Length];
        mub8.AsSpan(0, 0x50).CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 0x50);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), (uint)dataSize);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)tagOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)tags.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(20), pcmOffset == 0 ? 0u : (uint)(tagOffset + tags.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(0x1e), 0);    // jump line
        data.CopyTo(result, 0x50);
        tags.CopyTo(result, tagOffset);
        pcm.CopyTo(result, tagOffset + tags.Length);
        return result;
    }

    public static byte[] Extended(byte[] mub8, byte[] source, bool noTempo = false)
    {
        var (data, pcm, _) = Sections(mub8);
        if (noTempo && data.Length > 5) data[5] = DefaultTempo;
        // DATA: tempo at +5, then 11 x (start16, loop16), addresses relative to -5.
        // Addresses are 16-bit; a song past 64 KiB wraps, so rebuild them in order.
        long[] start = new long[11];
        long high = 0, previous = -1;
        for (int p = 0; p < 11; p++)
        {
            long a = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6 + p * 4)) + high;
            if (a < previous) { high += 0x10000; a += 0x10000; }
            start[p] = a; previous = a;
        }
        long voices = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(1)) + (start[10] & ~0xffffL);
        if (voices < start[10]) voices += 0x10000;
        var pages = new List<(byte[] bytes, int loop)>();
        for (int p = 0; p < 11; p++)
        {
            long from = start[p] + 5, to = p < 10 ? start[p + 1] + 5 : voices;
            byte[] bytes = data.AsSpan((int)from, (int)(to - from)).ToArray();
            int loopRaw = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8 + p * 4));
            int loop = -1;
            if (loopRaw != 0)
            {
                long l = loopRaw + (start[p] & ~0xffffL);
                if (l < start[p]) l += 0x10000;
                loop = (int)(l + 5 - from);
            }
            pages.Add((bytes, loop));
        }
        byte[] instrument = data.AsSpan((int)voices).ToArray();

        int perPart = data.Length + 1 > LegacyDataLimit ? 10 : 1;
        var all = new List<(byte[] bytes, int loop)>();
        foreach (var page in pages)
        {
            all.Add(page);
            for (int i = 1; i < perPart; i++) all.Add((new byte[] { 0 }, -1));
        }
        byte[] counts = new byte[55];
        Array.Fill(counts, (byte)perPart, 0, 11);
        return WriteExtended(all, counts, data[5], instrument, pcm, source);
    }

    // AUX_IMPL_PREFIX in MUC2MUB counts an explicit page zero too. One
    // C-number requests the 20-page directory. Any other numbered primary
    // part requests 110 pages, even when the selected page is empty.
    private static byte[] PageCounts(byte[] source)
    {
        byte[] counts = new byte[55];
        Array.Fill(counts, (byte)1, 0, 11);
        for (int start = 0, end; start < source.Length; start = end + 1)
        {
            end = start;
            while (end < source.Length && source[end] != '\r' && source[end] != '\n') end++;
            bool fm3 = false, wide = false;
            int p = start;
            while (p < end && source[p] >= 'A' && source[p] <= 'K')
            {
                byte part = source[p++];
                if (p >= end || source[p] < '0' || source[p] > '9') continue;
                if (part == 'C') fm3 = true;
                else wide = true;
                while (p < end && source[p] >= '0' && source[p] <= '9') p++;
            }
            if (p == end || (source[p] != ' ' && source[p] != '\t')) continue;
            if (wide)
            {
                Array.Fill(counts, (byte)10, 0, 11);
                break;
            }
            if (fm3) counts[2] = 10;
        }
        return counts;
    }

    // Only compact the upstream five-group, 550-page layout when all
    // omitted pages really are empty. Never lose an extra chip, bank or loop.
    internal static byte[] Paged(MmlDatum[] output, byte[] source, int tempo)
    {
        var header = new MUBHeader(output, myEncoding.Default);
        var info = header.mupb;
        if (info == null || info.usePageCount != 550 || info.usePartCount != 55 ||
            info.useChipCount != 5 || info.parts.Any(part => part.pageCount != 10) ||
            info.instruments.Length > 1 || info.pcms.Length > 1 || header.jumpcount != 0 ||
            (info.pcms.Length == 1 && info.chips[0].pcmNumber.Length == 0)) return null;

        var counts = PageCounts(source);
        var pages = new List<(byte[] bytes, int loop)>();
        for (int i = 0; i < info.pages.Length; i++)
        {
            var page = info.pages[i];
            if (i % 10 < counts[i / 10])
                pages.Add((page.data.Select(d => (byte)d.dat).ToArray(), page.loopPoint));
            else if (page.length != 1 || page.data[0].dat != 0 || page.loopPoint != -1)
                return null;
        }
        byte[] voices = info.instruments.FirstOrDefault()?.data;
        if (voices == null || voices.Length == 0) voices = new byte[] { 0 };
        byte[] pcm = info.pcms.FirstOrDefault()?.data ?? Array.Empty<byte>();
        return WriteExtended(pages, counts, tempo < 0 ? DefaultTempo : (byte)tempo, voices, pcm, source);
    }

    private static byte[] WriteExtended(List<(byte[] bytes, int loop)> all, byte[] counts,
        byte tempo, byte[] instrument, byte[] pcm, byte[] source)
    {
        // MPB_SELECT_TEMPO keeps the independent prefix on a wide score.
        var a0 = all[0];
        byte[] prefix = { 0xfa, 0x26, tempo };
        if (counts[0] == 10 || !a0.bytes.AsSpan().StartsWith(prefix))
            all[0] = (prefix.Concat(a0.bytes).ToArray(), a0.loop >= 0 ? a0.loop + 3 : -1);
        byte[] tags = ExtendedTags(source);

        var header = new List<byte>();
        header.AddRange(Encoding.ASCII.GetBytes("muPb0100"));
        header.Add(5); header.Add(5);
        void U16(int v) { header.Add((byte)v); header.Add((byte)(v >> 8)); }
        void U32(long v) { for (int i = 0; i < 4; i++) header.Add((byte)(v >> (8 * i))); }
        U16(55); U16(all.Count); U16(1); U16(1);
        int tagFields = header.Count;
        U32(0); U32(0); U32(0); U32(0);                 // tag offset/size, jump count, jump line
        header.AddRange(Chips);
        header.AddRange(counts);
        foreach (var page in all) { U32(page.bytes.Length); U32(page.loop); }
        U32(instrument.Length); U32(pcm.Length);
        long tagOffset = header.Count + all.Sum(x => (long)x.bytes.Length) + instrument.Length + pcm.Length;
        byte[] head = header.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(tagFields), (uint)tagOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(tagFields + 4), (uint)tags.Length);

        using MemoryStream output = new();
        output.Write(head);
        foreach (var page in all) output.Write(page.bytes);
        output.Write(instrument);
        output.Write(pcm);
        output.Write(tags);
        return output.ToArray();
    }
}
