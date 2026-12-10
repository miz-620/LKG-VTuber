using System.Collections.Generic;
using System.IO;
using LKGVTuber;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// メニュー「LKG VTuber」から、プロジェクト設定と VTuber 用シーンの作成を行う。
/// </summary>
public static class LKGVTuberSetup
{
    const string PluginDir = "Assets/Looking Glass Plugin";
    const string RpAssetPath = PluginDir + "/Settings/Multiview RP Asset.asset";
    const string ScenePath = "Assets/LKGVTuber/Scenes/LKG VTuber.unity";

    // 実行時に読み込む VRM 用のシェーダー。
    // 「常に含める」に入れると全バリアントがビルドされるので、バリアントの少ないものだけにする。
    static readonly string[] RuntimeShaders =
    {
        "VRM10/Universal Render Pipeline/MToon10",
        "LKGVTuber/MToon10 (LKG)",
        "UniGLTF/UniUnlit",
    };

    // 全バリアント（数十万）のコンパイルでビルドが終わらなくなるので、「常に含める」から外すシェーダー
    static readonly string[] TooHeavyShaders =
    {
        "Universal Render Pipeline/Lit",
        "Universal Render Pipeline/Unlit",
    };

    [MenuItem("LKG VTuber/1. プロジェクトを設定する", priority = 1)]
    public static void SetupProject()
    {
        // ---- LKG の Multiview RP を、既定とすべての品質レベルに設定（LKG の Project Setup と同じ内容） ----
        var rp = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(RpAssetPath);
        if (rp == null)
        {
            EditorUtility.DisplayDialog("LKG VTuber", $"{RpAssetPath} が見つかりません。Looking Glass プラグインが取り込まれているか確認してください。", "OK");
            return;
        }
        GraphicsSettings.defaultRenderPipeline = rp;
        int current = QualitySettings.GetQualityLevel();
        for (int i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = rp;
        }
        QualitySettings.SetQualityLevel(current, false);
        EditorUtility.SetDirty(GraphicsSettings.GetGraphicsSettings());
        EditorUtility.SetDirty(QualitySettings.GetQualitySettings());

        // ---- 実行時に読み込む VRM のシェーダーをビルドに含める ----
        var gs = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
        var list = gs.FindProperty("m_AlwaysIncludedShaders");
        // 以前の版で追加してしまった重いシェーダーを取り除く
        for (int i = list.arraySize - 1; i >= 0; i--)
        {
            var sh = list.GetArrayElementAtIndex(i).objectReferenceValue as Shader;
            if (sh != null && System.Array.IndexOf(TooHeavyShaders, sh.name) >= 0)
            {
                list.GetArrayElementAtIndex(i).objectReferenceValue = null;
                list.DeleteArrayElementAtIndex(i);
            }
        }
        var existing = new HashSet<Object>();
        for (int i = 0; i < list.arraySize; i++) existing.Add(list.GetArrayElementAtIndex(i).objectReferenceValue);
        foreach (var name in RuntimeShaders)
        {
            var shader = Shader.Find(name);
            if (shader == null || existing.Contains(shader)) continue;
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
        }
        gs.ApplyModifiedPropertiesWithoutUndo();

        // ---- 背面に回っても推定を止めない ----
        PlayerSettings.runInBackground = true;
        PlayerSettings.visibleInBackground = true;

        AssetDatabase.SaveAssets();
        Debug.Log("[LKG VTuber] プロジェクト設定を適用しました（Multiview RP / 常に含めるシェーダー / バックグラウンド実行）");
    }

    [MenuItem("LKG VTuber/2. VTuber シーンを作成する", priority = 2)]
    public static void CreateScene()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

        var containerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PluginDir + "/Prefabs/Hologram Container.prefab");
        var finalPassPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PluginDir + "/Prefabs/Final Pass Canvas.prefab");
        var klakPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PluginDir + "/Prefabs/Klak Preview Sender.prefab");
        if (containerPrefab == null || finalPassPrefab == null || klakPrefab == null)
        {
            EditorUtility.DisplayDialog("LKG VTuber", "Looking Glass プラグインのプレハブが見つかりません。", "OK");
            return;
        }

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // ライト（アバターの正面やや上から）
        var light = new GameObject("Directional Light").AddComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = 1.1f;
        light.shadows = LightShadows.None;
        light.transform.rotation = Quaternion.Euler(25f, 160f, 0f);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.6f);

        // LKG 用のカメラ一式。アバターは +Z を向くので、カメラが +Z 側に来るよう 180 度回す
        var container = (GameObject)PrefabUtility.InstantiatePrefab(containerPrefab);
        container.transform.SetPositionAndRotation(new Vector3(0, 1.3f, 0), Quaternion.Euler(0, 180, 0));
        container.transform.localScale = Vector3.one * 0.5f;
        var holoCam = container.GetComponentInChildren<Camera>(true);

        var finalPass = (GameObject)PrefabUtility.InstantiatePrefab(finalPassPrefab);
        PrefabUtility.InstantiatePrefab(klakPrefab);

        // Final Pass Canvas にホログラム用カメラを登録（サンプルシーンと同じ設定）
        var loader = finalPass.GetComponentInChildren<CalibrationLoader>(true);
        if (loader != null && holoCam != null)
        {
            var so = new SerializedObject(loader);
            var cams = so.FindProperty("multiviewCams");
            cams.arraySize = 1;
            cams.GetArrayElementAtIndex(0).objectReferenceValue = holoCam;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        else
        {
            Debug.LogWarning("[LKG VTuber] CalibrationLoader またはホログラムカメラが見つかりませんでした");
        }

        // アプリ本体
        new GameObject("VTuber App").AddComponent<VTuberApp>();

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        EditorSceneManager.SaveScene(scene, ScenePath);

        // ビルド設定の先頭に登録
        var scenes = new List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(ScenePath, true) };
        foreach (var s in EditorBuildSettings.scenes) if (s.path != ScenePath) scenes.Add(s);
        EditorBuildSettings.scenes = scenes.ToArray();

        Debug.Log($"[LKG VTuber] シーンを作成しました: {ScenePath}");
    }
}
