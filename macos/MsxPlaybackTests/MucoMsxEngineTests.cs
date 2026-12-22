using System.Reflection;
using System.Text;
using MDPlayer.Driver.MUCOM;
using musicDriverInterface;

// Playback rules where the mucomDotNET driver is made to follow MucoMSX (MUBPLAY), the
// reference player: the detune is added to the 16-bit block/F-number value without
// moving the block, an SSG part still takes its last software-LFO step on the tick it
// ends, an FM software-LFO or portamento step checks the octave only on the side it
// moves to, and an SCC part writes its volume at the v command.
internal static class MucoMsxEngineTests
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    internal static void Run(Action<bool, string> check, string fixtures)
    {
        // FM detune across the octave edge (MUCOM88 v1.7 FMGFQ): b (F-number 1167) + 100
        // stays in its block as 1267, c (618) - 100 stays as 518.
        foreach ((string note, int detune, int expected) in new[] { ("b", 100, 1167 + 100), ("c", -100, 618 - 100) })
        {
            var ticks = Play(check, fixtures, $"#driver mucomDotNET\nA t200 o4 l4 D{detune} {note}\n", 8);
            int? Last(int address) => ticks.SelectMany(t => t).Where(w => w.Port == 0 && w.Address == address).Select(w => (int?)w.Value).LastOrDefault();
            var plain = Play(check, fixtures, $"#driver mucomDotNET\nA t200 o4 l4 {note}\n", 8);
            int? plainHigh = plain.SelectMany(t => t).Where(w => w.Port == 0 && w.Address == 0xa4).Select(w => (int?)w.Value).LastOrDefault();
            int? high = Last(0xa4), low = Last(0xa0);
            check(high != null && low != null && plainHigh != null, "FM detune test wrote no F-number.");
            check(((high & 7) << 8 | low) == expected && (high >> 3) == (plainHigh >> 3),
                $"FM detune {detune:+0;-0} on {note} moved the block or F-number ({high:X2} {low:X2}).");
        }

        // SSG software LFO (every tick) on a note that ends the part: the tick the part
        // ends still writes one more LFO step, later ticks write none.
        var ssg = Play(check, fixtures, "#driver mucomDotNET\nD t200 o4 l16 M0,1,3,20 c\n", 40);
        int end = -1;
        for (int t = 0; t < ssg.Count; t++)
            if (ssg[t].Any(w => w.Port == 0 && w.Address == 8 && (w.Value & 15) == 0)) end = t;
        check(end > 0, "SSG LFO test did not end.");
        bool Freq(int t) => ssg[t].Any(w => w.Port == 0 && w.Address is 0 or 1);
        check(Freq(end - 1) && Freq(end), "SSG part skipped its last LFO step on the end tick.");
        check(Enumerable.Range(end + 1, ssg.Count - end - 1).All(t => !Freq(t)), "SSG LFO continued after the part ended.");
        Console.WriteLine("PASS MucoMSX engine: FM detune at the octave edge, last SSG LFO step");

        // FM software LFO on a note the detune put under the octave's first F-number
        // (c 618 - 15 = 603). The first step rises (+5 = 608) and stays in the block; the
        // next one falls under 618 again and borrows from the block below (603 + 618 =
        // 1221). GetFnum dropped the block on the first step already (1226).
        List<(int Block, int Fnum)> Pitches(List<List<Write>> ticks)
        {
            var result = new List<(int, int)>();
            int high = 0, block = -1, fnum = -1;
            foreach (var tick in ticks)
            {
                foreach (var w in tick.Where(w => w.Port == 0))
                {
                    if (w.Address == 0xa4) high = w.Value;
                    else if (w.Address == 0xa0) { block = high >> 3 & 7; fnum = (high & 7) << 8 | w.Value; }
                }
                result.Add((block, fnum));
            }
            return result;
        }
        // v1.6.0 writes 0x1298, not 0x1297, on the penultimate
        // two-thirds phase of this descending two-octave portamento.
        foreach (int clocks in new[] { 18, 36 })
        {
            var glide = Pitches(Play(check, fixtures,
                $"#driver mucomDotNET\nA t200 o5 D-4 {{c%{clocks}<<c}}\n", clocks));
            int tick = clocks * 17 / 18;
            check(glide[tick].Fnum == 0x298,
                $"Downward slide at {tick}/{clocks}: {glide[tick]}");
        }

        var prime = Play(check, fixtures,
            "#driver mucomDotNET\nA t200 o4 M0,1,4,5 c4\nH o4 e4\n", 2)[0];
        int trigger = prime.FindIndex(w => w.Port == 0 && w.Address == 0x28 && w.Value == 0xf0);
        int lastPitch = prime.FindLastIndex(w => w.Address == 0xa0);
        check(lastPitch >= 0 && trigger > lastPitch &&
            prime.Skip(trigger).Any(w => w.Port == 0 && w.Address == 0x28 && w.Value == 0xf4),
            "FM chord must start after both channels and the first LFO step.");
        Console.WriteLine("PASS MucoMSX v1.6 pitch interpolation and first-tick OPNA chord");

        int octave = Pitches(Play(check, fixtures, "#driver mucomDotNET\nA t200 o4 l2 c\n", 2))[0].Block;
        var lfo = Pitches(Play(check, fixtures, "#driver mucomDotNET\nA t200 o4 l2 M0,1,5,3 D-15 c\n", 4));
        check(lfo.SequenceEqual(new[] { (octave, 608), (octave - 1, 1221), (octave - 1, 1216), (octave - 1, 1211) }),
            "FM LFO on a detuned c: " + string.Join(" ", lfo));

        // Portamento from the same detuned c rises inside its block.
        var porta = Pitches(Play(check, fixtures, "#driver mucomDotNET\nA t200 o4 D-15 {ce}2\n", 4));
        check(porta.All(p => p.Block == octave) && porta[0].Fnum == 603 && porta[1].Fnum == 605,
            "FM portamento from a detuned c: " + string.Join(" ", porta));
        Console.WriteLine("PASS MucoMSX engine: FM LFO and portamento at the octave edge");

        // Reproduce the second pass of "Is This What You Desired?" with MT
        // already active. After the two-tick c and the initial slide position,
        // each of the remaining 37 steps must go to pitch, including the last.
        const string mtSlide = "#driver mucomDotNET\nA C128 q0 t197 vm2 v121 p3 D0 o2 MT10,22 c%2&{cf}%38&f%106\n";
        var slide = Play(check, fixtures, mtSlide, 40);
        int[] lowBytes = { 32, 37, 42, 47, 52, 57, 62, 67, 72, 77, 82, 87, 92, 97, 102,
            108, 113, 119, 124, 129, 135, 140, 146, 151, 157, 163, 169, 175, 180, 186, 192, 198, 204, 210, 216, 222, 228 };
        for (int i = 0; i < lowBytes.Length; i++)
        {
            var step = slide[i + 3].Where(w => w.Port == 0 && w.Address is 0xa4 or 0xa0 or 0x48 or 0x4c);
            check(step.SequenceEqual(new[] { new Write(0, 0xa4, 0), new Write(0, 0xa0, lowBytes[i]) }),
                $"MT slide step {i + 1} expected pitch {lowBytes[i]}, got {string.Join(", ", step)}");
        }
        // A real LFO step still has to reach the two selected TL slots first.
        // Finishing the slide must not clear MT for the next note.
        var combined = Play(check, fixtures, mtSlide.Replace("MT10,22", "MT10,22 M0,1,1,30"), 42);
        int[] Registers(int tick) => combined[tick].Where(w => w.Port == 0 && w.Address is 0xa4 or 0xa0 or 0x48 or 0x4c)
            .Select(w => w.Address).ToArray();
        check(Registers(3).SequenceEqual(new[] { 0x48, 0x4c, 0xa4, 0xa0 }), "MT LFO and slide writes lost or out of order.");
        check(Registers(41).SequenceEqual(new[] { 0x48, 0x4c }), "Slide cleared MT on the following note.");
        Console.WriteLine("PASS MucoMSX engine: 37 FM slide steps with MT enabled");

        // v between tied notes: the SCC takes the new volume on the tick of the command
        // (tick 32, where the second quarter note starts), the OPNA SSG one tick later.
        const string tied = "E255,0,0,255,0,255 q0 o4 v9 c4&v4c4\n";
        var scc = PlayMsx(check, fixtures, "; Requires current MucoMSX MSX PSG/SCC extensions (msPb0102).\n\n  @W0:{ " +
            string.Join(',', Enumerable.Repeat(100, 32)) + " }\n\nD T144 " + tied + "SCCA @0 T144 " + tied, 40);
        int FirstTick(Func<MDPlayer.MucoNative.NativeChipWrite, bool> match) => scc.FindIndex(t => t.Any(match));
        int sccTick = FirstTick(w => w.Chip == MDPlayer.MucoNative.NativeChip.Scc && w.Port == 2 && w.Address == 0 && (w.Value & 15) == 4);
        int ssgTick = FirstTick(w => w.Chip == MDPlayer.MucoNative.NativeChip.Opna1 && w.Port == 0 && w.Address == 8 && (w.Value & 31) == 4);
        check(sccTick == 32 && ssgTick == 33, $"v between tied notes: SCC tick {sccTick}, SSG tick {ssgTick}.");
        Console.WriteLine("PASS MucoMSX engine: SCC volume at the v command");
    }

    // An MSX-format score through the native session, one list of chip writes per tick.
    private static List<List<MDPlayer.MucoNative.NativeChipWrite>> PlayMsx(Action<bool, string> check, string fixtures, string score, int count)
    {
        string path = Path.Combine(fixtures, "engine-msx.muc");
        byte[] mub = MucomDotNET.CompileMuc(Encoding.ASCII.GetBytes(score), path, out string error);
        check(mub != null, "Engine MSX test compile: " + error);
        var ticks = new List<List<MDPlayer.MucoNative.NativeChipWrite>>();
        var current = new List<MDPlayer.MucoNative.NativeChipWrite>();
        using var session = new MDPlayer.MucoNative.NativeMucomSession(mub, 44100, w => current.Add(w), _ => null, null, Path.ChangeExtension(path, ".mub"));
        object sequencer = session.GetType().GetProperty("Sequencer", F)!.GetValue(session)!;
        object music = sequencer.GetType().GetField("music2", F)!.GetValue(sequencer)!;
        MethodInfo tick = music.GetType().GetMethod("PL_SND", F)!;
        for (int t = 0; t < count; t++)
        {
            current = new List<MDPlayer.MucoNative.NativeChipWrite>();
            tick.Invoke(music, null);
            ticks.Add(current);
        }
        return ticks;
    }

    private sealed record Write(int Port, int Address, int Value);

    private static List<List<Write>> Play(Action<bool, string> check, string fixtures, string score, int count)
    {
        byte[] mub = MucomDotNET.CompileMuc(Encoding.ASCII.GetBytes(score), Path.Combine(fixtures, "engine.muc"), out string error);
        check(mub != null, "Engine test compile: " + error);
        var ticks = new List<List<Write>>();
        List<Write> current = new();
        var driver = new mucomDotNET.Driver.Driver();
        var actions = new List<ChipAction>();
        for (int c = 0; c < 5; c++)
        {
            int chip = c;
            actions.Add(new Sink(d => { if (chip == 0 && d.port >= 0 && d.address >= 0 && d.data >= 0) current.Add(new Write(d.port, d.address, d.data)); }));
        }
        driver.Init(actions, mub.Select(b => new MmlDatum(b)).ToArray(), _ => null, new object[] { false, true, false, "engine.mub" });
        driver.StartRendering(44100, new[] { Tuple.Create("", 7987200), Tuple.Create("", 7987200), Tuple.Create("", 8000000), Tuple.Create("", 8000000), Tuple.Create("", 3579545) });
        driver.MusicSTART(0);
        object music = driver.GetType().GetField("music2", F)!.GetValue(driver)!;
        MethodInfo tick = music.GetType().GetMethod("PL_SND", F)!;
        current.Clear();
        for (int t = 0; t < count; t++)
        {
            current = new List<Write>();
            tick.Invoke(music, null);
            ticks.Add(current);
        }
        return ticks;
    }

    private sealed class Sink : ChipAction
    {
        private readonly Action<ChipDatum> write;
        public Sink(Action<ChipDatum> write) => this.write = write;
        public override string GetChipName() => "test";
        public override void WriteRegister(ChipDatum value) => write(value);
        public override void WritePCMData(byte[] data, int startAddress, int endAddress) { }
        public override void WaitSend(long elapsed, int size) { }
    }
}
