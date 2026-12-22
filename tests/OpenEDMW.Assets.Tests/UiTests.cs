using System.Buffers.Binary;
using System.Text;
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
