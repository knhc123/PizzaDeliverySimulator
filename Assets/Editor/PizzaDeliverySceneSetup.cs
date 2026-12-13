#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.IO;
using System.Collections.Generic;

public static class PizzaDeliverySceneSetup
{
    [MenuItem("Pizza Delivery/1. Configure MainMenu and PizzaCity Scenes")]
    public static void Install()
    {
        if (EditorApplication.isPlaying)
        {
            EditorUtility.DisplayDialog("Play 중지", "Play 모드를 먼저 중지하세요.", "확인");
            return;
        }

        string main = "Assets/Scenes/MainMenu.unity";
        Directory.CreateDirectory("Assets/Scenes");
        if (!File.Exists(main))
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Pizza Delivery Controller").AddComponent<PizzaGame>();
            AddCamera();
            EditorSceneManager.SaveScene(scene, main);
        }

        // Search the existing scene instead of generating a blank Game scene.
        string city = null;
        foreach (string guid in AssetDatabase.FindAssets("t:Scene"))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (Path.GetFileNameWithoutExtension(path) == "PizzaCity")
            {
                city = path;
                break;
            }
        }
        if (string.IsNullOrEmpty(city))
        {
            EditorUtility.DisplayDialog("PizzaCity 씬을 찾을 수 없음",
                "프로젝트에서 PizzaCity.unity 씬을 찾지 못했습니다. 기존 도시 씬이 있는지 확인하세요. 새로운 빈 씬은 생성하지 않았습니다.", "확인");
            return;
        }

        // Make sure the menu contains the persistent network/game controller.
        var menuScene = EditorSceneManager.OpenScene(main);
        if (Object.FindFirstObjectByType<PizzaGame>() == null)
            new GameObject("Pizza Delivery Controller").AddComponent<PizzaGame>();
        if (Camera.main == null) AddCamera();
        EditorSceneManager.MarkSceneDirty(menuScene);
        EditorSceneManager.SaveScene(menuScene);

        // Keep other scenes in the list, but put MainMenu first and PizzaCity second.
        var list = new List<EditorBuildSettingsScene> {
            new EditorBuildSettingsScene(main, true),
            new EditorBuildSettingsScene(city, true)
        };
        foreach (var entry in EditorBuildSettings.scenes)
            if (entry.path != main && entry.path != city)
                list.Add(entry);
        EditorBuildSettings.scenes = list.ToArray();
        EditorSceneManager.OpenScene(main);
        EditorUtility.DisplayDialog("완료",
            "MainMenu와 기존 PizzaCity 씬을 빌드 씬 목록에 등록했습니다.\n" +
            "씬 전환 대상: PizzaCity\n" +
            "File > Build Profiles > Scene List에서도 두 씬이 활성화되어 있는지 확인하세요.", "확인");
    }

    static void AddCamera()
    {
        var go = new GameObject("Main Camera");
        go.tag = "MainCamera";
        var cam = go.AddComponent<Camera>();
        cam.enabled = true;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(.65f,.82f,.96f);
        go.AddComponent<AudioListener>();
    }
}
#endif
