using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Remix: when a guest's connection drops unexpectedly, it does not end the game for them any
/// more. The tab goes back through the menu and rejoins its room (the same path as a page
/// reload), and the host's bot keeps their chef cooking meanwhile. This panel only shows when the
/// host closed the room or removed the player on purpose.
/// </summary>
public class HostDisconnectUI : MonoBehaviour {


    [SerializeField] private Button playAgainButton;


    private bool handled;


    private void Awake() {
        playAgainButton.onClick.AddListener(() => {
            KitchenGameLobby.ClearSession();
            Loader.Load(Loader.Scene.MainMenuScene);
        });
    }

    private void Start() {
        NetworkManager.Singleton.OnClientDisconnectCallback += NetworkManager_OnClientDisconnectCallback;

        Hide();
    }

    private void OnDestroy() {
        if (NetworkManager.Singleton != null) {
            NetworkManager.Singleton.OnClientDisconnectCallback -= NetworkManager_OnClientDisconnectCallback;
        }
    }

    private void NetworkManager_OnClientDisconnectCallback(ulong clientId) {
        NetworkManager manager = NetworkManager.Singleton;
        if (handled || manager == null) return;
        // The host hears about every guest; only a guest losing its own connection matters here.
        if (manager.IsServer) return;
        if (clientId != manager.LocalClientId && clientId != NetworkManager.ServerClientId) return;
        handled = true;

        bool gameOver = KitchenGameManager.Instance != null && KitchenGameManager.Instance.IsGameOver();
        if (!string.IsNullOrEmpty(manager.DisconnectReason) || gameOver) {
            // Removed on purpose, replaced by another tab, or the match is over: nothing to rejoin.
            KitchenGameLobby.ClearSession();
            Show();
            return;
        }

        // Unexpected drop: rejoin through the menu, exactly like a reload.
        ReconnectBanner.Show("Connection lost. Rejoining your kitchen...");
        Loader.Load(Loader.Scene.MainMenuScene);
    }

    private void Show() {
        gameObject.SetActive(true);

        playAgainButton.Select();
    }

    private void Hide() {
        gameObject.SetActive(false);
    }

}
