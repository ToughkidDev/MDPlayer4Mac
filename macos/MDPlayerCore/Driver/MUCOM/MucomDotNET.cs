using musicDriverInterface;
using MDPlayer.MucoNative;
using mucomDotNET.Common;
using mucomDotNET.Driver;

namespace MDPlayer.Driver.MUCOM
{
    // A driver that counts a song's passes itself: PassLimit 0 plays on, 2 ends after the second pass.
    public interface IScorePasses { uint PassLimit { get; set; } }

    // Thin cross-platform adapter around the official mucomDotNET driver.  MUC source is
    // compiled to an in-memory MUB before this same driver receives it.
    public sealed class MucomDotNET : baseDriver, IScorePasses
    {
        public const uint OPNABaseClock = 7_987_200;
        public const uint OPNBBaseClock = 8_000_000;
        public const uint OPMBaseClock = 3_579_545;

        private mucomDotNET.Driver.Driver driver;
        private MsxMubProfile msxProfile;
        private NativeMucomSession native;
        // The desktop transport selects MUBPLAY /L2 or unlimited playback.
        // A standalone host keeps its existing behavior unless it opts in.
        // Set from the UI thread, consumed by the audio callback.
        private volatile uint passLimit;
        public uint PassLimit { get => passLimit; set => passLimit = value; }
        public string PlaybackError { get; private set; } = string.Empty;
        // Not an error: the song plays, but the listener should know (MucoMSX's MUBPLAY
        // prints "PCM file not found" and plays without PCM).
        public string PlaybackNotice => string.IsNullOrEmpty(driver?.MissingPcmFile)
            ? string.Empty
            : "PCM file not found: " + driver.MissingPcmFile + " (playing without PCM)";
        public string SourcePath { get; set; }
        public uint OpmClock { get; private set; } = OPMBaseClock;

        public override GD3 getGD3Info(byte[] buf, uint vgmGd3)
        {
            GD3 result = new();
            try
            {
                if (MsxMubProfile.HasMagic(buf)) buf = MsxMubProfile.Parse(buf).SequencerData;
                GD3Tag tag = new mucomDotNET.Driver.Driver().GetGD3TagInfo(buf);
                if (tag?.dicItem == null) return result;

                result.TrackName = GetTag(tag, enmTag.Title);
                result.TrackNameJ = GetTag(tag, enmTag.TitleJ);
                result.Composer = GetTag(tag, enmTag.Composer);
                result.ComposerJ = GetTag(tag, enmTag.ComposerJ);
                result.VGMBy = GetTag(tag, enmTag.Artist);
                result.Converted = GetTag(tag, enmTag.ReleaseDate);
            }
            catch
            {
                // Driver initialization below is the authoritative validity check. Metadata
                // must not prevent a valid MUB from being played.
            }
            return result;
        }

        public override bool init(byte[] data, ChipRegister register, EnmModel playbackModel,
            EnmChip[] requestedChips, uint requestedLatency, uint requestedWaitTime)
        {
            if (!IsMub(data)) return false;

            GD3 = getGD3Info(data, 0);
            vgmBuf = data;
            chipRegister = register;
            model = playbackModel;
            useChip = requestedChips;
            latency = requestedLatency;
            waitTime = requestedWaitTime;
            Counter = TotalCounter = LoopCounter = 0;
            vgmCurLoop = 0;
            vgmFrameCounter = -requestedLatency - requestedWaitTime;
            vgmSpeed = 1;
            vgmSpeedCounter = 0;
            Stopped = false;
            PlaybackError = string.Empty;
            native?.Dispose();
            native = null;
            driver = null;
            OpmClock = GetOpmClock(data);

            try
            {
                msxProfile = MsxMubProfile.HasMagic(data) ? MsxMubProfile.Parse(data) : null;
                if (msxProfile != null)
                {
                    native = new NativeMucomSession(data, Common.VGMProcSampleRate, WriteNative,
                        OpenSiblingFile, WriteNativePcm, SourcePath);
                    // Preserve the reference harness's managed-sequencer handle.
                    driver = native.Sequencer;
                    return true;
                }
                driver = new mucomDotNET.Driver.Driver();
                List<ChipAction> actions = new()
                {
                    new MucomChipAction(WriteOpna1, null, null),
                    new MucomChipAction(WriteOpna2, null, null),
                    new MucomChipAction(WriteOpnb1, WriteOpnb1Pcm, null),
                    new MucomChipAction(WriteOpnb2, WriteOpnb2Pcm, null),
                    new MucomChipAction(WriteOpm, null, null),
                };
                MmlDatum[] source = data.Select(value => new MmlDatum(value)).ToArray();
                driver.Init(actions, source, OpenSiblingFile, new object[] { false, true, false, SourcePath ?? string.Empty });
                driver.StartRendering(Common.VGMProcSampleRate, new[]
                {
                    Tuple.Create(string.Empty, (int)OPNABaseClock),
                    Tuple.Create(string.Empty, (int)OPNABaseClock),
                    Tuple.Create(string.Empty, (int)OPNBBaseClock),
                    Tuple.Create(string.Empty, (int)OPNBBaseClock),
                    Tuple.Create(string.Empty, (int)OpmClock),
                });
                driver.MusicSTART(0);
                return true;
            }
            catch (Exception exception)
            {
                PlaybackError = exception.Message;
                SilenceMsx();
                Stopped = true;
                return false;
            }
        }

        public override bool init(byte[] data, int fileType, ChipRegister register, EnmModel playbackModel,
            EnmChip[] requestedChips, uint requestedLatency, uint requestedWaitTime)
            => init(data, register, playbackModel, requestedChips, requestedLatency, requestedWaitTime);

        public override void oneFrameProc()
        {
            if (Stopped || driver == null) return;
            try
            {
                vgmSpeedCounter += (double)Common.VGMProcSampleRate / setting.outputDevice.SampleRate * vgmSpeed;
                while (vgmSpeedCounter >= 1.0)
                {
                    vgmSpeedCounter -= 1.0;
                    if (native != null) native.AdvanceSample();
                    else driver.Rendering();
                    Counter++;
                    vgmFrameCounter++;
                }

                uint previous = vgmCurLoop;
                vgmCurLoop = (uint)(native?.LoopCounter ?? Math.Max(0, driver.GetNowLoopCounter()));
                uint limit = passLimit;
                if ((native?.Status ?? driver.GetStatus()) < 1)
                {
                    SilenceMsx();
                    Stopped = true;
                }
                else if (limit != 0 && vgmCurLoop >= limit && vgmCurLoop > previous)
                {
                    // Only stop on a new boundary. Turning repeat off after
                    // pass two must let the current pass finish.
                    if (native != null) SilenceMsx();
                    else driver.MusicSTOP();
                    Stopped = true;
                }
            }
            catch (Exception exception)
            {
                PlaybackError = exception.Message;
                SilenceMsx();
                Stopped = true;
            }
        }

        public static bool IsMub(byte[] data)
            => data?.Length >= 4
                && ((data[0] == 'M' && data[1] == 'U' && (data[2] == 'C' || data[2] == 'B') && data[3] == '8')
                    || (data[0] == 'm' && (data[1] == 'u' || data[1] == 's') && data[2] == 'P' && data[3] == 'b'));

        // Matches the Windows player's MUC path: compile in memory, then feed the resulting
        // MUB bytes to this same driver.  The companion-file callback resolves relative
        // #voice/#pcm/include paths inside the selected source file's folder.
        // MUC sources of 60,000 bytes or more do not fit the MUCOM88 format and are
        // rejected rather than compiled, so the largest accepted file is 59,999 bytes. The
        // limit applies to the file as given (before the optional BOM/EOF framing below is
        // removed). MUB files are not affected.
        public const int MucSourceRejectBytes = 60_000;

        public static byte[] CompileMuc(byte[] source, string sourcePath, out string error)
        {
            error = string.Empty;
            if (source != null && source.Length >= MucSourceRejectBytes)
            {
                error = $"MUC source is {source.Length:N0} bytes; MUC files of {MucSourceRejectBytes:N0} bytes or more do not fit the MUCOM88 format and are rejected.";
                return null;
            }
            // Work accepts an optional UTF-8 BOM and the traditional CP/M EOF.
            // Strip only these framing bytes; Shift-JIS/MML bytes stay unchanged.
            if(source != null)
            {
                int start=source.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
                int eof=Array.IndexOf(source,(byte)0x1a,start);
                int end=eof<0?source.Length:eof;
                if(start!=0 || end!=source.Length)source=source.AsSpan(start,end-start).ToArray();
            }
            if (source == null || source.Length == 0)
            {
                error = "MUC source is empty.";
                return null;
            }

            try
            {
                // MucoMSX refuses some sources before compiling (a missing #pcm file,
                // a row over 1023 bytes); see MucoMsxSourceRules. NativeMucCompiler
                // makes both checks itself.
                // MSX sources use the native compiler. Everything else goes to the upstream
                // compiler under the MucoMSX output-mode rule (MucomCompileMode): classic
                // scores compile as MUCOM88 v1.7 MUB8, extended scores in DotNet mode.
                // Indentation is kept: like MUCOM88, a track label must start in column 1.
                if (MsxMucCompiler.IsNativeSource(source))
                    return NativeMucCompiler.Compile(source, name => OpenSiblingFile(sourcePath,name), sourcePath);
                error = MDPlayer.MucoNative.MucoMsxSourceRules.CheckPcm(source,
                            requestedName => OpenSiblingFile(sourcePath, requestedName))
                        ?? MDPlayer.MucoNative.MucoMsxSourceRules.CheckRows(source)
                        ?? MDPlayer.MucoNative.MucoMsxSourceRules.CheckMacroDepth(source);
                if (error != null) return null;
                error = string.Empty;
                return MDPlayer.MucoNative.MucomCompileMode.Compile(source,
                    requestedName => OpenSiblingFile(sourcePath, requestedName), out error);
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return null;
            }
        }

        // MUB/MUC8 is always one OPNA.  Extended muPb files preserve the same five-chip
        // layout as the Windows player: OPNA #1/#2, OPNB #1/#2, then OPM.
        public static bool[] GetUsedChips(byte[] data)
        {
            bool[] result = new bool[5];
            if (!IsMub(data)) return result;
            if (!(data[0] == 'm' && data[1] == 'u' && data[2] == 'P' && data[3] == 'b'))
            {
                result[0] = true;
                return result;
            }

            try
            {
                MmlDatum[] source = data.Select(value => new MmlDatum(value)).ToArray();
                MUBHeader header = new(source, myEncoding.Default);
                if (header.mupb?.chips == null) return result;

                for (int chip = 0; chip < Math.Min(result.Length, header.mupb.chips.Length); chip++)
                {
                    MupbInfo.ChipDefine definition = header.mupb.chips[chip];
                    result[chip] = definition?.parts?.Any(part =>
                        part?.pages?.Any(page => page?.length > 1) == true) == true;
                }
            }
            catch
            {
                // Let the upstream driver decide whether the malformed data can still be
                // initialized. The conservative fallback prevents a channel-less session.
                result[0] = true;
            }
            return result;
        }

        private static string GetTag(GD3Tag tag, enmTag key)
            => tag.dicItem.TryGetValue(key, out string[] values) && values.Length > 0 ? values[0] : string.Empty;

        public static uint GetOpmClock(byte[] data)
        {
            // MUCOM's extended header stores tags after the binary data.  OPM clock tags are
            // optional; retain the standard OPM clock whenever the header/tag is absent.
            try
            {
                string text = System.Text.Encoding.GetEncoding(932).GetString(data);
                if (text.IndexOf("#opmclockmode x68000", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("#opmclockmode x68k", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("#opmclockmode 4000000", StringComparison.OrdinalIgnoreCase) >= 0)
                    return 4_000_000;
            }
            catch { }
            return OPMBaseClock;
        }

        private Stream OpenSiblingFile(string requestedName)
            => OpenSiblingFile(SourcePath, requestedName);

        internal static Stream OpenSiblingFile(string sourcePath, string requestedName)
        {
            try
            {
                string directory = Path.GetDirectoryName(sourcePath);
                if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(requestedName)) return null;

                string sourceDirectory = Path.GetFullPath(directory);
                string candidate = Path.GetFullPath(Path.Combine(sourceDirectory, requestedName.Replace('\\', Path.DirectorySeparatorChar)));
                string sourcePrefix = sourceDirectory.EndsWith(Path.DirectorySeparatorChar)
                    ? sourceDirectory
                    : sourceDirectory + Path.DirectorySeparatorChar;
                if (!candidate.StartsWith(sourcePrefix, StringComparison.Ordinal) && !string.Equals(candidate, sourceDirectory, StringComparison.Ordinal)) return null;

                if (!File.Exists(candidate))
                {
                    candidate = MDPlayer.MucoNative.MucoMsxSourceRules.FindCompanion(sourceDirectory, requestedName);
                    if (candidate == null) return null;
                }
                return new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch { return null; }
        }

        internal static byte[] NormalizeTrackDeclarationIndentation(byte[] source)
            => MDPlayer.MucoNative.MucSourceNormalization.NormalizeTrackDeclarationIndentation(source);
        internal static void MovePortamentoLengths(byte[] line)
            => MDPlayer.MucoNative.MucSourceNormalization.MovePortamentoLengths(line);

        private bool CanWrite(ChipDatum value) => value != null && value.port >= 0 && value.address >= 0 && value.data >= 0;
        private void WriteOpna1(ChipDatum value)
        {
            if (CanWrite(value)) chipRegister.setYM2608Register(0,value.port,value.address,value.data,model,vgmFrameCounter);
        }
        private void WriteOpna2(ChipDatum value)
        {
            if (CanWrite(value)) chipRegister.setYM2608Register(1,value.port,value.address,value.data,model,vgmFrameCounter);
        }
        private void WriteNative(NativeChipWrite value)
        {
            switch(value.Chip)
            {
                case NativeChip.Opna1: chipRegister.setYM2608Register(0,value.Port,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Opna2: chipRegister.setYM2608Register(1,value.Port,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Opnb1: chipRegister.setYM2610Register(0,value.Port,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Opnb2: chipRegister.setYM2610Register(1,value.Port,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Opm: chipRegister.setYM2151Register(0,value.Port,value.Address,value.Value,model,0,vgmFrameCounter); break;
                case NativeChip.Psg: chipRegister.setAY8910Register(0,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Opll: chipRegister.setYM2413Register(0,value.Address,value.Value,model,vgmFrameCounter); break;
                case NativeChip.Scc:
                    chipRegister.writeK051649(0,(uint)(value.Port*2),(byte)value.Address,model,vgmFrameCounter);
                    chipRegister.writeK051649(0,(uint)(value.Port*2+1),(byte)value.Value,model,vgmFrameCounter); break;
            }
        }
        private void WriteNativePcm(NativeChip chip,byte[] data,int type)
        {
            if(chip==NativeChip.Opnb1) WriteOpnb1Pcm(data,type,0);
            else if(chip==NativeChip.Opnb2) WriteOpnb2Pcm(data,type,0);
        }
        private void SilenceMsx() => native?.Dispose();
        private void WriteOpnb1(ChipDatum value) { if (CanWrite(value)) chipRegister.setYM2610Register(0, value.port, value.address, value.data, model, vgmFrameCounter); }
        private void WriteOpnb2(ChipDatum value) { if (CanWrite(value)) chipRegister.setYM2610Register(1, value.port, value.address, value.data, model, vgmFrameCounter); }
        private void WriteOpm(ChipDatum value) { if (value != null && value.address >= 0 && value.data >= 0) chipRegister.setYM2151Register(0, value.port, value.address, value.data, model, 0, vgmFrameCounter); }
        private void WriteOpnb1Pcm(byte[] data, int type, int _) { if (data != null) { if (type == 0) chipRegister.WriteYM2610_SetAdpcmA(0, data, model); else chipRegister.WriteYM2610_SetAdpcmB(0, data, model); } }
        private void WriteOpnb2Pcm(byte[] data, int type, int _) { if (data != null) { if (type == 0) chipRegister.WriteYM2610_SetAdpcmA(1, data, model); else chipRegister.WriteYM2610_SetAdpcmB(1, data, model); } }

        private sealed class MucomChipAction : ChipAction
        {
            private readonly Action<ChipDatum> write;
            private readonly Action<byte[], int, int> writePcm;
            private readonly Action<long, int> wait;

            public MucomChipAction(Action<ChipDatum> write, Action<byte[], int, int> writePcm, Action<long, int> wait)
                => (this.write, this.writePcm, this.wait) = (write, writePcm, wait);

            public override string GetChipName() => "MDPlayer4Mac";
            public override void WriteRegister(ChipDatum value) => write?.Invoke(value);
            public override void WritePCMData(byte[] data, int startAddress, int endAddress) => writePcm?.Invoke(data, startAddress, endAddress);
            public override void WaitSend(long elapsed, int size) => wait?.Invoke(elapsed, size);
        }
    }
}
