using OpenEDMW.Launcher.Core;

namespace OpenEDMW.Launcher.Tests;

public class GameStartTests
{
    private const string Gen0Size = "DOTNET_GCgen0size";

    [Fact]
    public void GameStartsInItsFolderWithTheArgumentsAndAFixedYoungGeneration()
    {
        string executable = Path.Combine(Path.GetTempPath(), "game", "OpenEDMW.exe");
        string? before = Environment.GetEnvironmentVariable(Gen0Size);
        try
        {
            Environment.SetEnvironmentVariable(Gen0Size, null);
            var startInfo = UpdateService.CreateGameStartInfo(executable, "--menu");

            Assert.Equal(executable, startInfo.FileName);
            Assert.Equal(Path.GetDirectoryName(executable), startInfo.WorkingDirectory);
            Assert.Equal("--menu", startInfo.Arguments);
            Assert.False(startInfo.UseShellExecute);
            Assert.Equal("0x1000000", startInfo.Environment[Gen0Size]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Gen0Size, before);
        }
    }

    [Fact]
    public void ASettingAlreadyOnTheComputerIsKept()
    {
        string executable = Path.Combine(Path.GetTempPath(), "game", "OpenEDMW.exe");
        string? before = Environment.GetEnvironmentVariable(Gen0Size);
        try
        {
            Environment.SetEnvironmentVariable(Gen0Size, "0x800000");
            Assert.Equal("0x800000", UpdateService.CreateGameStartInfo(executable, string.Empty).Environment[Gen0Size]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Gen0Size, before);
        }
    }
}
