using System;
using KitchenCoop;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The room as every peer sees it: the seats and whether the match has started. Spawned by the
/// host once, kept across scene loads (DestroyWithScene = false), so a player who reconnects in
/// the middle of the match receives the current seats with the rest of the scene.
/// (The course kept this list on an in-scene object and refused late joins.)
/// </summary>
public class RoomState : NetworkBehaviour {

    public static RoomState Instance { get; private set; }

    public event EventHandler OnSeatsChanged;

    private NetworkList<PlayerData> seats;
    private readonly NetworkVariable<bool> matchStarted = new NetworkVariable<bool>(false);

    public int SeatCount => seats.Count;
    public bool MatchStarted => matchStarted.Value;

    private void Awake() {
        seats = new NetworkList<PlayerData>();
    }

    public override void OnNetworkSpawn() {
        Instance = this;
        seats.OnListChanged += _ => OnSeatsChanged?.Invoke(this, EventArgs.Empty);
        OnSeatsChanged?.Invoke(this, EventArgs.Empty);
    }

    public override void OnNetworkDespawn() {
        if (Instance == this) Instance = null;
    }

    public PlayerData GetSeat(int index) => seats[index];

    public int IndexOfClient(ulong clientId) {
        for (int i = 0; i < seats.Count; i++) {
            if (!seats[i].isBot && seats[i].isConnected && seats[i].clientId == clientId) return i;
        }
        return -1;
    }

    // ---------------- host ----------------

    /// <summary>Copies the host's table into the network list, touching only seats that changed.</summary>
    public void Publish(SeatTable table) {
        if (!IsServer) return;
        for (int i = 0; i < table.Count; i++) {
            PlayerData data = ToData(table[i]);
            if (i < seats.Count) {
                if (!seats[i].Equals(data)) seats[i] = data;
            } else {
                seats.Add(data);
            }
        }
        while (seats.Count > table.Count) seats.RemoveAt(seats.Count - 1);
    }

    public void SetMatchStarted() {
        if (IsServer) matchStarted.Value = true;
    }

    private static PlayerData ToData(Seat seat) {
        return new PlayerData {
            clientId = seat.ClientId,
            colorId = seat.ColorId,
            playerName = Truncate(seat.Name),
            playerId = Truncate(seat.PlayerId),
            isBot = seat.IsBot,
            isConnected = seat.IsConnected,
            isReady = seat.IsReady,
        };
    }

    private static string Truncate(string s) {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length > 30 ? s.Substring(0, 30) : s;
    }

    // ---------------- requests from any peer (validated by the host) ----------------

    public void RequestColor(int colorId) => ChangeColorRpc(colorId);
    public void RequestReady() => SetReadyRpc();

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void ChangeColorRpc(int colorId, RpcParams rpcParams = default) {
        KitchenGameMultiplayer.Instance.ServerChangeColor(rpcParams.Receive.SenderClientId, colorId);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SetReadyRpc(RpcParams rpcParams = default) {
        KitchenGameMultiplayer.Instance.ServerSetReady(rpcParams.Receive.SenderClientId);
    }
}
