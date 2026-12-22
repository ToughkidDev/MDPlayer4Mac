using System.Text;
using MDPlayer;
using MDPlayer.Driver.MUCOM;

internal static class MucomPassLimitTests
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (string score in new[]
        {
            "A t198 o4 L c%6 d%6\n",
            "A t198 o4 L c%6 d%6\nMSXD ?EP- v12 o4 c%2\n",
            "MSXD ?EP- v12 o4 L c%2 d%2\nMSXE ?EP- v12 o4 L e%3 f%3\n",
            "A t198 o4 c%6 d%6\n",
            "A t198 o4 c%6 d%6\nMSXD ?EP- v12 o4 c%2\n"
        })
        {
            bool loops = score.Contains(" L ");
            byte[] source = Encoding.ASCII.GetBytes(score);
            byte[] mub = MucomDotNET.CompileMuc(source, "passes.muc", out string error);
            check(mub != null, $"Pass test fixture: {error}");
            foreach (bool compiled in new[] { false, true })
            {
                MusicEngineSession Load() => MusicEngine.Load(compiled ? mub! : source,
                    compiled ? "passes.mub" : "passes.muc") ?? throw new Exception(MusicEngine.LastLoadError);
                var session = Load();
                var driver = (MucomDotNET)session.Driver;
                var buffer = new short[128];
                void RenderUntil(uint passes)
                {
                    for (int i = 0; i < 4000 && !driver.Stopped && driver.vgmCurLoop < passes; i++)
                        session.RenderSamples(buffer, 0, buffer.Length);
                    check(driver.PlaybackError == "", driver.PlaybackError);
                }
                check(driver.PassLimit == 0, "Standalone playback must default to unlimited loops.");
                driver.PassLimit = 2;
                RenderUntil(3);
                check(driver.Stopped && driver.vgmCurLoop == (loops ? 2 : 0), $"Unexpected /L2 end: {score}");
                long end = driver.vgmFrameCounter;
                session.RenderSamples(buffer, 0, buffer.Length);
                check(driver.vgmFrameCounter == end, "Stopped playback advanced.");
                session = Load();
                driver = (MucomDotNET)session.Driver;
                RenderUntil(3);
                if (!loops)
                {
                    check(driver.Stopped && driver.vgmFrameCounter == end, "A one-shot was cut short or restarted.");
                    continue;
                }
                check(!driver.Stopped && driver.vgmCurLoop == 3, "Unlimited playback stopped at /L2.");
                driver.PassLimit = 2;
                session.RenderSamples(buffer, 0, buffer.Length);
                check(!driver.Stopped, "Disabling repeat stopped mid-phrase.");
                RenderUntil(5);
                check(driver.Stopped && driver.vgmCurLoop == 4, "Missed the next pass boundary.");
                session = Load();
                driver = (MucomDotNET)session.Driver;
                driver.PassLimit = 2;
                RenderUntil(1);
                driver.PassLimit = 0;
                RenderUntil(3);
                check(!driver.Stopped && driver.vgmCurLoop == 3, "Enabling repeat retained the old limit.");
            }
        }
        // A loops at ticks 9, 17 and 25. B joins at tick 21 and loops
        // again at 23. The two earlier A wraps belong to the first pass.
        long EndFrame(string music)
        {
            var playback = MusicEngine.Load(Encoding.ASCII.GetBytes(music), "phases.muc")
                ?? throw new Exception(MusicEngine.LastLoadError);
            var driver = (MucomDotNET)playback.Driver;
            driver.PassLimit = 2;
            var buffer = new short[128];
            for (int i = 0; i < 4000 && !driver.Stopped; i++)
                playback.RenderSamples(buffer, 0, buffer.Length);
            check(driver.Stopped && driver.PlaybackError == "", "Phase test failed to finish.");
            return driver.vgmFrameCounter;
        }
        long reference = EndFrame("A t198 o4 c%24\nB o4 d%24\n");
        foreach (string second in new[] { "B", "D" })
        {
            string staggered = $"A t198 o4 L c%8\n{second} o4 r%18 L d%2\n";
            check(EndFrame(staggered) == reference, $"Page {second} reused a previous pass.");
        }

        Console.WriteLine("PASS MUC/MUB pass limit, live repeat changes and one-shot endings");
    }
}
