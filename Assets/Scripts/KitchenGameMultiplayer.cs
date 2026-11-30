using System;
using System.Collections.Generic;
using KitchenCoop;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

/// <summary>
/// Connection manager and seat authority (lives in LobbyScene, kept across scenes).
///
/// Remix changes from the course version:
/// - Seats are keyed by the Authentication player id sent in the connection payload, so a
///   reload or a dropped connection gets the same chef back mid-match (the course refused
///   every connection once the game had started).
/// - Bot seats: the host can add bots, and a person who drops mid-match is played by a bot
///   until they return.
/// - The seat list lives on <see cref="RoomState"/>, a spawned object that persists across
///   scenes, instead of on this in-scene object.
/// - Kitchen objects are spawned and destroyed only by the host, inside the host's own
///   validated interaction, instead of by fire-and-forget RPCs from any client.
/// </summary>
public class KitchenGameMultiplayer : MonoBehaviour {


    public const int MAX_PLAYER_AMOUNT = SeatTable.MaxSeats;
    private const string PLAYER_PREFS_PLAYER_NAME_MULTIPLAYER = "PlayerNameMultiplayer";
    private static readonly string[] BotNames = { "Bot Basil", "Bot Pepper", "Bot Olive", "Bot Sage" };


    public static KitchenGameMultiplayer Instance { get; private set; }


    public static bool playMultiplayer = true;
    /// <summary>Bots added when playing solo.</summary>
    public static int soloBotCount = 2;


    public event EventHandler OnTryingToJoinGame;
    public event EventHandler OnFailedToJoinGame;
    public event EventHandler OnPlayerDataNetworkListChanged;
    /// <summary>Host only: a person came back to their seat during the match.</summary>
    public event Action<int, ulong> OnSeatReconnected;


    [SerializeField] private KitchenObjectListSO kitchenObjectListSO;
    [SerializeField] private List<Color> playerColorList;


    private string playerName;
    private SeatTable table;
    private readonly Dictionary<ulong, PendingConnection> pending = new Dictionary<ulong, PendingConnection>();
    private NetworkObject roomStatePrefab;
    private RoomState subscribedRoom;

    private struct PendingConnection {
        public Approval approval;
        public string playerId;
        public string playerName;
    }

    [Serializable]
    private class ConnectionPayload {
        public string playerId;
        public string playerName;
    }


    private void Awake() {
        Instance = this;

        DontDestroyOnLoad(gameObject);

        // Remix: the default name is kept per tab, so a reload rejoins under the same name
        // (PlayerPrefs is shared by every tab of the site in a browser).
        string tabName = BrowserBridge.Get(BrowserBridge.Scoped("kc.name"));
        if (string.IsNullOrEmpty(tabName)) {
            tabName = "Chef" + UnityEngine.Random.Range(100, 1000);
            BrowserBridge.Set(BrowserBridge.Scoped("kc.name"), tabName);
        }
        playerName = PlayerPrefs.GetString(PLAYER_PREFS_PLAYER_NAME_MULTIPLAYER, tabName);
        table = new SeatTable(playerColorList.Count);
        roomStatePrefab = Resources.Load<NetworkObject>("RoomState");
    }

    private void Start() {
        if (!playMultiplayer) {
            StartSolo();
        }
    }

    private void Update() {
        // Forward seat changes from whichever RoomState is alive (it spawns after this object).
        if (RoomState.Instance != subscribedRoom) {
            if (subscribedRoom != null) subscribedRoom.OnSeatsChanged -= RoomState_OnSeatsChanged;
            subscribedRoom = RoomState.Instance;
            if (subscribedRoom != null) subscribedRoom.OnSeatsChanged += RoomState_OnSeatsChanged;
            OnPlayerDataNetworkListChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RoomState_OnSeatsChanged(object sender, EventArgs e) {
        OnPlayerDataNetworkListChanged?.Invoke(this, EventArgs.Empty);
    }

    public string GetPlayerName() {
        return playerName;
    }

    public void SetPlayerName(string playerName) {
        this.playerName = playerName;

        PlayerPrefs.SetString(PLAYER_PREFS_PLAYER_NAME_MULTIPLAYER, playerName);
    }


    // ---------------------------------------------------------------- starting

    private void RegisterNetworkPrefabs() {
        NetworkManager manager = NetworkManager.Singleton;
        if (roomStatePrefab != null && !manager.NetworkConfig.Prefabs.Contains(roomStatePrefab.gameObject)) {
            manager.AddNetworkPrefab(roomStatePrefab.gameObject);
        }
    }

    private byte[] BuildPayload() {
        var payload = new ConnectionPayload {
            playerId = OnlineServices.PlayerIdOrLocal,
            playerName = playerName,
        };
        return System.Text.Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload));
    }

    public void StartHost() {
        NetworkManager manager = NetworkManager.Singleton;
        RegisterNetworkPrefabs();
        manager.NetworkConfig.ConnectionApproval = true;
        manager.NetworkConfig.ConnectionData = BuildPayload();
        manager.ConnectionApprovalCallback += NetworkManager_ConnectionApprovalCallback;
        manager.OnClientConnectedCallback += NetworkManager_OnClientConnectedCallback;
        manager.OnClientDisconnectCallback += NetworkManager_Server_OnClientDisconnectCallback;
        manager.StartHost();

        NetworkObject room = Instantiate(roomStatePrefab);
        room.Spawn(destroyWithScene: false);
        room.GetComponent<RoomState>().Publish(table);
    }

    /// <summary>You and bots, no services: the host runs on a transport that connects nobody.</summary>
    private void StartSolo() {
        NetworkManager manager = NetworkManager.Singleton;
        var offline = manager.GetComponent<OfflineTransport>();
        if (offline == null) offline = manager.gameObject.AddComponent<OfflineTransport>();
        manager.NetworkConfig.NetworkTransport = offline;

        for (int i = 0; i < soloBotCount; i++) table.AddBot(BotNames[i % BotNames.Length]);
        StartHost();
        StartMatch();
    }

    public void StartClient() {
        OnTryingToJoinGame?.Invoke(this, EventArgs.Empty);

        NetworkManager manager = NetworkManager.Singleton;
        RegisterNetworkPrefabs();
        manager.NetworkConfig.ConnectionData = BuildPayload();
        manager.OnClientDisconnectCallback += NetworkManager_Client_OnClientDisconnectCallback;
        manager.OnClientConnectedCallback += NetworkManager_Client_OnClientConnectedCallback;
        manager.StartClient();
    }

    private void NetworkManager_Client_OnClientConnectedCallback(ulong clientId) {
        if (clientId == NetworkManager.Singleton.LocalClientId) ReconnectBanner.Mark("connected");
    }

    private void NetworkManager_Client_OnClientDisconnectCallback(ulong clientId) {
        if (NetworkManager.Singleton != null && !NetworkManager.Singleton.IsServer) {
            OnFailedToJoinGame?.Invoke(this, EventArgs.Empty);
        }
    }


    // ---------------------------------------------------------------- host: connections

    private RoomPhase Phase => RoomState.Instance != null && RoomState.Instance.MatchStarted ? RoomPhase.Match : RoomPhase.Room;

    private void NetworkManager_ConnectionApprovalCallback(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response) {
        ConnectionPayload payload = null;
        try {
            payload = JsonUtility.FromJson<ConnectionPayload>(System.Text.Encoding.UTF8.GetString(request.Payload));
        } catch (Exception) {
            // Falls through to the refusal below.
        }

        if (payload == null || string.IsNullOrEmpty(payload.playerId)) {
            response.Approved = false;
            response.Reason = "Could not read your sign-in. Reload the page and try again.";
            return;
        }

        Approval approval = table.Approve(payload.playerId, Phase);
        response.Approved = approval.Approved;
        response.Reason = approval.Reason;
        response.CreatePlayerObject = false;
        if (!approval.Approved) return;

        pending[request.ClientNetworkId] = new PendingConnection {
            approval = approval,
            playerId = payload.playerId,
            playerName = string.IsNullOrWhiteSpace(payload.playerName) ? "Chef" : payload.playerName.Trim(),
        };
    }

    private void NetworkManager_OnClientConnectedCallback(ulong clientId) {
        if (!pending.TryGetValue(clientId, out PendingConnection connection)) return;
        pending.Remove(clientId);

        int seat = table.Connect(connection.approval, connection.playerId, connection.playerName, clientId);
        Publish();

        ulong stale = connection.approval.ReplacesClientId;
        if (stale != Seat.NoClient && stale != clientId && IsConnected(stale)) {
            // The same player opened the game again before the old connection timed out.
            NetworkManager.Singleton.DisconnectClient(stale, "You joined this room from somewhere else.");
        }

        if (Phase == RoomPhase.Match) {
            OnSeatReconnected?.Invoke(seat, clientId);
        }
    }

    private void NetworkManager_Server_OnClientDisconnectCallback(ulong clientId) {
        pending.Remove(clientId);
        if (clientId == NetworkManager.ServerClientId) return;

        RoomPhase phase = Phase;
        int index = table.IndexOfClient(clientId);
        if (index < 0) return;
        string playerId = table[index].PlayerId;

        table.Disconnect(clientId, phase);
        Publish();
        Debug.Log($"[Host] {DateTime.UtcNow:HH:mm:ss.fff} UTC: seat {index} lost its connection ({phase}).");

        if (phase == RoomPhase.Room && KitchenGameLobby.Instance != null) {
            // Free the Lobby slot too, or a closed tab would keep the room "full".
            KitchenGameLobby.Instance.KickPlayer(playerId);
        }
        // During the match the seat stays reserved: the chef keeps its place and what it holds,
        // and KitchenGameManager's bot takes over until the player comes back.
    }

    private static bool IsConnected(ulong clientId) {
        foreach (ulong id in NetworkManager.Singleton.ConnectedClientsIds) {
            if (id == clientId) return true;
        }
        return false;
    }

    private void Publish() {
        if (RoomState.Instance != null) RoomState.Instance.Publish(table);
    }


    // ---------------------------------------------------------------- host: room actions

    public void ServerChangeColor(ulong clientId, int colorId) {
        if (table.TrySetColor(table.IndexOfClient(clientId), colorId)) Publish();
    }

    public void ServerSetReady(ulong clientId) {
        if (Phase != RoomPhase.Room) return;
        table.SetReady(table.IndexOfClient(clientId), true);
        Publish();

        if (table.AllHumansReady) {
            StartMatch();
        }
    }

    private void StartMatch() {
        RoomState.Instance.SetMatchStarted();
        if (KitchenGameLobby.Instance != null) KitchenGameLobby.Instance.LockLobby();
        Loader.LoadNetwork(Loader.Scene.GameScene);
    }

    public bool CanAddBot => NetworkManager.Singleton.IsServer && Phase == RoomPhase.Room && table.Count < MAX_PLAYER_AMOUNT;

    public void AddBot() {
        if (!CanAddBot) return;
        table.AddBot(BotNames[table.BotCount % BotNames.Length]);
        Publish();
    }

    public void KickPlayer(int seatIndex) {
        if (!NetworkManager.Singleton.IsServer || seatIndex < 0 || seatIndex >= table.Count) return;
        Seat seat = table[seatIndex];
        if (seat.IsBot) {
            table.RemoveBot(seatIndex);
            Publish();
            return;
        }
        if (seat.ClientId == NetworkManager.ServerClientId) return;
        if (KitchenGameLobby.Instance != null) KitchenGameLobby.Instance.KickPlayer(seat.PlayerId);
        NetworkManager.Singleton.DisconnectClient(seat.ClientId, "The host removed you from the room.");
        NetworkManager_Server_OnClientDisconnectCallback(seat.ClientId);
    }


    // ---------------------------------------------------------------- kitchen objects (host only)

    public KitchenObject SpawnKitchenObject(KitchenObjectSO kitchenObjectSO, IKitchenObjectParent kitchenObjectParent) {
        if (!NetworkManager.Singleton.IsServer) {
            Debug.LogError("Only the host spawns kitchen objects.");
            return null;
        }
        if (kitchenObjectParent.HasKitchenObject()) {
            return null;
        }

        Transform kitchenObjectTransform = Instantiate(kitchenObjectSO.prefab);
        NetworkObject kitchenObjectNetworkObject = kitchenObjectTransform.GetComponent<NetworkObject>();
        kitchenObjectNetworkObject.Spawn(true);

        KitchenObject kitchenObject = kitchenObjectTransform.GetComponent<KitchenObject>();
        kitchenObject.SetKitchenObjectParent(kitchenObjectParent);
        return kitchenObject;
    }

    public void DestroyKitchenObject(KitchenObject kitchenObject) {
        if (!NetworkManager.Singleton.IsServer) {
            Debug.LogError("Only the host destroys kitchen objects.");
            return;
        }
        if (kitchenObject == null || !kitchenObject.IsSpawned) return;

        kitchenObject.ClearKitchenObjectOnParent();
        kitchenObject.NetworkObject.Despawn(true);
    }

    public int GetKitchenObjectSOIndex(KitchenObjectSO kitchenObjectSO) {
        return kitchenObjectListSO.kitchenObjectSOList.IndexOf(kitchenObjectSO);
    }

    public KitchenObjectSO GetKitchenObjectSOFromIndex(int kitchenObjectSOIndex) {
        if (kitchenObjectSOIndex < 0 || kitchenObjectSOIndex >= kitchenObjectListSO.kitchenObjectSOList.Count) return null;
        return kitchenObjectListSO.kitchenObjectSOList[kitchenObjectSOIndex];
    }


    // ---------------------------------------------------------------- seat queries (any peer)

    public bool IsPlayerIndexConnected(int playerIndex) {
        return RoomState.Instance != null && playerIndex < RoomState.Instance.SeatCount;
    }

    public int GetPlayerDataIndexFromClientId(ulong clientId) {
        return RoomState.Instance != null ? RoomState.Instance.IndexOfClient(clientId) : -1;
    }

    public PlayerData GetPlayerDataFromClientId(ulong clientId) {
        int index = GetPlayerDataIndexFromClientId(clientId);
        return index >= 0 ? RoomState.Instance.GetSeat(index) : default;
    }

    public PlayerData GetPlayerData() {
        return GetPlayerDataFromClientId(NetworkManager.Singleton.LocalClientId);
    }

    public PlayerData GetPlayerDataFromPlayerIndex(int playerIndex) {
        return RoomState.Instance.GetSeat(playerIndex);
    }

    public Color GetPlayerColor(int colorId) {
        return playerColorList[Mathf.Clamp(colorId, 0, playerColorList.Count - 1)];
    }

    public void ChangePlayerColor(int colorId) {
        if (RoomState.Instance != null) RoomState.Instance.RequestColor(colorId);
    }

    private void OnDestroy() {
        if (subscribedRoom != null) subscribedRoom.OnSeatsChanged -= RoomState_OnSeatsChanged;
        NetworkManager manager = NetworkManager.Singleton;
        if (manager != null) {
            manager.ConnectionApprovalCallback -= NetworkManager_ConnectionApprovalCallback;
            manager.OnClientConnectedCallback -= NetworkManager_OnClientConnectedCallback;
            manager.OnClientDisconnectCallback -= NetworkManager_Server_OnClientDisconnectCallback;
            manager.OnClientDisconnectCallback -= NetworkManager_Client_OnClientDisconnectCallback;
        }
        if (Instance == this) Instance = null;
    }

}
