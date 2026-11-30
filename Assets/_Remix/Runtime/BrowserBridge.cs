using System;
using System.Runtime.InteropServices;
using UnityEngine;

/// <summary>
/// Per-tab storage, clipboard and address bar. In the browser the storage is sessionStorage
/// (one value per tab, kept across reloads); in the Editor and desktop builds it falls back to
/// memory, so each process (or Multiplayer Play Mode clone) is its own player.
/// </summary>
public static class BrowserBridge {

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern string KC_SessionGet(string key);
    [DllImport("__Internal")] private static extern void KC_SessionSet(string key, string value);
    [DllImport("__Internal")] private static extern void KC_SessionRemove(string key);
    [DllImport("__Internal")] private static extern int KC_CopyText(string text);
    [DllImport("__Internal")] private static extern void KC_SetRoomInUrl(string code);
#else
    private static readonly System.Collections.Generic.Dictionary<string, string> memory =
        new System.Collections.Generic.Dictionary<string, string>();
    private static string KC_SessionGet(string key) => memory.TryGetValue(key, out string v) ? v : null;
    private static void KC_SessionSet(string key, string value) => memory[key] = value;
    private static void KC_SessionRemove(string key) => memory.Remove(key);
    private static int KC_CopyText(string text) {
        GUIUtility.systemCopyBuffer = text;
        return 1;
    }
    private static void KC_SetRoomInUrl(string code) { }
#endif

    public static string Get(string key) => KC_SessionGet(key);
    public static void Set(string key, string value) => KC_SessionSet(key, value);
    public static void Remove(string key) => KC_SessionRemove(key);
    public static bool Copy(string text) => KC_CopyText(text) == 1;
    public static void SetRoomInUrl(string code) => KC_SetRoomInUrl(code ?? "");

    /// <summary>A stable id for this tab, used as the Authentication profile.</summary>
    public static string TabId {
        get {
            // iframes on one page share sessionStorage, so ?p=NAME separates them (Tools/side-by-side.html).
            string key = "kc.tab" + UrlParam("p");
            string id = Get(key);
            if (string.IsNullOrEmpty(id)) {
                id = "t" + Guid.NewGuid().ToString("N").Substring(0, 12);
                Set(key, id);
            }
            return id;
        }
    }

    /// <summary>Key prefix so two iframes on one page keep separate session values.</summary>
    public static string Scoped(string key) => key + UrlParam("p");

    /// <summary>Reads ?room=CODE from the page URL.</summary>
    public static string RoomFromUrl() {
        string code = UrlParam("room").Trim().ToUpperInvariant();
        return code.Length > 0 ? code : null;
    }

    /// <summary>Value of a query parameter in the page URL, or "". Letters, digits, '-' and '_' only.</summary>
    public static string UrlParam(string name) {
        string url = Application.absoluteURL;
        if (string.IsNullOrEmpty(url)) return "";
        int q = url.IndexOf('?');
        if (q < 0) return "";
        string prefix = name + "=";
        foreach (string pair in url.Substring(q + 1).Split('&', '#')) {
            if (pair.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                string value = Uri.UnescapeDataString(pair.Substring(prefix.Length));
                var clean = new System.Text.StringBuilder();
                foreach (char ch in value) {
                    if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') clean.Append(ch);
                }
                return clean.Length > 12 ? clean.ToString(0, 12) : clean.ToString();
            }
        }
        return "";
    }

    /// <summary>The page URL with ?room=CODE, for sharing. Null outside the browser.</summary>
    public static string InviteLink(string code) {
        string url = Application.absoluteURL;
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http")) return null;
        int cut = url.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) url = url.Substring(0, cut);
        return url + "?room=" + code;
    }
}
