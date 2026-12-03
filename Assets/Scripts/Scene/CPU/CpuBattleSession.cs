using UnityEngine;

/// <summary>
/// CPU戦（1P vs CPU）の設定・選択結果を、シーンをまたいで保持する置き場。
///
/// ・CharacterSelectCPUController が書き込み、StageSelectCPUController / インゲーム / リザルトが読む。
/// ・人間のプレイヤーは常に1P、CPUは常に2P側として扱う。
/// ・通常の1v1対戦に入る時は、CharacterSelectController.Start() などで CpuBattleSession.Clear() を呼ぶと、
///   CPU戦のフラグが残ったまま通常対戦に入ってしまうのを防げる。
/// </summary>
public static class CpuBattleSession
{
    public enum CpuDifficulty
    {
        Easy,
        Normal,
        Hard
    }

    /// <summary>今のセッションがCPU戦か。インゲーム側でCPUのAIを有効にするかどうかの判定に使う。</summary>
    public static bool IsCpuBattle;

    // 人間プレイヤー（1P）の選択キャラ
    public static int PlayerCharacterIndex = -1;
    public static string PlayerCharacterName;

    // CPUの選択キャラ
    public static int CpuCharacterIndex = -1;
    public static string CpuCharacterName;

    public static CpuDifficulty Difficulty = CpuDifficulty.Normal;

    // 選択されたステージ（StageSelectCPUControllerが書き込む）
    public static int StageIndex = -1;
    public static string StageName;

    /// <summary>プレイヤーとCPUの両方のキャラが確定しているか。</summary>
    public static bool IsValid => PlayerCharacterIndex >= 0 && CpuCharacterIndex >= 0;

    /// <summary>新しいCPU戦セッションを始める（前回の内容を消して、CPU戦フラグを立てる）。</summary>
    public static void Begin()
    {
        Clear();
        IsCpuBattle = true;
    }

    /// <summary>CPU戦の情報を全て消す。</summary>
    public static void Clear()
    {
        IsCpuBattle = false;
        PlayerCharacterIndex = -1;
        PlayerCharacterName = null;
        CpuCharacterIndex = -1;
        CpuCharacterName = null;
        Difficulty = CpuDifficulty.Normal;
        StageIndex = -1;
        StageName = null;
    }

    // Enter Play Mode Options（ドメインリロード無効）でも、再生のたびに前回の値が残らないようにする
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetOnPlay()
    {
        Clear();
    }
}
