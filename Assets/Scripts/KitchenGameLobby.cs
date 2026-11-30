using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Lobbies;
using Unity.Services.Lobbies.Models;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Lobby + Relay. The Lobby code is the room code players share (also as a ?room=CODE link);
/// the Relay join code travels inside the Lobby data.
///
/// Remix changes from the course version:
/// - Relay over secure WebSockets, so the game runs as a WebGL build.
/// - The Lobby is kept (locked) during the match instead of deleted, and the joined Lobby id is
///   kept in the tab's sessionStorage: a reload or a dropped connection rejoins the same room
///   through <c>ReconnectToLobbyAsync</c> and gets its seat back.
/// - The Relay allocation has one spare slot, so a returning player can connect while Relay
///   still holds their old connection.
/// - Errors carry a readable reason (room full, already cooking, wrong code).
/// </summary>
public class KitchenGameLobby : MonoBehaviour {


    private const string KEY_RELAY_JOIN_CODE = "RelayJoinCode";
    private const string SESSION_LOBBY_ID = "kc.lobby";
    private const string RoomClosedMessage = "Your last room has closed.";


    public static KitchenGameLobby Instance { get; private set; }

    /// <summary>?room=CODE is used once per page load.</summary>
    private static bool urlRoomConsumed;

    /// <summary>This tab was in a room (reload or dropped connection): rejoin it.</summary>
    public static bool HasSavedSession => !string.IsNullOrEmpty(BrowserBridge.Get(BrowserBridge.Scoped(SESSION_LOBBY_ID)));

    /// <summary>The page was opened from an invite link that has not been used yet.</summary>
    public static bool HasPendingUrlRoom => !urlRoomConsumed && !string.IsNullOrEmpty(BrowserBridge.RoomFromUrl());


    public event EventHandler OnCreateLobbyStarted;
    public event EventHandler OnCreateLobbyFailed;
    public event EventHandler OnJoinStarted;
    public event EventHandler OnQuickJoinFailed;
    public event EventHandler OnJoinFailed;
    public event EventHandler<OnLobbyListChangedEventArgs> OnLobbyListChanged;
    public class OnLobbyListChangedEventArgs : EventArgs {
        public List<Lobby> lobbyList;
    }

    /// <summary>Why the last create/join failed, in words a player can act on.</summary>
    public string LastError { get; private set; }
    /// <summary>True while rejoining a room after a reload or a dropped connection.</summary>
    public bool IsRejoining { get; private set; }


    private Lobby joinedLobby;
    private float heartbeatTimer;
    private float listLobbiesTimer;
    private bool busy;



    private void Awake() {
        Instance = this;

        DontDestroyOnLoad(gameObject);
    }

    private async void Start() {
        if (!KitchenGameMultiplayer.playMultiplayer) return;

        try {
            await OnlineServices.EnsureSignedInAsync();
        } catch (Exception e) {
            Fail(OnJoinFailed, e);
            return;
        }

        string savedLobbyId = BrowserBridge.Get(BrowserBridge.Scoped(SESSION_LOBBY_ID));
        string urlRoom = urlRoomConsumed ? null : BrowserBridge.RoomFromUrl();
        urlRoomConsumed = true;

        if (!string.IsNullOrEmpty(savedLobbyId)) {
            await Rejoin(savedLobbyId);
        } else if (!string.IsNullOrEmpty(urlRoom)) {
            JoinWithCode(urlRoom);
        }
    }

    private void Update() {
        HandleHeartbeat();
        HandlePeriodicListLobbies();
    }

    private void HandlePeriodicListLobbies() {
        if (joinedLobby == null && !busy &&
            OnlineServices.IsSignedIn &&
            SceneManager.GetActiveScene().name == Loader.Scene.LobbyScene.ToString()) {

            listLobbiesTimer -= Time.deltaTime;
            if (listLobbiesTimer <= 0f) {
                float listLobbiesTimerMax = 3f;
                listLobbiesTimer = listLobbiesTimerMax;
                ListLobbies();
            }
        }
    }

    private void HandleHeartbeat() {
        if (IsLobbyHost()) {
            heartbeatTimer -= Time.deltaTime;
            if (heartbeatTimer <= 0f) {
                float heartbeatTimerMax = 15f;
                heartbeatTimer = heartbeatTimerMax;

                SendHeartbeat(joinedLobby.Id);
            }
        }
    }

    private static async void SendHeartbeat(string lobbyId) {
        try {
            await LobbyService.Instance.SendHeartbeatPingAsync(lobbyId);
        } catch (LobbyServiceException e) {
            Debug.Log(e);
        }
    }

    private bool IsLobbyHost() {
        return joinedLobby != null && OnlineServices.IsSignedIn && joinedLobby.HostId == AuthenticationService.Instance.PlayerId;
    }

    private async void ListLobbies() {
        try {
            QueryLobbiesOptions queryLobbiesOptions = new QueryLobbiesOptions {
                Filters = new List<QueryFilter> {
                  new QueryFilter(QueryFilter.FieldOptions.AvailableSlots, "0", QueryFilter.OpOptions.GT)
             }
            };
            QueryResponse queryResponse = await LobbyService.Instance.QueryLobbiesAsync(queryLobbiesOptions);

            OnLobbyListChanged?.Invoke(this, new OnLobbyListChangedEventArgs {
                lobbyList = queryResponse.Results
            });
        } catch (LobbyServiceException e) {
            Debug.Log(e);
        }
    }


    // ---------------------------------------------------------------- transport

    private static UnityTransport PrepareTransport() {
        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.UseWebSockets = true;
        // Notice a dropped player in seconds, so the bot takes over the chef quickly.
        transport.DisconnectTimeoutMS = 8000;
        transport.HeartbeatTimeoutMS = 500;
        NetworkManager.Singleton.NetworkConfig.NetworkTransport = transport;
        return transport;
    }


    // ---------------------------------------------------------------- create / join

    public async void CreateLobby(string lobbyName, bool isPrivate) {
        if (busy) return;
        busy = true;
        OnCreateLobbyStarted?.Invoke(this, EventArgs.Empty);
        try {
            await OnlineServices.EnsureSignedInAsync();

            // Room for the 3 guests plus one spare connection for a returning player.
            Allocation allocation = await RelayService.Instance.CreateAllocationAsync(KitchenGameMultiplayer.MAX_PLAYER_AMOUNT);
            string relayJoinCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);

            joinedLobby = await LobbyService.Instance.CreateLobbyAsync(
                string.IsNullOrWhiteSpace(lobbyName) ? "Kitchen" : lobbyName,
                KitchenGameMultiplayer.MAX_PLAYER_AMOUNT,
                new CreateLobbyOptions {
                    IsPrivate = isPrivate,
                    Data = new Dictionary<string, DataObject> {
                        { KEY_RELAY_JOIN_CODE, new DataObject(DataObject.VisibilityOptions.Member, relayJoinCode) }
                    }
                });
            heartbeatTimer = 15f;
            SaveSession();

            PrepareTransport().SetRelayServerData(allocation.ToRelayServerData(OnlineServices.RelayProtocol));
            KitchenGameMultiplayer.Instance.StartHost();
            Loader.LoadNetwork(Loader.Scene.CharacterSelectScene);
        } catch (Exception e) {
            joinedLobby = null;
            Fail(OnCreateLobbyFailed, e);
        } finally {
            busy = false;
        }
    }

    public async void QuickJoin() {
        await JoinAsync(() => LobbyService.Instance.QuickJoinLobbyAsync(), OnQuickJoinFailed);
    }

    public async void JoinWithId(string lobbyId) {
        await JoinAsync(() => LobbyService.Instance.JoinLobbyByIdAsync(lobbyId), OnJoinFailed);
    }

    public async void JoinWithCode(string lobbyCode) {
        lobbyCode = (lobbyCode ?? "").Trim().ToUpperInvariant();
        if (lobbyCode.Length == 0) {
            LastError = "Type a room code first.";
            OnJoinFailed?.Invoke(this, EventArgs.Empty);
            return;
        }
        await JoinAsync(async () => {
            try {
                return await LobbyService.Instance.JoinLobbyByCodeAsync(lobbyCode);
            } catch (LobbyServiceException e) when (e.Reason == LobbyExceptionReason.LobbyConflict) {
                // Already a member (the browser kept our seat): find that lobby and reconnect.
                foreach (string id in await LobbyService.Instance.GetJoinedLobbiesAsync()) {
                    Lobby lobby = await LobbyService.Instance.GetLobbyAsync(id);
                    if (string.Equals(lobby.LobbyCode, lobbyCode, StringComparison.OrdinalIgnoreCase)) {
                        return await LobbyService.Instance.ReconnectToLobbyAsync(id);
                    }
                }
                throw;
            }
        }, OnJoinFailed);
    }

    /// <summary>Back to the room this tab was in (after a reload or a dropped connection).</summary>
    private async Task Rejoin(string lobbyId) {
        IsRejoining = true;
        try {
            await JoinAsync(async () => {
                Lobby lobby = await LobbyService.Instance.ReconnectToLobbyAsync(lobbyId);
                if (lobby.HostId == AuthenticationService.Instance.PlayerId) {
                    // We were the host. Host migration is out of scope: that room is over.
                    try { await LobbyService.Instance.DeleteLobbyAsync(lobby.Id); } catch (LobbyServiceException) { }
                    throw new InvalidOperationException(RoomClosedMessage);
                }
                return lobby;
            }, OnJoinFailed);
        } finally {
            IsRejoining = false;
        }
    }

    private void Fail(EventHandler handler, Exception e) {
        Debug.LogWarning(e);
        LastError = OnlineServices.Describe(e);
        // Rejoining a room whose host is gone fails in Lobby (room deleted) or in Relay (allocation gone).
        if (IsRejoining && (e is RelayServiceException
                            || (e is LobbyServiceException lobby && lobby.Reason == LobbyExceptionReason.LobbyNotFound))) {
            LastError = RoomClosedMessage;
        }
        handler?.Invoke(this, EventArgs.Empty);
    }

    private async Task JoinAsync(Func<Task<Lobby>> getLobby, EventHandler onFailed) {
        if (busy) return;
        busy = true;
        OnJoinStarted?.Invoke(this, EventArgs.Empty);
        try {
            await OnlineServices.EnsureSignedInAsync();
            joinedLobby = await getLobby();
            SaveSession();
            ReconnectBanner.Mark("lobby");

            string relayJoinCode = joinedLobby.Data[KEY_RELAY_JOIN_CODE].Value;
            JoinAllocation joinAllocation = await RelayService.Instance.JoinAllocationAsync(relayJoinCode);
            ReconnectBanner.Mark("relay");

            PrepareTransport().SetRelayServerData(joinAllocation.ToRelayServerData(OnlineServices.RelayProtocol));
            KitchenGameMultiplayer.Instance.StartClient();
        } catch (Exception e) {
            ClearSession();
            joinedLobby = null;
            Fail(onFailed, e);
        } finally {
            busy = false;
        }
    }

    private void SaveSession() {
        if (joinedLobby == null) return;
        BrowserBridge.Set(BrowserBridge.Scoped(SESSION_LOBBY_ID), joinedLobby.Id);
        BrowserBridge.SetRoomInUrl(joinedLobby.LobbyCode);
    }

    /// <summary>Forgets the room in this tab: no automatic rejoin on the next load.</summary>
    public static void ClearSession() {
        BrowserBridge.Remove(BrowserBridge.Scoped(SESSION_LOBBY_ID));
        BrowserBridge.SetRoomInUrl(null);
    }


    // ---------------------------------------------------------------- host / leave

    /// <summary>The match started: nobody new may join, but members can still reconnect.</summary>
    public async void LockLobby() {
        if (!IsLobbyHost()) return;
        try {
            joinedLobby = await LobbyService.Instance.UpdateLobbyAsync(joinedLobby.Id, new UpdateLobbyOptions { IsLocked = true });
        } catch (LobbyServiceException e) {
            Debug.Log(e);
        }
    }

    public async void DeleteLobby() {
        if (joinedLobby != null) {
            string id = joinedLobby.Id;
            joinedLobby = null;
            try {
                await LobbyService.Instance.DeleteLobbyAsync(id);
            } catch (LobbyServiceException e) {
                Debug.Log(e);
            }
        }
    }

    /// <summary>A deliberate leave: frees the Lobby seat (or closes the room for the host).</summary>
    public async void LeaveLobby() {
        ClearSession();
        if (joinedLobby == null) return;

        if (IsLobbyHost()) {
            DeleteLobby();
            return;
        }

        string id = joinedLobby.Id;
        joinedLobby = null;
        try {
            await LobbyService.Instance.RemovePlayerAsync(id, AuthenticationService.Instance.PlayerId);
        } catch (LobbyServiceException e) {
            Debug.Log(e);
        }
    }

    public async void KickPlayer(string playerId) {
        if (IsLobbyHost() && !string.IsNullOrEmpty(playerId)) {
            try {
                await LobbyService.Instance.RemovePlayerAsync(joinedLobby.Id, playerId);
            } catch (LobbyServiceException e) {
                Debug.Log(e);
            }
        }
    }

    public Lobby GetLobby() {
        return joinedLobby;
    }

    private void OnApplicationQuit() {
        // Best effort: a closed host tab should not leave a joinable room behind.
        if (IsLobbyHost()) DeleteLobby();
    }

    private void OnDestroy() {
        if (Instance == this) Instance = null;
    }
}
