using MDPlayer;
using System.Buffers.Binary;

// The YMF278B (OPL4) has 2 MB of sample RAM after its 2 MB sample ROM. A wave whose data
// sits in the last bytes of that RAM must sound, whether the RAM arrives as a VGM data
// block or is written through the chip's memory registers the way a driver uploads it.
internal static class Opl4SampleRamTests
{
    const int RamBase = 0x200000, RamSize = 0x200000, WaveLength = 256;

    internal static void Run(Action<bool,string> check)
    {
        check(Movement(Song(viaRegisters:false, dataAt:RamSize - WaveLength)) > 100_000, "OPL4 RAM wave from a data block at the top of 2 MB does not play");
        check(Movement(Song(viaRegisters:true, dataAt:RamSize - WaveLength)) > 100_000, "OPL4 RAM wave written through the memory registers at the top of 2 MB does not play");
        check(Movement(Song(viaRegisters:false, dataAt:0x1000)) > 100_000, "OPL4 RAM wave in the first 512 KB does not play");
        // Choosing a wave is not a key on, whatever the wave numbers of the other slots are.
        check(Movement(Song(viaRegisters:false, dataAt:0x1000, keyOn:false, neighbourWave:0x91), all:true) == 0, "OPL4 wave number write started a note without a key on");
        // A wave number written while the slot is keyed on is heard.
        check(Movement(Song(viaRegisters:false, dataAt:0x1000, keyOn:true, waveAfterKeyOn:true)) > 100_000, "OPL4 wave number written during key on does not play");
    }

    // RAM wave 384: its 12-byte header at the start of the RAM, an 8-bit square wave at dataAt.
    static byte[] Song(bool viaRegisters, int dataAt, bool keyOn = true, int neighbourWave = -1, bool waveAfterKeyOn = false)
    {
        int address = RamBase + dataAt, last = WaveLength - 1;
        byte[] header = { (byte)(address >> 16), (byte)(address >> 8), (byte)address, 0, 0,
            (byte)((last ^ 0xffff) >> 8), (byte)(last ^ 0xffff), 0, 0xf0, 0x00, 0x0f, 0 };
        byte[] wave = new byte[WaveLength];
        for (int i = 0; i < WaveLength; i++) wave[i] = (byte)((i & 16) == 0 ? 0x60 : 0xa0);

        List<byte> body = new();
        void Write(int port, int register, int value) => body.AddRange(new byte[] { 0xd0, (byte)port, (byte)register, (byte)value });
        void Block(int start, byte[] data)
        {
            body.AddRange(new byte[] { 0x67, 0x66, 0x87 });
            byte[] sizes = new byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(sizes, data.Length + 8);
            BinaryPrimitives.WriteInt32LittleEndian(sizes.AsSpan(4), RamSize);
            BinaryPrimitives.WriteInt32LittleEndian(sizes.AsSpan(8), start);
            body.AddRange(sizes); body.AddRange(data);
        }
        void Upload(int chipAddress, byte[] data)
        {
            Write(2, 0x03, chipAddress >> 16); Write(2, 0x04, chipAddress >> 8); Write(2, 0x05, chipAddress);
            foreach (byte b in data) Write(2, 0x06, b);
        }

        Write(1, 0x05, 0x03);                       // OPL4 mode
        if (viaRegisters)
        {
            Write(2, 0x02, 0x11);                   // memory access mode, wave table header at 200000h
            Upload(RamBase, header); Upload(address, wave);
            Write(2, 0x02, 0x10);
        }
        else
        {
            Block(0, header); Block(dataAt, wave);
            Write(2, 0x02, 0x10);                   // wave table header at 200000h: RAM waves 384..
        }
        Write(2, 0xf9, 0x00);
        Write(2, 0x38, 0x10); Write(2, 0x20, 0x01); // octave 1, F-number 0, wave number bit 8
        Write(2, 0x50, 0x01);                       // full level
        if (neighbourWave >= 0) Write(2, 0x08 + 4, neighbourWave);   // the wave number of the slot four along
        if (waveAfterKeyOn)
        {
            Write(2, 0x68, 0x80);                   // key on with wave 0, which is empty here
            body.AddRange(new byte[] { 0x61, 0x10, 0x00 });
            Write(2, 0x08, 0x80);                   // wave 384 while keyed on
        }
        else
        {
            Write(2, 0x08, 0x80);                   // wave 384
            if (keyOn) Write(2, 0x68, 0x80);        // key on
        }
        body.AddRange(new byte[] { 0x61, 0x44, 0xac, 0x66 });   // one second, end

        byte[] vgm = new byte[0x100 + body.Count];
        "Vgm "u8.CopyTo(vgm);
        BinaryPrimitives.WriteInt32LittleEndian(vgm.AsSpan(0x04), vgm.Length - 4);
        BinaryPrimitives.WriteInt32LittleEndian(vgm.AsSpan(0x08), 0x171);
        BinaryPrimitives.WriteInt32LittleEndian(vgm.AsSpan(0x18), 44100);
        BinaryPrimitives.WriteInt32LittleEndian(vgm.AsSpan(0x34), 0x100 - 0x34);
        BinaryPrimitives.WriteInt32LittleEndian(vgm.AsSpan(0x60), 33_868_800);
        body.CopyTo(vgm, 0x100);
        return vgm;
    }

    // How much the output moves from one frame to the next. Memory that is not there reads as
    // a constant, which is not silence but does not move either.
    static long Movement(byte[] vgm, bool all = false)
    {
        string folder = Path.Combine(Path.GetTempPath(), "mdplayer-opl4-ram-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var session = VgmEngine.Load(vgm, 2048, Path.Combine(folder, "song.vgm"));
            if (session == null) return 0;
            short[] audio = new short[4096]; long movement = 0;
            for (int i = 0; i < 8 && !session.Driver.Stopped; i++)
            {
                int n = session.RenderSamplesWithMasterVolume(audio, 0, audio.Length);
                if (i == 0 && !all) continue;       // the note's start is a step even for a constant
                for (int k = 2; k < n; k++) movement += Math.Abs(audio[k] - audio[k - 2]);
            }
            return movement;
        }
        finally { Directory.Delete(folder, true); }
    }
}
