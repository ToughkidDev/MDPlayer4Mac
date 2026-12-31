using MDPlayer;
using MDPlayer.Driver.MUCOM;
using MucPlayground;
using System.Text;
using Chip = MDSound.MDSound.enmInstrumentType;

// MUCPlayground's songs: OPL4 MML, the #opl4 and #mucomsx tags, their stream MUBs (msPs), the
// MUBs that left their samples in a package or a bank, and albums (msPa). The .mub files of
// EngineSmokeTest/testdata/opl4 were made by MUCPlayground.
internal static class Opl4SongTests
{
    internal static void Run(Action<bool, string> check, string folder)
    {
        string At(string name) => Path.Combine(folder, name);
        MusicEngineSession Load(string name, byte[] data = null)
            => MusicEngine.Load(data ?? File.ReadAllBytes(At(name)), At(name)) ?? throw new Exception(name + ": " + MusicEngine.LastLoadError);
        string Refuse(string name, byte[] data)
        {
            check(MusicEngine.Load(data, At(name)) == null, name + " was not refused");
            return MusicEngine.LastLoadError;
        }

        // The song's text and the .mub MUCPlayground saved from it sound the same, and so does the
        // .mub without its samples when their file is beside it.
        foreach (var (name, chips, outside) in new (string, Chip[], bool)[]
        {
            ("adpcm", new[] { Chip.YMF278B }, true),
            ("bend-opna", new[] { Chip.YMF278B }, false),
            ("compat-mix", new[] { Chip.YMF278B }, false),
            ("compat-fm3ex", new[] { Chip.YMF278B }, false),
            ("kpick-mda", new[] { Chip.YMF278B, Chip.YM2608 }, true),
            ("pack", new[] { Chip.YMF278B }, true),
            ("rhythm", new[] { Chip.YMF278B }, false),
            ("texts", new[] { Chip.YMF278B }, true),      // a package with tables, OPL voices and commands (3.00)
            ("high", new[] { Chip.YMF278B }, true),       // the same with numbers up to 1023 (4.00)
            ("y-psg", new[] { Chip.YMF278B, Chip.AY8910 }, false),
            ("tag", new[] { Chip.YMF278B, Chip.AY8910, Chip.K051649 }, true),
            ("own", new[] { Chip.YM2608, Chip.YM2413emu, Chip.AY8910, Chip.K051649 }, true),
        })
        {
            // The compiler makes MUCPlayground's own bytes.
            byte[] saved = File.ReadAllBytes(At(name + ".mub"));
            if (name is not ("tag" or "own"))
                check(MucoStreamSong.Compile(File.ReadAllBytes(At(name + ".muc")), At(name + ".muc"), out string error)?.Mub.AsSpan().SequenceEqual(saved) == true, name + ": the compiled .mub is not MUCPlayground's " + error);
            else if (name == "tag")
                check(MucoStreamSong.Compile(File.ReadAllBytes(At("tag.muc")), At("tag.muc"), out string error)?.Mub.AsSpan().SequenceEqual(saved) == true, "tag: the converted .mub is not MUCPlayground's " + error);

            var song = Load(name + ".mub");
            check(song.Notice == "" || song.Notice.StartsWith("yrw801.rom"), name + ": " + song.Notice);
            check(song.ChipClocks.Keys.ToHashSet().SetEquals(chips), $"{name}: plays on {string.Join(", ", song.ChipClocks.Keys)}");
            short[] a = Render(song, 6);
            check(a.Any(x => Math.Abs((int)x) > 500), name + ".mub is silent");
            // (a song with a tag plays from its text at its own driver's times, not at the .mub's)
            if (name is not ("own" or "tag")) check(Same(a, Render(Load(name + ".muc"), 6)), name + ": the .muc sounds other than its .mub");
            if (!outside) continue;
            if (name is "own" or "tag") check(Render(Load(name + ".muc"), 6).Any(x => Math.Abs((int)x) > 500), name + ".muc is silent");
            string part = name + "-outside.mub";
            check(Same(a, Render(Load(part), 6)), part + " sounds other than the whole .mub");
            // Without the file it plays on and says so.
            var lone = MusicEngine.Load(File.ReadAllBytes(At(part)), part);
            check(lone != null && lone.Notice.Contains("not found"), part + ": no notice about the missing samples");
        }

        // u on a WAV row is ?TL by a shorter name; on the other rows it is no command.
        byte[] Mub(string text) => MucoStreamSong.Compile(Encoding.ASCII.GetBytes(text), At("level.muc"), out string _)?.Mub;
        MacroNumbers(check, Mub);
        // ?VLn, ?PLn: a level (with q) and a pan of a list for each note.
        byte[] lists = Mub("WAVA C96 ?GM0 l8 o4 ?VL1?PL1 cd&dr*1 ?VL- v9e L ?VL1 f[g]2\n?VL1={13, 24, 16}\n?VL2={(13,1),\n (16,2)}\n?PL1={-7,7}\n#*1{?VL2cde}\n"),
            byHand = Mub("WAVA C96 ?GM0 l8 o4 ?TL13?PA-7c ?TL24?PA7d&dr q1?TL13?PA-7c q2?TL16?PA7d q1?TL13?PA-7e v9?PA7e L q1?TL13?PA-7f ?TL24?PA7g ?TL16?PA-7g\n");
        check(lists != null && byHand != null && lists.AsSpan().SequenceEqual(byHand), "?VL and ?PL: not the song as written out by hand");
        foreach (string bad in new[] { "WAVA ?GM0 ?VL1 c\n", "WAVA ?GM0 ?VL1 c\n?VL1={1,(2,3)}\n", "WAVA ?GM0 c\n?PL1={8}\n", "RHTM @1 ?PL1 c\n?PL1={1}\n" })
            check(Mub(bad) == null, "compiled: " + bad.Trim());
        byte[] shorter = Mub("WAVA C96 ?GM0 l8 o4 u13gu16g*1\n#*1{u32,24c4?TL12g}\n"), longer = Mub("WAVA C96 ?GM0 l8 o4 ?TL13g?TL16g*1\n#*1{?TL32,24c4u12g}\n");
        check(shorter != null && longer != null && shorter.AsSpan().SequenceEqual(longer), "u is not ?TL on a WAV row");
        foreach (string bad in new[] { "WAVA ?GM0 u128 c\n", "WAVA ?GM0 u13,0 c\n", "RHTM @1 u13 c\n", "WAVA ?GM0 c\nA o4 u13 c\n" })
            check(Mub(bad) == null, "compiled: " + bad.Trim());

        // Passes of a song that repeats: as MucomDotNET's.
        foreach (string name in new[] { "tag.muc", "tag.mub", "own.mub" })
        {
            var session = Load(name);
            var driver = (MucoStream)session.Driver;
            check(driver.PassLimit == 0, "Standalone playback must default to unlimited loops.");
            driver.PassLimit = 2;
            Render(session, 30);
            check(driver.Stopped && driver.vgmCurLoop == 2 && driver.PlaybackError == "", $"{name}: ends at pass {driver.vgmCurLoop}");
            session = Load(name); driver = (MucoStream)session.Driver;
            Render(session, 12);
            check(!driver.Stopped && driver.vgmCurLoop > 2, name + ": unlimited playback stopped");
            driver.PassLimit = 2;
            var buffer = new short[256];
            session.RenderSamples(buffer, 0, buffer.Length);
            check(!driver.Stopped, name + ": turning repeat off stopped mid-phrase");
            Render(session, 12);
            check(driver.Stopped, name + ": turning repeat off did not end the song at its next pass");
        }

        // A song that ends falls silent, at double speed too in half the time.
        {
            var slow = Load("pack.mub"); var fast = Load("pack.mub"); fast.Driver.vgmSpeed = 2;
            int full = Render(slow, 20).Length, half = Render(fast, 20).Length;
            check(slow.Driver.Stopped && fast.Driver.Stopped && Math.Abs(full - 2 * half) < 8192, $"Playback speed: {full} and {half} samples");
        }

        check(Load("tag.muc").Driver.GD3.TrackName == "tag" && Load("own.mub").Driver.GD3.Composer == "tests", "The song's tags are not shown");
        check(Load("own.muc").Driver is MucomDotNET, "A #mucomsx song from its text plays through MUCOM's own driver");

        // What cannot play says why.
        string text = File.ReadAllText(At("tag.muc"));
        check(Refuse("a.muc", Encoding.ASCII.GetBytes("#mucomsx\n" + text)).Contains("line "), "#opl4 with #mucomsx");
        check(Refuse("a.muc", Encoding.ASCII.GetBytes("#opl4wavs none.o4w\nWAVA @1 c\n")).Contains("none.o4w"), "A missing package is not named");
        check(Refuse("a.muc", Encoding.ASCII.GetBytes("#title x\nOP3A o4 zz\n")).StartsWith("line 2"), "An error without its line");
        byte[] cut = File.ReadAllBytes(At("pack.mub"));
        for (int size = 1; size < cut.Length; size += size < 200 ? 7 : 911) MusicEngine.Load(cut[..size], At("cut.mub"));
        check(Refuse("cut.mub", cut[..5000]).Length > 0, "A cut .mub");
        cut[7] = (byte)'9';
        check(Refuse("new.mub", cut).Contains("0109"), "A .mub of a later version");

        // Albums: their songs come back as the files they were; the album itself plays its first.
        byte[] album = File.ReadAllBytes(At("songs.mua"));
        var songs = MusicEngine.AlbumSongs(album);
        check(songs.Select(s => s.Name).SequenceEqual(new[] { "adpcm.mub", "pack.mub", "rhythm.mub", "tag.mub" }), "Album songs: " + string.Join(", ", songs.Select(s => s.Name)));
        foreach (var (name, data) in songs) check(data.AsSpan().SequenceEqual(File.ReadAllBytes(At(name))), name + " of the album is not the file it was");
        check(Same(Render(Load("songs.mua"), 2), Render(Load("adpcm.mub"), 2)), "The album does not play its first song");
        check(MusicEngine.AlbumSongs(cut).Count == 0, "A .mub taken for an album");
        for (int size = 1; size < album.Length; size += 997)
            foreach (var (name, data) in MusicEngine.AlbumSongs(album[..size])) MusicEngine.Load(data, name);
    }

    // The macros a song's other rows get beside rows of OPL4 MML: the last of a number, called as *31, *031 or *$1F.
    static void MacroNumbers(Action<bool, string> check, Func<string, byte[]> mub)
    {
        foreach (string part in new[] { "A", "D", "MSXD" })
            foreach (var (defs, call, plays) in new[] { ("#*1{o3c}\n#*01{o4d}", "*1", "o4d"), ("#*31{o4d}", "*031", "o4d"), ("#*31{o4d}", "*$1F", "o4d"),
                ("#*1{*$1F}\n#*31{o4d}", "*1", "o4d"), ("#*31{o4g}\n#*$1F{o5e}", "*31", "o5e"), ("#*$1F{o5e}\n#*31{o4g}", "*31", "o4g") })
            {
                byte[] Song(string mml) => mub($"{defs}\nWAVA ?GM0 l8 o3 r2\n{part} {(part == "A" ? "@1" : "@0")} l8 o3 v8 {mml}\n{part} e\n");
                byte[] called = Song(call), written = Song(plays);
                check(called != null && written != null && called.AsSpan().SequenceEqual(written), $"{part}: {call} with {defs.Replace('\n', ' ')} is not {plays}.");
            }
    }

    static bool Same(short[] a, short[] b) => a.AsSpan().SequenceEqual(b);

    // Up to `seconds` of the song; less when it ends before.
    static short[] Render(MusicEngineSession session, double seconds)
    {
        List<short> all = new();
        var buffer = new short[2048];
        while (all.Count < seconds * 88200 && !session.Driver.Stopped)
            all.AddRange(buffer.Take(session.RenderSamples(buffer, 0, buffer.Length)));
        return all.ToArray();
    }
}
