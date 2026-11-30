using TMPro;
using UnityEngine;

/// <summary>Name above each chef, saying who drives it: a person, a bot, or a bot covering for someone who dropped.</summary>
public class ChefNameTag : MonoBehaviour {

    private TextMeshPro text;
    private string shown;

    public static ChefNameTag Create(Player player) {
        var go = new GameObject("NameTag");
        go.transform.SetParent(player.transform, false);
        go.transform.localPosition = new Vector3(0f, 2.35f, 0f);

        var tag = go.AddComponent<ChefNameTag>();
        tag.text = go.AddComponent<TextMeshPro>();
        tag.text.alignment = TextAlignmentOptions.Center;
        tag.text.fontSize = 3.2f;
        tag.text.textWrappingMode = TextWrappingModes.NoWrap;
        // Dark text: the kitchen floor is white.
        tag.text.color = new Color32(28, 30, 44, 255);
        tag.text.fontStyle = FontStyles.Bold;
        tag.text.rectTransform.sizeDelta = new Vector2(8f, 1f);
        tag.text.text = "";
        return tag;
    }

    public void SetSeat(PlayerData seat) {
        string label;
        if (seat.isBot) {
            label = seat.playerName.ToString();
        } else if (!seat.isConnected) {
            label = seat.playerName + " <size=70%><color=#C2410C>(away, bot cooking)</color></size>";
        } else {
            label = seat.playerName.ToString();
        }
        if (label == shown) return;
        shown = label;
        text.text = label;
    }

    private void LateUpdate() {
        Camera cam = Camera.main;
        if (cam != null) transform.forward = cam.transform.forward;
    }
}
