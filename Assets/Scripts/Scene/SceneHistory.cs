using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 「一個前のシーン」を記録する共通クラス。
/// ゲーム起動時に自動で登録され（シーンに置く必要はない）、シーンが切り替わるたびに直前のシーンを覚えておく。
/// 同名の別シーンを区別できるよう、シーン名ではなくパスで記録する。
/// </summary>
public static class SceneHistory
{
    static string currentScenePath;

    /// <summary>一個前のシーンのパス。LoadSceneにそのまま渡せる。記録が無い場合は空。</summary>
    public static string PreviousScenePath { get; private set; }

    /// <summary>一個前のシーン名（表示・ログ用）。同名シーンの区別には使わないこと。</summary>
    public static string PreviousSceneName =>
        string.IsNullOrEmpty(PreviousScenePath) ? "" : System.IO.Path.GetFileNameWithoutExtension(PreviousScenePath);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        currentScenePath = SceneManager.GetActiveScene().path;
        PreviousScenePath = null;
        SceneManager.sceneLoaded -= OnSceneLoaded; // Domain Reload無効時の二重登録防止
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single) return;     // 加算ロードは「遷移」とみなさない
        if (scene.path == currentScenePath) return;   // 同じシーンの読み直しでは更新しない
        PreviousScenePath = currentScenePath;
        currentScenePath = scene.path;
    }
}
