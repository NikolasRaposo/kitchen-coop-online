using System;
using Unity.Netcode;

/// <summary>
/// Remix: "ready" is part of the seat (<see cref="PlayerData.isReady"/>), so it is in the
/// replicated seat list instead of a per-client dictionary filled by ClientRpcs. The host starts
/// the match when every connected person is ready (bots always are).
/// </summary>
public class CharacterSelectReady : NetworkBehaviour {


    public static CharacterSelectReady Instance { get; private set; }


    public event EventHandler OnReadyChanged;


    private void Awake() {
        Instance = this;
    }

    private void Start() {
        KitchenGameMultiplayer.Instance.OnPlayerDataNetworkListChanged += KitchenGameMultiplayer_OnPlayerDataNetworkListChanged;
    }

    public override void OnDestroy() {
        if (KitchenGameMultiplayer.Instance != null) {
            KitchenGameMultiplayer.Instance.OnPlayerDataNetworkListChanged -= KitchenGameMultiplayer_OnPlayerDataNetworkListChanged;
        }
        base.OnDestroy();
    }

    private void KitchenGameMultiplayer_OnPlayerDataNetworkListChanged(object sender, EventArgs e) {
        OnReadyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetPlayerReady() {
        if (RoomState.Instance != null) RoomState.Instance.RequestReady();
    }

    public bool IsPlayerReady(ulong clientId) {
        return KitchenGameMultiplayer.Instance.GetPlayerDataFromClientId(clientId).isReady;
    }

}
