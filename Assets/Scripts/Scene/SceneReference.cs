using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// インスペクターでシーンファイル（SceneAsset）をドラッグ&ドロップして指定するための型。
/// エディタではSceneAssetを保持し、保存・ビルド時に自動でシーンの「パス」へ変換する。
/// 同名の別シーンがあっても区別できるよう、名前ではなくパスで管理する。
/// </summary>
[System.Serializable]
public class SceneReference : ISerializationCallbackReceiver
{
#if UNITY_EDITOR
    [SerializeField] SceneAsset sceneAsset;   // エディタ専用。ビルドには含まれない
#endif

    [SerializeField, HideInInspector] string scenePath;

    /// <summary>LoadSceneに渡すシーンのパス（例: Assets/Scenes/Story/Stage1.unity）。未設定なら空文字。</summary>
    public string ScenePath => scenePath;

    /// <summary>表示・ログ用のシーン名（拡張子なし）。</summary>
    public string SceneName => string.IsNullOrEmpty(scenePath) ? "" : System.IO.Path.GetFileNameWithoutExtension(scenePath);

    /// <summary>シーンが設定されているか。</summary>
    public bool IsValid => !string.IsNullOrEmpty(scenePath);

    public void OnBeforeSerialize()
    {
#if UNITY_EDITOR
        // 移動・リネームに追従して、保存のたびにパスを更新する。
        scenePath = sceneAsset != null ? AssetDatabase.GetAssetPath(sceneAsset) : "";
#endif
    }

    public void OnAfterDeserialize() { }
}
