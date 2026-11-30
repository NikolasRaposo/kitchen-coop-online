using TMPro;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.UI;

public class CharacterSelectUI : MonoBehaviour {


    [SerializeField] private Button mainMenuButton;
    [SerializeField] private Button readyButton;
    [SerializeField] private TextMeshProUGUI lobbyNameText;
    [SerializeField] private TextMeshProUGUI lobbyCodeText;


    private Button addBotButton;
    private Button inviteButton;
    private TextMeshProUGUI inviteLabel;
    private float inviteLabelResetTime;


    private void Awake() {
        mainMenuButton.onClick.AddListener(() => {
            KitchenGameLobby.Instance.LeaveLobby();
            NetworkManager.Singleton.Shutdown();
            Loader.Load(Loader.Scene.MainMenuScene);
        });
        readyButton.onClick.AddListener(() => {
            CharacterSelectReady.Instance.SetPlayerReady();
        });

        // Remix: two more buttons, cloned from the course's Ready button so they share its style.
        addBotButton = CloneButton(readyButton, "ADD BOT", new Vector2(0f, -1f), () => KitchenGameMultiplayer.Instance.AddBot());
        inviteButton = CloneButton(readyButton, "COPY INVITE LINK", new Vector2(0f, -2f), CopyInvite);
        inviteLabel = inviteButton.GetComponentInChildren<TextMeshProUGUI>();
    }

    private void Start() {
        Lobby lobby = KitchenGameLobby.Instance.GetLobby();

        if (lobby != null) {
            lobbyNameText.text = "Room: " + lobby.Name;
            lobbyCodeText.text = "Room code: " + lobby.LobbyCode;
        } else {
            // Solo: no room to share. Bots are optional (ADD BOT, and X removes one).
            lobbyNameText.text = "Solo";
            lobbyCodeText.text = "Add bots if you like, then press Ready";
            inviteButton.gameObject.SetActive(false);
        }
    }

    private void Update() {
        addBotButton.gameObject.SetActive(KitchenGameMultiplayer.Instance.CanAddBot);
        if (inviteLabelResetTime > 0f && Time.unscaledTime > inviteLabelResetTime) {
            inviteLabelResetTime = 0f;
            inviteLabel.text = "COPY INVITE LINK";
        }
    }

    private void CopyInvite() {
        Lobby lobby = KitchenGameLobby.Instance.GetLobby();
        if (lobby == null) return;
        string link = BrowserBridge.InviteLink(lobby.LobbyCode) ?? lobby.LobbyCode;
        inviteLabel.text = BrowserBridge.Copy(link) ? "COPIED!" : link;
        inviteLabelResetTime = Time.unscaledTime + 2.5f;
    }

    /// <summary>A copy of <paramref name="template"/> stacked above it, by multiples of its own height.</summary>
    private static Button CloneButton(Button template, string label, Vector2 offsetInHeights, UnityEngine.Events.UnityAction onClick) {
        Button copy = Instantiate(template, template.transform.parent);
        copy.name = label;
        copy.onClick = new Button.ButtonClickedEvent();
        copy.onClick.AddListener(onClick);

        var rect = (RectTransform)copy.transform;
        var source = (RectTransform)template.transform;
        float step = source.rect.height + 16f;
        rect.anchoredPosition = source.anchoredPosition + new Vector2(offsetInHeights.x * source.rect.width, offsetInHeights.y * step);

        TextMeshProUGUI text = copy.GetComponentInChildren<TextMeshProUGUI>();
        if (text != null) text.text = label;
        return copy;
    }

}
