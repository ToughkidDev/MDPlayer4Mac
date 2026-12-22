internal static class SccClockTests
{
    internal static void Run(Action<bool, string> check)
    {
        const int clock = 1_789_773, period = 678, count = 10081;
        var chip = new MDSound.K051649();
        int[][] buffer = { new int[1], new int[1] };
        void Frequency(int part, int value)
        {
            chip.Write(0, 0, 2, part);
            chip.Write(0, 0, 3, value);
        }
        void Advance(int n)
        {
            for (int i = 0; i < n; i++) chip.Update(0, buffer, 1);
        }

        int rate = (int)chip.Start(0, 44100, clock, "mucom-exact-clock");
        chip.Reset(0);
        var voice = chip.GetK051649_State(0).channel_list[0];
        ulong Phase(int n) => ((ulong)n * 2 * clock << 16) / ((ulong)rate * (period + 1));
        Frequency(0, period & 255);
        Frequency(1, period >> 8);
        Advance(count);
        check(voice.counter == Phase(count), "SCC counter lost a fractional clock remainder.");

        // A period write drops the fraction while retaining the waveform position.
        Frequency(0, period & 255);
        Advance(count);
        check(voice.counter == (Phase(count) & 0xffff0000) + Phase(count),
            "SCC period write retained a fractional clock remainder.");
        chip.Reset(0);
        Frequency(0, period & 255);
        Frequency(1, period >> 8);
        Advance(count);
        check(voice.counter == Phase(count), "SCC phase leaked through reset.");

        // Starting the same instrument without a MUCOM option keeps legacy timing.
        chip.Start(0, 44100, clock);
        chip.Reset(0);
        Frequency(0, period & 255);
        Frequency(1, period >> 8);
        Advance(count);
        int legacy = (int)(((long)clock << 16) / (float)((period + 1) * 16 * (rate / 32)) + 0.5);
        check(voice.counter == (ulong)count * (uint)legacy && voice.counter != Phase(count),
            "SCC clock selection leaked into a host without the MUCOM option.");
    }
}
