using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using musicDriverInterface;
using mucomDotNET.Common;
using mucomDotNET.Driver;

namespace MDPlayer.MucoNative;

internal static class PackedMubContainer
{
    internal sealed record Page(byte[] Bytes,int Loop=-1);

    // PTAG_BOTH emits the original PCM rows first (the player reads a bounded
    // tag prefix), then the descriptive rows in source order. Latin1 is a
    // one-to-one mapping here, so Shift-JIS names are never transcoded.
    private static byte[] AdditionalTags(byte[] source)
    {
        string header = Encoding.Latin1.GetString(MucoMsxMubWriter.HeaderText(source));
        var pcm = new StringBuilder();
        var info = new StringBuilder();
        foreach (string row in header.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            int end = row.AsSpan().IndexOfAny(' ', '\t');
            switch ((end < 0 ? row : row[..end]).ToUpperInvariant())
            {
                case "#PCM": pcm.Append(row).Append("\r\n"); break;
                case "#COMPOSER":
                case "#AUTHOR":
                case "#COMMENT": info.Append(row).Append("\r\n"); break;
            }
        }
        return Encoding.Latin1.GetBytes(pcm.Append(info).ToString());
    }

    private static void RestoreHeaderTempos(List<Page>[] parts, byte[] source, int timer)
    {
        // Only OPNA tracks participate in the legacy pass. Macro definitions
        // are global, but only calls on earlier tracks can force extended mode
        // before a leading t/T (e.g. nesting past four calls in D affects E/F).
        var preceding = new StringBuilder();
        var tracks = new StringBuilder[6];
        for (int i = 0; i < tracks.Length; i++) tracks[i] = new StringBuilder();
        // Read the original header here. The compiler input has a synthetic #driver.
        foreach (string raw in Encoding.Latin1.GetString(source).Replace('\r', '\n').Split('\n'))
        {
            int comment = raw.IndexOf(';');
            string row = (comment < 0 ? raw : raw[..comment]).TrimEnd(' ', '\t');
            if (row.Length == 0) continue;
            if (row[0] == '#')
            {
                if (row.StartsWith("#OPNA1RhythmMute", StringComparison.OrdinalIgnoreCase)) return;
                var macro = row.AsSpan(1).TrimStart();
                if (macro.StartsWith("*") && !BasicOpna(macro)) return;
                preceding.Append(row).Append('\n');
                continue;
            }
            if (row[0] < 'A' || row[0] > 'K') continue;
            int end = row.AsSpan().IndexOfAny(' ', '\t');
            if (end < 1) continue;
            if (end != 1) return; // leave page labels and combined parts alone
            if (row[0] <= 'F') tracks[row[0] - 'A'].Append(row).Append('\n');
        }
        // TSW_SPLIT: an SSG t/T reached before extended OPNA mode sets
        // only the shared timer. The packed pass forces the DotNet driver,
        // so undo only a redundant, source-confirmed initial t/T. Explicit
        // writes and later timed commands must survive unchanged.
        byte[] prefix = { 0xff, 0xf7, 0, 0, 0x26, (byte)timer };
        for (int part = 0; part <= 5; part++)
        {
            string rows = tracks[part].ToString();
            if (rows.Length == 0) continue;
            var body = rows.AsSpan(1).TrimStart();
            if (part >= 3 && parts[part].Count == 1 && !body.IsEmpty && body[0] is 't' or 'T')
            {
                if (!MucomCompileMode.PrefersClassic(Encoding.Latin1.GetBytes(preceding.ToString()))) break;
                var page = parts[part][0];
                if (page.Bytes.Length > prefix.Length && page.Bytes.AsSpan().StartsWith(prefix)
                    && (page.Loop == -1 || (page.Loop >= prefix.Length && page.Loop < page.Bytes.Length)))
                    parts[part][0] = new(page.Bytes[prefix.Length..],
                        page.Loop < 0 ? -1 : page.Loop - prefix.Length);
            }
            if (!BasicOpna(rows.AsSpan())) break;
            preceding.Append(rows);
        }
    }

    // PrefersClassic checks the tags and macro depth. Also require preceding
    // rows to be plain OPNA: commands such as x, l%, four-operand y, ** or
    // a wide macro ID already require extended timed writes. On ambiguous
    // syntax leave the original events in place.
    private static bool BasicOpna(ReadOnlySpan<char> body)
    {
        if (body.Contains("l%", StringComparison.Ordinal)) return false;
        foreach (char c in body)
            if (!" \t\r\n0123456789+-.,%[]<>@&^*{}abcdefglorqtvABCDEFPLT".Contains(c)) return false;
        int p;
        while ((p = body.IndexOf('*')) >= 0)
        {
            body = body[(p + 1)..].TrimStart();
            int end = 0;
            while (end < body.Length && char.IsAsciiDigit(body[end])) end++;
            if (!byte.TryParse(body[..end], out _)) return false;
            body = body[end..];
        }
        return true;
    }

    internal static byte[] Compile(MsxMusicalCompiler.Compilation score, Func<string, Stream> asset, byte[] source)
    {
        string legacy=score.LegacySource;
        // Resource declarations belong to MSX only. Ordinary OPNA text and FM
        // definitions are compiled by the existing managed MUCOM compiler.
        legacy=string.Join('\n',legacy.Split('\n').Where(line=>!Regex.IsMatch(line.TrimStart(),@"^[@?](?:WD|WS|IU|IT|KT|IM|[WwOT])(?=[^A-Za-z]|$)|^#(?:sccvoice|driver)\b",RegexOptions.IgnoreCase)));
        if(Regex.IsMatch(legacy,@"(?im)^#SSGExtend\s+On\b"))throw new FormatException("Dedicated packed SCC channels cannot be combined with #SSGExtend On.");
        bool mixed=Regex.IsMatch(legacy,@"(?m)^\s*[A-K][A-K0-9]*[ \t]+");
        byte[] sourceTags = AdditionalTags(source);
        if (!mixed) return Write(score.Object, score.Title, score.Timer, sourceTags: sourceTags);
        legacy=InlineFmDefinitions.NormalizeBraces(legacy);
        var compiler=new mucomDotNET.Compiler.Compiler();compiler.Init();
        // Tempo as MucoMSX writes it: a t/T on an FM-type OPNA track is FA 26 n, on an
        // SSG track FF F7 00 00 26 n. Nothing is added to part A. The FA 26 n in front
        // of the packed object (Write) is the last tempo of the OPNA rows, or 225 when
        // they have none.
        string text="#driver mucomDotNET\r\n"+legacy+"\r\nL ; preserve five-group directory\r\n";
        using var input=new MemoryStream(MucSourceNormalization.NormalizeTrackDeclarationIndentation(Encoding.Latin1.GetBytes(text)),false);
        int[] lastTempo={-1};
        MmlDatum[] output=mucomDotNET.Compiler.Muc88.CompileMucoMsxExtended(()=>compiler.Compile(input,name=>asset?.Invoke(name)),lastTempo);var info=compiler.GetCompilerInfo();
        int timer=lastTempo[0]<0?MucoMsxMubWriter.DefaultTempo:lastTempo[0];
        if(output==null||info?.errorList?.Count>0)throw new FormatException(info?.errorList?.Count>0?string.Join('\n',info.errorList.Select(x=>x.Item3)):"OPNA compilation failed.");
        var header=new MUBHeader(output,myEncoding.Default);header.GetTags();if(header.mupb==null)throw new FormatException("Mixed packed score requires an OPNA directory.");
        var parts=Enumerable.Range(0,55).Select(_=>new List<Page>()).ToArray();
        for(int chip=0;chip<header.mupb.chips.Length;chip++)for(int p=0;p<header.mupb.chips[chip].parts.Length;p++)
        {
            var pages=header.mupb.chips[chip].parts[p].pages;
            if(chip>0&&pages.Any(x=>x.length>1))throw new FormatException("Packed MSX mixing currently reserves the additional chip groups; use primary OPNA A..K.");
            if(chip==0)
            {
                foreach(var page in pages)parts[p].Add(new(page.data.Select(x=>(byte)x.dat).ToArray(),page.loopPoint));
                while(parts[p].Count>1&&parts[p][^1].Bytes.SequenceEqual(new byte[]{0})&&parts[p][^1].Loop==-1)parts[p].RemoveAt(parts[p].Count-1);
            }
        }
        var instruments=header.mupb.instruments.Select(x=>x.data).ToList();if(instruments.Count==0)instruments.Add(new byte[]{0});
        int inst=header.mupb.chips[0].instrumentNumber.Length>0?(int)header.mupb.chips[0].instrumentNumber[0]:0;
        byte[] pcm=header.mupb.chips[0].pcmNumber.Length>0?header.mupb.pcms[header.mupb.chips[0].pcmNumber[0]].data:Array.Empty<byte>();
        string tags="";if(header.CarrierCorrection)tags+="#CarrierCorrection Yes\r\n";
        if(header.RhythmMute[0]!=63)tags+="#OPNA1RhythmMute "+new string("BSCHTR".Where((_,i)=>(header.RhythmMute[0]&(1<<i))==0).ToArray())+"\r\n";
        RestoreHeaderTempos(parts, source, timer);
        return Write(score.Object, score.Title, timer, parts, instruments, pcm, inst, tags, sourceTags);
    }

    internal static byte[] Write(byte[] obj, string title, int timer, List<Page>[] parts = null,
        List<byte[]> instruments = null, byte[] pcm = null, int instrument = 0,
        string extraTags = "", byte[] sourceTags = null)
    {
        _=new PackedScoreData(obj);if(timer is <0 or >255)throw new FormatException("Invalid packed tempo.");
        int version=obj[2]-'0';bool mixed=parts!=null;
        parts=parts?.Select(x=>new List<Page>(x)).ToArray()??Enumerable.Range(0,55).Select(_=>new List<Page>()).ToArray();
        if(!mixed)for(int p=0;p<27;p++)parts[p].Add(new(new byte[]{0}));
        byte[] typed=new byte[obj.Length+3];typed[0]=0xfa;typed[1]=0x26;typed[2]=(byte)timer;obj.CopyTo(typed,3);
        if(!mixed)parts[0][0]=new(typed);else{for(int p=0;p<11;p++)if(parts[p].Count==0)parts[p].Add(new(new byte[]{0}));parts[0].Insert(0,new(typed));}
        instruments??=new(){new byte[]{0}};pcm??=Array.Empty<byte>();
        if(instruments.Count is <1 or >2||parts.Any(x=>x.Count>11))throw new FormatException("Invalid packed container layout.");
        uint caps=(uint)(version>=3?23:21)|(version>=4?128u:0)|(version>=5?256u:0)|(mixed?32u:0);
        string magic=version>=5?mixed?"msPb010A":"msPb0109":version>=4?mixed?"msPb0108":"msPb0107":version>=3?mixed?"msPb0106":"msPb0105":mixed?"msPb0104":"msPb0103";
        byte[] tags=Encoding.UTF8.GetBytes("#title "+title+"\r\n#driver MUCOMSX Packed Notes\r\n"+extraTags);
        if (sourceTags is { Length: > 0 }) tags = tags.Concat(sourceTags).ToArray();
        using var stream=new MemoryStream();using var writer=new BinaryWriter(stream,Encoding.ASCII,true);
        writer.Write(Encoding.ASCII.GetBytes(magic));writer.Write((byte)5);writer.Write((byte)5);writer.Write((ushort)55);writer.Write((ushort)parts.Sum(x=>x.Count));writer.Write((ushort)instruments.Count);writer.Write((ushort)1);writer.Write(0u);writer.Write((uint)tags.Length);writer.Write(caps);writer.Write(0u);
        for(int c=0;c<5;c++)
        {
            writer.Write((ushort)c);writer.Write(c<2?72u:c<4?76u:48u);writer.Write(c<2?7_987_200u:c<4?8_000_000u:3_579_545u);writer.Write(0u);writer.Write(1u);writer.Write(0u);writer.Write((byte)11);
            writer.Write((byte)(c==0?1:0));if(c==0)writer.Write((ushort)instrument);writer.Write((byte)(c==0?1:0));if(c==0)writer.Write((ushort)0);
        }
        foreach(var part in parts)writer.Write((byte)part.Count);
        foreach(var page in parts.SelectMany(x=>x)){writer.Write((uint)page.Bytes.Length);writer.Write(page.Loop);}
        foreach(byte[] inst in instruments)writer.Write((uint)inst.Length);writer.Write((uint)pcm.Length);
        foreach(var page in parts.SelectMany(x=>x))writer.Write(page.Bytes);foreach(byte[] inst in instruments)writer.Write(inst);writer.Write(pcm);
        int tag=(int)stream.Position;writer.Write(tags);writer.Flush();byte[] result=stream.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(18),(uint)tag);return result;
    }
}
