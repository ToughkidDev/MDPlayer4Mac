# MUCOM compiler overlay

`muc88.cs` derives from kuma4649/mucomDotNET f040376 (GPL-3.0); see
`../ThirdParty/mucomDotNET/LICENSE.txt`. So does `expand.cs`. All remaining sources/resources are linked
from that pinned submodule without modification.

The `<` and `>` of the parts (`OctaveStep`) now require `CHCHK() == ChannelType.ADPCM` for
`#PCMInvert`. Upstream applied it to every part, despite the documented PCM-only
meaning. Global `#invert` behavior remains unchanged. Tests compare music data
rather than tag bytes and verify both K inversion and D isolation.

Rebase this file together with the driver overlay when changing the submodule.

Upstream's warning W0408 (a carrier's TL is not 0) is left out. Without
`#CarrierCorrection Yes` the driver sets every carrier's level from `v`, as
MUCOM88 does, so that TL is never heard; with it there was no warning.

Upstream makes a new list of warnings for each part (`INIT`), so all but the
last part's were lost. The list is kept here, and the warnings are those of
something that is heard: W0411 (K part) is of v246 and up, which are silent,
not of v242 to v245; W0406 only of the two-value `y` on an SSG part, which the
driver takes for `E`; W0412 only of a `t` on an SSG part after its start; W0401
of `r&` but not of `r^4`, which is right. W0407 (`p` on an SSG part) and W0410
(voices 0 and 1) are left out.

A macro call that is met inside itself is an error. Upstream reads a macro on into
the rows below it when an `o`, `v` or `#` before its `}` takes the `}` away or a `;`
hides it. A call from below the macro then comes again and again, and the compiler
took memory without end. A macro that calls itself over `**n` did the same. The
output of every score that has an end is unchanged.

`:` skips the rest of its row, as in MucoMSX; the later rows of the part go on. In a
macro it ends the macro, and the row goes on behind the call. Upstream ends the part
at a `:`, as at a `!`.

Three more rules are MucoMSX's. A part with an `L` goes round from it, also where a
`!` ends the part; upstream takes the `L` away. A `<` at `o1` and a `>` at `o8` change
nothing (upstream: an error). In a slide (`{c<c}`) nothing stops them: the octave goes
on below `o1`, where the notes are those of `o8` down, and above `o8`, till an `o`.
A `&` right before a macro's `}` leaves no tie, whatever stands before it (`{r&}`).

A part whose data is over 65,535 bytes is an error (E0700), for every part and at the
row and column where it goes over. Upstream checks the last part only when the song has
no pages, so a longer part was compiled without a word and had no sound.

`expand.cs` is the same source with two changes. The search for an FM voice
(`FVTEXT`) passes over `  @Wn` waveform definitions. Upstream reads them as
voice 0, so a waveform above `  @0` took its place (with warning W0409).
Its warnings gave the row counted from 0; it is from 1, as in every other
message, and `  @W` without a number says so (upstream has no text for it).

The 2026-10-13 Work comparison also fixes `pm1 p4..p6`: every selected
drum's expanded F8 command now carries its own validated wait operand.
Omitted waits use the current default length; a single trailing operand
previously made playback decode later pan commands as long notes.
Tests compare 768 combinations against independently expanded packed-pan
source and require equal MUC/toolchain-MUB duration for RhythmMute fixtures.
