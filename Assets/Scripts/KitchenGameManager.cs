using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix changes from the course version:
/// - One chef per seat (people and bots), spawned when the scene has loaded everywhere.
/// - A person who reconnects gets their own chef back (ownership is handed to their new
///   connection), with whatever it was holding; meanwhile a bot cooked for them.
/// - Pause is local in an online match (it opens the menu without stopping everybody's game,
///   so one player cannot freeze the others). It still stops the game when nobody else is human.
/// - "Ready to start" counts people only; bots are always ready, and a person who reconnects
///   after the countdown is simply in.
/// </summary>
public class KitchenGameManager : NetworkBehaviour {


    public static KitchenGameManager Instance { get; private set; }



    public event EventHandler OnStateChanged;
    public event EventHandler OnLocalGamePaused;
    public event EventHandler OnLocalGameUnpaused;
    public event EventHandler OnMultiplayerGamePaused;
    public event EventHandler OnMultiplayerGameUnpaused;
    public event EventHandler OnLocalPlayerReadyChanged;


    private enum State {
        WaitingToStart,
        CountdownToStart,
        GamePlaying,
        GameOver,
    }


    [SerializeField] private Transform playerPrefab;


    private NetworkVariable<State> state = new NetworkVariable<State>(State.WaitingToStart);
    private bool isLocalPlayerReady;
    private NetworkVariable<float> countdownToStartTimer = new NetworkVariable<float>(3f);
    private NetworkVariable<float> gamePlayingTimer = new NetworkVariable<float>(0f);
    private float gamePlayingTimerMax = 120f;
    private bool isLocalGamePaused = false;
    private NetworkVariable<bool> isGamePaused = new NetworkVariable<bool>(false);
    private readonly HashSet<ulong> readyClients = new HashSet<ulong>();
    private bool chefsSpawned;


    private void Awake() {
        Instance = this;
    }

    private void Start() {
        GameInput.Instance.OnPauseAction += GameInput_OnPauseAction;
        GameInput.Instance.OnInteractAction += GameInput_OnInteractAction;
    }

    public override void OnNetworkSpawn() {
        state.OnValueChanged += State_OnValueChanged;
        isGamePaused.OnValueChanged += IsGamePaused_OnValueChanged;

        if (IsServer) {
            NetworkManager.Singleton.SceneManager.OnLoadEventCompleted += SceneManager_OnLoadEventCompleted;
            NetworkManager.Singleton.OnClientDisconnectCallback += NetworkManager_OnClientDisconnectCallback;
            KitchenGameMultiplayer.Instance.OnSeatReconnected += KitchenGameMultiplayer_OnSeatReconnected;
        }

        if (!IsServer) ReconnectBanner.Mark("match scene");

        if (!IsServer && state.Value != State.WaitingToStart) {
            // Reconnected mid-match: there is nothing to get ready for.
            isLocalPlayerReady = true;
            OnLocalPlayerReadyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public override void OnNetworkDespawn() {
        if (NetworkManager.Singleton != null && NetworkManager.Singleton.SceneManager != null) {
            NetworkManager.Singleton.SceneManager.OnLoadEventCompleted -= SceneManager_OnLoadEventCompleted;
            NetworkManager.Singleton.OnClientDisconnectCallback -= NetworkManager_OnClientDisconnectCallback;
        }
        if (KitchenGameMultiplayer.Instance != null) {
            KitchenGameMultiplayer.Instance.OnSeatReconnected -= KitchenGameMultiplayer_OnSeatReconnected;
        }
        Time.timeScale = 1f;
    }

    private void SceneManager_OnLoadEventCompleted(string sceneName, UnityEngine.SceneManagement.LoadSceneMode loadSceneMode, List<ulong> clientsCompleted, List<ulong> clientsTimedOut) {
        if (chefsSpawned || sceneName != Loader.Scene.GameScene.ToString()) return;
        SpawnChefs();
    }

    private void SpawnChefs() {
        chefsSpawned = true;
        RoomState room = RoomState.Instance;
        for (int seatIndex = 0; seatIndex < room.SeatCount; seatIndex++) {
            PlayerData seat = room.GetSeat(seatIndex);
            Transform playerTransform = Instantiate(playerPrefab);
            Player player = playerTransform.GetComponent<Player>();
            player.SetSeat(seatIndex);

            NetworkObject networkObject = playerTransform.GetComponent<NetworkObject>();
            // A dropped player's chef must stay in the kitchen (the bot takes it over).
            networkObject.DontDestroyWithOwner = true;
            bool human = !seat.isBot && seat.isConnected;
            if (human && seat.clientId != NetworkManager.ServerClientId) {
                networkObject.SpawnWithOwnership(seat.clientId, true);
            } else {
                networkObject.Spawn(true);
            }
        }
    }

    private void KitchenGameMultiplayer_OnSeatReconnected(int seatIndex, ulong clientId) {
        foreach (Player player in Player.AllPlayers) {
            if (player.SeatIndex == seatIndex) {
                player.NetworkObject.ChangeOwnership(clientId);
                // The returning owner may hold a stale position (from its scene sync, before the bot
                // moved the chef). Tell it where the chef really is, so the two views agree.
                player.HandOverTo(clientId);
                Debug.Log($"[Host] Seat {seatIndex} is back (client {clientId}); the bot hands the chef over.");
                return;
            }
        }
    }

    private void NetworkManager_OnClientDisconnectCallback(ulong clientId) {
        readyClients.Remove(clientId);
        // A person who leaves during "press to start" should not block everyone else.
        if (state.Value == State.WaitingToStart) TryStartCountdown();
    }

    private void IsGamePaused_OnValueChanged(bool previousValue, bool newValue) {
        if (isGamePaused.Value) {
            Time.timeScale = 0f;

            OnMultiplayerGamePaused?.Invoke(this, EventArgs.Empty);
        } else {
            Time.timeScale = 1f;

            OnMultiplayerGameUnpaused?.Invoke(this, EventArgs.Empty);
        }
    }

    private void State_OnValueChanged(State previousValue, State newValue) {
        OnStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void GameInput_OnInteractAction(object sender, EventArgs e) {
        if (state.Value == State.WaitingToStart && !isLocalPlayerReady) {
            isLocalPlayerReady = true;
            OnLocalPlayerReadyChanged?.Invoke(this, EventArgs.Empty);

            SetPlayerReadyRpc();
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetPlayerReadyRpc(RpcParams rpcParams = default) {
        readyClients.Add(rpcParams.Receive.SenderClientId);
        TryStartCountdown();
    }

    private void TryStartCountdown() {
        if (state.Value != State.WaitingToStart) return;
        foreach (ulong clientId in NetworkManager.Singleton.ConnectedClientsIds) {
            if (!readyClients.Contains(clientId)) {
                // This player is NOT ready
                return;
            }
        }
        state.Value = State.CountdownToStart;
    }

    private void GameInput_OnPauseAction(object sender, EventArgs e) {
        TogglePauseGame();
    }

    private void Update() {
        if (!IsServer) {
            return;
        }

        switch (state.Value) {
            case State.WaitingToStart:
                break;
            case State.CountdownToStart:
                countdownToStartTimer.Value -= Time.deltaTime;
                if (countdownToStartTimer.Value < 0f) {
                    state.Value = State.GamePlaying;
                    gamePlayingTimer.Value = gamePlayingTimerMax;
                }
                break;
            case State.GamePlaying:
                gamePlayingTimer.Value -= Time.deltaTime;
                if (gamePlayingTimer.Value < 0f) {
                    state.Value = State.GameOver;
                }
                break;
            case State.GameOver:
                break;
        }
    }

    public bool IsGamePlaying() {
        return state.Value == State.GamePlaying;
    }

    public bool IsCountdownToStartActive() {
        return state.Value == State.CountdownToStart;
    }

    public float GetCountdownToStartTimer() {
        return countdownToStartTimer.Value;
    }

    public bool IsGameOver() {
        return state.Value == State.GameOver;
    }

    public bool IsWaitingToStart() {
        return state.Value == State.WaitingToStart;
    }

    public bool IsLocalPlayerReady() {
        return isLocalPlayerReady;
    }

    public float GetGamePlayingTimerNormalized() {
        return 1 - (gamePlayingTimer.Value / gamePlayingTimerMax);
    }

    public float GetGamePlayingTimeLeft() {
        return Mathf.Max(0f, gamePlayingTimer.Value);
    }

    /// <summary>Only the host is a person: pausing stops the game for real.</summary>
    private bool IsOnlyHuman {
        get {
            if (!IsServer || RoomState.Instance == null) return false;
            for (int i = 0; i < RoomState.Instance.SeatCount; i++) {
                PlayerData seat = RoomState.Instance.GetSeat(i);
                if (!seat.isBot && seat.isConnected && seat.clientId != NetworkManager.ServerClientId) return false;
            }
            return true;
        }
    }

    public void TogglePauseGame() {
        isLocalGamePaused = !isLocalGamePaused;
        if (isLocalGamePaused) {
            if (IsOnlyHuman) isGamePaused.Value = true;

            OnLocalGamePaused?.Invoke(this, EventArgs.Empty);
        } else {
            if (IsServer) isGamePaused.Value = false;

            OnLocalGameUnpaused?.Invoke(this, EventArgs.Empty);
        }
    }

}
