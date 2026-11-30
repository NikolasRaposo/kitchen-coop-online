using System;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Lobbies;
using Unity.Services.Relay;

/// <summary>
/// Unity Gaming Services sign-in, once per browser tab. Each tab uses its own Authentication
/// profile (kept in sessionStorage), so two tabs are two players while a reload keeps the same
/// player id: that id is what gives a reloaded tab its chef back.
/// </summary>
public static class OnlineServices {

    /// <summary>Browsers can only speak WebSockets, so every peer uses secure WebSockets to Relay.</summary>
    public const string RelayProtocol = "wss";

    private static Task signInTask;

    public static bool IsSignedIn =>
        UnityServices.State == ServicesInitializationState.Initialized && AuthenticationService.Instance.IsSignedIn;

    /// <summary>The Authentication player id, or a per-tab id when playing solo without services.</summary>
    public static string PlayerIdOrLocal => IsSignedIn ? AuthenticationService.Instance.PlayerId : "local-" + BrowserBridge.TabId;

    public static Task EnsureSignedInAsync() {
        if (signInTask == null || signInTask.IsFaulted || signInTask.IsCanceled) signInTask = SignInAsync();
        return signInTask;
    }

    private static async Task SignInAsync() {
        if (UnityServices.State != ServicesInitializationState.Initialized) {
            var options = new InitializationOptions().SetProfile(BrowserBridge.TabId);
            await UnityServices.InitializeAsync(options);
        }
        if (!AuthenticationService.Instance.IsSignedIn) {
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }
        ReconnectBanner.Mark("signed in");
    }

    /// <summary>A short message a player can act on.</summary>
    public static string Describe(Exception e) {
        switch (e) {
            case LobbyServiceException lobby when lobby.Reason == LobbyExceptionReason.LobbyNotFound
                                               || lobby.Reason == LobbyExceptionReason.InvalidJoinCode:
                return "Room not found. Check the code.";
            case LobbyServiceException lobby when lobby.Reason == LobbyExceptionReason.LobbyFull:
                return "This room is full (4 chefs).";
            case LobbyServiceException lobby when lobby.Reason == LobbyExceptionReason.LobbyLocked:
                return "This kitchen is already cooking. Ask for a new room code.";
            case LobbyServiceException lobby when lobby.Reason == LobbyExceptionReason.NoOpenLobbies:
                return "No open rooms right now. Create one!";
            case LobbyServiceException lobby:
                return "Lobby error: " + lobby.Reason;
            case RelayServiceException relay:
                return "Relay error: " + relay.Reason;
            case AuthenticationException:
            case RequestFailedException:
                return "Could not reach Unity Gaming Services. Check your connection.";
            default:
                return e.Message;
        }
    }
}
