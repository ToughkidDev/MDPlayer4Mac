using System.Text;

namespace MDPlayer.MucoNative;

// Source checks of the MucoMSX toolchain (muc2mub, MUCPLAY, MUCEDIT). MucoMSX is the
// reference for MUC output, so a source it refuses is refused here too, with the same
// code and message.
//
//  * code 19: the PCM file of the header's #pcm tag does not exist. The compile does
//    not start. A name with ? or * counts as not found. A #pcm tag without a name
//    selects MUCOMPCM.BIN, which must exist like any named file.
//  * code 20: the K part has a note but the header has no #pcm tag. MucoMSX finds this
//    at the end of the compile, so the message has no line. Without a #pcm tag
//    MUCOMPCM.BIN is never looked for (PcmAsset).
//  * code 16: a macro call on a track row is nested more than eight macros deep
//    (MucoMSX has eight macro slots).
//  * code 9: a score in the MSX grammar (the packed path of NativeMucCompiler) does
//    not fit one input window of the MucoMSX compiler (SourceWindows).
//  * code 17: a physical row (prefix, spaces, comments and tags included; CR/LF not
//    counted) is longer than 1023 bytes. muc2mub checks this in the preflight of its
//    legacy grammar; a score its probe hands to the MSX grammar (PSGS/OPLS rows, MSX or
//    SCC rows with ?/@ commands) is not checked. Here that is the packed path of
//    NativeMucCompiler, so callers check rows only for the other paths.
//
// Header rows follow muc2mub's SCAN_MUC_TAGS: rows end at CR, LF or CRLF; a row that
// is empty, blank or a ';' comment (after spaces/tabs) is skipped; a column-1 '#' row
// is a tag; any other row ends the header. The tag name is matched case-insensitively
// as a whole word (#PCMInvert is not #pcm). The value starts after spaces/tabs and
// ends at a space, tab or the end of the row (at most 63 characters).
public static class MucoMsxSourceRules
{
    public const int MaxRowBytes = 1023;
    public const int MaxMacroDepth = 8;
    public const int ClassicMacroDepth = 4;
    public const string DefaultPcmName = "MUCOMPCM.BIN";

    /// <summary>
    /// Finds a companion file (#pcm, #voice, ...) the way MSX-DOS would when the exact
    /// name is not in the folder: the same name in any letter case, then the name cut
    /// to 8.3 (MucoMSX opens a long name that way when the folder has no such long
    /// name). Only plain file names are looked up. Returns the full path, or null.
    /// The driver's own bank names for the chips MucoMSX does not have
    /// (mucompcm_2nd.bin, mucompcm_3rd_B.bin ...) are found in any letter case only:
    /// cut to 8.3 they all read MUCOMPCM.BIN, the first OPNA's bank, which would then be
    /// loaded as theirs.
    /// </summary>
    public static string FindCompanion(string folder, string name)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(name)) return null;
        if (name.IndexOfAny(new[] { '/', '\\', ':', '?', '*' }) >= 0) return null;
        string[] files;
        try { files = Directory.GetFiles(folder); }
        catch { return null; }
        string shortName = IsDriverBankName(name) ? null : ShortName(name);
        foreach (string wanted in new[] { name, shortName })
        {
            if (wanted == null) continue;
            string found = files.Where(f => string.Equals(Path.GetFileName(f), wanted, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).FirstOrDefault();
            if (found != null) return found;
        }
        return null;
    }

    // mucomDotNET's default bank files of OPNA #2 and the YM2610s (driver.cs
    // defaultPCMFileName), which the driver asks for whatever the song names.
    private static readonly string[] DriverBankNames =
    {
        "mucompcm_2nd.bin", "mucompcm_3rd_B.bin", "mucompcm_4th_B.bin", "mucompcm_3rd_A.bin", "mucompcm_4th_A.bin",
    };
    private static bool IsDriverBankName(string name)
        => DriverBankNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    // The name as MSX-DOS reads it: eight characters, a dot and three; null when the
    // name already has that form.
    private static string ShortName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = dot < 0 ? name : name[..dot], ext = dot < 0 ? string.Empty : name[(dot + 1)..];
        int next = ext.IndexOf('.');
        if (next >= 0) ext = ext[..next];
        if (stem.Length <= 8 && ext.Length <= 3 && next < 0) return null;
        stem = stem.Length > 8 ? stem[..8] : stem;
        ext = ext.Length > 3 ? ext[..3] : ext;
        return ext.Length == 0 ? stem : stem + "." + ext;
    }

    /// <summary>True when the header has a #pcm tag (with or without a name).</summary>
    public static bool HasPcmTag(byte[] source)
    {
        bool found = false;
        if (source != null) ScanPcmTags(source, SplitRows(source), (_, _) => { found = true; return false; });
        return found;
    }

    /// <summary>
    /// The companion-file callback a compile gets: without a #pcm tag the compiler's
    /// default PCM name is never opened; a #pcm tag without a name opens MUCOMPCM.BIN.
    /// </summary>
    public static Func<string, Stream> PcmAsset(byte[] source, Func<string, Stream> asset)
    {
        if (asset == null || HasPcmTag(source)) return asset;
        return name => string.Equals(name, DefaultPcmName, StringComparison.OrdinalIgnoreCase) ? null : asset(name);
    }

    /// <summary>Code 20 text when the K part has a note and there is no #pcm tag, or null.</summary>
    public static string CheckKPart(byte[] source, bool kPartHasNote)
        => kPartHasNote && !HasPcmTag(source) ? "Error, line unknown (code 20): K part needs a #pcm tag" : null;

    /// <summary>
    /// Runs a compile under the #pcm rules: PcmAsset for its files, then the code 20
    /// check. Returns the output, or null with the MucoMSX error text.
    /// </summary>
    public static byte[] CompileWithPcmRules(byte[] source, Func<string, Stream> asset,
        Func<Func<string, Stream>, byte[]> compile, out string refused)
    {
        int[] kNote = { 0 };
        Func<string, Stream> files = PcmAsset(source, asset);
        byte[] output = mucomDotNET.Compiler.Muc88.CapturePcmNote(kNote, () => compile(files));
        refused = output == null ? null : CheckKPart(source, kNote[0] != 0);
        return refused == null ? output : null;
    }

    /// <summary>
    /// The input windows MucoMSX's loader (LOAD_MUC) makes of a source: it reads
    /// 128-byte records (the last one padded) and, once a window holds 15,000 bytes
    /// or more, ends it after the last CR/LF of the record just read.
    /// </summary>
    public static int SourceWindows(byte[] source)
    {
        if (source == null) return 0;
        int windows = 1, held = 0;
        for (int at = 0; at < source.Length; at += 128)
        {
            int length = Math.Min(128, source.Length - at);
            held += 128;
            if (held < 15000) continue;
            int last = -1;
            for (int i = 0; i < length; i++)
                if (source[at + i] == 13 || source[at + i] == 10) last = i;
            if (last < 0) continue;
            windows++;
            held = 128 - (last + 1);
        }
        return windows;
    }

    /// <summary>MucoMSX's message for any error of a score in the MSX grammar.</summary>
    public const string MsxGrammarError = "Error, line unknown (code 9): Command not valid for this channel";

    /// <summary>Code 9 check for a score in the MSX grammar. Returns the MucoMSX error text, or null.</summary>
    public static string CheckSourceWindow(byte[] source)
        => SourceWindows(source) > 1 ? MsxGrammarError : null;

    /// <summary>Code 16 check. Returns the MucoMSX error text, or null.</summary>
    public static string CheckMacroDepth(byte[] source)
    {
        if (source == null) return null;
        List<(int Start, int Length)> rows = SplitRows(source);
        int row = MacroCallDepth(source, rows, MaxMacroDepth, out _, out _);
        return row < 0 ? null : Diagnostic(source, rows[row], row + 1, 16, "Invalid macro definition");
    }

    /// <summary>
    /// Whether MucoMSX writes the score in its extended format for its macro calls: MUCOM88
    /// nests four deep, and has no **n (a number added to the calls after it) and no macro
    /// above 255. Only what the parts play counts: not a macro nothing calls, nor what
    /// follows a part's end (!).
    /// </summary>
    public static bool MacrosNeedExtended(byte[] source)
    {
        if (source == null) return false;
        MacroCallDepth(source, SplitRows(source), int.MaxValue, out int deepest, out bool extended);
        return extended || deepest > ClassicMacroDepth;
    }

    // What a macro (or a row) does: how deep its calls nest, the **n in force after it, and
    // whether the part ends in it (!) or it has a call only the extended format takes.
    private readonly record struct MacroRun(int Depth, int After, bool Ends, bool Extended);

    // Returns the first track row whose macro calls nest deeper than `limit` or never end (-1
    // when there is none); `deepest` and `extended` are those of the rows up to there.
    private static int MacroCallDepth(byte[] source, List<(int Start, int Length)> rows, int limit, out int deepest, out bool extended)
    {
        const int endless = 1000;                                // deeper than anything: no need to go on
        deepest = 0;
        extended = false;
        var bodies = new Dictionary<int, (int Start, int End)>();
        var tracks = new List<int>();
        for (int row = 0; row < rows.Count; row++)
        {
            (int start, int length) = rows[row];
            int end = start + length;
            if (length == 0) continue;
            if (source[start] == '#')
            {
                int p = SkipBlanks(source, start + 1, end);
                if (p >= end || source[p] != '*') continue;
                p++;
                if (!MacroNumber(source, ref p, end, out int id)) continue;
                p = SkipBlanks(source, p, end);
                if (id >= 0 && p < end && source[p] == '{') bodies[id] = (p + 1, end);
            }
            else if (source[start] >= 'A' && source[start] <= 'Z') tracks.Add(row);   // column-1 track label
        }

        var known = new Dictionary<(int Id, int Shift), MacroRun>();
        MacroRun Run(int id, int shift, int depth)
        {
            if (known.TryGetValue((id, shift), out MacroRun run)) return run;
            if (!bodies.TryGetValue(id, out var body)) return new(0, shift, false, false);
            if (depth >= 64) return new(endless, shift, true, false);
            run = Walk(body.Start, body.End, shift, depth, true);
            run = run with { Depth = run.Depth + 1 };
            if (run.Depth < endless) known[(id, shift)] = run;
            return run;
        }
        // The calls (*n) and shifts (**n) of source[p..end), up to a ';' comment, a ':' (the rest of
        // the row is not read) or, in a macro, its closing brace. Names in quotes and memos are skipped.
        MacroRun Walk(int p, int end, int shift, int depth, bool macro)
        {
            int nested = 0, braces = 1;
            bool above = false;
            for (; p < end; p++)
            {
                byte c = source[p];
                if (c == '"' || c == '\'')
                {
                    int close = Array.IndexOf(source, c, p + 1, end - p - 1);
                    if (close < 0 && c == '\'') break;
                    if (close >= 0) p = close;
                    continue;
                }
                if (c == ';' || c == ':') break;
                if (c == '!') return new(nested, shift, true, above);
                if (macro && c == '{') braces++;
                if (macro && c == '}' && --braces == 0) break;
                if (c != '*') continue;
                bool set = p + 1 < end && source[p + 1] == '*';
                int q = p + (set ? 2 : 1);
                if (!MacroNumber(source, ref q, end, out int number)) continue;
                p = q - 1;
                if (set) { shift = number; above = true; continue; }
                int id = number + shift;
                if (id is < 0 or > 255) above = true;
                MacroRun run = Run(id, shift, depth + 1);
                nested = Math.Max(nested, run.Depth);
                above |= run.Extended;
                if (run.Ends || run.Depth >= endless) return new(nested, run.After, true, above);
                shift = run.After;
            }
            return new(nested, shift, false, above);
        }

        var parts = new Dictionary<string, (int Shift, bool Ended)>();
        foreach (int row in tracks)
        {
            (int start, int length) = rows[row];
            int end = start + length, body = start;
            while (body < end && source[body] != ' ' && source[body] != '\t') body++;
            if (body >= end) continue;
            foreach (string part in PartsOf(Encoding.Latin1.GetString(source, start, body - start)))
            {
                (int shift, bool ended) = parts.GetValueOrDefault(part);
                if (ended) continue;
                MacroRun run = Walk(body, end, shift, 0, false);
                parts[part] = (run.After, run.Ends);
                deepest = Math.Max(deepest, run.Depth);
                extended |= run.Extended;
                if (deepest > limit || run.Depth >= endless) return row;
            }
        }
        return -1;
    }

    // The parts a row's label names, each with its own **n: A, D0 (the same as D), D1, AB; MSXD, SCCE …
    private static List<string> PartsOf(string label)
    {
        var parts = new List<string>();
        string kind = label.Length > 3 && label[..3] is "MSX" or "SCC" or "PSG" or "OPL" or "WAV" ? label[..3] : string.Empty;
        for (int i = kind.Length; i < label.Length;)
        {
            char part = label[i++];
            int digits = i;
            while (i < label.Length && label[i] is >= '0' and <= '9') i++;
            if (digits == i) parts.Add(kind + part + '0');
            for (; digits < i; digits++) parts.Add(kind + part + label[digits]);
        }
        return parts;
    }

    private static int SkipBlanks(byte[] source, int p, int end)
    {
        while (p < end && (source[p] == ' ' || source[p] == '\t')) p++;
        return p;
    }

    // A macro's number at p, after any blanks: decimal, or hexadecimal after a $. It may have a minus.
    private static bool MacroNumber(byte[] source, ref int p, int end, out int value)
    {
        value = 0;
        int q = SkipBlanks(source, p, end);
        bool minus = q < end && source[q] == '-';
        if (minus) q++;
        int radix = q < end && source[q] == '$' ? 16 : 10;
        if (radix == 16) q++;
        int first = q;
        for (; q < end; q++)
        {
            int digit = source[q] is >= (byte)'0' and <= (byte)'9' ? source[q] - '0'
                : (source[q] | 32) is >= 'a' and <= 'f' ? (source[q] | 32) - 'a' + 10 : 16;
            if (digit >= radix) break;
            value = Math.Min(value * radix + digit, 1 << 20);
        }
        if (q == first) return false;
        if (minus) value = -value;
        p = q;
        return true;
    }

    /// <summary>Code 19 check. Returns the MucoMSX error text, or null.</summary>
    public static string CheckPcm(byte[] source, Func<string, Stream> asset)
        => source == null ? null : CheckPcmTags(source, SplitRows(source), asset);

    /// <summary>Code 17 check. Returns the MucoMSX error text, or null.</summary>
    public static string CheckRows(byte[] source)
    {
        if (source == null) return null;
        List<(int Start, int Length)> rows = SplitRows(source);
        for (int row = 0; row < rows.Count; row++)
            if (rows[row].Length > MaxRowBytes)
                return Diagnostic(source, rows[row], row + 1, 17, "Line/macro exceeds 1023 bytes");
        return null;
    }

    private static string CheckPcmTags(byte[] source, List<(int Start, int Length)> rows, Func<string, Stream> asset)
    {
        string refused = null;
        ScanPcmTags(source, rows, (row, name) =>
        {
            if (name.Length == 0) name = DefaultPcmName;         // #pcm without a name
            if (name.IndexOf('?') < 0 && name.IndexOf('*') < 0 && Exists(asset, name)) return true;
            refused = Diagnostic(source, rows[row], row + 1, 19, "PCM file in #pcm tag not found");
            return false;
        });
        return refused;
    }

    // Calls visit(row, name) for each #pcm tag of the header until it returns false.
    private static void ScanPcmTags(byte[] source, List<(int Start, int Length)> rows, Func<int, string, bool> visit)
    {
        for (int row = 0; row < rows.Count; row++)
        {
            (int start, int length) = rows[row];
            int end = start + length;
            int p = start;
            while (p < end && (source[p] == ' ' || source[p] == '\t')) p++;
            if (p == end || source[p] == ';') continue;          // blank row or comment
            if (source[start] != '#') break;                     // first non-header row
            if (!IsTag(source, start + 1, end, "PCM", out int after)) continue;
            while (after < end && (source[after] == ' ' || source[after] == '\t')) after++;
            int nameEnd = after;
            while (nameEnd < end && nameEnd - after < 63 && source[nameEnd] != ' ' && source[nameEnd] != '\t') nameEnd++;
            if (!visit(row, Encoding.Latin1.GetString(source, after, nameEnd - after))) return;
        }
    }

    private static bool IsTag(byte[] source, int p, int end, string name, out int after)
    {
        after = p;
        for (int i = 0; i < name.Length; i++, p++)
            if (p >= end || char.ToUpperInvariant((char)source[p]) != name[i]) return false;
        if (p < end && source[p] != ' ' && source[p] != '\t') return false;
        after = p;
        return true;
    }

    private static bool Exists(Func<string, Stream> asset, string name)
    {
        if (asset == null) return false;
        try
        {
            using Stream stream = asset(name);
            return stream != null;
        }
        catch { return false; }
    }

    private static List<(int Start, int Length)> SplitRows(byte[] source)
    {
        var rows = new List<(int, int)>();
        int start = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] != 13 && source[i] != 10) continue;
            rows.Add((start, i - start));
            if (source[i] == 13 && i + 1 < source.Length && source[i + 1] == 10) i++;
            start = i + 1;
        }
        if (start < source.Length) rows.Add((start, source.Length - start));
        return rows;
    }

    private static string Diagnostic(byte[] source, (int Start, int Length) row, int line, int code, string reason)
    {
        Encoding sjis;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); sjis = Encoding.GetEncoding(932); }
        catch { sjis = Encoding.Latin1; }
        string text = sjis.GetString(source, row.Start, Math.Min(row.Length, 72));
        return $"Error line {line} (code {code}): {reason}\n> {text}";
    }
}
