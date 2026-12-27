# MucoOpl4

MUCPlayground's OPL4 MML compiler, `#opl4` converter and stream MUB (`msPs`) reader, built as
`MDPlayer.MucoOpl4.dll` for this player.

- `Engine/*.cs` are the files of `MUCPlayground/src/Engine` in
  [MUCOMSX](https://github.com/ToughkidDev/MUCOMSX), unchanged. `MucomDotNETShim.cs` is left out: the
  player has its own `MucomDotNET`. Change them there and copy them here, so that a song compiles
  and plays the same in both.
- `OutsideSamples.cs` is this project's own: the C# counterpart of MUCPlayground's `mub-outside.js`,
  which puts the samples of a `.o4w` package or a `#pcm` bank back into a MUB saved without them.
- `Assets/opl4-gm-free.rom` is `MUCPlayground/opl4/opl4-gm-free.rom`, heard in place of the OPL4's
  sample ROM when the user has no `yrw801.rom`. Its samples come from the FluidR3Mono GM SoundFont
  (MIT, `licenses/FluidR3Mono-MIT.txt`); its wave numbers and envelopes follow the instrument table of
  Linux's OPL4 driver (BSD, `licenses/yrw801-table-BSD.txt`). It holds no Yamaha data.

The engine's idle hooks (`Idle` in `NativeMucomSession.cs`, `MucomDriver/driver.cs` and `music2.cs`)
let it skip the samples in which a driver does nothing. They do not change what the drivers play.

The formats are described in MUCOMSX's `docs/OPL4_MML.TXT`, `OPL4_STREAM_MUB.TXT` and
`MUCOMSX_STREAM_MUB.TXT`. `MDPlayerCore/Driver/MUCOM/MucoStream.cs` connects this project to the chips.
