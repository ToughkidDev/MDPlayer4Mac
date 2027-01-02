# MDPlayer4Mac Muco native core

MDPlayer4Mac owns this managed C# compiler and musical sequencer. The project
builds independently of the MSX toolchain, MDPlayerCore and MDSound. It has no
MSX CPU, COM/overlay loader, mapper, Python, game ROM or disk dependency. The
host supplies companion assets, synthesis and the audio sample clock.

`NativeMucCompiler.Compile` compiles MUC in memory. `NativeMucomSession` supplies
ordered `NativeChipWrite` events through `AdvanceSample`, with isolated song
state, status, loop count, diagnostics and explicit stop/disposal. Asset streams
are disposed by the compiler/driver. No fallback to expanded register timelines
is used. Existing public `MsxMubProfile`/`MsxSoundMapper` types remain available.

## Formats and channels

* Existing `msPb0100`–`0102`, raw transports and old SCC5 MML retain their paths.
* `msPb0103`–`010A` contain bounded PN1–PN6 musical objects. The core reads and
  sequences notes, shared phrases/resources, repeats and effects directly.
* PSG: `MSXD`, `MSXE`, `MSXF`; SCC+: `SCCA`–`SCCE`; OPLL melodies:
  `MSXA/B/C/H/I/J`, rhythm: `MSXG`. Shared definitions use `PSGS/SCCS/OPLS`.
* Ordinary OPNA `A`–`K` can play alongside these parts. Its MML and managed
  MUCOM compiler/driver remain unchanged. Extra OPNA/OPNB/OPM groups are reserved
  by the packed mixed container and rejected if they contain music.

No `#msx compact` switch is required. An explicit `?XU` selects compact length
units for its MSX channel; ordinary MUC lengths and native extensions can coexist.
An ordinary MSX row without new extensions retains the previous compiler path.

## MSX commands

The two-letter `?` names are accepted together with existing single-letter `?`
and historical `@` aliases. Numeric `@N` keeps its existing voice meaning. These
extensions do not rename or reinterpret OPNA commands. Channel restrictions and
operand limits are checked; unsupported commands produce diagnostics.

| Commands | Musical function |
|---|---|
| `?EP`, `?EA`, `?ET`, `?EN`, `?EL` | Envelope profiles, attack, initial target, onset attenuation, floor |
| `?DB`, `?DW`, `?DR`, `?DS` | Legacy/signed detune, disable, byte/word sweep |
| `?MV`, `?MW`, `?QR`, `?QP` | Vibrato/table pitch program, delay, gate controls |
| `?NP`, `?GS`, `?GH`, `?GL` | Shared PSG noise policy, shape restart, independent period bytes |
| `?WD`, `?WS`, `?WM`, `?WP` | SCC waves, aliases/SCWD bank import, morph, sharing policy |
| `?WI`, `?WF`, `?WE` | Iterative interpolation, policy flags, envelope-phase waves |
| `?IR`, `?IU`, `?IT`, `?IS`, `?ID`, `?IB` | OPLL ROM/custom voices, drum setup, sustain and drum hits |
| `?FD`, `?FC`, `?FR`, `?FJ`, `?FB` | Shared phrase definitions, calls, returns, jumps, repeats |
| `?XD`, `?XM`, `?XI`, `?XS`, `?XP`, `?XT`, `?XU` | Shared effects and compact musical streams |
| `?KT`, `?IM` | Pitch-table and instrument-program selection with per-note latching |
| `?XH`, `?XC`, `?XR`, `?VF` | Effect hold, cancel/group end, restart and global fade |

Global resources use `?WDn={32 signed samples}`, `?WSlocal,bank,1` with
`#sccvoice`, `?IUn={8 OPLL bytes}`, `?ITn={6 drum bytes}`, and `?KTn`/`?IMn`
word tables. `?IR`/`?IU` explicit selection is used on ordinary OPLL MUC rows;
compact OPLL also retains its historical numeric `@N` instrument encoding.
PSG hardware-envelope shape writes and repeated SCC gate/wave transactions are
events: adapters must preserve them even when values repeat.

## Validation boundary

The current compatibility baseline is MucoMSX v1.6.0 (msPb0100–010A,
PN1–PN6, with PN5/PN6 both in 0109 or mixed 010A). The app's About page names
this baseline separately from its published MDPlayer4Mac version.

The v1.6.0 check uses all 1,598 MUC files in
[MUCOMSX Samples/Muc at 9e5e462](https://github.com/ToughkidDev/MUCOMSX/tree/9e5e462/Samples/Muc).
Both the application compiler and the standalone native compiler match the
MSX `MUC2MUB /P` output byte for byte (192 MUB8, 637 muPb, 769 msPb).
The reference uses the same adjacent voice and PCM banks.

To repeat the comparison, mirror the sample tree in a separate directory.
Use each source's original basename with the extension `.MUB` for the MSX
output. The command emits one JSON object per song, including the three
SHA-256 hashes. A missing input, error or mismatch fails the check.

```sh
dotnet build macos/MsxPlaybackTests -c Release
dotnet run --project macos/MsxPlaybackTests -c Release --no-build -- --mub-parity /path/to/Samples/Muc /path/to/msx-mubs > parity.jsonl
```

The FM3 directory, initial tempo and loop offsets follow MUC2MUB. A
portamento length after the braces works within a macro. Ties to the
starting note merge when the next note follows directly. If MT remains
active at a loop boundary, the LFO still changes total level while the
slide writes pitch. Packed scores retain PCM and descriptive tags. A
leading SSG tempo in classic mode can share the header timer. Extended
commands and explicit register writes retain their timed events.

For MucoMSX v1.6.0 playback, the first FM chord waits for the initial
pitch and LFO writes. Slides use integer interpolation through each
semitone. Packed SCC+ setup loads E through A with the volumes muted
before enabling all five gates.

On a packed score the route jump policy follows `native_loop.asm`.
A one-shot route holds back the pass counter until it ends. Once it
ends, a still-running OPNA sequence can report its own loops. The
counter reports the musical boundary to the host, which can still
request unlimited playback. For the equivalent of `MUBPLAY /L2`,
observe the second completed pass or a natural end. A block delivered
to an audio callback can contain frames beyond that boundary.

An earlier synchronization campaign used 743 supplied MUCs and two synthetic mixed
controls. It checks compiler bytes, ordered chip events, natural end or an
explicit 6,000-tick bound, including gates, shape restarts and the independent
fifth SCC+ wave. Engine tests cover mixed playback, old MUC/MUB compatibility,
stop and error/restart. These are software comparisons, not full human
listening, complete original-game equivalence or an MSX hardware deadline
claim. Quarth 14 and TwinBee 16 retain their prior conversion limits.

```sh
dotnet run --project macos/MucoNativeTests -c Release -- macos/EngineSmokeTest/testdata/msx
dotnet run --project macos/MsxPlaybackTests -c Release
```

Trace probes are test-only entry points. The shipped core does not access the
reference toolchain or test captures. A successful build alone is not playback
qualification. Keep the UI, harness and native-core DLLs from one coherent build.

### Original-driver OPLL and PSG controls (PN6)

Compact OPLL melodies can select a twelve-entry ?KTid[,start] F-number window
(1..1023), with ?KT- restoring the ordinary table. Values at least 512 advance
the block after halving the F-number. PSG/SCC KT semantics are unchanged.
?QPvalue,1 starts fresh gate arithmetic for each OPLL note; mode 0 retains the
old accumulated counter. One-operand QP keeps the selected mode.

On MSXG, ?ITid,bias adds 0..15 to high-hat attenuation while preserving the
six-byte resource and existing one-operand default. ?ID-,length commits any
pending kit/volume and disables rhythm during the rest; numeric masks stay 0..31.
?XT0 clears saved OPLL type state and requires ?XT1 before pitched notes.

?QE0/1/2 is a new OPLL end-policy family: ordinary key-off (default), a keyed
frequency-zero end preserving the instrument (melody only), or final physical
state hold. Explicit stop/disposal silences the session. ?NP-,3 selects
one shared last-writer PSG noise latch without changing policies 0..2.

Declare global resources before musical channel rows. Existing supported
@/? aliases and OPNA syntax retain their paths. The MDPlayer core remains
an independent managed implementation; these controls require no MSX runtime,
ROM, disk, Python process or CPU emulator at playback.

`SCCE ?WG15` enables the explicit song-wide static-upload sample/gate policy; `?WG-` disables it. Only compact SCC routes with WP0 accept it. Default playback, OPNA syntax and existing aliases retain their semantics. Each static upload writes zero and then the shared gate mask to the chosen physical sample, without changing the real gate latch or logical voice resources. WM dynamic writes skip this policy. New playback instances reset it.

### MucoMSX 2026-11-18 synchronization

MUC output follows the MucoMSX toolchain of 2026-11-18 (MSX-DOS2 build of the
v1.5 line with the `#pcm` rules of 2026-11-17). Of 1,955 test MUCs, the 1,953
MucoMSX compiles give the same MUB bytes as `MUC2MUB /P`, and the two it refuses
are refused with its codes.

`#pcm` rules (`MucoMsxSourceRules`):

* code 20: the K part has a note but the header has no `#pcm` tag. MucoMSX
  finds this at the end of the compile, so the message has no line
  (`Error, line unknown (code 20): K part needs a #pcm tag`). A K part with
  rests and controls only is accepted.
* A `#pcm` tag without a name selects `MUCOMPCM.BIN`; when that file is missing
  the source is refused with code 19, like any named file.
* Without a `#pcm` tag `MUCOMPCM.BIN` is never opened.
* The PCM file is attached to the MUB only when the K part has a note (an `@n`
  alone does not attach it). MDPlayer4Mac always attaches it then, which is
  `MUC2MUB /P`; MUC2MUB without `/P` leaves it out of the file.
* A MUB without embedded PCM whose tag block has a `#pcm` row without a name
  reads `MUCOMPCM.BIN` from the MUB's folder. When the `#pcm` file of such a MUB
  is missing, the song plays without PCM as before and the session carries a
  notice (`MusicEngineSession.Notice`, shown in the status line), as MUBPLAY
  prints "PCM file not found".
* Companion files (`#pcm`, `#voice`, ...) that are not in the folder under the
  exact name are looked up in any letter case and then under the name cut to
  8.3, which is how MucoMSX opens a long name the folder does not have. The
  driver's own default banks of OPNA #2 and the YM2610s (`mucompcm_2nd.bin`,
  `mucompcm_3rd_B.bin`, ...) are looked up in any letter case only: cut to 8.3
  they would all read `MUCOMPCM.BIN`, the first OPNA's bank (v0.3.3).

Output corrections found by comparing the larger test set:

* A score without any `t`/`T` gets Timer-B 225: the header tempo of a MUB8, the
  `FA 26 n` at the head of part A of a muPb. It was 0.
* In a mixed score, a `t`/`T` on an MSX-group row (`MSXA`...) is written as on
  the first OPNA, which owns the only tempo timer: `FA 26 n` on FM-type tracks,
  `FF F7 00 00 26 n` on the SSG tracks. It was `FF F7 01 00 26 n`.
* In a packed mixed score (msPb0104/0106/0108/010A) the OPNA rows keep their
  own tempo commands (`FA 26 n`); the `FA 26 n` in front of the packed object is
  the last tempo of the OPNA rows, or 225 when they have none.
* A track row that calls macros nested more than four deep makes the score
  extended (muPb), as in MucoMSX. Nine or more deep is refused with code 16
  (`Invalid macro definition`) on the first such row in the file.
  A number shift (`**n`) and a macro above 255 that a part plays make it extended
  too. The depth is that of the macros the shifted numbers come to; a shift holds
  on the part's later rows and after the macro it is in.
* A `:` on a row of A–K or of a plain score's MSX parts skips the rest of that row; the
  part goes on with its next row. In a macro it skips the rest of the macro. `!` ends the
  part. With an `L` before the `!` it goes round from there, and stops without one.
* A `<` at `o1` and a `>` at `o8` change nothing on those rows. In a slide (`{c<c}`) the
  octave goes on past them, to the notes of the other end, till an `o`.
* A `&` right before a macro's `}` leaves no tie, whatever stands before it.
* A part whose compiled data is over 65,535 bytes is an error (E0700) that names the part
  and the place where it goes over. It used to lose its sound without a word.
* An MSX-grammar score (the packed path) that does not fit one input window of
  the MucoMSX loader is refused with code 9. The loader reads 128-byte records
  and ends a window after the last CR/LF of the record that brings it to 15,000
  bytes, so the largest accepted source is 14,976 bytes; `SourceWindows`
  reproduces this. Any other error of the MSX grammar is reported with
  MucoMSX's code 9 line followed by the reason found here.

Not changed: the sequencers. A missing `#voice` file is still an error here;
MucoMSX prints `Warning: voice not found:` and compiles the source without
those voices.

### MucoMSX 2026-11-13 synchronization

Playback follows the MucoMSX players of 2026-11-13 in three more places:

* A MUB without embedded PCM reads the file its `#pcm` tag names from the
  MUB's own folder. When that file is missing too, the song sends no ADPCM-B
  register write and every other channel plays as before. `mucompcm.bin` is no
  longer looked up for a MUB without a `#pcm` tag.
* An SCC part writes its volume at the `v` command itself (the envelope level
  it has now, scaled by the new volume). OPNA SSG parts keep MUCOM88's timing,
  where the next note or envelope tick writes it.
* An FM software-LFO or portamento step, and the FM3 SE-mode slot detune,
  check the octave only on the side the step moves to (`AddFmPitchDelta`,
  MucoMSX's `FM3_AddDetune` + `FM3_LFOBoundary`). mucomDotNET's `GetFnum`
  checked both sides on every step.

MucoMSX changed on its side as well: the software LFO of an SSG or SCC part
now runs on across tied notes, as it already did here. The sequencer's write
trace changes in the 210 msPb0102 test songs and in no other (867 further
MSX-format songs, 417 MUB8 songs). In those 210 the SCC volume, the order of
SCC volume changes inside a tick and the FM pitch now match MucoMSX tick by
tick (3,000 ticks). The native streams of msPb0103-0109 scores are not touched
by these changes.

### MucoMSX 2026-11-10 synchronization

MUC output follows the MucoMSX toolchain of 2026-11-10; all 1,458 test MUCs
compile to the same MUB bytes as its muc2mub. Sources MucoMSX refuses before
compiling are refused with its code and message (`MucoMsxSourceRules`):

* code 19: a header `#pcm` tag names a PCM file that does not exist (also a
  name with `?` or `*`). Since 2026-11-18 an empty value means `MUCOMPCM.BIN`
  (see above).
* code 17: a physical row longer than 1023 bytes. muc2mub checks this in its
  legacy grammar only, so packed MSX scores (PSGS/OPLS rows, MSX/SCC rows with
  `?`/`@` commands) are not checked here either.

Playback in the mucomDotNET driver follows MucoMSX's MUBPLAY: each chip keeps
its own FM pan/LFO bytes (`(FMPORT + channel) * 10 + page`; one shared table
let an MSX-MUSIC score's second FM chip overwrite OPNA pans after `H`), an
ordinary FM note adds its detune to the 16-bit block/F-number value as
MUCOM88 v1.7 does (FM3 extended slots keep mucomDotNET's octave carry, as
MucoMSX does), and an SSG part takes its last software-LFO step on the tick it
ends. Tick-by-tick chip output of the 1,458 songs (3,600 ticks) now matches
MucoMSX except for start-up initialization writes in 265 songs.

### MucoMSX 2026-10-26 synchronization

The native core accepts the current toolchain's musical msPb profiles through
010A, including PN6 and `?WG`. New two-letter commands retain existing `?`/`@`
aliases; OPNA MML remains on its established managed compiler/driver path.
The About page displays the compatibility date independently of app version.

Compact byte sweeps now rearm on the next duration boundary. Ordinary PSG `w`
writes the shared noise latch; `?NP` retains explicit ownership policies. A rest
after `?IM- ?XC` releases cancelled program ownership while preserving native
pitch phases. These distinctions are covered by regression cases.

For mixed MUC, braced FM definitions (`@N:{38 parameters}` and
`@%N:{25 bytes}`) are converted in memory to the managed compiler's existing
fixed-column voice format. Existing fixed-column definitions and external banks
retain their paths. A missing referenced FM voice still fails compilation; no
empty default bank is substituted. OPLL projection shares the same packing.
The on-disk MUC is not rewritten.

This macOS implementation has no MSX CPU, ROM, COM, mapper or external toolchain
process dependency during playback. See MucoNative/README.md and the native
regression executable for the validation boundary.

Compact channel routes are also established when shared phrase definitions
precede their main notes in a mixed ordinary/compact source. Definition-only
rows remain silent; a real following main stream must not become an empty route.

### Compact-row authoring fixes

Compiled scores that were accepted before are unchanged byte for byte (the 38 chip
extension MUCs of MUCOMSX's Samples compile to the same objects). Fixed playback:

* `?FB0 … ?FBn` now repeats on OPLL melody and `MSXG` routes; the OPLL player
  stopped at the loop mark (opcode `DE`) the compiler emitted.
* A rest on a `?XT4` effect track waits instead of stopping playback, and a rest
  on an `MSXG` `?XT64` track hits nothing instead of mask 12 (snare and tom).
* `?ID` hits apply a pending `?IT` kit, rhythm volume and `?IB`, as note hits do.
* A wave morph whose stride runs past the last wave wraps to the first wave
  instead of stopping playback.

Newly accepted source (previously compile errors):

* Compact rows take `|`, `[ ]n` (two levels, also across lines; labelled repeats)
  and `L` (the closing `!` jumps back to it). `/` is refused with a hint.
* Compact OPLL rows take `?IRn` (as `@n`) and `?IUn` (custom patch n).
* Songs whose compact rows are all PSG need no `?WD`; a silent wave 0 is added.
  A compact SCC row without waves names `?WD` in its error.
* Messages name the two-letter commands (`?IR`, `?WM` …) instead of internal letters.

`macos/MucoNativeTests/CompactRowTests.cs` covers these cases.
