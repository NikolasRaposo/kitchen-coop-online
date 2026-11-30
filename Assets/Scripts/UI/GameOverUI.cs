using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

public class GameOverUI : MonoBehaviour {


    [SerializeField] private TextMeshProUGUI recipesDeliveredText;
    [SerializeField] private Button playAgainButton;


    private void Awake() {
        playAgainButton.onClick.AddListener(() => {
            KitchenGameLobby.Instance?.LeaveLobby();
            KitchenGameLobby.ClearSession();
            NetworkManager.Singleton.Shutdown();
            Loader.Load(Loader.Scene.MainMenuScene);
        });
    }

    private void Start() {
        KitchenGameManager.Instance.OnStateChanged += KitchenGameManager_OnStateChanged;

        Hide();
    }

    private void KitchenGameManager_OnStateChanged(object sender, System.EventArgs e) {
        if (KitchenGameManager.Instance.IsGameOver()) {
            // The match is over: a reload should open the menu, not rejoin a finished room.
            KitchenGameLobby.ClearSession();
            if (Unity.Netcode.NetworkManager.Singleton.IsServer && KitchenGameLobby.Instance != null) {
                KitchenGameLobby.Instance.DeleteLobby();
            }

            Show();

            recipesDeliveredText.text = DeliveryManager.Instance.GetSuccessfulRecipesAmount().ToString();
        } else {
            Hide();
        }
    }

    private void Show() {
        gameObject.SetActive(true);

        playAgainButton.Select();
    }

    private void Hide() {
        gameObject.SetActive(false);
    }


}
