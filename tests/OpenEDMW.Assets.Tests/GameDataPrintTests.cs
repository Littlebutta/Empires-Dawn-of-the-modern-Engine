using OpenEDMW.Assets.Install;
using OpenEDMW.Assets.Vfs;

namespace OpenEDMW.Assets.Tests;

public sealed class GameDataPrintTests
{
    [Fact]
    public void Installs_with_the_same_tables_and_unit_files_print_alike_and_a_patch_tells_them_apart()
    {
        string plain = PrintOf();
        Assert.Equal(8, plain.Length);
        Assert.Equal(plain, PrintOf());

        // What the patches changed: a loose table over the archive's, a loose unit file.
        Assert.NotEqual(plain, PrintOf(looseTable: "patched"));
        Assert.NotEqual(plain, PrintOf(looseUnit: "faster swing"));

        // Another archive: a unit file of another size.
        Assert.NotEqual(plain, PrintOf(archiveUnit: "a longer unit file"));
    }

    [Fact]
    public void Menus_sounds_and_looks_do_not_count()
    {
        string plain = PrintOf();
        Assert.Equal(plain, PrintOf(looseSounds: "other sounds"));
        Assert.Equal(plain, PrintOf(looseMenu: "translated menu"));
    }

    private static string PrintOf(string? looseTable = null, string? looseUnit = null, string archiveUnit = "unit", string? looseSounds = null, string? looseMenu = null)
    {
        using var temp = new TempDirectory();
        temp.Write(Path.Combine("Data", "data.ssa"), TestArchives.BuildRass(
            ("db\\dbobjects.dat", "disc"u8.ToArray()),
            ("db\\dbsounds.dat", "sounds"u8.ToArray()),
            ("db\\dbuiforms.dat", "menu"u8.ToArray()),
            ("units\\inf_longbow.udf", System.Text.Encoding.ASCII.GetBytes(archiveUnit)),
            ("textures\\grass.sst", "grass"u8.ToArray())));
        temp.Write(Path.Combine("Data", "moredata.ssa"), TestArchives.BuildRass(("db\\dbtechtree.dat", "tree"u8.ToArray())));
        Write(temp, looseTable, "db", "dbobjects.dat");
        Write(temp, looseUnit, "units", "inf_knight.udf");
        Write(temp, looseSounds, "db", "dbsounds.dat");
        Write(temp, looseMenu, "db", "dbuiforms.dat");

        Assert.True(InstallLocator.TryValidate(temp.Path, InstallSource.Explicit, out GameInstall? install, out _));
        using GameFileSystem files = GameFileSystem.Mount(install);
        return GameDataPrint.Compute(files);
    }

    private static void Write(TempDirectory temp, string? text, string folder, string name)
    {
        if (text is not null)
        {
            temp.Write(Path.Combine("Data", folder, name), System.Text.Encoding.ASCII.GetBytes(text));
        }
    }
}
