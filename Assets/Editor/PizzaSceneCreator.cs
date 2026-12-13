#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class PizzaSceneCreator
{
    [MenuItem("Pizza Game/Create Playable Scene")]
    public static void Create()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Pizza Game Controller").AddComponent<PizzaGame>();
        System.IO.Directory.CreateDirectory("Assets/Scenes");
        EditorSceneManager.SaveScene(scene, "Assets/Scenes/PizzaDelivery.unity");
        EditorBuildSettings.scenes = new[] {
            new EditorBuildSettingsScene("Assets/Scenes/PizzaDelivery.unity", true)
        };
        Selection.activeGameObject = GameObject.Find("Pizza Game Controller");
        Debug.Log("피자 배달 씬 생성 완료! Unity Services 설정 후 Play를 누르세요.");
    }
}
#endif
