using System.Reflection;
using System.Runtime.InteropServices;
using Steamworks;
using Steamworks.Data;

namespace OpenEDMW.Net;

/// <summary>
/// Starts Steam when it is there and wraps the bits of it a match needs: the player's name,
/// friends-only lobbies, the invite overlay and invites accepted from Steam. Everything is
/// optional: without Steam (or without steam_api64.dll) <see cref="TryStart"/> says why and the
/// game carries on with direct connections only.
/// </summary>
public static class SteamService
{
    /// <summary>
    /// Valve's public test app ("Spacewar"), which every Steam account may use while a game has
    /// no app id of its own. Invites then show "Spacewar" in the friends list.
    /// </summary>
    public const uint DevelopmentAppId = 480;

    /// <summary>Lobby data key that marks lobbies made by OpenEDMW.</summary>
    public const string GameKey = "openedmw";

    private static bool _hooked;
    private static bool _resolverSet;
    private static string[] _searchFolders = Array.Empty<string>();

    /// <summary>Raised when the player accepted an invite or clicked "Join game" in Steam.</summary>
    public static event Action<ulong>? JoinRequested;

    /// <summary>True once Steam is running for this game.</summary>
    public static bool IsRunning { get; private set; }

    /// <summary>Why Steam did not start; null when it did or was not tried.</summary>
    public static string? Error { get; private set; }

    /// <summary>The player's Steam id; 0 without Steam.</summary>
    public static ulong LocalId => IsRunning ? SteamClient.SteamId.Value : 0;

    /// <summary>The player's Steam name; the machine's user name without Steam.</summary>
    public static string PlayerName => IsRunning ? SteamClient.Name : Environment.UserName;

    /// <summary>Starts Steam for the given app; false (with <see cref="Error"/>) when it cannot.</summary>
    /// <param name="appId">The Steam app id.</param>
    /// <param name="searchFolders">
    /// Folders to look in for steam_api64.dll before the usual places. Godot loads the game's
    /// code without searching its build folder for native libraries, so the client names it here.
    /// </param>
    public static bool TryStart(uint appId = DevelopmentAppId, IReadOnlyList<string>? searchFolders = null)
    {
        if (IsRunning)
        {
            return true;
        }

        UseNativeLibraryFrom(searchFolders);

        try
        {
            // Callbacks are run from RunCallbacks on the game's own thread, never in the background.
            SteamClient.Init(appId, false);
            IsRunning = SteamClient.IsValid;
            Error = IsRunning ? null : "Steam did not accept the game.";
        }
        catch (DllNotFoundException)
        {
            Error = "steam_api64.dll was not found next to the game.";
        }
        catch (Exception exception)
        {
            Error = $"Steam is not running or not signed in ({exception.Message}).";
        }

        if (IsRunning && !_hooked)
        {
            _hooked = true;
            SteamFriends.OnGameLobbyJoinRequested += (lobby, _) => JoinRequested?.Invoke(lobby.Id.Value);
        }

        return IsRunning;
    }

    /// <summary>
    /// Points Steamworks' native calls at steam_api64.dll in the given folders, then beside this
    /// library, then the program's own folder.
    /// </summary>
    private static void UseNativeLibraryFrom(IReadOnlyList<string>? searchFolders)
    {
        var folders = new List<string>();
        if (searchFolders is not null)
        {
            folders.AddRange(searchFolders);
        }

        string? here = Path.GetDirectoryName(typeof(SteamService).Assembly.Location);
        if (!string.IsNullOrEmpty(here))
        {
            folders.Add(here);
        }

        folders.Add(AppContext.BaseDirectory);
        _searchFolders = folders.ToArray();
        if (_resolverSet)
        {
            return;
        }

        _resolverSet = true;
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(SteamClient).Assembly, ResolveSteamLibrary);
        }
        catch (InvalidOperationException)
        {
            // Someone already set a resolver for Steamworks; theirs stays.
        }
    }

    private static IntPtr ResolveSteamLibrary(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!name.StartsWith("steam_api", StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        string file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
        foreach (string folder in _searchFolders)
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out IntPtr handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }

    /// <summary>Lets Steam deliver its callbacks; call once a frame.</summary>
    public static void RunCallbacks()
    {
        if (IsRunning)
        {
            SteamClient.RunCallbacks();
        }
    }

    /// <summary>Makes a friends-only lobby with room for the given number of people; null when Steam refused.</summary>
    public static async Task<Lobby?> HostLobbyAsync(int people)
    {
        if (!IsRunning)
        {
            return null;
        }

        Lobby? made = await SteamMatchmaking.CreateLobbyAsync(Math.Clamp(people, 2, 250)).ConfigureAwait(true);
        if (made is not Lobby lobby)
        {
            return null;
        }

        lobby.SetFriendsOnly();
        lobby.SetJoinable(true);
        lobby.SetData(GameKey, "1");
        return lobby;
    }

    /// <summary>Enters a lobby by id, as when an invite was accepted; null when it failed.</summary>
    public static async Task<Lobby?> JoinLobbyAsync(ulong lobbyId)
    {
        if (!IsRunning)
        {
            return null;
        }

        return await SteamMatchmaking.JoinLobbyAsync(lobbyId).ConfigureAwait(true);
    }

    /// <summary>Opens Steam's own window for inviting friends into a lobby.</summary>
    public static void OpenInviteOverlay(Lobby lobby)
    {
        if (IsRunning)
        {
            SteamFriends.OpenGameInviteOverlay(lobby.Id);
        }
    }

    /// <summary>
    /// The player's Steam friends who are online now: id, name, and whether they are in
    /// OpenEDMW already. Friends in the game come first, then by name.
    /// </summary>
    public static IReadOnlyList<(ulong Id, string Name, bool InGame)> OnlineFriends()
    {
        var friends = new List<(ulong Id, string Name, bool InGame)>();
        if (!IsRunning)
        {
            return friends;
        }

        foreach (Friend friend in SteamFriends.GetFriends())
        {
            if (friend.IsOnline)
            {
                friends.Add((friend.Id.Value, friend.Name, friend.IsPlayingThisGame));
            }
        }

        friends.Sort((a, b) => a.InGame != b.InGame ? (a.InGame ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return friends;
    }

    /// <summary>Sends a friend Steam's invite to a lobby; false when Steam refused.</summary>
    public static bool InviteToLobby(Lobby lobby, ulong friendId) => IsRunning && lobby.InviteFriend(friendId);

    /// <summary>Stops the lobby being joinable once the match starts.</summary>
    public static void CloseLobby(Lobby lobby)
    {
        if (IsRunning)
        {
            lobby.SetJoinable(false);
        }
    }

    /// <summary>
    /// The lobby in a <c>+connect_lobby &lt;id&gt;</c> argument, which Steam passes when the game
    /// is started by accepting an invite; 0 when there is none.
    /// </summary>
    public static ulong LobbyFromArguments(IReadOnlyList<string> arguments)
    {
        for (int i = 0; i + 1 < arguments.Count; i++)
        {
            if (arguments[i] == "+connect_lobby" && ulong.TryParse(arguments[i + 1], out ulong id))
            {
                return id;
            }
        }

        return 0;
    }

    /// <summary>Shuts Steam down when the game closes.</summary>
    public static void Stop()
    {
        if (IsRunning)
        {
            SteamClient.Shutdown();
            IsRunning = false;
        }
    }
}
