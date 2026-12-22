using System.Text;
using MDPlayer.Driver.MUCOM;
using MDPlayer.MucoNative;

internal static class PackedV16Tests
{
    internal static void Run(Action<bool,string> check)
    {
        const string msx = "MSXD ?XU7 ?XT1 v12 o4 c%8 !\n";
        const string fm = "A t198 c4\n";
        byte[] Compile(string source) => NativeMucCompiler.Compile(Encoding.Latin1.GetBytes(source + msx),
            file => file.Equals("M.BIN", StringComparison.OrdinalIgnoreCase) ? new MemoryStream(new byte[0x440]) : null);

        // TAG_WALK preserves raw Shift-JIS bytes (82 A0), empty fields and original spelling.
        // The packed driver needs the PCM row before the descriptive fields.
        const string header = "#title T\n#AuThor\t\x82\xa0\n#PCMInvert Yes\n#pCm\tM.BIN\n#composer\n#comment  ;hello\n";
        const string tags = "#title T\r\n#driver MUCOMSX Packed Notes\r\n#pCm\tM.BIN\r\n"
            + "#AuThor\t\x82\xa0\r\n#composer\r\n#comment  ;hello\r\n";
        foreach (string opna in new[] { "", fm })
        {
            byte[] file = Compile(header + opna);
            int offset = BitConverter.ToInt32(file, 18), size = BitConverter.ToInt32(file, 22);
            check(offset + size == file.Length && file.AsSpan(offset).SequenceEqual(Encoding.Latin1.GetBytes(tags)),
                "Packed header fields changed order, spelling or encoding.");
        }

        // The leading SSG tempo sets the shared timer. Removing it moves L by six bytes.
        byte[] plain = Compile(fm + "D o4 c4 L d4\n");
        check(Compile(fm + "D t198 o4 c4 L d4\n").SequenceEqual(plain),
            "A redundant SSG tempo changed the music or its loop offset.");
        check(MsxMubProfile.Parse(Compile("D t198 o4 c4\n")).PackedTimer == 198,
            "The SSG header tempo did not reach the packed timer.");

        // The same bytes can be an explicit register command or a timed write.
        byte[] write = Compile(fm + "D y0,0,38,198 o4 c4 L d4\n");
        check(!write.SequenceEqual(plain), "An explicit SSG register write disappeared.");
        check(Compile("#driver mucomDotNET\n" + fm + "D t198 o4 c4 L d4\n").SequenceEqual(write),
            "An explicitly extended SSG tempo was folded into the header.");
        check(Compile(fm + "D c4 t198 d4\n").SequenceEqual(Compile(fm + "D c4 y0,0,38,198 d4\n")),
            "A tempo in the middle of an SSG part was moved.");
        check(Compile(fm + "D L t198 c4\n").SequenceEqual(Compile(fm + "D L y0,0,38,198 c4\n")),
            "A tempo at a loop target was dropped.");

        // The fifth nested call in D switches to extended mode after D's tempo.
        // E and F still need their timed writes (Gradius II, A Dream of Dreamer).
        const string macros = "#*0{c}\n#*1{*0}\n#*2{*1}\n#*3{*2}\n#*4{*3}\n";
        check(Compile(macros + fm + "D t198 *4\nE t198 c4\nF t198 c4\n").SequenceEqual(
            Compile(macros + fm + "D *4\nE y0,0,38,198 c4\nF y0,0,38,198 c4\n")),
            "Nested OPNA macros changed the SSG tempo transition.");
    }
}
