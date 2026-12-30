# MUCOM compiler overlay

`muc88.cs` derives from kuma4649/mucomDotNET f040376 (GPL-3.0); see
`../ThirdParty/mucomDotNET/LICENSE.txt`. So does `expand.cs`. All remaining sources/resources are linked
from that pinned submodule without modification.

Two conditions in SOU1/SOD1 now require `CHCHK() == ChannelType.ADPCM` for
`#PCMInvert`. Upstream applied it to every part, despite the documented PCM-only
meaning. Global `#invert` behavior remains unchanged. Tests compare music data
rather than tag bytes and verify both K inversion and D isolation.

Rebase this file together with the driver overlay when changing the submodule.

Upstream's warning W0408 (a carrier's TL is not 0) is left out. Without
`#CarrierCorrection Yes` the driver sets every carrier's level from `v`, as
MUCOM88 does, so that TL is never heard; with it there was no warning.

`expand.cs` is the same source with one change: the search for an FM voice
(`FVTEXT`) passes over `  @Wn` waveform definitions. Upstream reads them as
voice 0, so a waveform above `  @0` took its place (with warning W0409).

The 2026-10-13 Work comparison also fixes `pm1 p4..p6`: every selected
drum's expanded F8 command now carries its own validated wait operand.
Omitted waits use the current default length; a single trailing operand
previously made playback decode later pan commands as long notes.
Tests compare 768 combinations against independently expanded packed-pan
source and require equal MUC/toolchain-MUB duration for RhythmMute fixtures.
