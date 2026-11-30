using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

/// <summary>
/// A small status line that survives scene loads (the rejoin path goes through the menu), and the
/// stopwatch behind the reconnect numbers in the README: each step of a rejoin is marked, and
/// when the player controls their chef again the whole timeline goes to the browser console.
/// </summary>
public class ReconnectBanner : MonoBehaviour {

    private static ReconnectBanner instance;
    private static float rejoinStartedAt = -1f;
    private static readonly List<string> marks = new List<string>();

    private string message;
    private float hideAt;
    private GUIStyle style;

    public static void Show(string text, float seconds = 8f) {
        Ensure();
        instance.message = text;
        instance.hideAt = Time.unscaledTime + seconds;
        rejoinStartedAt = Time.realtimeSinceStartup;
        marks.Clear();
    }

    public static void Hide() {
        if (instance != null) instance.message = null;
    }

    private static float Origin => rejoinStartedAt >= 0f ? rejoinStartedAt : 0f;

    /// <summary>Records a step of joining or rejoining, in seconds since the drop or since the player started.</summary>
    public static void Mark(string step) {
        marks.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00}s", step, Time.realtimeSinceStartup - Origin));
    }

    /// <summary>Called when the local chef is under our control again.</summary>
    public static void ReportBackInControl(bool afterReload) {
        float since = Time.realtimeSinceStartup - Origin;
        string what = rejoinStartedAt >= 0f ? "the dropped connection" : "the game started in this tab";
        var sb = new StringBuilder();
        sb.AppendFormat(CultureInfo.InvariantCulture, "[Remix] Back in control of the chef {0:0.00} s after {1}.", since, what);
        if (marks.Count > 0) sb.Append(" Steps: ").Append(string.Join(", ", marks)).Append('.');
        sb.AppendFormat(CultureInfo.InvariantCulture, " Kitchen objects that arrived before their counter or chef: {0}.", KitchenObject.ArrivedBeforeParent);
        Debug.Log(sb.ToString());
        rejoinStartedAt = -1f;
        marks.Clear();
        Hide();
    }

    private static void Ensure() {
        if (instance != null) return;
        var go = new GameObject("ReconnectBanner");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<ReconnectBanner>();
    }

    private void OnGUI() {
        if (string.IsNullOrEmpty(message)) return;
        if (Time.unscaledTime > hideAt) {
            message = null;
            return;
        }
        if (style == null) {
            style = new GUIStyle(GUI.skin.box) {
                fontSize = Mathf.Max(16, Screen.height / 36),
                alignment = TextAnchor.MiddleCenter,
            };
            style.normal.textColor = Color.white;
        }
        float w = Mathf.Min(Screen.width - 40f, 640f), h = style.fontSize * 2.4f;
        GUI.Box(new Rect((Screen.width - w) / 2f, 20f, w, h), message, style);
    }
}
