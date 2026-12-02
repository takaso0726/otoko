using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Users;

//=====================================================
// PlayerInputManagerと同じGameObjectにアタッチしてください（PlayerInputManagerは残す）。
//
// 役割：
//   ・セレクト画面で選んだキャラを、PlayerInputManager.JoinPlayer で1P/2Pとして生成する
//     （JoinPlayerの直前に playerPrefab を選択キャラのものへ差し替える）
//   ・1P/2Pは名前付きで固定（配列の順番に依存しない）
//       1P = Player1CharacterName / player1SpawnPoint / キーボード + Gamepad[0]
//       2P = Player2CharacterName / player2SpawnPoint / Gamepad[1]
//   ・ゲームパッドの抜き差しがあっても、生成済みキャラは入れ替わらず、
//     操作デバイスだけを割り当て直す（新しいパッドでの自動参加はしない）
//   ・【デバッグ】インゲーム画面で F9 を押すたびに、既存の1P/2Pを消して生成し直す
//       セレクト画面でキャラを選択済み ... 選択したキャラで再生成
//       未選択                         ... Inspector「デバッグ生成」で選んだキャラで生成（初回もF9で生成）
//     （Editor / Development Build のみ有効）
//
// PlayerInputManager側の設定：
//   ・Player Prefab は空でOK（このスクリプトが実行時に設定する）
//   ・Max Player Count は 2 以上（または -1）にすること
//=====================================================
[RequireComponent(typeof(PlayerInputManager))]
[DefaultExecutionOrder(-100)]
public class GameInputManager : MonoBehaviour
{
    [Serializable]
    public class CharacterPrefabEntry
    {
        [Tooltip("CharacterSelectController側のCharacterEntry.characterNameと完全一致させること")]
        public string characterName;
        [Tooltip("PlayerInputが付いたキャラクターのプレハブ")]
        public GameObject prefab;
    }

    [Header("デバッグ生成（セレクト未選択時にキーで生成するキャラクター）")]
    [Tooltip("デバッグ生成で選べる全キャラクターのプレハブ（PlayerInputが付いたもの）。\n" +
             "全キャラをここに登録し、下の1P/2Pのドロップダウンで生成するキャラを選びます。")]
    [SerializeField] GameObject[] debugCharacterPrefabs;
    [Tooltip("1Pとして生成するキャラクター（上のリストから選択）。\n" +
             "プレイ中に変更してから再生成キーを押すと反映されます。未登録の場合はfallbackPrefabを使用します。")]
    [SerializeField, DebugCharacterSelect] int debugPlayer1Character = 0;
    [Tooltip("2Pとして生成するキャラクター（上のリストから選択）。\n" +
             "プレイ中に変更してから再生成キーを押すと反映されます。未登録の場合はfallbackPrefabを使用します。")]
    [SerializeField, DebugCharacterSelect] int debugPlayer2Character = 0;
    [Tooltip("デバッグ再生成を行うキー（押すたびに既存の1P/2Pを消して生成し直す）")]
    [SerializeField] Key debugSpawnKey = Key.F9;

    [Header("キャラクター名→プレハブの対応表")]
    [SerializeField] CharacterPrefabEntry[] characterPrefabs;

    [Header("生成位置（1Pは1P用、2Pは2P用に配置）")]
    [SerializeField] Transform player1SpawnPoint;
    [SerializeField] Transform player2SpawnPoint;

    [Header("該当キャラが見つからなかった場合の保険（任意）")]
    [SerializeField] GameObject fallbackPrefab;

    [Header("シーン内の参照（空なら実行時に自動で探す）")]
    [Tooltip("HPバー・漢気ゲージを管理するGameMNG。空ならシーンから自動で探します。")]
    [SerializeField] GameMNG gameMNG;
    [Tooltip("追従カメラ（FightingCameraController）。空ならシーンから自動で探します。")]
    [SerializeField] FightingCameraController cameraController;

    [Header("Control Scheme（空なら自動選択）")]
    [SerializeField] string player1ControlScheme = "";
    [SerializeField] string player2ControlScheme = "";

    PlayerInputManager manager;
    bool spawned;    // 二重生成防止
    bool respawning; // 再生成中（Destroyの完了待ち）の連打防止

    public GameObject Player1Instance { get; private set; }
    public GameObject Player2Instance { get; private set; }

    /// <summary>両キャラの生成後に通知（引数: 1P, 2P）</summary>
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
        if (manager.maxPlayerCount >= 0 && manager.maxPlayerCount < 2)
        {
            Debug.LogWarning("[GameInputManager] PlayerInputManagerのMax Player Countが2未満です。" +
                             "2Pが生成できないため、2以上（または-1）にしてください。");
        }

        if (!CharacterSelectController.CharacterSelectionResult.IsValid)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // 未選択時は自動生成せず、デバッグキー入力を待つ（Updateで処理）
            Debug.LogWarning($"[GameInputManager] キャラが選択されていません。" +
                             $"{debugSpawnKey}キーでデバッグ生成できます。");
            return;
#else
            Debug.LogWarning("[GameInputManager] CharacterSelectionResultが未設定です" +
                             "（fallbackPrefabを使用）。");
#endif
        }

        SpawnAll(false);
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    void Update()
    {
        if (respawning) return;

        var kb = Keyboard.current;
        if (kb != null && kb[debugSpawnKey].wasPressedThisFrame)
            StartCoroutine(RespawnRoutine());
    }

    // 既存の1P/2Pを消して、1フレーム待ってから生成し直す。
    // Destroyはフレーム終了時に実行されるため、同じフレームでJoinPlayerすると
    // 古いPlayerInputがまだ残っており、人数カウントやデバイスの割り当てが衝突してしまう。
    IEnumerator RespawnRoutine()
    {
        respawning = true;

        DestroyPlayer(Player1Instance);
        DestroyPlayer(Player2Instance);
        Player1Instance = null;
        Player2Instance = null;
        spawned = false;

        yield return null;

        // セレクト済みなら選択キャラで、未選択ならデバッグ用プレハブで生成する
        bool debugSpawn = !CharacterSelectController.CharacterSelectionResult.IsValid;
        SpawnAll(debugSpawn);

        respawning = false;
    }

    static void DestroyPlayer(GameObject go)
    {
        if (go != null) Destroy(go);
    }
#endif

    // 1P/2Pの生成から、相互参照・シーン連携・通知までをまとめて行う
    void SpawnAll(bool debugSpawn)
    {
        if (spawned) return;
        spawned = true;

        if (debugSpawn)
        {
            Debug.Log("[GameInputManager] デバッグ生成を実行します。");

            // Inspectorの「デバッグ生成」で選んだキャラクターを取得する
            var debugPrefab1 = GetDebugPrefab(debugPlayer1Character, "1P");
            var debugPrefab2 = GetDebugPrefab(debugPlayer2Character, "2P");

            Player1Instance = SpawnPrefab(
                debugPrefab1,
                player1SpawnPoint, "1P", 0, player1ControlScheme, GetP1Devices());

            Player2Instance = SpawnPrefab(
                debugPrefab2,
                player2SpawnPoint, "2P", 1, player2ControlScheme, GetP2Devices());

            // 結果画面で「勝者が使っていたキャラ」を出せるよう、実際に生成したキャラ名を記録する
            // （デバッグ生成ではセレクト結果が無いため、プレハブから逆引きする）
            MatchCharacters.Player1Name = ResolveCharacterName(debugPrefab1);
            MatchCharacters.Player2Name = ResolveCharacterName(debugPrefab2);
        }
        else
        {
            Player1Instance = SpawnFor(
                CharacterSelectController.CharacterSelectionResult.Player1CharacterName,
                player1SpawnPoint, "1P", 0, player1ControlScheme, GetP1Devices());

            Player2Instance = SpawnFor(
                CharacterSelectController.CharacterSelectionResult.Player2CharacterName,
                player2SpawnPoint, "2P", 1, player2ControlScheme, GetP2Devices());

            MatchCharacters.Player1Name =
                CharacterSelectController.CharacterSelectionResult.Player1CharacterName;
            MatchCharacters.Player2Name =
                CharacterSelectController.CharacterSelectionResult.Player2CharacterName;
        }

        LinkOpponents(Player1Instance, Player2Instance);
        SetupSceneLinks(Player1Instance, Player2Instance);

        OnSpawned?.Invoke(Player1Instance, Player2Instance);
    }

    // 生成した1P/2PのenemyPlayerを、お互いに設定する。
    // プレハブはシーン上のオブジェクトを参照できないため、プレハブのenemyPlayerは空になっている。
    // ※被弾判定（当たり判定）は、Player側が「触れた攻撃コライダーの持ち主」を直接たどって行うため、
    //   enemyPlayerの設定には依存しない（同じキャラ同士でも、タグや参照に関係なく判定できる）。
    //   ここでの相互設定は、自動向き合い・押しのけ・投げなど「相手を参照する処理」のために行う。
    void LinkOpponents(GameObject p1, GameObject p2)
    {
        if (p1 == null || p2 == null) return;

        var player1 = p1.GetComponent<Player>();
        var player2 = p2.GetComponent<Player>();
        if (player1 == null || player2 == null)
        {
            Debug.LogWarning("[GameInputManager] 生成したオブジェクトにPlayerコンポーネントが見つからず、" +
                             "enemyPlayerを設定できませんでした。");
            return;
        }

        player1.enemyPlayer = player2;
        player2.enemyPlayer = player1;
    }

    // 生成した1P/2Pを、シーン上のカメラ・GameMNG（HPバー/漢気ゲージ）につなぐ。
    // プレハブはシーン上のオブジェクトを参照できないため、生成のたびに実行時に設定する必要がある。
    //   ・PlayerName ... GameMNGがHPバー更新や勝敗判定を"P1"/"P2"で振り分けているため、
    //                    プレハブ側の値に関係なく、生成時に1Pは"P1"、2Pは"P2"へ固定する。
    //   ・PLayerTagName . 同じキャラを選ぶとプレハブ側の値が1P/2Pで同じになるため、これも生成時に固定する。
    //   ・カメラ ........ 追従対象へ登録し、Player側のfightingCamera（ガード演出・復活演出用）も設定する。
    //   ・GameMNG ....... p1/p2を差し替え、HPバー・漢気ゲージを生成したプレイヤーの値に合わせ直す。
    void SetupSceneLinks(GameObject p1, GameObject p2)
    {
        var player1 = p1 != null ? p1.GetComponent<Player>() : null;
        var player2 = p2 != null ? p2.GetComponent<Player>() : null;

        if (player1 != null) { player1.PlayerName = "P1"; player1.PLayerTagName = "P1"; }
        if (player2 != null) { player2.PlayerName = "P2"; player2.PLayerTagName = "P2"; }

        // ★追加：プレイヤー番号に応じて、親と各部位のtag/layerを設定する
        if (player1 != null) player1.ApplyPlayerTagAndLayer("P1");
        if (player2 != null) player2.ApplyPlayerTagAndLayer("P2");

        var cam = cameraController != null ? cameraController : FindAnyObjectByType<FightingCameraController>();
        if (cam != null)
        {
            if (player1 != null)
            {
                player1.fightingCamera = cam;
                cam.RegisterTarget(player1.transform);
            }
            if (player2 != null)
            {
                player2.fightingCamera = cam;
                cam.RegisterTarget(player2.transform);
            }
        }
        else
        {
            Debug.LogWarning("[GameInputManager] シーン内にFightingCameraControllerが見つからないため、" +
                             "カメラの追従対象に登録できませんでした。");
        }

        var mng = gameMNG != null ? gameMNG : FindAnyObjectByType<GameMNG>();
        if (mng != null)
        {
            mng.SetPlayers(player1, player2, cam);
        }
        else
        {
            Debug.LogWarning("[GameInputManager] シーン内にGameMNGが見つからないため、" +
                             "HPバー・漢気ゲージを生成したプレイヤーにつなげませんでした。");
        }

        // マスク方式のゲージ（MaskGauge）にも、生成した1P/2Pを割り当てる（PlayerSlotがP1/P2のもののみ）
        var gauges = FindObjectsByType<MaskGauge>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var gauge in gauges)
        {
            gauge.AssignFromSlot(player1, player2);
        }
    }

    // ---- 生成 ----

    // キャラ名からプレハブを解決して生成する（通常のセレクト経由）
    GameObject SpawnFor(string characterName, Transform spawnPoint, string label,
                        int playerIndex, string controlScheme, InputDevice[] devices)
    {
        var prefab = FindPrefab(characterName);
        if (prefab == null)
        {
            Debug.LogWarning($"[GameInputManager] {label} の選択キャラ'{characterName}'に対応するプレハブが" +
                             "見つかりません。fallbackPrefabを使用します。");
            prefab = fallbackPrefab;
        }

        return SpawnPrefab(prefab, spawnPoint, label, playerIndex, controlScheme, devices);
    }

    // 指定されたプレハブを実際に生成する（通常・デバッグ共通）
    GameObject SpawnPrefab(GameObject prefab, Transform spawnPoint, string label,
                           int playerIndex, string controlScheme, InputDevice[] devices)
    {
        if (spawnPoint == null)
        {
            Debug.LogWarning($"[GameInputManager] {label} 用のspawnPointが設定されていません。");
            return null;
        }

        if (prefab == null)
        {
            Debug.LogWarning($"[GameInputManager] {label} 用のプレハブが設定されていません。");
            return null;
        }

        if (prefab.GetComponent<PlayerInput>() == null)
        {
            Debug.LogWarning($"[GameInputManager] {prefab.name} にPlayerInputが付いていないため、" +
                             "JoinPlayerを使わず通常生成します。");
            var plain = Instantiate(prefab, spawnPoint.position, spawnPoint.rotation);
            plain.name = $"{label}_{prefab.name}";
            return plain;
        }

        // JoinPlayerの直前にPlayer Prefabを選択キャラへ差し替える
        manager.playerPrefab = prefab;

        // JoinPlayerは1デバイスしか渡せないので、まず先頭のデバイスで参加させる
        var firstDevice = devices.Length > 0 ? devices[0] : null;
        var scheme = string.IsNullOrEmpty(controlScheme) ? null : controlScheme;
        var pi = manager.JoinPlayer(playerIndex, -1, scheme, firstDevice);

        if (pi == null)
        {
            Debug.LogWarning($"[GameInputManager] {label} のJoinPlayerに失敗しました。");
            return null;
        }

        // 残りのデバイス（1Pのキーボードなど）も含めて割り当てを確定する
        Repair(pi.gameObject, devices);

        pi.gameObject.name = $"{label}_{prefab.name}";
        pi.transform.SetPositionAndRotation(spawnPoint.position, spawnPoint.rotation);
        Physics.SyncTransforms(); // CharacterController/Rigidbodyの位置ズレ対策
        return pi.gameObject;
    }

    // デバッグ生成用：debugCharacterPrefabsの番号からプレハブを取得する。
    //   範囲外・未設定（空欄）の場合は警告を出してfallbackPrefabを返す。
    GameObject GetDebugPrefab(int index, string label)
    {
        if (debugCharacterPrefabs != null && index >= 0 && index < debugCharacterPrefabs.Length
            && debugCharacterPrefabs[index] != null)
        {
            return debugCharacterPrefabs[index];
        }

        Debug.LogWarning($"[GameInputManager] デバッグ生成：{label} に選択されたキャラクター（番号{index}）が" +
                         "debugCharacterPrefabsに登録されていないため、fallbackPrefabを使用します。");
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

    // ---- ゲームパッドの抜き差し対応 ----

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

    /// <summary>1P/2Pのデバイス割り当てをやり直す（キャラは再生成しない）</summary>
    public void RefreshInputPairing()
    {
        Repair(Player1Instance, GetP1Devices());
        Repair(Player2Instance, GetP2Devices());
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

    // ---- デバイス取得（CharacterSelectControllerの入力割り当てと同じ規則） ----

    // 1P: Gamepad[0] + キーボード（Gamepadを先頭にしてJoinPlayerへ渡す）
    static InputDevice[] GetP1Devices()
    {
        var list = new List<InputDevice>();
        if (Gamepad.all.Count > 0) list.Add(Gamepad.all[0]);
        if (Keyboard.current != null) list.Add(Keyboard.current);
        return list.ToArray();
    }

    // 2P: Gamepad[1]のみ
    static InputDevice[] GetP2Devices()
    {
        return Gamepad.all.Count > 1
            ? new InputDevice[] { Gamepad.all[1] }
            : new InputDevice[0];
    }
}

/// <summary>
/// インゲームで実際に生成された1P/2Pのキャラ名の記録（結果画面で勝者のキャラを出すために使う）。
/// 通常のセレクト経由でも、F9のデバッグ生成でも、生成時に GameInputManager が書き込む。
/// </summary>
public static class MatchCharacters
{
    public static string Player1Name = "";
    public static string Player2Name = "";
}

/// <summary>
/// GameInputManager のデバッグ生成で、生成するキャラクターを選ぶためのドロップダウン表示用の属性。
/// int型のフィールドに付けると、同じコンポーネントの debugCharacterPrefabs に登録したプレハブ名から選べる。
/// </summary>
public class DebugCharacterSelectAttribute : PropertyAttribute { }

#if UNITY_EDITOR
[UnityEditor.CustomPropertyDrawer(typeof(DebugCharacterSelectAttribute))]
public class DebugCharacterSelectDrawer : UnityEditor.PropertyDrawer
{
    public override void OnGUI(Rect position, UnityEditor.SerializedProperty property, GUIContent label)
    {
        if (property.propertyType != UnityEditor.SerializedPropertyType.Integer)
        {
            UnityEditor.EditorGUI.LabelField(position, label.text, "int型のフィールドにのみ使えます");
            return;
        }

        var list = property.serializedObject.FindProperty("debugCharacterPrefabs");
        if (list == null || !list.isArray || list.arraySize == 0)
        {
            UnityEditor.EditorGUI.LabelField(position, label, new GUIContent("（先に上のリストへキャラクターを登録してください）"));
            return;
        }

        // 「番号: プレハブ名」の一覧を作る（"/"はメニューの階層区切りになるため全角に置き換える）
        var options = new GUIContent[list.arraySize];
        for (int i = 0; i < options.Length; i++)
        {
            var obj = list.GetArrayElementAtIndex(i).objectReferenceValue;
            string prefabName = obj != null ? obj.name.Replace('/', '／') : "(未設定)";
            options[i] = new GUIContent($"{i}: {prefabName}");
        }

        // リストを減らして範囲外になった場合は、実際に使われる値と表示が食い違わないよう範囲内へ丸める
        int clamped = Mathf.Clamp(property.intValue, 0, options.Length - 1);
        if (property.intValue != clamped) property.intValue = clamped;

        UnityEditor.EditorGUI.BeginProperty(position, label, property);
        UnityEditor.EditorGUI.BeginChangeCheck();
        int selected = UnityEditor.EditorGUI.Popup(position, label, clamped, options);
        if (UnityEditor.EditorGUI.EndChangeCheck()) property.intValue = selected;
        UnityEditor.EditorGUI.EndProperty();
    }
}
#endif
