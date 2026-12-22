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

        // A leading SSG tempo may live only on the typed A page. OPNA
        // startup must not replace it with t200 or mask a first-row change.
        void CheckClock(string command, int expected)
        {
            string source = $"D t198 {command}o4 L c%12\nMSXD ?EP- v12 o4 c%2\n";
            byte[] file = NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(source), _ => null);
            check(MsxMubProfile.Parse(file).PackedTimer == 198, "Unexpected test header timer.");
            using var playback = new NativeMucomSession(file, 44100, _ => {});
            int samples = 12 * mucomDotNET.Driver.MsxRawTimer.TickSamples(expected);
            for (int i = 1; i < samples; i++) playback.AdvanceSample();
            check(playback.LoopCounter == 0, $"First SSG pass ended early at t{expected}.");
            playback.AdvanceSample();
            check(playback.LoopCounter == 1, $"First SSG pass did not end at t{expected}.");
        }
        CheckClock("", 198);
        CheckClock("y0,0,38,166 ", 166);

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

        // Route closures are independent. The 4- and 6-tick tracks have
        // both returned twice at tick 13, not after two 12-tick cycles.
        PackedMusicPlayer Routes(string score) => new(
            new PackedScoreData(MsxMusicalCompiler.Parse(score, _ => null).Object), _ => {}, _ => {});
        const string independent = "MSXD ?EP- v12 o4 L c%2 d%2\nMSXE ?EP- v12 o4 L e%3 f%3\n";
        var routes = Routes(independent);
        for (int i = 1; i <= 13; i++)
        {
            routes.Tick();
            check(routes.LoopCounter == (i - 1) / 6, $"Route pass at tick {i}: {routes.LoopCounter}.");
        }
        var withTail = Routes(independent + "MSXF ?EP- v12 o4 g%14\n");
        for (int i = 0; i < 14; i++) withTail.Tick();
        check(withTail.LoopCounter == 0, "A non-looping route was cut short.");
        withTail.Tick();
        check(withTail.LoopCounter == 2, "A completed tail held the loop count at zero.");

        // /L2 must report two OPNA passes even after every native voice
        // ended. Unlimited playback can continue until the host stops it.
        const string music = "A t198 o4 L c%6 d%6\nMSXD ?EP- v12 o4 c%2\n";
        var mixedFile = NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(music), _ => null);
        using var mixed = new NativeMucomSession(mixedFile, 44100, _ => {});
        int pass = 12 * mucomDotNET.Driver.MsxRawTimer.TickSamples(198);
        for (int i = 0; i < 2 * pass - 1; i++) mixed.AdvanceSample();
        check(mixed.LoopCounter == 1, $"Expected first mixed pass, got {mixed.LoopCounter}.");
        mixed.AdvanceSample();
        check(mixed.LoopCounter == 2 && mixed.Status == 1, "Mixed OPNA loop remained blocked after a one-shot.");
        for (int i = 0; i < pass; i++) mixed.AdvanceSample();
        check(mixed.LoopCounter == 3 && mixed.Status == 1, "Loop observation stopped unlimited playback.");
    }
}
