using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Users;

//=====================================================
// GameInputManagerCPU：CPU戦（1P vs CPU）専用のキャラ生成スクリプト。
// 対人戦用の GameInputManager の代わりに、CPU戦のシーンへ置く（同じシーンに両方は置かないこと）。
// PlayerInputManagerと同じGameObjectにアタッチしてください（PlayerInputManagerは残す）。
//
// 役割：
//   ・キャラセレクト（CharacterSelectCPUController）が CpuBattleSession に保存した結果から、
//     1P（人間）とCPUを生成する。
//       1P  = CpuBattleSession.PlayerCharacterName / player1SpawnPoint / キーボード + 接続中の全ゲームパッド
//       CPU = CpuBattleSession.CpuCharacterName    / player2SpawnPoint / 入力デバイスなし（PlayerCPUがAI操作）
//   ・CPUは、Enemy ではなく「Player + PlayerCPU」として生成する（PlayerName = "P2"）。
//     人間用のPlayerInputは起動前に無効化するので、1Pの入力デバイスを奪わない。
//   ・難易度は CpuBattleSession.Difficulty をそのまま PlayerCPU が読む。
//   ・生成後の相互参照・カメラ・GameMNG（HPバー等）への接続は、GameInputManager と同じ。
//   ・【デバッグ】F9で、既存の1P/CPUを消して生成し直す（Editor / Development Build のみ）。
//       セレクト済み ... 選択したキャラで再生成
//       未選択       ... Inspector「デバッグ生成」で選んだキャラ・難易度で生成（CPU戦として扱う）
//
// 注意：
//   ・GameMNG側で、このシーン名を勝敗判定のswitchに入れておく必要がある。
//     GameMNG.cs の Start() と Update() にある switch (currentScene) の、"InGame1v1" / "TrainingRoom" と同じ case に
//     このCPU戦のシーン名を1行ずつ追加する（例：case "InGameCPU":）。
//   ・シーンに旧CPU用の Enemy オブジェクトが残っていると、GameMNGがそちらをCPUとして扱うので外すこと。
//=====================================================
[RequireComponent(typeof(PlayerInputManager))]
[DefaultExecutionOrder(-100)]
public class GameInputManagerCPU : MonoBehaviour
{
    [Serializable]
    public class CharacterPrefabEntry
    {
        [Tooltip("CharacterSelectCPUController側のCharacterEntry.characterNameと完全一致させること")]
        public string characterName;
        [Tooltip("Playerが付いたキャラクターのプレハブ（1P・CPU共通）")]
        public GameObject prefab;
    }

    [Header("デバッグ生成（セレクト未選択時にキーで生成するキャラクター）")]
    [Tooltip("デバッグ生成で選べる全キャラクターのプレハブ。")]
    [SerializeField] GameObject[] debugCharacterPrefabs;
    [Tooltip("1P（人間）として生成するキャラクター（上のリストから選択）。")]
    [SerializeField, DebugCharacterSelect] int debugPlayer1Character = 0;
    [Tooltip("CPUとして生成するキャラクター（上のリストから選択）。")]
    [SerializeField, DebugCharacterSelect] int debugCpuCharacter = 0;
    [Tooltip("デバッグ生成時のCPUの難易度。")]
    [SerializeField] CpuBattleSession.CpuDifficulty debugDifficulty = CpuBattleSession.CpuDifficulty.Normal;
    [Tooltip("デバッグ再生成を行うキー（押すたびに既存の1P/CPUを消して生成し直す）")]
    [SerializeField] Key debugSpawnKey = Key.F9;

    [Header("キャラクター名→プレハブの対応表")]
    [SerializeField] CharacterPrefabEntry[] characterPrefabs;

    [Header("生成位置")]
    [SerializeField] Transform player1SpawnPoint;
    [SerializeField] Transform cpuSpawnPoint;

    [Header("該当キャラが見つからなかった場合の保険（任意）")]
    [SerializeField] GameObject fallbackPrefab;

    [Header("シーン内の参照（空なら実行時に自動で探す）")]
    [SerializeField] GameMNG gameMNG;
    [SerializeField] FightingCameraController cameraController;

    [Header("Control Scheme（空なら自動選択）")]
    [SerializeField] string player1ControlScheme = "";

    PlayerInputManager manager;
    bool spawned;    // 二重生成防止
    bool respawning; // 再生成中（Destroyの完了待ち）の連打防止

    public GameObject Player1Instance { get; private set; }
    public GameObject CpuInstance { get; private set; }

    /// <summary>両キャラの生成後に通知（引数: 1P, CPU）</summary>
    public event Action<GameObject, GameObject> OnSpawned;

    void Awake()
    {
        manager = GetComponent<PlayerInputManager>();

        // ボタン押下による自動参加は使わず、こちらから完全に制御する
        manager.DisableJoining();
    }

    void OnEnable()
    {
        InputSystem.onDeviceChange += OnDeviceChange;
    }

    void OnDisable()
    {
        InputSystem.onDeviceChange -= OnDeviceChange;
    }

    void Start()
    {
        if (manager.maxPlayerCount >= 0 && manager.maxPlayerCount < 1)
        {
            Debug.LogWarning("[GameInputManagerCPU] PlayerInputManagerのMax Player Countが1未満です。1Pが生成できないため、1以上（または-1）にしてください。");
        }

        if (!HasCpuSelection())
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // 未選択時は自動生成せず、デバッグキー入力を待つ（Updateで処理）
            Debug.LogWarning($"[GameInputManagerCPU] CPU戦のキャラが選択されていません。{debugSpawnKey}キーでデバッグ生成できます。");
            return;
#else
            Debug.LogWarning("[GameInputManagerCPU] CpuBattleSessionが未設定です（fallbackPrefabを使用）。");
#endif
        }

        SpawnAll(false);
    }

    // セレクト画面でCPU戦のキャラが選ばれているか
    static bool HasCpuSelection()
    {
        return CpuBattleSession.IsCpuBattle && CpuBattleSession.IsValid;
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    void Update()
    {
        if (respawning) return;

        var kb = Keyboard.current;
        if (kb != null && kb[debugSpawnKey].wasPressedThisFrame)
            StartCoroutine(RespawnRoutine());
    }

    // 既存の1P/CPUを消して、1フレーム待ってから生成し直す（Destroyはフレーム終了時に実行されるため）
    IEnumerator RespawnRoutine()
    {
        respawning = true;

        DestroyPlayer(Player1Instance);
        DestroyPlayer(CpuInstance);
        Player1Instance = null;
        CpuInstance = null;
        spawned = false;

        yield return null;

        SpawnAll(!HasCpuSelection());

        respawning = false;
    }

    static void DestroyPlayer(GameObject go)
    {
        if (go != null) Destroy(go);
    }
#endif

    // 1P/CPUの生成から、相互参照・シーン連携・通知までをまとめて行う
    void SpawnAll(bool debugSpawn)
    {
        if (spawned) return;
        spawned = true;

        GameObject prefab1;
        GameObject prefabCpu;

        if (debugSpawn)
        {
            Debug.Log("[GameInputManagerCPU] デバッグ生成を実行します。");

            // セレクトを通っていないので、CPU戦として扱うための情報をここで用意する
            CpuBattleSession.IsCpuBattle = true;
            CpuBattleSession.Difficulty = debugDifficulty;

            prefab1 = GetDebugPrefab(debugPlayer1Character, "1P");
            prefabCpu = GetDebugPrefab(debugCpuCharacter, "CPU");

            MatchCharacters.Player1Name = ResolveCharacterName(prefab1);
            MatchCharacters.Player2Name = ResolveCharacterName(prefabCpu);
        }
        else
        {
            prefab1 = ResolvePrefab(CpuBattleSession.PlayerCharacterName, "1P");
            prefabCpu = ResolvePrefab(CpuBattleSession.CpuCharacterName, "CPU");

            MatchCharacters.Player1Name = CpuBattleSession.PlayerCharacterName;
            MatchCharacters.Player2Name = CpuBattleSession.CpuCharacterName;
        }

        // 1P（人間）を先に生成して、入力デバイスを割り当てる
        Player1Instance = SpawnHuman(prefab1, player1SpawnPoint, "1P", 0, player1ControlScheme, GetP1Devices());
        // CPUは入力デバイスを持たず、PlayerCPUがAI操作する
        CpuInstance = SpawnCpu(prefabCpu, cpuSpawnPoint);

        LinkOpponents(Player1Instance, CpuInstance);
        SetupSceneLinks(Player1Instance, CpuInstance);

        OnSpawned?.Invoke(Player1Instance, CpuInstance);
    }

    // 生成した1PとCPUのenemyPlayerを、お互いに設定する（自動向き合い・押しのけ・投げなど相手を参照する処理用）
    void LinkOpponents(GameObject p1, GameObject cpu)
    {
        if (p1 == null || cpu == null) return;

        var player1 = p1.GetComponent<Player>();
        var playerCpu = cpu.GetComponent<Player>();
        if (player1 == null || playerCpu == null)
        {
            Debug.LogWarning("[GameInputManagerCPU] 生成したオブジェクトにPlayerコンポーネントが見つからず、enemyPlayerを設定できませんでした。");
            return;
        }

        player1.enemyPlayer = playerCpu;
        playerCpu.enemyPlayer = player1;
    }

    // 生成した1P/CPUを、シーン上のカメラ・GameMNG（HPバー/漢気ゲージ）につなぐ。
    //   CPUは "P2" として扱う（GameMNGが "P1"/"P2" でHPバー更新や勝敗判定を振り分けているため）。
    void SetupSceneLinks(GameObject p1, GameObject cpu)
    {
        var player1 = p1 != null ? p1.GetComponent<Player>() : null;
        var playerCpu = cpu != null ? cpu.GetComponent<Player>() : null;

        if (player1 != null) { player1.PlayerName = "P1"; player1.PLayerTagName = "P1"; }
        if (playerCpu != null) { playerCpu.PlayerName = "P2"; playerCpu.PLayerTagName = "P2"; }

        if (player1 != null) player1.ApplyPlayerTagAndLayer("P1");
        if (playerCpu != null) playerCpu.ApplyPlayerTagAndLayer("P2");

        var cam = cameraController != null ? cameraController : FindAnyObjectByType<FightingCameraController>();
        if (cam != null)
        {
            if (player1 != null)
            {
                player1.fightingCamera = cam;
                cam.RegisterTarget(player1.transform);
            }
            if (playerCpu != null)
            {
                playerCpu.fightingCamera = cam;
                cam.RegisterTarget(playerCpu.transform);
            }
        }
        else
        {
            Debug.LogWarning("[GameInputManagerCPU] シーン内にFightingCameraControllerが見つからないため、カメラの追従対象に登録できませんでした。");
        }

        var mng = gameMNG != null ? gameMNG : FindAnyObjectByType<GameMNG>();
        if (mng != null)
        {
            mng.SetPlayers(player1, playerCpu, cam);
        }
        else
        {
            Debug.LogWarning("[GameInputManagerCPU] シーン内にGameMNGが見つからないため、HPバー・漢気ゲージを生成したプレイヤーにつなげませんでした。");
        }

        // マスク方式のゲージ（MaskGauge）にも、生成した1P/CPU(P2)を割り当てる
        var gauges = FindObjectsByType<MaskGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var gauge in gauges)
        {
            gauge.AssignFromSlot(player1, playerCpu);
        }
    }

    // ---- 生成 ----

    // 1P（人間）：PlayerInputManager.JoinPlayer で生成し、キーボード＋全ゲームパッドを割り当てる
    GameObject SpawnHuman(GameObject prefab, Transform spawnPoint, string label,
                          int playerIndex, string controlScheme, InputDevice[] devices)
    {
        if (spawnPoint == null)
        {
            Debug.LogWarning($"[GameInputManagerCPU] {label} 用のspawnPointが設定されていません。");
            return null;
        }
        if (prefab == null)
        {
            Debug.LogWarning($"[GameInputManagerCPU] {label} 用のプレハブが設定されていません。");
            return null;
        }

        if (prefab.GetComponent<PlayerInput>() == null)
        {
            Debug.LogWarning($"[GameInputManagerCPU] {prefab.name} にPlayerInputが付いていないため、JoinPlayerを使わず通常生成します。");
            var plain = Instantiate(prefab, spawnPoint.position, spawnPoint.rotation);
            plain.name = $"{label}_{prefab.name}";
            return plain;
        }

        // JoinPlayerの直前にPlayer Prefabを選択キャラへ差し替える
        manager.playerPrefab = prefab;

        var firstDevice = devices.Length > 0 ? devices[0] : null;
        var scheme = string.IsNullOrEmpty(controlScheme) ? null : controlScheme;
        var pi = manager.JoinPlayer(playerIndex, -1, scheme, firstDevice);

        if (pi == null)
        {
            Debug.LogWarning($"[GameInputManagerCPU] {label} のJoinPlayerに失敗しました。");
            return null;
        }

        // 残りのデバイス（キーボードや2台目以降のパッド）も含めて割り当てを確定する
        Repair(pi.gameObject, devices);

        pi.gameObject.name = $"{label}_{prefab.name}";
        pi.transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);
        Physics.SyncTransforms();
        return pi.gameObject;
    }

    // CPU：入力デバイスを持たない Player として生成し、PlayerCPU（AI）を付ける。
    //   プレハブにはPlayerInputが付いているが、起動すると1Pのデバイスを奪う恐れがあるため、
    //   「非アクティブな親」の下に生成して、起動する前にPlayerInputを無効化してから表に出す。
    GameObject SpawnCpu(GameObject prefab, Transform spawnPoint)
    {
        if (spawnPoint == null)
        {
            Debug.LogWarning("[GameInputManagerCPU] CPU用のspawnPointが設定されていません。");
            return null;
        }
        if (prefab == null)
        {
            Debug.LogWarning("[GameInputManagerCPU] CPU用のプレハブが設定されていません。");
            return null;
        }

        var holder = new GameObject("CpuSpawnHolder");
        holder.SetActive(false);

        var go = Instantiate(prefab, spawnPoint.position, spawnPoint.rotation, holder.transform);

        // 人間用の入力は使わない（Awake/OnEnableが走る前に無効化する）
        var pi = go.GetComponent<PlayerInput>();
        if (pi != null) pi.enabled = false;

        // AI（まだ無ければ追加。プレハブに付けてある場合はそれを使う）
        if (go.GetComponent<PlayerCPU>() == null) go.AddComponent<PlayerCPU>();

        // PlayerName は PlayerCPU の判定に使われるので、起動前に "P2" にしておく
        var player = go.GetComponent<Player>();
        if (player != null) { player.PlayerName = "P2"; player.PLayerTagName = "P2"; }

        // 表に出す（ここで Awake / OnEnable が走る）
        go.transform.SetParent(null, true);
        go.name = $"CPU_{prefab.name}";
        go.transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);
        Destroy(holder);

        Physics.SyncTransforms();
        return go;
    }

    // キャラ名からプレハブを解決する（見つからなければ fallbackPrefab）
    GameObject ResolvePrefab(string characterName, string label)
    {
        var prefab = FindPrefab(characterName);
        if (prefab == null)
        {
            Debug.LogWarning($"[GameInputManagerCPU] {label} の選択キャラ'{characterName}'に対応するプレハブが見つかりません。fallbackPrefabを使用します。");
            prefab = fallbackPrefab;
        }
        return prefab;
    }

    GameObject GetDebugPrefab(int index, string label)
    {
        if (debugCharacterPrefabs != null && index >= 0 && index < debugCharacterPrefabs.Length
            && debugCharacterPrefabs[index] != null)
        {
            return debugCharacterPrefabs[index];
        }

        Debug.LogWarning($"[GameInputManagerCPU] デバッグ生成：{label} に選択されたキャラクター（番号{index}）がdebugCharacterPrefabsに登録されていないため、fallbackPrefabを使用します。");
        return fallbackPrefab;
    }

    // プレハブからキャラ名を逆引きする（対応表に無ければプレハブ名を返す）
    string ResolveCharacterName(GameObject prefab)
    {
        if (prefab == null) return "";

        if (characterPrefabs != null)
        {
            foreach (var entry in characterPrefabs)
            {
                if (entry != null && entry.prefab == prefab)
                    return entry.characterName;
            }
        }
        return prefab.name;
    }

    GameObject FindPrefab(string characterName)
    {
        if (string.IsNullOrEmpty(characterName) || characterPrefabs == null) return null;

        foreach (var entry in characterPrefabs)
        {
            if (entry != null && entry.characterName == characterName)
                return entry.prefab;
        }
        return null;
    }

    // ---- ゲームパッドの抜き差し対応（1Pのみ。CPUは入力デバイスを持たない） ----

    void OnDeviceChange(InputDevice device, InputDeviceChange change)
    {
        if (!(device is Gamepad)) return;

        switch (change)
        {
            case InputDeviceChange.Added:
            case InputDeviceChange.Removed:
            case InputDeviceChange.Reconnected:
            case InputDeviceChange.Disconnected:
                RefreshInputPairing();
                break;
        }
    }

    /// <summary>1Pのデバイス割り当てをやり直す（キャラは再生成しない）</summary>
    public void RefreshInputPairing()
    {
        Repair(Player1Instance, GetP1Devices());
    }

    static void Repair(GameObject go, InputDevice[] devices)
    {
        if (go == null) return;
        var pi = go.GetComponent<PlayerInput>();
        if (pi == null || !pi.user.valid) return;

        pi.user.UnpairDevices();
        foreach (var d in devices)
            InputUser.PerformPairingWithDevice(d, pi.user);
    }

    // 1P：接続中の全ゲームパッド＋キーボード（CPU戦は1人用なので、どのパッドでも操作できるようにする。
    //     キャラセレクト画面と同じ規則）。Gamepadを先頭にしてJoinPlayerへ渡す。
    static InputDevice[] GetP1Devices()
    {
        var list = new List<InputDevice>();
        foreach (var pad in Gamepad.all) list.Add(pad);
        if (Keyboard.current != null) list.Add(Keyboard.current);
        return list.ToArray();
    }
}
