namespace OpenEDMW.Net;

/// <summary>
/// What a computer runs, as a lobby compares it before letting someone in: the program's
/// version for people to read, a print of its code (two builds of one version differ), and a
/// print of the original game's files that a match is played from. Every computer in a match
/// needs the same, or their games drift apart; the original refused another version too ("To
/// join this game you need version %s.  You are running version %s.", string 10008).
/// </summary>
/// <param name="Version">The program's version, such as "0.1.15".</param>
/// <param name="Code">A print of the program's code.</param>
/// <param name="Data">A print of the game files a match is played from.</param>
public readonly record struct BuildStamp(string Version, string Code, string Data)
{
    private const char Separator = '|';

    /// <summary>The version and code print, for people to read: "0.1.15 (build 1a2b3c4d)".</summary>
    public string Label => Code.Length == 0 || Code == Version ? Version : $"{Version} (build {Code})";

    /// <summary>The stamp as the lobby sends it.</summary>
    public override string ToString() => string.Join(Separator, Version, Code, Data);

    /// <summary>A stamp as the lobby sent it; anything else is taken as a version alone.</summary>
    public static BuildStamp Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] parts = text.Split(Separator);
        return parts.Length == 3 ? new BuildStamp(parts[0], parts[1], parts[2]) : new BuildStamp(text, text, string.Empty);
    }

    /// <summary>Why someone running <paramref name="joiner"/> cannot play with a host running <paramref name="host"/>; null when they can.</summary>
    public static string? Mismatch(string host, string joiner)
    {
        if (string.Equals(host, joiner, StringComparison.Ordinal))
        {
            return null;
        }

        BuildStamp hosts = Parse(host);
        BuildStamp theirs = Parse(joiner);
        if (!string.Equals(hosts.Version, theirs.Version, StringComparison.Ordinal) || !string.Equals(hosts.Code, theirs.Code, StringComparison.Ordinal))
        {
            return $"To join this game you need OpenEDMW {hosts.Label}. You are running OpenEDMW {theirs.Label}. Everyone needs the same version: update OpenEDMW with its launcher.";
        }

        return "Your Empires: Dawn of the Modern World files differ from the host's (another version or patch of the original game). Everyone needs the same game files.";
    }
}
