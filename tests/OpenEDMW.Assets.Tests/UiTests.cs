using System.Buffers.Binary;
using System.Text;
using OpenEDMW.Assets.Database;
using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Ui;
using Xunit;

namespace OpenEDMW.Assets.Tests;

public class UiTests
{
    [Fact]
    public void UiTables_ReadFormsControlsBackgroundsAndFonts()
    {
        byte[] forms = Table(308, 2, (record, index) =>
        {
            if (index == 1)
            {
                Name(record, 0, "Main Menu Screen");
                Name(record, 100, "Empires Theme.mp3");
                Int(record, 204, 12);
                Int(record, 208, 11);
                Int(record, 232, 1024);
                Int(record, 236, 768);
                Int(record, 240, 2000);
            }
        });
        byte[] controls = Table(944, 3, (record, index) =>
        {
            if (index == 0)
            {
                return;
            }

            Name(record, 0, index == 1 ? "Exit Game Button" : "Single Player Button");
            Single(record, 632, 0.305f);
            Single(record, 636, 0.695f);
            Single(record, 640, 0.4954f);
            Single(record, 644, 0.3911f);
            Int(record, 656, 454);
            Int(record, 664, 12);
            Int(record, 672, UiControlKind.Button);
            Int(record, 680, index == 1 ? 4 : 0);
            Int(record, 720, 30200);
            Int(record, 728, 47);
            Int(record, 732, 255);
            Int(record, 736, 254);
            Int(record, 740, 253);
            Int(record, 744, 2);
            Int(record, 848, 236);
            Int(record, 852, 201);
            Int(record, 856, 8);
            Int(record, 876, 8550);
        });
        byte[] backgrounds = Table(564, 1, (record, _) =>
        {
            Name(record, 0, "Diplomacy Background");
            Name(record, 100, "textures\\SilverRivetBorderT");
            Single(record, 400, 0.083f);
            Single(record, 404, 0.722f);
            Single(record, 408, 0.121f);
            Single(record, 412, 0.882f);
            Single(record, 416, 0.5f);
            Int(record, 428, 22);
            Int(record, 436, 12);
            Int(record, 448, 256);
            Int(record, 452, 256);
            Int(record, 456, 36);
            Int(record, 488, UiBackgroundKind.Frame);
            Int(record, 516, 3);
            Int(record, 536, 18);
            Int(record, 540, 18);
        });
        byte[] fonts = Table(128, 2, (record, index) =>
        {
            if (index == 1)
            {
                Name(record, 0, "Times New Roman36-bold/shadow");
                Int(record, 112, 36);
                Int(record, 120, 0x01000001);
            }
        });

        UiTables tables = UiTables.Read(forms, controls, backgrounds, fonts);

        UiForm form = Assert.Single(tables.Forms);
        Assert.Equal(new UiForm(12, "Main Menu Screen", "Empires Theme.mp3", 11, new UiRect(0, 0, 0, 0), 1024, 768, 2000), form);
        Assert.Same(form, tables.FindForm("main menu screen"));

        IReadOnlyList<UiControl> ordered = tables.ControlsOf(12);
        Assert.Equal(new[] { "Single Player Button", "Exit Game Button" }, ordered.Select(c => c.Name));
        UiControl button = ordered[0];
        Assert.Equal(new UiRect(0.305f, 0.3911f, 0.695f, 0.4954f), button.Rect);
        Assert.Equal((30200, 47, 2, 8550), (button.TextId, button.FontId, button.Alignment, button.TooltipId));
        Assert.Equal(new UiColor(255, 254, 253), button.TextColor);
        Assert.Equal(new UiColor(236, 201, 8), button.HighlightColor);

        UiBackground background = Assert.Single(tables.BackgroundsOf(12));
        Assert.Equal("silverrivetbordert", background.TextureName);
        Assert.Equal(new UiRect(0.121f, 0.083f, 0.882f, 0.722f), background.Rect);
        Assert.Equal((UiBackgroundKind.Frame, 256, 256, 36, 3, 18), (background.Kind, background.SourceRight, background.SourceBottom, background.SourceInset, background.Layer, background.BorderWidth));

        UiFont font = Assert.Single(tables.Fonts);
        Assert.Equal(new UiFont(1, "Times New Roman36-bold/shadow", "Times New Roman", 36, true, true), font);
        Assert.Same(font, tables.FindFont(1));
    }

    [Fact]
    public void UiTables_RejectAWrongRecordSize()
    {
        byte[] good = Table(308, 1, (_, _) => { });
        Assert.Throws<InvalidDataException>(() => UiTables.Read(Table(300, 1, (_, _) => { }), good, good, good));
    }

    [Fact]
    public void CivilizationTable_ReadsNamesAndTransitionTexts()
    {
        byte[] data = Table(CivilizationTable.RecordSize, 3, (record, index) =>
        {
            Int(record, 0, index + 1);
            Int(record, 4, index);
            Name(record, 8, index == 2 ? "Portugal" : "Any Civilization");
            Int(record, 208, 31893 + index);
            Int(record, 336, index == 1 ? 22002 : -1);
        });

        IReadOnlyList<CivilizationRow> rows = CivilizationTable.Read(data);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new CivilizationRow(1, "Any Civilization", 31894, 22002), rows[1]);
        Assert.Equal(new CivilizationRow(2, "Portugal", 31895, 0), rows[2]);
        Assert.Throws<InvalidDataException>(() => CivilizationTable.Read(Table(340, 1, (_, _) => { })));
    }

    [Fact]
    public void LanguageStrings_ReadStringResourcesOfAModule()
    {
        LanguageStrings strings = LanguageStrings.Read(BuildModule(1888, new Dictionary<int, string>
        {
            [8] = "Single Player",
            [9] = "© 2002 /fbStudio/fd, Inc.",
        }));

        Assert.Equal(2, strings.Count);
        Assert.Equal("Single Player", strings.Find(30200));
        Assert.Equal("© 2002 Studio, Inc.", strings.Text(30201));
        Assert.Equal("fallback", strings.Text(5, "fallback"));
        Assert.Null(strings.Find(5));
    }

    [Fact]
    public void LanguageStrings_RejectDataThatIsNotAModule()
    {
        Assert.Throws<InvalidDataException>(() => LanguageStrings.Read(new byte[200]));
        Assert.Equal(0, LanguageStrings.Load(Path.Combine(Path.GetTempPath(), "no-such-openedmw-folder")).Count);
    }

    [Fact]
    public void Background3DScene_ParsesCameraAndModels()
    {
        const string Xml = """
            <?xml version="1.0" encoding="iso-8859-1"?>
            <Background3DScene FieldOfView="45.0" TagPointFileName="Tags" Duration="100">
              <ClearScreen Red="1" Green="2" Blue="3"/>
              <Camera Position="Camera 01" Direction="Camera 02"/>
              <AddModel UDFFileName="Globe" Scale="2" Red="40" Green="40" Blue="40">
                <DirectionalLight Position="Direct 01" Intensity="85" Direction="Direct 02" Range=".001"/>
              </AddModel>
              <AddModel Opacity="100" UDFFileName="Icons" Scale="1" Position="P 02">
                <AmbientLight Intensity="0"/>
                <PlayAnimation Animation="0" LoopAnimation="true"/>
              </AddModel>
            </Background3DScene>
            """;

        Background3DScene scene = Background3DScene.Parse(Xml.TrimStart());

        Assert.Equal((45f, "Tags", "Camera 01", "Camera 02"), (scene.FieldOfView, scene.TagPointModel, scene.CameraPositionTag, scene.CameraDirectionTag));
        Assert.Equal(new UiColor(1, 2, 3), scene.ClearColor);
        Assert.Equal(2, scene.Models.Count);
        Assert.Equal(new SceneModel("Globe", 2f, "", -1f, 40, 40, 40, new SceneLight("Direct 01", "Direct 02", 85f), -1, false), scene.Models[0]);
        Assert.Equal(new SceneModel("Icons", 1f, "P 02", 0f, 0, 0, 0, null, 0, true), scene.Models[1]);
        Assert.Throws<InvalidDataException>(() => Background3DScene.Parse("<Other/>"));
        Assert.Throws<InvalidDataException>(() => Background3DScene.Parse("not xml"));
    }

    private static byte[] Table(int recordSize, int count, Action<byte[], int> fill)
    {
        var data = new byte[4 + (recordSize * count)];
        BinaryPrimitives.WriteInt32LittleEndian(data, count);
        for (int i = 0; i < count; i++)
        {
            var record = new byte[recordSize];
            fill(record, i);
            record.CopyTo(data, 4 + (i * recordSize));
        }

        return data;
    }

    private static void Name(byte[] record, int offset, string text) => Encoding.Latin1.GetBytes(text).CopyTo(record, offset);

    private static void Int(byte[] record, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(offset), value);

    private static void Single(byte[] record, int offset, float value) => BinaryPrimitives.WriteSingleLittleEndian(record.AsSpan(offset), value);

    /// <summary>A minimal 32-bit Windows module with one section that holds one block of string resources.</summary>
    private static byte[] BuildModule(int blockId, Dictionary<int, string> strings)
    {
        const int SectionAddress = 0x1000;
        const int SectionOffset = 0x200;
        var block = new MemoryStream();
        var blockWriter = new BinaryWriter(block);
        for (int i = 0; i < 16; i++)
        {
            string text = strings.TryGetValue(i, out string? value) ? value : string.Empty;
            blockWriter.Write((ushort)text.Length);
            blockWriter.Write(Encoding.Unicode.GetBytes(text));
        }

        // Three directory levels (type, block, language) of one entry each, then the data entry.
        var resources = new MemoryStream();
        var writer = new BinaryWriter(resources);
        void Directory(int id, int target)
        {
            writer.Write(new byte[12]);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write(id);
            writer.Write(target);
        }

        Directory(6, unchecked((int)0x80000018));
        Directory(blockId, unchecked((int)0x80000030));
        Directory(1033, 0x48);
        writer.Write(SectionAddress + 0x58);
        writer.Write((int)block.Length);
        writer.Write(0L);
        writer.Write(block.ToArray());

        var module = new byte[SectionOffset + (int)resources.Length];
        module[0] = (byte)'M';
        module[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(0x3C), 0x40);
        "PE\0\0"u8.CopyTo(module.AsSpan(0x40));
        BinaryPrimitives.WriteUInt16LittleEndian(module.AsSpan(0x46), 1);       // sections
        BinaryPrimitives.WriteUInt16LittleEndian(module.AsSpan(0x54), 224);     // optional header size
        BinaryPrimitives.WriteUInt16LittleEndian(module.AsSpan(0x58), 0x10B);   // 32-bit
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(0x58 + 96 + 16), SectionAddress);
        int section = 0x58 + 224;
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(section + 8), (int)resources.Length);
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(section + 12), SectionAddress);
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(section + 16), (int)resources.Length);
        BinaryPrimitives.WriteInt32LittleEndian(module.AsSpan(section + 20), SectionOffset);
        resources.ToArray().CopyTo(module, SectionOffset);
        return module;
    }
}

public class SoundTests
{
    [Fact]
    public void SoundDefinitionReadsFileVolumeRangeAndLoop()
    {
        var bytes = new List<byte>();
        bytes.AddRange("SSTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(1));
        byte[] name = System.Text.Encoding.ASCII.GetBytes("beep.wav\0\0");
        bytes.AddRange(BitConverter.GetBytes(name.Length));
        bytes.AddRange(name);
        bytes.AddRange(BitConverter.GetBytes(0.5f));
        bytes.AddRange(BitConverter.GetBytes(2));
        bytes.AddRange(BitConverter.GetBytes(1));
        bytes.AddRange(BitConverter.GetBytes(40));
        bytes.Add(1);
        bytes.Add(0);

        var sound = OpenEDMW.Assets.Sounds.SoundDefinition.Read(bytes.ToArray());

        Assert.Equal(new[] { "beep.wav" }, sound.Files);
        Assert.Equal(0.5f, sound.Volume);
        Assert.Equal(40, sound.Range);
        Assert.True(sound.Loop);
        Assert.Throws<InvalidDataException>(() => OpenEDMW.Assets.Sounds.SoundDefinition.Read(new byte[12]));
    }

    [Fact]
    public void WaveFileReadsPlainSamplesAndRejectsCompressed()
    {
        byte[] Wave(ushort format)
        {
            var bytes = new List<byte>();
            bytes.AddRange("RIFF"u8.ToArray());
            bytes.AddRange(BitConverter.GetBytes(36 + 4));
            bytes.AddRange("WAVEfmt "u8.ToArray());
            bytes.AddRange(BitConverter.GetBytes(16));
            bytes.AddRange(BitConverter.GetBytes(format));
            bytes.AddRange(BitConverter.GetBytes((ushort)1));
            bytes.AddRange(BitConverter.GetBytes(22050));
            bytes.AddRange(BitConverter.GetBytes(44100));
            bytes.AddRange(BitConverter.GetBytes((ushort)2));
            bytes.AddRange(BitConverter.GetBytes((ushort)16));
            bytes.AddRange("data"u8.ToArray());
            bytes.AddRange(BitConverter.GetBytes(4));
            bytes.AddRange(new byte[] { 1, 2, 3, 4 });
            return bytes.ToArray();
        }

        Assert.True(OpenEDMW.Assets.Sounds.WaveFile.TryRead(Wave(1), out var wave));
        Assert.Equal(22050, wave!.SampleRate);
        Assert.Equal(16, wave.BitsPerSample);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, wave.Samples);
        Assert.False(OpenEDMW.Assets.Sounds.WaveFile.TryRead(Wave(2), out _));
    }
}

public class MusicTableTests
{
    [Fact]
    public void PiecesAreChosenByNationAndEpochMarks()
    {
        byte[] data = new byte[4 + 3 * 208];
        BitConverter.GetBytes(3).CopyTo(data, 0);
        Write(data, 1, "Song1", "Heroic.spt", new[] { 5, 6, 7, 8, 9 }, new[] { 4, 10 });
        Write(data, 2, "Song1", "PattonMusic.spt", new[] { 8, 9 }, new[] { 6, 11 });

        var table = OpenEDMW.Assets.Sounds.MusicTable.Read(data);

        Assert.Equal(2, table.Pieces.Count);
        Assert.Equal(new[] { "Heroic.spt" }, table.PiecesFor(10, 5).Select(p => p.File));
        Assert.Equal(new[] { "PattonMusic.spt" }, table.PiecesFor(11, 9).Select(p => p.File));
        Assert.Empty(table.PiecesFor(6, 5));
        Assert.Empty(table.PiecesFor(2, 5));
        Assert.Throws<InvalidDataException>(() => OpenEDMW.Assets.Sounds.MusicTable.Read(new byte[] { 9, 0, 0, 0, 1 }));
    }

    private static void Write(byte[] data, int record, string folder, string file, int[] epochs, int[] nations)
    {
        int start = 4 + record * 208;
        BitConverter.GetBytes(record).CopyTo(data, start);
        System.Text.Encoding.ASCII.GetBytes(folder).CopyTo(data, start + 8);
        System.Text.Encoding.ASCII.GetBytes(file).CopyTo(data, start + 108);
        foreach (int epoch in epochs)
        {
            data[start + 186 + epoch - 5] = 1;
        }

        foreach (int nation in nations)
        {
            data[start + 198 + nation - 3] = 1;
        }
    }
}

public class EffectDefinitionTests
{
    [Fact]
    public void PartsAreFoundWithModelTextureAndTurn()
    {
        var bytes = new List<byte>();
        bytes.AddRange("ESTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(26));
        AddPart(bytes, "Arrows", string.Empty, string.Empty, 0f);
        bytes.AddRange(new byte[40]);
        bytes.AddRange(BitConverter.GetBytes(2));
        bytes.AddRange(new byte[30]);
        AddPart(bytes, "New", "sfx_xconfirmarrow", "red", 1.5f);
        bytes.AddRange(new byte[25]);

        var effect = OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray());

        Assert.Equal(2, effect.Parts.Count);
        Assert.Equal("Arrows", effect.Parts[0].Name);
        Assert.Equal(string.Empty, effect.Parts[0].ModelName);
        Assert.Equal("sfx_xconfirmarrow", effect.Parts[1].ModelName);
        Assert.Equal("red", effect.Parts[1].TextureName);
        Assert.Equal(1.5f, effect.Parts[1].Turn);
        Assert.Throws<InvalidDataException>(() => OpenEDMW.Assets.Effects.EffectDefinition.Read(new byte[16]));
    }

    [Fact]
    public void BloodMarkIsReadWhereEachVersionKeepsIt()
    {
        // Version 26: a blood node (mark at +384 after the texts) that sends out a plain child.
        var bytes = new List<byte>();
        bytes.AddRange("ESTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(26));
        AddNode(bytes, "Blood pool", 384, children: 1);
        AddNode(bytes, "Spray", -1, children: 0);
        var effect = OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray());
        Assert.True(effect.Root!.Blood);
        Assert.Single(effect.Root.Children);
        Assert.False(effect.Root.Children[0].Blood);

        // Version 28 keeps one more byte before the mark: +385 counts, +384 does not.
        foreach ((int at, bool blood) in new[] { (385, true), (384, false) })
        {
            bytes.Clear();
            bytes.AddRange("ESTR"u8.ToArray());
            bytes.AddRange(BitConverter.GetBytes(28));
            AddNode(bytes, "New", at, children: 0);
            Assert.Equal(blood, OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray()).Root!.Blood);
        }
    }

    [Fact]
    public void GroundModeFacingAndColourCurveAreReadWhereEachVersionKeepsThem()
    {
        // Version 26: an explosion's glow that lies on the ground (mode 2 at +379), faces the
        // camera (2 at +367) and keeps its colour (curve 0 at +332); a muzzle flash ring that
        // stands facing the camera (mode 0).
        var bytes = new List<byte>();
        bytes.AddRange("ESTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(26));
        AddNode(bytes, "New", -1, children: 1, (379, 2), (367, 2), (332, 0));
        AddNode(bytes, "Ring", -1, children: 0, (379, 0), (367, 2), (332, 3));
        var effect = OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray());
        Assert.Equal(2, effect.Root!.GroundMode);
        Assert.Equal(2, effect.Root.Facing);
        Assert.Equal(0, effect.Root.ColorCurve);
        Assert.Equal(0, effect.Root.Children[0].GroundMode);
        Assert.Equal(3, effect.Root.Children[0].ColorCurve);

        // Version 28 keeps one more byte before them: +380 and +368 count; values out of range are unknown.
        bytes.Clear();
        bytes.AddRange("ESTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(28));
        AddNode(bytes, "New", -1, children: 0, (380, 4), (368, 1));
        Assert.Equal(4, OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray()).Root!.GroundMode);
        Assert.Equal(1, OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray()).Root!.Facing);
        bytes.Clear();
        bytes.AddRange("ESTR"u8.ToArray());
        bytes.AddRange(BitConverter.GetBytes(26));
        AddNode(bytes, "New", -1, children: 0, (379, 256));
        Assert.Equal(-1, OpenEDMW.Assets.Effects.EffectDefinition.Read(bytes.ToArray()).Root!.GroundMode);
    }

    [Theory]
    [InlineData(0, 0.25f, 0.25f)]
    [InlineData(1, 0.25f, 0.25f)]
    [InlineData(2, 0.5f, 0.75f)]
    [InlineData(3, 0.5f, 0.25f)]
    [InlineData(4, 0.5f, 1f)]
    [InlineData(4, 1f, 0f)]
    [InlineData(5, 0f, 1f)]
    [InlineData(5, 0.5f, 0.5f)]
    [InlineData(5, 1f, 0f)]
    public void CurvesFollowTheGame(int curve, float share, float expected)
    {
        Assert.Equal(expected, OpenEDMW.Assets.Effects.EffectNode.CurveShare(curve, share), 4);
    }

    /// <summary>A node with a full block of 420 bytes after its texts, a mark byte at <paramref name="markAt"/> (none when negative) and its child count last.</summary>
    private static void AddNode(List<byte> bytes, string name, int markAt, int children, params (int At, int Value)[] numbers)
    {
        AddPart(bytes, name, string.Empty, "sfx_xbloodpool", 0f);
        var body = new byte[420 - 4];
        if (markAt >= 0)
        {
            body[markAt - 4] = 1;
        }

        // Whole numbers at offsets counted from the end of the texts (the turn is the first four bytes).
        foreach ((int at, int value) in numbers)
        {
            BitConverter.GetBytes(value).CopyTo(body, at - 4);
        }

        BitConverter.GetBytes(children).CopyTo(body, body.Length - 4);
        bytes.AddRange(body);
    }

    private static void AddPart(List<byte> bytes, string name, string model, string texture, float turn)
    {
        foreach (string text in new[] { name, model, string.Empty, texture })
        {
            bytes.AddRange(BitConverter.GetBytes(text.Length + 2));
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(text));
            bytes.Add(0);
            bytes.Add(0);
        }

        bytes.AddRange(BitConverter.GetBytes(turn));
    }
}

public class ButtonTableTests
{
    [Fact]
    public void UsedButtonsAreReadWithPictureAndPlace()
    {
        var bytes = new byte[4 + (2 * 228)];
        BitConverter.GetBytes(2).CopyTo(bytes, 0);
        // The first record is unused: no name and an index below zero.
        BitConverter.GetBytes(-1).CopyTo(bytes, 4 + 204);
        int second = 4 + 228;
        System.Text.Encoding.Latin1.GetBytes("Q Citizen (English)").CopyTo(bytes, second);
        System.Text.Encoding.Latin1.GetBytes("textures\\but_xEcitizen_06T").CopyTo(bytes, second + 100);
        BitConverter.GetBytes(1619).CopyTo(bytes, second + 200);
        BitConverter.GetBytes(1507).CopyTo(bytes, second + 204);
        BitConverter.GetBytes(1).CopyTo(bytes, second + 216);

        var buttons = OpenEDMW.Assets.Ui.ButtonTable.Read(bytes);

        Assert.Single(buttons);
        Assert.Equal("but_xecitizen_06t", buttons[1507].TextureName);
        Assert.Equal(1, buttons[1507].Slot);
        Assert.Equal(1619, buttons[1507].Id);
        Assert.Throws<InvalidDataException>(() => OpenEDMW.Assets.Ui.ButtonTable.Read(new byte[] { 9, 0, 0, 0 }));
    }
}

public class HotkeyTableTests
{
    [Fact]
    public void TheThirdHeldKeyIsRead()
    {
        var bytes = new byte[4 + 136];
        BitConverter.GetBytes(1).CopyTo(bytes, 0);
        WriteKey(bytes, 0, 127, 91, "NOTUSABLE - AI Attack 1", 44, (224, 0), 0, 0, true);
        BitConverter.GetBytes(226).CopyTo(bytes, 4 + 116);

        OpenEDMW.Assets.Ui.UiHotkey key = Assert.Single(OpenEDMW.Assets.Ui.HotkeyTable.Read(bytes));

        Assert.True(key.WithControl && key.WithAlt && key.Fixed);
    }

    [Fact]
    public void UsedKeysAreReadWithTheKeysHeldWithThem()
    {
        var bytes = new byte[4 + (3 * 136)];
        BitConverter.GetBytes(3).CopyTo(bytes, 0);
        WriteKey(bytes, 0, 103, 78, "Barracks Select", 48, (224, 32767), 15053, 0, false);
        // An unused record: no name and a place below zero.
        WriteKey(bytes, 1, 0, -1, string.Empty, -1, (-1, -1), -1, -1, false);
        WriteKey(bytes, 2, 131, 94, "Scout", 23, (0, 0), 15070, 1, false);

        IReadOnlyList<OpenEDMW.Assets.Ui.UiHotkey> keys = OpenEDMW.Assets.Ui.HotkeyTable.Read(bytes);

        Assert.Equal(2, keys.Count);
        Assert.Equal(("Barracks Select", 103, 48, 15053, 0), (keys[0].Name, keys[0].Command, keys[0].Key, keys[0].TextId, keys[0].Group));
        Assert.True(keys[0].WithControl);
        Assert.False(keys[0].WithShift || keys[0].WithAlt);
        Assert.Equal(new[] { 224 }, keys[0].Modifiers);
        Assert.Empty(keys[1].Modifiers);
        Assert.Equal(1, keys[1].Group);
        Assert.Equal((78, 94), (keys[0].Place, keys[1].Place));
        Assert.Throws<InvalidDataException>(() => OpenEDMW.Assets.Ui.HotkeyTable.Read(new byte[] { 9, 0, 0, 0 }));
    }

    private static void WriteKey(byte[] bytes, int index, int command, int place, string name, int key, (int First, int Second) held, int text, int group, bool fixedKey)
    {
        int at = 4 + (index * 136);
        BitConverter.GetBytes(command).CopyTo(bytes, at);
        BitConverter.GetBytes(place).CopyTo(bytes, at + 4);
        System.Text.Encoding.Latin1.GetBytes(name).CopyTo(bytes, at + 8);
        BitConverter.GetBytes(held.First).CopyTo(bytes, at + 108);
        BitConverter.GetBytes(held.Second).CopyTo(bytes, at + 112);
        BitConverter.GetBytes(key).CopyTo(bytes, at + 120);
        BitConverter.GetBytes(text).CopyTo(bytes, at + 124);
        BitConverter.GetBytes(group).CopyTo(bytes, at + 128);
        BitConverter.GetBytes(fixedKey ? 1 : 0).CopyTo(bytes, at + 132);
    }
}

public class HotkeyProfileTests
{
    private const int England = 10;
    private const int China = 3;
    private const int Korea = 4;
    private const int Tab = 15;
    private const int B = 48;
    private const int S = 31;
    private const int A = 30;
    private const int Y = 21;
    private const int F2 = 60;

    private static TechEntry Tech(string name, int key, int hotkey, int group, int nations, int shares = -1, int text = 0) =>
        new(key, name, TechKind.Object, 0, 0, 0, 0, 0, 0, 0, Array.Empty<int>(), Array.Empty<int>(), NameStringId: 5000 + (key % 1000))
        {
            Key = key,
            HotkeyKey = hotkey,
            HotkeyGroup = group,
            NationMask = nations,
            HotkeyShares = shares,
            HotkeyNameStringId = text,
        };

    private static UiHotkey Row(string name, int key, int group, int place, bool fixedKey = false, params int[] held) =>
        new(0, name, key, held, 15000 + place, group, fixedKey) { Place = place };

    private static readonly TechEntry BarracksKey = Tech("HOTKEY - Barracks", 14900, B, 2, (1 << England) | (1 << China), text: 1038);
    private static readonly TechEntry EnglishBarracks = Tech("b  Barracks (English)", 6001, B, 2, 1 << England, shares: 14900);
    private static readonly TechEntry Longbowman = Tech("Arc06 - Longbowman (English)", 6002, A, 5, 1 << England);
    private static readonly TechEntry Swordsman = Tech("Inf06 - Long Swordsman (English)", 6003, S, 5, 1 << England);
    private static readonly TechEntry Stop = Tech("ACTION - Stop", 6004, Y, 1, 0b1111_1111_1000);
    private static readonly TechEntry Heal = Tech("HOTKEY - Heal", 6005, 18, 17, 1 << England);
    private static readonly TechEntry Convert = Tech("HOTKEY - Convert", 6006, 46, 17, 1 << England);

    private static HotkeyProfile Build() => HotkeyProfile.Build(
        new[] { BarracksKey, EnglishBarracks, Longbowman, Swordsman, Stop, Heal, Convert },
        new[]
        {
            Row("All idle Citizens", F2, 0, 40),
            Row("Citizen Select", Tab, 0, 54),
            Row("Citizen Add Select", Tab, 0, 61, false, UiHotkey.Shift),
            Row("NOTUSABLE - Escape", 1, 0, 47, true),
            Row("Select Saved Group1", 2, 0, 0, true),
            Row("Scout", 23, 1, 94),
        },
        new[] { new HotkeyBinding(F2) });

    [Fact]
    public void EachNationListsItsOwnCommandsAndTheGlobalOnes()
    {
        HotkeyProfile profile = Build();

        // The English Barracks uses the key of "HOTKEY - Barracks", which is listed once.
        Assert.Equal("#14900", profile.NameOf(EnglishBarracks));
        Assert.Single(profile.Commands(England, 2), state => state.Command.Name == "#14900" && state.Command.TextId == 1038);
        Assert.DoesNotContain(profile.Commands(England, 2), state => state.Command.Name == "#6001");
        Assert.True(profile.TryGetKey(England, EnglishBarracks, out HotkeyBinding barracks));
        Assert.Equal(B, barracks.Key);
        Assert.Empty(profile.Commands(Korea, 2));
        Assert.Equal(2, profile.Commands(England, 5).Count);

        // The keys that work everywhere are in every nation; the fixed ones are not listed.
        Assert.Equal(3, profile.Commands(Korea, 0).Count);
        Assert.True(profile.TryGetKey(Korea, 0, "Citizen Add Select", out HotkeyBinding add));
        Assert.Equal(new HotkeyBinding(Tab, HotkeyBinding.Shift), add);
        Assert.Single(profile.Commands(Korea, 1), state => state.Command.Name == "Scout");

        // F2 is this program's: All idle Citizens starts without a key.
        Assert.False(profile.TryGetKey(England, 0, "All idle Citizens", out _));
        Assert.True(profile.IsReserved(new HotkeyBinding(F2)));
        Assert.True(profile.IsReserved(new HotkeyBinding(1, HotkeyBinding.Shift)));
        Assert.True(profile.IsReserved(new HotkeyBinding(2, HotkeyBinding.Control)));
        Assert.False(profile.IsReserved(new HotkeyBinding(B)));
    }

    [Fact]
    public void ClashesFollowTheOriginalsSets()
    {
        HotkeyProfile profile = Build();

        Assert.Equal("#6003", profile.Clash(England, 5, "#6002", new HotkeyBinding(S))?.Name);
        Assert.Equal("Citizen Select", profile.Clash(England, 5, "#6002", new HotkeyBinding(Tab))?.Name);
        Assert.Null(profile.Clash(England, 5, "#6002", new HotkeyBinding(Tab, HotkeyBinding.Control)));
        Assert.Null(profile.Clash(England, 5, "#6002", new HotkeyBinding(A)));

        // A building's key does not clash with another building's set.
        Assert.Null(profile.Clash(England, 6, "#9999", new HotkeyBinding(A)));

        // Special actions clash with unit commands, not with each other.
        Assert.Equal("#6004", profile.Clash(England, 17, "#6005", new HotkeyBinding(Y))?.Name);
        Assert.Null(profile.Clash(England, 17, "#6005", new HotkeyBinding(46)));
        Assert.Equal("#6005", profile.Clash(England, 1, "#6004", new HotkeyBinding(18))?.Name);

        // A global key clashes with every set of every nation.
        Assert.Equal("#6002", profile.Clash(England, 0, "Citizen Select", new HotkeyBinding(A))?.Name);
    }

    [Fact]
    public void TakingAKeyInvalidatesTheOtherUntilTheKeyIsFreeAgain()
    {
        HotkeyProfile profile = Build();

        profile.Assign(England, 5, "#6002", new HotkeyBinding(S), takeFromOthers: true);

        Assert.True(profile.TryGetKey(England, Longbowman, out HotkeyBinding bow));
        Assert.Equal(S, bow.Key);
        Assert.False(profile.TryGetKey(England, Swordsman, out _));
        Assert.True(profile.HasInvalid(England, 5));
        Assert.False(profile.HasInvalid(England, 6));

        // The longbowman moves on: S is free and the swordsman has it again.
        profile.Assign(England, 5, "#6002", new HotkeyBinding(19), takeFromOthers: false);

        Assert.True(profile.TryGetKey(England, Swordsman, out HotkeyBinding sword));
        Assert.Equal(S, sword.Key);
        Assert.False(profile.HasInvalid(England, 5));
    }

    [Fact]
    public void SharedSetsChangeEveryNation()
    {
        HotkeyProfile profile = Build();

        profile.Assign(England, 2, "#14900", new HotkeyBinding(16), takeFromOthers: false);
        profile.Assign(England, 0, "Citizen Select", new HotkeyBinding(41, HotkeyBinding.Control), takeFromOthers: false);

        Assert.True(profile.TryGetKey(China, 2, "#14900", out HotkeyBinding chinese));
        Assert.Equal(16, chinese.Key);
        Assert.True(profile.TryGetKey(Korea, 0, "Citizen Select", out HotkeyBinding select));
        Assert.Equal(new HotkeyBinding(41, HotkeyBinding.Control), select);

        // Alt+Tab is never taken.
        profile.Assign(England, 5, "#6002", new HotkeyBinding(Tab, HotkeyBinding.Alt), takeFromOthers: false);
        Assert.True(profile.TryGetKey(England, Longbowman, out HotkeyBinding bow));
        Assert.Equal(A, bow.Key);
    }

    [Fact]
    public void ChangesAreKeptAndPutBackAndResetGoesToTheDefaults()
    {
        HotkeyProfile profile = Build();
        profile.Assign(England, 5, "#6002", new HotkeyBinding(S), takeFromOthers: true);
        profile.Assign(England, 0, "All idle Citizens", new HotkeyBinding(59, HotkeyBinding.Shift), takeFromOthers: false);

        IReadOnlyList<(int Nation, int Group, string Name, int Value)> changes = profile.Changes();

        // The longbowman's new key, the swordsman's lost one, and the global key once.
        Assert.Equal(3, changes.Count);
        Assert.Contains((England, 5, "#6003", HotkeyProfile.Encode(new HotkeyBinding(S), false)), changes);
        Assert.Contains((0, 0, "All idle Citizens", HotkeyProfile.Encode(new HotkeyBinding(59, HotkeyBinding.Shift), true)), changes);

        HotkeyProfile again = Build();
        foreach ((int nation, int group, string name, int value) in changes)
        {
            again.Restore(nation, group, name, value);
        }

        Assert.True(again.TryGetKey(England, Longbowman, out HotkeyBinding bow));
        Assert.Equal(S, bow.Key);
        Assert.False(again.TryGetKey(England, Swordsman, out _));
        Assert.True(again.TryGetKey(Korea, 0, "All idle Citizens", out HotkeyBinding idle));
        Assert.Equal(new HotkeyBinding(59, HotkeyBinding.Shift), idle);

        HotkeyProfile copy = again.Copy();
        again.Reset();
        Assert.Empty(again.Changes());
        Assert.Equal(3, copy.Changes().Count);
    }
}
