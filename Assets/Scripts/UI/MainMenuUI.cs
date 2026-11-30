using UnityEngine;
using UnityEngine.UI;

public class MainMenuUI : MonoBehaviour {


    [SerializeField] private Button playMultiplayerButton;
    [SerializeField] private Button playSingleplayerButton;
    [SerializeField] private Button quitButton;


    private void Awake() {
        playMultiplayerButton.onClick.AddListener(() => {
            KitchenGameMultiplayer.playMultiplayer = true;
            Loader.Load(Loader.Scene.LobbyScene);
        });
        playSingleplayerButton.onClick.AddListener(() => {
            // Remix: solo runs the same host code (bots optional) as an online match.
            KitchenGameMultiplayer.playMultiplayer = false;
            KitchenGameLobby.ClearSession();
            Loader.Load(Loader.Scene.LobbyScene);
        });
        quitButton.onClick.AddListener(() => {
            Application.Quit();
        });
#if UNITY_WEBGL
        // There is nothing to quit to in a browser tab.
        quitButton.gameObject.SetActive(false);
#endif

        Time.timeScale = 1f;
    }

    private void Start() {
        // Remix: an invite link (?room=CODE) or a tab that was in a room goes straight to the lobby,
        // which joins or rejoins it.
        if (KitchenGameLobby.HasSavedSession || KitchenGameLobby.HasPendingUrlRoom) {
            KitchenGameMultiplayer.playMultiplayer = true;
            Loader.Load(Loader.Scene.LobbyScene);
        }
    }

}
