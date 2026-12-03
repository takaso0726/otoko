using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 「一個前のシーン」を記録する共通クラス。
/// ゲーム起動時に自動で登録され（シーンに置く必要はない）、シーンが切り替わるたびに直前のシーン名を覚えておく。
/// Bボタンで前のシーンへ戻す処理（MainMenuController / StageSelectController など）から参照する。
/// </summary>
public static class SceneHistory
{
    static string currentSceneName;

    /// <summary>一個前のシーン名。記録が無い（起動後まだ遷移していない）場合は空。</summary>
    public static string PreviousSceneName { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        currentSceneName = SceneManager.GetActiveScene().name;
        PreviousSceneName = null;
        SceneManager.sceneLoaded -= OnSceneLoaded; // エディタのDomain Reload無効時の二重登録防止
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single) return;   // 加算ロードは「遷移」とみなさない
        if (scene.name == currentSceneName) return; // 同じシーンの読み直しでは更新しない
        PreviousSceneName = currentSceneName;
        currentSceneName = scene.name;
    }
}
