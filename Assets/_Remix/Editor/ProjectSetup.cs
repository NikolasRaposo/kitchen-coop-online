using System.IO;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The scene and prefab changes of the remix, done in code so they can be reviewed and re-run:
///   Unity -batchmode -quit -executeMethod ProjectSetup.Setup
///   Unity -batchmode -quit -executeMethod ProjectSetup.BuildWebGL
/// </summary>
public static class ProjectSetup {

    private const string RoomStatePrefabPath = "Assets/_Remix/Resources/RoomState.prefab";
    private const string BuildDir = "Builds/WebGL";

    private static readonly string[] Scenes = {
        "Assets/Scenes/MainMenuScene.unity",
        "Assets/Scenes/LoadingScene.unity",
        "Assets/Scenes/LobbyScene.unity",
        "Assets/Scenes/CharacterSelectScene.unity",
        "Assets/Scenes/GameScene.unity",
    };

    [MenuItem("Kitchen Co-op/Apply remix setup")]
    public static void Setup() {
        CreateRoomStatePrefab();
        FixPlayerPrefab();

        foreach (string path in Scenes) {
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            int removed = 0;
            foreach (GameObject root in scene.GetRootGameObjects()) {
                removed += RemoveMissingScripts(root);
            }

            if (path.EndsWith("LobbyScene.unity")) FixLobbyScene(scene);
            if (path.EndsWith("GameScene.unity")) FixGameScene(scene);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log($"[Setup] {path}: removed {removed} missing script(s).");
        }

        var buildScenes = new EditorBuildSettingsScene[Scenes.Length];
        for (int i = 0; i < Scenes.Length; i++) buildScenes[i] = new EditorBuildSettingsScene(Scenes[i], true);
        EditorBuildSettings.scenes = buildScenes;

        ConfigurePlayer();
        AssetDatabase.SaveAssets();
        Debug.Log("[Setup] Done.");
    }

    private static int RemoveMissingScripts(GameObject go) {
        int count = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
        foreach (Transform child in go.transform) count += RemoveMissingScripts(child.gameObject);
        return count;
    }

    private static void CreateRoomStatePrefab() {
        Directory.CreateDirectory(Path.GetDirectoryName(RoomStatePrefabPath));
        if (AssetDatabase.LoadAssetAtPath<GameObject>(RoomStatePrefabPath) != null) return;

        var go = new GameObject("RoomState");
        go.AddComponent<NetworkObject>();
        go.AddComponent<RoomState>();
        PrefabUtility.SaveAsPrefabAsset(go, RoomStatePrefabPath);
        Object.DestroyImmediate(go);
        Debug.Log("[Setup] Created " + RoomStatePrefabPath);
    }

    private static void FixPlayerPrefab() {
        const string path = "Assets/Prefabs/Player.prefab";
        GameObject root = PrefabUtility.LoadPrefabContents(path);
        root.GetComponent<NetworkObject>().DontDestroyWithOwner = true;
        PrefabUtility.SaveAsPrefabAsset(root, path);
        PrefabUtility.UnloadPrefabContents(root);
    }

    private static void FixLobbyScene(Scene scene) {
        foreach (GameObject root in scene.GetRootGameObjects()) {
            // KitchenGameMultiplayer is a plain MonoBehaviour now; its seat list lives on RoomState.
            if (root.GetComponent<KitchenGameMultiplayer>() != null) {
                var networkObject = root.GetComponent<NetworkObject>();
                if (networkObject != null) Object.DestroyImmediate(networkObject, true);
            }

            var transport = root.GetComponent<UnityTransport>();
            if (transport != null) {
                transport.UseWebSockets = true;
                EditorUtility.SetDirty(transport);
            }
        }
    }

    private static void FixGameScene(Scene scene) {
        foreach (GameObject root in scene.GetRootGameObjects()) {
            // Multiplayer Tools' stats monitor (the package was removed); its object is now empty.
            if (root.name == "RuntimeNetStatsMonitor") Object.DestroyImmediate(root);
        }
    }

    private static void ConfigurePlayer() {
        PlayerSettings.companyName = "Nikolas Raposo";
        PlayerSettings.productName = "Kitchen Co-op Online";
        PlayerSettings.runInBackground = true;
        PlayerSettings.WebGL.template = "PROJECT:Responsive";
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
        // Lets the build run from any static host, even one that doesn't send Content-Encoding: br.
        PlayerSettings.WebGL.decompressionFallback = true;
        PlayerSettings.WebGL.dataCaching = true;
        PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
        PlayerSettings.WebGL.nameFilesAsHashes = false;
        PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.WebGL, ManagedStrippingLevel.Low);
        PlayerSettings.stripEngineCode = true;
    }

    [MenuItem("Kitchen Co-op/Build WebGL")]
    public static void BuildWebGL() {
        ConfigurePlayer();
        var options = new BuildPlayerOptions {
            scenes = Scenes,
            locationPathName = BuildDir,
            target = BuildTarget.WebGL,
            options = BuildOptions.None,
        };
        BuildReport report = BuildPipeline.BuildPlayer(options);
        Debug.Log($"[Build] WebGL {report.summary.result}: {report.summary.totalSize / (1024f * 1024f):0.0} MB, {report.summary.totalErrors} errors, {report.summary.totalTime.TotalSeconds:0} s");
        if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
