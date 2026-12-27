using System.Text;
using MucPlayground;
using Chip = MucPlayground.ChannelMixer.Chip;

namespace MDPlayer.Driver.MUCOM
{
    // The songs that MUCPlayground added to MUC and MUB and that play as a register stream:
    //   an OPL4 MML song (OP3, WAV, RHTM and ADPB rows, #opl4wav, #opl4wavs)   compiled to msPs 0101 / 0102
    //   a song with the #opl4 tag     played on an OPL4, the MSX's PSG and an SCC (msPs 0101)
    //   a saved stream .mub           msPs 0100 to 0105, and a #mucomsx song's 0200 and 0201
    //   an album of them (.mua)       msPa
    // The compiler, the converter and the stream's reader are MUCPlayground's own (macos/MucoOpl4);
    // the chips are this player's.
    internal static class MucoStreamSong
    {
        // What to play: a stream MUB with its samples in it.
        internal sealed class Source
        {
            public byte[] Mub;
            public Opl4Mub.Timeline Times;       // a #opl4 song from its text: the times its own driver has
            public string Notice = string.Empty;
        }

        private static readonly object setup = new();
        private static bool ready;

        // The engine's messages in the language MUCOM's have here, and the balance the compiler
        // levels OPL4 rows against YM2608 rows by: MUCPlayground's, which is this player's too.
        private static void Prepare()
        {
            lock (setup)
            {
                if (ready) return;
                MucEngine.Initialize(System.Globalization.CultureInfo.CurrentCulture.Name == "ja-JP" ? "ja" : "en");
                ChipLevels.Set("YM2608 SSG=-12;K051649 with YM2608=-20;AY8910 with YM2608=-20;YM2413 with YM2608=-20");
                ready = true;
            }
        }

        internal static bool IsStream(byte[] data) => Opl4Mub.IsStream(data);
        internal static bool IsAlbum(byte[] data) => Opl4Album.IsAlbum(data);

        // A MUC that is not for MUCOM's own compiler and driver alone. (#mucomsx only says how
        // MUCPlayground saves the song: here it plays as it does without the tag.)
        internal static bool IsSource(byte[] source)
        {
            if (source == null || source.Length == 0) return false;
            string text = Encoding.Latin1.GetString(source);
            return Opl4Mub.HasTag(text) || Opl4Mml.IsSong(text);
        }

        // An OPL4 MML song has no MUCOM88 score: the 60,000 bytes a MUC may have are not its limit.
        internal static bool IsOpl4Mml(byte[] source) => Opl4Mml.IsSong(Encoding.Latin1.GetString(source));

        // How much of a #opl4 song that neither repeats nor ends is converted.
        private const int LongestSeconds = 1800;

        internal static Source Compile(byte[] source, string sourcePath, out string error)
        {
            Prepare();
            error = string.Empty;
            Func<string, Stream> open = name => MucomDotNET.OpenSiblingFile(sourcePath, name);
            CompileResult made = MucEngine.Compile(source, open);
            if (!made.Ok) { error = Messages(made); return null; }
            if (IsStream(made.Mub)) return new Source { Mub = made.Mub };
            byte[] stream = Opl4Mub.Build(made.Mub, open, LongestSeconds, out error, out _, out Opl4Mub.Timeline times, source);
            if (stream == null) { if (string.IsNullOrEmpty(error)) error = "#opl4: the song cannot be converted."; return null; }
            error = string.Empty;
            return new Source { Mub = stream, Times = times };
        }

        private static string Messages(CompileResult made)
        {
            if (made.Errors.Count == 0) return "MUC compilation failed.";
            IEnumerable<string> lines = made.Errors.Take(3).Select(e => e.Row > 0 ? e.Col > 0 ? $"line {e.Row}, column {e.Col}: {e.Text}" : $"line {e.Row}: {e.Text}" : e.Text);
            return string.Join("\n", lines) + (made.Errors.Count > 3 ? $"\n(and {made.Errors.Count - 3} more)" : "");
        }

        // A saved stream: samples it left in a package or a bank come from the file beside it.
        internal static Source Open(byte[] mub, string sourcePath, out string error)
        {
            Prepare();
            string version = Encoding.Latin1.GetString(mub, 4, 4);
            if (version is not ("0100" or "0101" or "0102" or "0103" or "0104" or "0105" or "0200" or "0201"))
            {
                error = $"The .mub is a stream of a version this player does not know (msPs {version}).";
                return null;
            }
            byte[] whole = OutsideSamples.PutIn(mub, name => MucomDotNET.OpenSiblingFile(sourcePath, name), out string notice, out error);
            return whole == null ? null : new Source { Mub = whole, Notice = notice };
        }

        // The sample ROM of the OPL4: the user's yrw801.rom, or else a free set of the same instruments.
        internal static byte[] Rom(out bool free)
        {
            free = false;
            string own = DriverFiles.Find("yrw801.rom");
            if (own != null)
                try { return File.ReadAllBytes(own); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            using Stream s = typeof(MucEngine).Assembly.GetManifestResourceStream("opl4-gm-free.rom");
            if (s == null) return null;
            free = true;
            byte[] rom = new byte[s.Length];
            s.ReadExactly(rom);
            return rom;
        }
    }

    // Plays a stream MUB: its writes at their times, to the chips of this player.
    internal sealed class MucoStream : baseDriver, IScorePasses
    {
        private volatile uint passLimit;
        public uint PassLimit { get => passLimit; set => passLimit = value; }
        public string PlaybackError { get; private set; } = string.Empty;

        private readonly MucoStreamSong.Source song;
        internal Opl4Playback Stream { get; private set; }
        public string Error { get; private set; } = string.Empty;

        // The song is laid out here, before the chips are made: Stream says which ones it plays.
        internal MucoStream(MucoStreamSong.Source source)
        {
            song = source;
            try { Stream = Opl4Playback.Open(source.Mub, source.Times, out string error, null, Write); Error = error ?? string.Empty; }
            catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or FormatException or OverflowException) { Error = "The .mub is damaged."; Stream = null; }
        }

        public override GD3 getGD3Info(byte[] buf, uint vgmGd3)
        {
            GD3 info = new();
            int at = BitConverter.ToInt32(buf, 0x28), size = BitConverter.ToInt32(buf, 0x2C);
            if (at <= 0 || size <= 0 || (long)at + size > buf.Length) return info;
            foreach (string line in MucEngine.ShiftJis.GetString(buf, at, size).Split('\n'))
            {
                string t = line.Trim('\r', ' ', '\0');
                int space = t.IndexOfAny(new[] { ' ', '\t' });
                if (space < 2 || t[0] != '#') continue;
                string value = t[space..].Trim();
                switch (t[1..space].ToLowerInvariant())
                {
                    case "title": info.TrackName = info.TrackNameJ = value; break;
                    case "composer": info.Composer = info.ComposerJ = value; break;
                    case "author": info.VGMBy = value; break;
                    case "date": info.Converted = value; break;
                }
            }
            return info;
        }

        public override bool init(byte[] data, ChipRegister register, EnmModel playbackModel, EnmChip[] requestedChips, uint requestedLatency, uint requestedWaitTime)
        {
            if (Stream == null) return false;
            GD3 = getGD3Info(data, 0);
            vgmBuf = data; chipRegister = register; model = playbackModel; useChip = requestedChips;
            latency = requestedLatency; waitTime = requestedWaitTime;
            Counter = TotalCounter = LoopCounter = 0;
            vgmCurLoop = 0; vgmSpeed = 1; vgmSpeedCounter = 0;
            vgmFrameCounter = -requestedLatency - requestedWaitTime;
            Stopped = false;
            // What the chips hold before the first tick: the samples in the OPL4's RAM and the YM2608's.
            if (Stream.RamSize > 0) register.writeYMF278BPCMRAMData(0, 0x200000, 0, (uint)Stream.RamSize, song.Mub, (uint)Stream.RamAt, model);
            foreach (var (port, reg, val) in Stream.OpnaSetup) Write(Chip.Opna, port, reg, val);
            return true;
        }

        public override bool init(byte[] data, int fileType, ChipRegister register, EnmModel playbackModel, EnmChip[] requestedChips, uint requestedLatency, uint requestedWaitTime)
            => init(data, register, playbackModel, requestedChips, requestedLatency, requestedWaitTime);

        public override void oneFrameProc()
        {
            if (Stopped) return;
            try
            {
                vgmSpeedCounter += (double)Common.VGMProcSampleRate / setting.outputDevice.SampleRate * vgmSpeed;
                while (vgmSpeedCounter >= 1.0 && !Stream.Ended)
                {
                    vgmSpeedCounter -= 1.0;
                    Stream.Step();
                    Counter++;
                    vgmFrameCounter++;
                }
                uint previous = vgmCurLoop, limit = passLimit;
                vgmCurLoop = (uint)Stream.Loops;
                // (as MucomDotNET: a limit set after its pass lets the pass being played finish)
                if (Stream.Ended || (limit != 0 && vgmCurLoop >= limit && vgmCurLoop > previous)) { Stream.Silence(); Stopped = true; }
            }
            catch (Exception exception)
            {
                PlaybackError = exception.Message;
                Stream.Silence();
                Stopped = true;
            }
        }

        private void Write(Chip chip, int port, int address, int value)
        {
            switch (chip)
            {
                case Chip.Opl4: chipRegister.setYMF278BRegister(0, port, address, value, model); break;
                case Chip.Psg: chipRegister.setAY8910Register(0, address, value, model, vgmFrameCounter); break;
                case Chip.Opna: chipRegister.setYM2608Register(0, port, address, value, model, vgmFrameCounter); break;
                case Chip.Opll: chipRegister.setYM2413Register(0, address, value, model, vgmFrameCounter); break;
                case Chip.Scc:
                    chipRegister.writeK051649(0, (uint)(port * 2), (byte)address, model, vgmFrameCounter);
                    chipRegister.writeK051649(0, (uint)(port * 2 + 1), (byte)value, model, vgmFrameCounter); break;
            }
        }
    }
}
