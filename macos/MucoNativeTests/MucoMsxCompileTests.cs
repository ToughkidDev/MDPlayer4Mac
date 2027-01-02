using System.Text;
using MDPlayer.MucoNative;

// MUC output follows the MucoMSX toolchain (muc2mub), the reference compiler:
// output mode and MUB layout, the column-1 track rule, rest merging and ties.
internal static class MucoMsxCompileTests
{
    internal static void Run(Action<bool,string> check)
    {
        byte[] Compile(string score)=>NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(score),_=>null);
        bool Same(string a,string b)=>Compile(a).SequenceEqual(Compile(b));
        bool HasText(byte[] data,string text)=>Encoding.ASCII.GetString(data).Contains(text,StringComparison.Ordinal);

        // A classic score is a MUCOM88 v1.7 MUB8 played in classic mode: no #driver tag.
        byte[] classic=Compile("#title classic\nA t200 o4 l8 cdef\nD t200 o4 c4\n");
        check(Encoding.ASCII.GetString(classic,0,4)=="MUB8","Classic score is not MUB8.");
        check(!HasText(classic,"#driver"),"Classic score was written in mucomDotNET mode.");
        // An explicit driver tag, or a MucoMSX extension, keeps mucomDotNET mode.
        check(HasText(Compile("#driver mucomDotNET\nA t200 o4 c4\n"),"#driver mucomDotNET"),"Explicit #driver tag lost.");
        check(HasText(Compile("A t200 o4 {cg}4\n"),"#driver mucomDotNET"),"Pitched portamento is not mucomDotNET mode.");
        check(HasText(Compile("A0 t200 o4 c4\n"),"#driver mucomDotNET"),"Page digit is not mucomDotNET mode.");

        // The directory depends on declared pages, including page zero.
        byte[] fm3 = Compile("A t197 L c4\nC0 o4 c4\nC1 o4 d4\n");
        check(BitConverter.ToUInt16(fm3,12)==20 && fm3[163]==1 && fm3[165]==10,"FM3 page directory");
        check(fm3.AsSpan(386,3).SequenceEqual(new byte[]{0xfa,0x26,197}) && fm3[389]!=0xfa,"Duplicate compact Timer B prefix");
        byte[] wide = Compile("A0 t197 L c4\nC0 c4\n");
        check(BitConverter.ToUInt16(wide,12)==110 && wide[163]==10,"A0 must use the wide directory");
        check(wide.AsSpan(1106,6).SequenceEqual(new byte[]{0xfa,0x26,197,0xfa,0x26,197}),"Wide Timer B prefix");
        check(BitConverter.ToUInt16(Compile("A0 c4\nL c4\n"),12)==550,"Second OPNA lost in repacking");
        const string slides = "#driver mucomDotNET\nA ; header ends\n#*1{{g+f}%3&{fc}%5d}\n#*2{*1 e}\nD C128 t197 l16 o4 *2 g4\n";
        check(Same(slides,slides.Replace("{g+f}%3&{fc}%5","{g+%3f}&{f%5c}")),"Slide lengths inside nested macros");
        const string header = "#*1{{cf}%3d}\n";
        check(HasText(Compile("#driver mucomDotNET\n"+header+"A t197 l16 o4 *1\n"),"#*1{{cf}%3d}\r\n"),"Saved macro text changed during normalization");
        byte[] quoted = Encoding.ASCII.GetBytes("#*1{@\"{ab}4\" {cd}%3v10} ; {ef}%4");
        MucSourceNormalization.MovePortamentoLengths(quoted);
        check(Encoding.ASCII.GetString(quoted)=="#*1{@\"{ab}4\" {c%3d}v10} ; {ef}%4","Quoted names and comments in macros");

        // Column-1 rule: an indented track label is not a track row and is ignored;
        // an indented header comment does not become music.
        check(Same("A t200 o4 c4\n G o4 c4\n","A t200 o4 c4\n"),"Indented track row was compiled.");
        check(Same("#title x\n   note text\nA t200 o4 c4\n","#title x\nA t200 o4 c4\n"),"Indented text line was compiled.");

        // Rests merge only when they follow each other directly.
        check(Same("A t200 l8 r r\n","A t200 l8 r4\n"),"Adjacent rests were not merged.");
        check(!Same("A t200 l8 r %16 r\n","A t200 l8 r4\n"),"Rests separated by a command were merged.");
        check(!Same("A t200 l8 r\nA r\n","A t200 l8 r4\n"),"Rests on separate rows were merged.");

        // A tie continues into the next row; a command between tie and note ends the
        // merge (the notes stay joined by FD), except the direct count %.
        check(Same("A t200 o4 c4&\nA c4\n","A t200 o4 c4&c4\n"),"Tie across rows was not merged.");
        check(!Same("A t200 o4 c4&l4c\n","A t200 o4 c4&c4\n"),"Tie through a command was merged.");
        check(Same("A t200 o4 c4&%32c\n","A t200 o4 c4&c4\n"),"Direct count % ended the tie.");
        // MUC2MUB 1.6.0 keeps the three-tick slide but combines the note
        // lengths for a direct tie to its starting pitch. An intervening
        // command or a different pitch still needs a separate FD event.
        check(Compile("A t200 o4 {ff+}%3&f%9\n").AsSpan().IndexOf(new byte[]{0xff,0xf9,0x35,0x36,3,0,12,0x35})>=0,"A direct tie to the starting pitch did not merge.");
        check(Compile("A t200 o4 {ff+}%3&o4f%9\n").AsSpan().IndexOf(new byte[]{0xff,0xf9,0x35,0x36,3,0,3,0x35,0xfd,9,0x35})>=0,"An octave command must prevent tie merging.");
        check(Compile("A t200 o4 {ff+}%3&f+%9\n").AsSpan().IndexOf(new byte[]{0xff,0xf9,0x35,0x36,3,0,3,0x35,0xfd,9,0x36})>=0,"A slide tied on to its last note changed.");
        // MucoMSX layout: classic MUB8 keeps jump line 0, the final SSG-count byte and
        // MucoMSX's tag block; an extended score is muPb0100 with the tempo at A's head.
        byte[] tagged=Compile("#title layout\n; note\nA t200 o4 c4\n");
        check(BitConverter.ToUInt16(tagged,0x1e)==0,"Classic jump line is not 0.");
        int dataSize=(int)BitConverter.ToUInt32(tagged,8),tagOffset=(int)BitConverter.ToUInt32(tagged,12);
        check(tagged[0x50+dataSize-1]==0 && tagOffset==0x50+dataSize,"Classic DATA lacks its final byte.");
        string tagText=Encoding.ASCII.GetString(tagged,tagOffset,(int)BitConverter.ToUInt32(tagged,16));
        check(tagText.StartsWith("#title layout\r\n\0#mucver 1.7d\r\n",StringComparison.Ordinal),"Classic tag block differs from MucoMSX.");
        byte[] mupb=Compile("#title x\n\nA t200 o4 {cg}4\n");
        check(Encoding.ASCII.GetString(mupb,0,8)=="muPb0100" && BitConverter.ToUInt16(mupb,12)==11,"Extended score is not an 11-page muPb0100.");
        check(Encoding.ASCII.GetString(mupb).Contains("#title x\r\n#driver mucomDotNET\r\n\0#mucver 1.7d",StringComparison.Ordinal),"muPb tag block differs from MucoMSX.");
        // Tag text is the '#' rows of the whole header (any length), without blank or
        // comment rows; an indented '#' row ends the header.
        string Header(string source)=>Encoding.ASCII.GetString(MucoMsxMubWriter.HeaderText(Encoding.ASCII.GetBytes(source)));
        check(Header("; c\r\n\r\n#title T\n  ;x\n\t\n#*1{c}\r\nA c\n#memo late\n")=="#title T\r\n#*1{c}\r\n","Blank or comment rows are in the tag text.");
        check(Header("#title T\n #memo X\n#memo Y\n")=="#title T\r\n","Indented # row did not end the header.");
        check(Header("#title end")=="#title end\r\n","Header at EOF lacks its CRLF.");
        string longHeader=string.Concat(Enumerable.Range(0,1100).Select(i=>$"#memo {i:00000} {new string('x',40)}\n"));
        check(Header(longHeader+"A c\n")==longHeader.Replace("\n","\r\n"),"Long header was cut.");
        // A tie still pending at the end of a macro body is dropped (no FD), as in MucoMSX.
        byte[] Data(byte[] mub)=>mub.AsSpan(BitConverter.ToInt32(mub,4),BitConverter.ToInt32(mub,8)).ToArray();
        check(Data(Compile("#*1{c4&}\nA t200 o4 *1 d4\n")).SequenceEqual(Data(Compile("#*1{c4}\nA t200 o4 *1 d4\n"))),"Tie at a macro end was kept.");
        check(!Data(Compile("#*1{c4& d4}\nA t200 o4 *1\n")).SequenceEqual(Data(Compile("#*1{c4 d4}\nA t200 o4 *1\n"))),"Tie inside a macro body was dropped.");
        // MucoMSX refuses a #pcm tag whose file is missing (code 19) and a row over 1023
        // bytes (code 17) before compiling.
        Stream Pcm(string name)=>name=="PCM.BIN"?new MemoryStream(new byte[]{0}):null;
        string Refused(string score,Func<string,Stream> asset=null)
        {
            try{ NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(score),asset??(_=>null)); return null; }
            catch(FormatException e){ return e.Message; }
        }
        check(Refused("#title t\n#pcm PCM.BIN\nA t200 o4 c4\n",Pcm)==null,"Existing #pcm file was refused.");
        string missing=Refused("#title t\n\n#pcm NONE.BIN\nA t200 o4 c4\n",Pcm);
        check(missing=="Error line 3 (code 19): PCM file in #pcm tag not found\n> #pcm NONE.BIN","Missing #pcm file was not code 19 on its row.");
        check(Refused("#PCM  none.bin ; x\nA t200 o4 c4\n")?.Contains("(code 19)")==true,"#PCM tag name is not case-insensitive.");
        check(Refused("#pcm P*.BIN\nA t200 o4 c4\n",_=>new MemoryStream(new byte[]{0}))?.Contains("(code 19)")==true,"Wildcard #pcm name was accepted.");
        // A voice number the #voice file does not reach is refused by name, not as an index
        // error: a file of 68 voices holds @0 to @67.
        Stream Voices(string name)=>name.Equals("V.DAT",StringComparison.OrdinalIgnoreCase)?new MemoryStream(Enumerable.Range(0,68*32).Select(i=>(byte)(i%32==9||i%32==10||i%32==11||i%32==12?31:0)).ToArray()):null;
        check(Refused("#voice V.DAT\nA t200 @67 o4 c4\n",Voices)==null,"The last voice of the voice file was refused.");
        string past=Refused("#voice V.DAT\nA t200 @68 o4 c4\n",Voices);
        check(past!=null && past.Contains("@68") && past.Contains("@0 to @67") && !past.Contains("outside the bounds"),"A voice past the end of the voice file was not refused by name: "+past);
        // A #pcm tag without a name selects MUCOMPCM.BIN, which must exist (MucoMSX 2026-11-17).
        Stream Default(string name)=>name.Equals("MUCOMPCM.BIN",StringComparison.OrdinalIgnoreCase)?new MemoryStream(new byte[0x400]):null;
        check(Refused("#title t\n#pcm\nA t200 o4 c4\n")=="Error line 2 (code 19): PCM file in #pcm tag not found\n> #pcm"
            && Refused("#pcm   \nA t200 o4 c4\n")?.Contains("(code 19)")==true,"#pcm without a name was accepted without MUCOMPCM.BIN.");
        check(Refused("#pcm\nA t200 o4 c4\n",Default)==null && Refused("#pcm \t\nA t200 o4 c4\nK @1 c4\n",Default)==null,"#pcm without a name did not take MUCOMPCM.BIN.");
        check(Refused("#PCMInvert On\nA t200 o4 c4\n")==null,"#PCMInvert was read as #pcm.");
        check(Refused("A t200 o4 c4\n#pcm NONE.BIN\n")==null && Refused("#title t\n #pcm NONE.BIN\nA t200 o4 c4\n")==null,"#pcm outside the header was checked.");
        check(Refused("; c\n#pcm NONE.BIN\nA t200 o4 c4\n")?.StartsWith("Error line 2 (code 19)")==true,"Comment row hid the #pcm tag.");
        string row1023="A t200 o4 c4"+new string(' ',1023-12), row1024=row1023+" ";
        check(Refused(row1023+"\r\n")==null,"A 1023-byte row was refused.");
        check(Refused("#title t\r\n"+row1024+"\r\n")?.StartsWith("Error line 2 (code 17): Line/macro exceeds 1023 bytes")==true,"A 1024-byte row was not code 17.");
        check(Refused("; "+new string('x',1100)+"\nA t200 o4 c4\n")?.Contains("(code 17)")==true,"A long comment row was not code 17.");
        // muc2mub's MSX grammar (here the packed path) has no such row check.
        string notes=string.Concat(Enumerable.Repeat("c8",560));
        check(Refused("MSXA t200 o4 ?DB1 "+notes+"\n")==null,"A long packed MSX row was refused.");
        check(Refused("MSXA t200 o4 "+notes+"\n")?.Contains("(code 17)")==true,"A long plain MSX row was not code 17.");
        MucoMsx20261118(check,Refused);
        // An instrument program (?IM) defined over several PSGS rows: the rows after the first are
        // in the program too, so ?XPperiod,level,1 and levels 13-15 are taken there as on the
        // first row, and the MUB is the one of the same program on one row (MUC2MUB 2026-11-29,
        // Usas MUS0080-8A; the whole msPb file, the title being the same).
        string Program(string body)=>"#title t\n?IM0={10,10,10,10,10,10,10,10,10,10,10,10}\n"+body+"\nMSXD ?XU1 ?XT1 ?MV0,$11 ?IM0 v12 o4 c%2 ?IM- ?XC r%4 !\n";
        byte[] oneRow=Compile(Program("PSGS ?FD10={?XM2,1 ?XP384,12 ?XP512,14,1 ?XP0,7,1 ?FR}"));
        check(Refused(Program("PSGS ?FD10={?XM2,1 ?XP384,12\nPSGS ?XP512,14,1 ?XP0,7,1 ?FR}"))==null
            && Compile(Program("PSGS ?FD10={?XM2,1 ?XP384,12\nPSGS ?XP512,14,1 ?XP0,7,1 ?FR}")).SequenceEqual(oneRow),
            "?XP with the step flag on a later row of a program was refused or compiled otherwise.");
        check(Compile(Program("PSGS ?FD10={?XM2,1\nPSGS ?XP384,12 ?XP512,14\nPSGS ?XP0,7,1 ?FR}")).SequenceEqual(oneRow),
            "A level of 14 on a later row of a program was refused or compiled otherwise.");
        // Outside a program a level stays 0-12 and the flag is not taken, on any row.
        check(Refused("#title t\nPSGS ?FD10={?XM2,1\nPSGS ?XP512,14 ?FR}\nMSXD ?XU1 ?XT1 v12 o4 ?FC10 c%2 !\n")?.Contains("(code 9)")==true,
            "A level of 14 outside an instrument program was taken.");
        // A refusal of the MSX grammar keeps MucoMSX's first row and names the row as written on the next.
        // (A row is named for what the rows' parser finds; a value checked when the data is packed, as
        // a level over 12 outside a program, comes without one.)
        string onRow=Refused("#title t\n\nPSGS ?FD10={?XM2,1\nPSGS ?XP512,12,1 ?FR}\nMSXD ?XU1 ?XT1 v12 o4 ?FC10 c%2 !\n");
        check(onRow!=null && onRow.StartsWith("Error, line unknown (code 9): Command not valid for this channel\nline 4: PSGS: ") && !onRow.Contains("(column"),
            "A refusal of the MSX grammar did not name the row as written: "+onRow);
        // A macro whose end is not reached, called from below it, and one that calls itself: refused at once (they were read
        // without end). The same macros where the compiler does come to an end stay as they were.
        foreach (string endless in new[] { "#*1{>>o}\nD l8 c*1de\nD g4\n", "#*1{>>o}\nD @0 v9 l8 c*1de\n", "#*1{c;d}\nK *1\n", "#*1{c#}\nMSXD *1\n" })
        {
            string why = "";
            try { NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(endless)); } catch (FormatException e) { why = e.Message; }
            check(why.Contains("would never end"), "An endless macro was not refused: " + endless + why);
        }
        // (one that comes to itself by a **n: code 16, as in MucoMSX)
        check(Refused("#*1{r}\r\n#*2{**1*1}\r\nD *2\r\n",null)=="Error line 3 (code 16): Invalid macro definition\n> D *2","A macro that comes to itself by a **n was not code 16.");
        foreach (string ends in new[] { "#*1{c!}\nAB l8 *1d\nC e\n", "#*1{c}\n#*2{*1*1}\nAB l8 *2*2*1 [*2]3\n", "D c*1d\n#*1{>>o}\nD e\n", "#*1{>>o}\nD c!*1d\n", "#*1{r}\n#*2{**1*0}\nD *2\n" })
            check(NativeMucCompiler.Compile(Encoding.ASCII.GetBytes(ends)) != null, "A song with an end was refused: " + ends);
        Console.WriteLine("PASS MucoMSX MUC output: classic/extended mode, column-1 rows, rest merging, ties, header tags, source refusals");
    }

    // Rules of the MucoMSX toolchain of 2026-11-18. The expected errors and hashes were
    // taken from MUC2MUB itself (MSX-DOS 2.20, and the toolchain's host harness).
    private static void MucoMsx20261118(Action<bool,string> check,Func<string,Func<string,Stream>,string> Refused)
    {
        byte[] Bytes(string score)=>Encoding.ASCII.GetBytes(score);
        string Sha(byte[] data)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        var opened=new List<string>();
        Stream Bank(string name){ opened.Add(name); return name.Equals("PCM.BIN",StringComparison.OrdinalIgnoreCase)?new MemoryStream(new byte[0x440]):null; }
        byte[] Compile(string score)=>NativeMucCompiler.Compile(Bytes(score),Bank);
        uint PcmSize(byte[] mub8)=>BitConverter.ToUInt32(mub8,24);
        const string K20="Error, line unknown (code 20): K part needs a #pcm tag";

        // #pcm rules: a K part with a note needs the tag (code 20); without the tag the
        // default PCM file is never opened; the file is attached only for a K note.
        check(Refused("A t200 o4 c4\nK @1 c4\n",Bank)==K20,"A K note without #pcm was not code 20.");
        check(Refused("A t200 o4 c4\nK {cd}4\n",Bank)==K20,"A K portamento without #pcm was not code 20.");
        check(Refused("#PCMInvert on\nA t200 o4 c4\nK @1 c4\n",Bank)==K20,"#PCMInvert counted as a #pcm tag.");
        check(Refused("A t200 o4 c4\nMSXD o4 c4\nK @1 c4\n",Bank)==K20,"A K note in a mixed MSX score without #pcm was not code 20.");
        opened.Clear();
        check(Refused("A t200 o4 c4\nK r4\n",Bank)==null && Refused("A t200 o4 c4\nK @1 r4\n",Bank)==null,"A K part without notes was refused.");
        check(!opened.Any(name=>name.Equals("MUCOMPCM.BIN",StringComparison.OrdinalIgnoreCase)),"A score without #pcm opened MUCOMPCM.BIN.");
        check(PcmSize(Compile("#pcm PCM.BIN\nA t200 o4 c4\nK @1 c4\n"))==0x440 && PcmSize(Compile("#pcm PCM.BIN\nA t200 o4 c4\nK c4\n"))==0x440,"The PCM file was not attached for a K note.");
        check(PcmSize(Compile("#pcm PCM.BIN\nA t200 o4 c4\nK @1 r4\n"))==0 && PcmSize(Compile("#pcm PCM.BIN\nA t200 o4 c4\n"))==0,"The PCM file was attached without a K note.");

        // A score without t/T has Timer-B 225; t0 stays 0.
        check(Sha(Compile("A o4 c4 d4\r\n"))=="32d9d59191e7fc0fe45567264edde316b892cde8100ac4ca89967007c4e7e023","Classic score without tempo differs from MucoMSX.");
        check(Sha(Compile("A o4 c4 {cd}4\r\n"))=="fa46027ae9b597664d447d06add8e8b880f4117e3eb1e0c6db96cbb9f34370e6","muPb score without tempo differs from MucoMSX.");
        byte[] zero=Compile("A t0 o4 c4\r\n");
        check(zero[BitConverter.ToInt32(zero,4)+5]==0,"t0 was replaced by the default tempo.");

        // Tempo in the MSX group of a mixed score: FA 26 n on FM-type tracks, FF F7 00 00 26 n on SSG tracks.
        check(Sha(Compile("A o4 c4\r\nMSXA t150 o4 c4 d4 t140 e4\r\n"))=="912dce37ee03c5cc453715d4d213a8dc4d816dd21fb8e761531f8716706639a4","MSXA tempo differs from MucoMSX.");
        check(Sha(Compile("A o4 c4\r\nMSXD t150 o4 c4 d4 t140 e4\r\n"))=="9578183bd5c679a62a44930f910785d9c0e7fff03e534d24a67050165c5c623a","MSXD tempo differs from MucoMSX.");

        // Macro nesting: four deep is classic, five to eight deep is muPb, nine is code 16.
        string macros=string.Concat(Enumerable.Range(1,10).Select(i=>"#*"+i+"{ "+(i==1?"c":"*"+(i-1))+" }\r\n"));
        check(Sha(Compile(macros+"A o4 *4\r\n"))=="d318888b09edbea893fcf2f47cd537676c98cb71d3ba8cadd80c09d7408710d9","Four nested macros differ from MucoMSX.");
        check(Sha(Compile(macros+"A o4 *5\r\n"))=="4427f65f1ba71e9c30d07871bf932365214bc8064cdc1bba688cfa9d504f8bfd","Five nested macros differ from MucoMSX.");
        check(Sha(Compile(macros+"A o4 *8\r\n"))=="4427f65f1ba71e9c30d07871bf932365214bc8064cdc1bba688cfa9d504f8bfd","Eight nested macros differ from MucoMSX.");
        check(Refused(macros+"A o4 *9\r\n",null)=="Error line 11 (code 16): Invalid macro definition\n> A o4 *9","Nine nested macros were not code 16.");
        check(Refused(macros+"A o4 c4\r\nMSXD o4 *9\r\n",null)?.StartsWith("Error line 12 (code 16)")==true,"Nine nested macros on an MSX row were not code 16.");
        check(Refused(macros+"A o4 c4 ; *9\r\nB @\"*9\" c4\r\n",null)?.Contains("(code 16)")!=true,"A macro id in a comment or a voice name was counted.");
        // **n is added to the macro numbers after it, on the part's later rows and out of a macro too. It takes the
        // extended format, as a macro above 255 does, and the depth is that of the macros it comes to.
        string Shifted(int deep)=>string.Concat(Enumerable.Range(1,deep).Select(i=>"#*"+(10+i)+"{"+(i==deep?"c4":"*"+(i+1))+"}\r\n"))+"A o4 **10*1\r\n";
        check(Sha(Compile("#*2{**2}\r\nA o4 *2c4\r\n"))=="82472d47363456796f399d64ccdaf53fdf93fd535a9b3c0cbf696e312eb50a56","A **n was read as a macro call.");
        check(Sha(Compile("#*2{**2}\r\n#*3{c4}\r\nA o4 *2\r\nA *1\r\n"))=="8d2ea55ec001465d5c8123d9fa78e3b6204db73a98dcb5ac4547f9327481e78f","A macro's **n is not in force on the part's next row.");
        check(Sha(Compile(Shifted(4)))=="db6185938b26b65587638846fbffdd507c52a488e52f2f7d6881566e0da2e71c","A **n with four nested macros differs from MucoMSX.");
        check(Sha(Compile(Shifted(8)))=="fbf685b30729deca9c1994ea41c2563b00d43b8ed2664e812668f7eed4d0b5de","A **n with eight nested macros differs from MucoMSX.");
        check(Refused(Shifted(9),null)=="Error line 10 (code 16): Invalid macro definition\n> A o4 **10*1","Nine macros nested by a **n were not code 16.");
        check(Refused(macros+"A o4 *$9\r\n",null)?.Contains("(code 16)")==true,"Nine nested macros called in hexadecimal were not code 16.");
        check(Sha(Compile("#*300{c4}\r\n#*44{e4}\r\nA o4 *300\r\n"))=="7a5efc5c57b426c686d7f5bf358a1a2ada5430e82a712133056f021860d93544","A macro above 255 differs from MucoMSX.");
        check(Sha(Compile("#*2{**2}\r\nA o4 c4\r\n"))=="ad173ff88521e5e648b4c6a5b484c048b2302e394fc1c41ad12e4fc99302a870","A **n in a macro nothing calls was counted.");
        check(Sha(Compile("A o4 c4!**2\r\n"))=="6316b66e57fafb1054b622516409014db4c6b7d55df3c59652d923d874c999a9","A **n after the part's end was counted.");
        // A : skips the rest of its row, or of the macro it is in; the part goes on.
        check(Sha(Compile("A o4 c4:d4\r\nA e4\r\n"))=="9b7820ed250491be8823d6e39bc921a4774929c6b5f3b3f222be7a6bf069429b","A : did not end its row alone.");
        check(Sha(Compile("#*1{c4:d4}\r\nA o4 *1e4\r\nA g4\r\n"))=="f08e7a9230082f05f2149ecc80d014ad1255f538fdf3b9935940c6c458454d71","A : in a macro differs from MucoMSX.");
        check(Sha(Compile("#*1{c4:d4}\r\n#*2{*1 a4}\r\nA o4 *2e4\r\n"))=="c3df5eb8bc4b74be6d0d85ea4c231e06fef02796a0c5cfbe2a75d9dc2167862e","A : in a nested macro differs from MucoMSX.");
        check(Sha(Compile("A o4 [c4:d4\r\nA e4]2\r\n"))=="2e6798381bddf60557f3f3e5299c85bee9cf8b13449d4443f772c6d49bed610d","A : in a repeat over two rows differs from MucoMSX.");
        check(Sha(Compile("A o4 c4\r\nMSXD o4 c4:d4\r\nMSXD e4\r\n"))=="82531f36c6f47e9626a5d6433b3cf242bdad7b2f0da7e9ad8049c680655f7415","A : on an MSX row differs from MucoMSX.");
        // A part with an L goes round also where a ! ends it; < at o1 and > at o8 change nothing, but in a slide the
        // octave goes on past them; the & right before a macro's } leaves no tie.
        check(Sha(Compile("A o4 c4L d4!\r\n"))=="63babb93c68aa02bf2849dea338f3d2f5c86eb16fc969a765be48cf3a32c9da1","A ! took the L of its part away.");
        check(Sha(Compile("A o4 c4\r\nMSXD o4 c4L d4!\r\n"))=="35ecd8b21f08a9a7f83eb5dd784eb1f42bbfafaae9c97e8764baef06e7703e68","A ! took the L of an MSX part away.");
        check(Sha(Compile("A o1 <c4<c4>c4\r\n"))=="f5d8bdbd364085860c6542608366ba4a58ef7331b5e3ff98669b34c61bd52843","A < at o1 differs from MucoMSX.");
        check(Sha(Compile("A o8 >c4>c4<c4\r\n"))=="6ab2fd04352e2822201e58851ffc7c17ce2e178977b64050b9ead2838114350f","A > at o8 differs from MucoMSX.");
        check(Sha(Compile("A o1 {c<c}4<c4>>>c4o8{c>c}4<<c4\r\n"))=="b00685cacf5e8d50910cf3c37b8e8c301589a4d0338e23367233ae2949058c3d","An octave past the ends in a slide differs from MucoMSX.");
        check(Sha(Compile("#*1{r4&}\r\nA o4 *1c4\r\n"))=="458a63c260e04ccdd64bb57bca4eeadf411c70d1a61a76038b383dce8b51bd25","A & after a rest at the end of a macro left its tie.");
        check(Sha(Compile("#*1{c4v9& }\r\n#*2{*1}\r\nA o4 *2d4\r\n"))=="f513ced90994b51de61be12ae32c9aeabf84a03d604eb482fd22e82490c09b44","A & after a command at the end of a macro left its tie.");
        check(Sha(Compile("#*1{[c4]2&}\r\nA o4 *1d4\r\n"))=="d72fdcc590fce5f68d56a74582ecd889bee1b763098f52386fca2cca07cdedc6","A & after a repeat at the end of a macro left its tie.");
        check(Sha(Compile("#*1{c4&&}\r\nA o4 *1d4\r\n"))=="6dec4d70e8f0bf5b43442d46e3553a4e677025921747376eed99a0a6a4120866","Two & at the end of a macro differ from MucoMSX.");
        // A part holds 65,535 bytes; over that it is an error with the part's name and its place, whichever part it is.
        foreach(string part in new[]{"A","D","F"})
        {
            string Long(int notes){var t=new StringBuilder(part+" o4\r\n");for(int i=0;i<notes;i+=100)t.Append(part+" l16 ").Append(string.Concat(Enumerable.Repeat("cdefgab",15)).AsSpan(0,Math.Min(100,notes-i))).Append("\r\n");return t+(part=="F"?"":"F o4 c4\r\n");}
            check(MDPlayer.MucoNative.MucomCompileMode.Compile(Encoding.Latin1.GetBytes(Long(32760)),_=>null,out string why)!=null,part+": a part of under 65,536 bytes was refused: "+why);
            check(MDPlayer.MucoNative.MucomCompileMode.Compile(Encoding.Latin1.GetBytes(Long(32900)),_=>null,out string said)==null && said.Contains("65535byte") && said.Contains("Ch."+part+":") && said.Contains("row:3"),part+": a part of over 65,535 bytes: "+said);
        }

        // An MSX-grammar score must fit one input window of the MucoMSX loader.
        string packed="MSXA t200 o4 ?DB1 c8c8\r\n";
        string Sized(int size)=>";"+new string('x',size-packed.Length-3)+"\r\n"+packed;
        check(MucoMsxSourceRules.SourceWindows(Bytes(Sized(14976)))==1 && MucoMsxSourceRules.SourceWindows(Bytes(Sized(14978)))==2
            && MucoMsxSourceRules.SourceWindows(Bytes(Sized(14976)+";xx"))==1,"Input windows differ from the MucoMSX loader.");
        check(Refused(Sized(14976),null)==null,"An MSX-grammar score of one window was refused.");
        check(Refused(Sized(14978),null)=="Error, line unknown (code 9): Command not valid for this channel","An MSX-grammar score of two windows was not code 9.");
        check(Refused("A t200 o4 c4\r\n;"+new string('x',900)+string.Concat(Enumerable.Repeat("\r\n;"+new string('x',900),20))+"\r\n",null)==null,"A long score in the ordinary grammar was refused.");

        // Companion files are found like MSX-DOS finds them: any letter case, then the name cut to 8.3.
        string folder=Path.Combine(Path.GetTempPath(),"mdp4mac-companion-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder,"MUCOMPCM.BIN"),new byte[1]);
            File.WriteAllBytes(Path.Combine(folder,"BOSCO_PC.BIN"),new byte[1]);
            string Found(string name)=>Path.GetFileName(MucoMsxSourceRules.FindCompanion(folder,name));
            check(Found("mucompcm.bin")=="MUCOMPCM.BIN","A companion file in another letter case was not found.");
            check(Found("bosco_pcm.bin")=="BOSCO_PC.BIN","A companion file under its 8.3 name was not found.");
            check(Found("none.bin")==null && Found("../MUCOMPCM.BIN")==null && Found("MUCO*.BIN")==null,"A companion file was found for a wrong name.");
            // The driver's default banks of the other chips are not MUCOMPCM.BIN under another name.
            check(new[]{"mucompcm_2nd.bin","mucompcm_3rd_B.bin","mucompcm_4th_B.bin","mucompcm_3rd_A.bin","mucompcm_4th_A.bin"}.All(n=>Found(n)==null),
                "A driver default bank name was found as MUCOMPCM.BIN.");
        }
        finally { Directory.Delete(folder,true); }
    }
}
