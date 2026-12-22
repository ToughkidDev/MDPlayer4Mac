namespace MDPlayer.MucoNative;

internal sealed partial class PackedMusicPlayer
{
    // MucoMSX v1.6 native_loop.asm counts route closures, not repeats of the
    // synthesizer state. A sustained note, effect phase or volume table can
    // outlive the score's loop. A call or finite repeat is not a closure.
    private long musicalLoops;

    private void TrackJump(Channel channel, int opcode, int target)
    {
        if (channel.Auxiliary || target == opcode + 3) return;

        // Before the first branch the stretch starts at the nearest route
        // header below the opcode. PN and OPLL use separate address windows.
        if (channel.StretchStart < 0)
        {
            int first = channel.Index < 8 ? 0 : 8;
            int end = first == 0 ? 8 : score.Routes.Length;
            for (int i = first; i < end; i++)
            {
                int route = score.Routes[i];
                if (route <= opcode && route > channel.StretchStart)
                    channel.StretchStart = route;
            }
        }
        if (channel.StretchStart >= 0 && target >= channel.StretchStart && target <= opcode)
        {
            channel.Loops++;
            return;
        }

        // A transfer to another phrase can be the introduction. Returning
        // to this same jump proves that the first two passes have completed.
        channel.StretchStart = target;
        if (channel.LastJump == opcode)
            channel.Loops += channel.Loops == 0 ? 2 : 1;
        channel.LastJump = opcode;
    }

    private void TrackCycle()
    {
        // NL_Tick checks after all routes have advanced, including one-shot
        // tails. Report the passes common to all live parts without stopping
        // unlimited playback or waiting for the LCM of independent lengths.
        long count = long.MaxValue;
        foreach (var channel in channels)
        {
            if (!channel.Active) continue;
            if (channel.Loops == 0) return;
            count = Math.Min(count, channel.Loops);
        }
        if (count != long.MaxValue) musicalLoops = count;
    }
}
