using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// キャラクターセレクト画面の制御。
/// 1P・2Pがそれぞれ独立したカーソルでキャラクターを選び、決定ボタンで確定する。
/// 左右の担当エリアという制限は無く、上下左右自由に移動できる。
/// ただし各キャラの selectableBy で「1Pだけ／2Pだけ」が選べるキャラを指定できる（既定は両方選択可）。
/// 両者の選択が確定したら、演出→ディレイを挟んでインゲームシーンへ遷移する。
///
/// 「ランダム枠」（CharacterEntry.isRandomSlot）：
///   1P・2Pのどちらも、ランダム枠を決定するとルーレット演出が始まり、そのプレイヤーが選べるキャラの中から
///   ランダムに決まって確定する（ランダム枠自身は抽選の対象外）。1Pと2Pは独立して動くので、
///   片方がルーレット中でも、もう片方は通常どおり操作できる。
///   どちらがランダム枠を選べるかは、その項目の selectableBy で決まる（Both なら両方）。
///
/// ・カーソル移動のコルーチンとSE再生パターンは MainMenuController.cs を踏襲。
/// ・「条件成立→演出SE→WaitForSeconds→SceneManager.LoadScene」の流れは
///   旧SelectController(SelectController2.cs)のPlayCrackAndTransition()を踏襲。
/// </summary>
public class CharacterSelectController : MonoBehaviour
{
    /// <summary>
    /// セレクト画面で確定した「どちらのプレイヤーが・どのキャラクターを選んだか」を
    /// シーン遷移後も参照できるように保持しておく置き場。
    ///
    /// 重要: Player1 / Player2 を配列やListのインデックス(0番目・1番目)で管理すると、
    /// 次シーン側の取得順（生成順・検索順など）次第で1Pと2Pの中身が入れ替わってしまう。
    /// それを避けるため、必ず名前で区別された別々のフィールドとして持つこと。
    ///
    /// 次シーン側では、必ず下記のように「名前で明示的に」参照すること。
    ///   int p1 = CharacterSelectionResult.Player1CharacterIndex;
    ///   int p2 = CharacterSelectionResult.Player2CharacterIndex;
    /// （foreachやインデックス0/1でPlayerSelectorを列挙して割り当てる、といった
    ///   順序依存の実装は絶対に行わないこと。1Pと2Pの入れ替わりバグの原因になる。）
    /// </summary>
    public static class CharacterSelectionResult
    {
        public static int Player1CharacterIndex = -1;
        public static int Player2CharacterIndex = -1;
        public static string Player1CharacterName;
        public static string Player2CharacterName;

        public static bool IsValid =>
            Player1CharacterIndex >= 0 && Player2CharacterIndex >= 0;

        public static void Clear()
        {
            Player1CharacterIndex = -1;
            Player2CharacterIndex = -1;
            Player1CharacterName = null;
            Player2CharacterName = null;
        }
    }

    /// <summary>このキャラクターをどのプレイヤーが選択できるか</summary>
    public enum SelectablePlayer
    {
        Both,         // 1P・2Pどちらも選択可能
        Player1Only,  // 1Pだけが選択可能（2Pのカーソルは飛ばされる）
        Player2Only   // 2Pだけが選択可能（1Pのカーソルは飛ばされる）
    }

    [System.Serializable]
    public class CharacterEntry
    {
        public string characterName;  // 表示名
        public RectTransform anchor;  // グリッド上の位置（各キャラアイコンのUI要素）

        [Tooltip("このキャラを選べるプレイヤー。例: 「Player1」というキャラは Player1Only、「Player2」は Player2Only にすると、それぞれ1P・2Pだけが選べる")]
        public SelectablePlayer selectableBy = SelectablePlayer.Both;

        [Header("ランダム枠")]
        [Tooltip("ONにすると、この項目は「ランダム」枠になる。1P・2Pのどちらも、この枠を決定するとルーレットが始まり、そのプレイヤーが選べるキャラの中からランダムに決まる（ランダム枠自身は抽選の対象外）。どちらがこの枠を選べるかは Selectable By で決まる（Both なら両方）。")]
        public bool isRandomSlot;

        [Tooltip("「同じキャラ」とみなすグループ名。同じ名前（空以外）を設定したキャラ同士は、1Pと2Pが別々に選んでも同キャラ扱いになる。例: 「Player1」と「Player2」の両方に \"Player\" と入れる。空なら通常どおり同じ項目を選んだ時だけ同キャラ")]
        public string sameCharacterGroup;

        [Header("ドアップ表示")]
        [Tooltip("カーソルを合わせた時に表示するドアップ用プレハブ（1P・2P共通）。各プレイヤーの portraitRoot の子として生成される。Image/アニメーション/Spine等、中身は自由")]
        public GameObject portraitPrefab;
        [Tooltip("このキャラのドアップ位置の微調整（1P側）。PlayerSelector.portraitOffset に【加算】される。0なら調整なし")]
        public Vector3 portraitOffsetP1 = Vector3.zero;
        [Tooltip("このキャラのドアップ位置の微調整（2P側）。PlayerSelector.portraitOffset に【加算】される。0なら調整なし")]
        public Vector3 portraitOffsetP2 = Vector3.zero;
        [Tooltip("このキャラのドアップ回転の微調整（1P側・オイラー角/度）。PlayerSelector.portraitRotation に【加算】される。0なら調整なし。UI(2D)ならZだけ触ればOK")]
        public Vector3 portraitRotationP1 = Vector3.zero;
        [Tooltip("このキャラのドアップ回転の微調整（2P側・オイラー角/度）。PlayerSelector.portraitRotation に【加算】される。0なら調整なし。UI(2D)ならZだけ触ればOK")]
        public Vector3 portraitRotationP2 = Vector3.zero;
        [Tooltip("このキャラ専用の拡大率（1P・2P共通）。PlayerSelector.portraitScale とプレハブ自身のスケールに掛け算される。1=等倍")]
        public float portraitScaleMultiplier = 1f;

        [Header("名前表示（画像）")]
        public Sprite nameImage;      // キャラ名を表す画像（ロゴ・ロゴタイプ等）。選択中にnameImageObjectへ反映する

        [Header("パラメーター表示（五角形チャート）")]
        [Tooltip("このキャラのパラメーター（ラベル名・値・タイプ名）。Create → Pentagon Chart → Character Parameter で作ったアセットを割り当てる。カーソルを合わせた時に、そのプレイヤー用の位置（PlayerSelector.parameterAnchor）へ五角形チャートとして表示される。未設定のキャラは、チャートが非表示になる")]
        public CharacterParameterData parameterData;
    }

    [System.Serializable]
    public class PlayerSelector
    {
        public string playerName;      // "1P" / "2P" など表示用
        public RectTransform cursor;   // このプレイヤー用カーソル
        public GameObject readyMark;   // 決定後に表示する「READY」表示（Inspectorで非アクティブにしておく。1Pと2Pで必ず別々のオブジェクトを割り当てること）
        [Tooltip("READYマークを選択キャラのアンカー位置からどれだけずらすか。1Pと2Pで違う値にしておくと、同じキャラを選んでも重ならず両方見える（例: 1P=(-40,0) / 2P=(40,0)）")]
        public Vector2 readyMarkOffset; // ScreenSpace-Overlayならピクセル単位
        [Header("ドアップ表示位置")]
        [Tooltip("ドアップ用プレハブを映す場所（親）。UIならCanvas内のRectTransform、3Dならシーン内の空オブジェクトなど、どのTransformでもOK。1Pと2Pで別々の場所を指定する")]
        public Transform portraitRoot;
        [Tooltip("portraitRoot の中心からのズレ。UIプレハブ(RectTransform)ならanchoredPosition、それ以外はlocalPosition。0なら中心にぴったり配置")]
        public Vector3 portraitOffset = Vector3.zero;
        [Tooltip("ドアップの拡大率。プレハブ自身のスケールに掛け算される（1=等倍、1.5=1.5倍）")]
        public float portraitScale = 1f;
        [Tooltip("ドアップの回転（オイラー角/度）。プレハブ自身の回転にさらに掛かる。0なら回転なし。UI(2D)ならZだけ触ればOK")]
        public Vector3 portraitRotation = Vector3.zero;
        public Image nameImageObject;  // 選択中キャラの名前画像表示用（未設定なら何もしない）
        public int startIndex;         // このプレイヤーの初期カーソル位置（characters配列のインデックス）

        [Header("パラメーター表示（五角形チャート）")]
        [Tooltip("このプレイヤーのパラメーターを出現させる場所。Canvas内に空のUI（RectTransform）を置いて、出したい位置に合わせてここへ割り当てる。このプレイヤーがどのキャラにカーソルを合わせても、常にこの場所に出る。1Pと2Pで必ず別々の場所を指定すること（同じだと重なる）。未設定ならパラメーターは表示されない")]
        public RectTransform parameterAnchor;
        [Tooltip("このプレイヤーのパラメーターのラベル（Power, Stamina など）の文字色。1P=青、2P=赤が初期値。ここを変えれば色を変えられる")]
        public Color parameterLabelColor = Color.white;

        // このプレイヤー用に生成した五角形チャート。毎回Instantiate/Destroyせず、位置と中身を切り替えて再利用する
        [System.NonSerialized] public PentagonChart parameterChartInstance;
        [System.NonSerialized] public GameObject parameterChartRoot; // 生成したプレハブのルート（表示・非表示の切り替え用）

        [HideInInspector] public int currentIndex;   // characters配列内でのカーソル位置（グローバルインデックス）
        [HideInInspector] public bool decided;
        [System.NonSerialized] public bool isRolling; // ランダム枠のルーレット演出中か（この間は入力を受け付けない）

        // キャラのインデックス → 生成済みドアッププレハブ。毎回Instantiate/Destroyせず、表示切り替えで再利用する
        [System.NonSerialized] public Dictionary<int, GameObject> portraitInstances;
        [System.NonSerialized] public GameObject currentPortrait;
    }

    [Header("キャラクター一覧（グリッド順）")]
    [SerializeField] CharacterEntry[] characters;

    [Header("プレイヤー")]
    [SerializeField] PlayerSelector player1 = new PlayerSelector { parameterLabelColor = new Color(0.2f, 0.5f, 1f) };   // 1P: 青
    [SerializeField] PlayerSelector player2 = new PlayerSelector { parameterLabelColor = new Color(1f, 0.25f, 0.25f) };  // 2P: 赤
    [SerializeField] float cursorMoveSpeed = 12f;

    [Header("ルーレット演出（ランダム枠を決定した時）")]
    [Tooltip("ルーレットが回り続ける時間（秒）。")]
    [SerializeField] float rouletteDuration = 2f;
    [Tooltip("ルーレット開始直後の、カーソルが次のキャラへ移る間隔（秒）。小さいほど速い。")]
    [SerializeField] float rouletteStartInterval = 0.05f;
    [Tooltip("ルーレット終了間際の間隔（秒）。開始時の間隔からだんだんこの値へ遅くなっていく。")]
    [SerializeField] float rouletteEndInterval = 0.25f;
    [Tooltip("ルーレットでカーソルが動くたびに鳴らすSE。未設定なら Move SE を使う。")]
    [SerializeField] AudioClip rouletteTickSE;

    [Header("パラメーター表示（五角形チャート）")]
    [Tooltip("パラメーター表示に使うチャートのプレハブ。プレハブの中に PentagonChart（と PentagonChartGraphic）が含まれていればよく、ルートに付いていても子に付いていてもOK。1Pと2Pそれぞれの Parameter Anchor の位置に、このプレハブから別々のチャートが生成される。中身（ラベル名・値・タイプ名）は、各キャラの Parameter Data で切り替わる")]
    [SerializeField] GameObject parameterChartPrefab;
    [Tooltip("ONにすると、カーソルが動くたびに「どのプレイヤーが・どのキャラに・どのParameter Dataで」チャートを更新したかをConsoleに出す。パラメーターが切り替わらない時の原因調べ用（確認できたらOFFにする）")]
    [SerializeField] bool parameterDebugLog = false;

    [Header("同じキャラを選んだ時のREADY")]
    [Tooltip("1Pと2Pが同じキャラを決定した時だけ表示する専用READYマーク（Inspectorで非アクティブにしておく）。表示中は1P用・2P用のREADYマークは両方消える")]
    [SerializeField] GameObject sameCharacterReadyMark;
    [Tooltip("同キャラ用READYマークを、キャラのアンカー位置からどれだけずらすか（ScreenSpace-Overlayならピクセル単位）")]
    [SerializeField] Vector2 sameCharacterReadyMarkOffset;

    [Header("SE")]
    [SerializeField] AudioSource se;
    [SerializeField] AudioClip moveSE;      // カーソル移動時
    [SerializeField] AudioClip decideSE;    // 1人が決定した時
    [SerializeField] AudioClip bothReadySE; // 両者決定＆遷移演出時

    [Header("BGM")]
    [Tooltip("BGMを再生するAudioSource。SEとは別のAudioSourceを割り当てること（同じものだとPlayOneShotとBGMが干渉する）。未設定ならBGMは何もしない")]
    [SerializeField] AudioSource bgmSource;
    [Tooltip("再生するBGMのクリップ。未設定の場合は bgmSource 自身に設定されているクリップを使う")]
    [SerializeField] AudioClip bgmClip;
    [Range(0f, 1f)]
    [SerializeField] float bgmVolume = 1f;
    [Tooltip("セレクト画面が開いた時に自動でBGMを再生するか")]
    [SerializeField] bool playBgmOnEnable = true;
    [Tooltip("ON: 両者決定でシーン遷移する時にBGMを止める／OFF: 鳴らしたまま遷移（次シーン側で扱う）")]
    [SerializeField] bool stopBgmOnTransition = false;

    [Header("遷移設定")]
    [SerializeField] string nextSceneName = "InGame1v1";
    [SerializeField] float transitionDelay = 0.7f;

    [Header("戻る設定（未決定の状態でBボタン）")]
    [Tooltip("未決定の状態でBボタン(buttonEast)／Escを押した時に遷移するシーン名（例: タイトル、メインメニュー）。空ならBボタンでの遷移はしない。Build Settingsに登録しておくこと")]
    [SerializeField] string backSceneName = "MainMenu";
    [SerializeField] float backTransitionDelay = 0.2f;
    [SerializeField] AudioClip backSE; // 戻る時のSE（未設定なら鳴らさない）

    bool isTransitioning;
    bool initialized;
    bool sameMarkShown; // 同キャラ用READYマークを表示中か
    Coroutine p1CursorRoutine;
    Coroutine p2CursorRoutine;

    void Awake()
    {
        // Parameter Chart Prefab に、Hierarchy（シーン上）にあるオブジェクトを直接割り当てている場合、
        // それは「コピー元」でしかないので、元のチャート（とそのラベル）が画面に残って、
        // 生成したチャートと重ならないように非表示にする。
        // （Projectのプレハブアセットを割り当てている場合は何もしない）
        if (parameterChartPrefab != null && parameterChartPrefab.scene.IsValid())
        {
            parameterChartPrefab.SetActive(false);
        }
    }

    void OnEnable()
    {
        // シーンに戻ってきた／再アクティブ化された時に必ずリセットする。
        // isTransitioning や decided が戻らないと、一度両者が決定した後に
        // このオブジェクトが再利用された場合、二度と入力を受け付けなくなる。
        isTransitioning = false;
        HideSameCharacterReadyMark();

        if (playBgmOnEnable) PlayBGM();

        if (player1 != null)
        {
            player1.isRolling = false;
            player1.decided = false;
            SetReadyMarkActive(player1, false);
            SetCursorVisible(player1, true);
        }
        if (player2 != null)
        {
            player2.isRolling = false;
            player2.decided = false;
            SetReadyMarkActive(player2, false);
            SetCursorVisible(player2, true);
        }

        // Start()は初回のみ呼ばれる仕様なので、2回目以降の有効化時は
        // ここでカーソル位置とドアップ表示も選択初期状態へ戻しておく。
        if (initialized)
        {
            ResetSelectionPositions();
        }
    }

    void Start()
    {
        if (characters == null || characters.Length == 0)
        {
            Debug.LogWarning("[CharacterSelectController] characters が設定されていません。", this);
            return;
        }

        // 1Pと2Pに同じREADYマークを割り当てていると、片方しか表示されないので警告する
        if (player1.readyMark != null && player1.readyMark == player2.readyMark)
        {
            Debug.LogWarning("[CharacterSelectController] player1 と player2 に同じ readyMark が設定されています。1P用・2P用で別々のオブジェクトを割り当ててください。", this);
        }

        // 新しいセレクトセッションの開始時点で、前回分の選択結果が残ったまま
        // 次シーンへ持ち越されてしまわないようにクリアしておく。
        CharacterSelectionResult.Clear();

        initialized = true;

        ResetSelectionPositions();
    }

    void ResetSelectionPositions()
    {
        player1.currentIndex = ResolveStartIndex(player1, 1);
        player2.currentIndex = ResolveStartIndex(player2, 2);

        if (player1.cursor != null)
        {
            var anchor = characters[player1.currentIndex].anchor;
            if (anchor != null) player1.cursor.position = anchor.position;
        }
        if (player2.cursor != null)
        {
            var anchor = characters[player2.currentIndex].anchor;
            if (anchor != null) player2.cursor.position = anchor.position;
        }

        SetReadyMarkActive(player1, false);
        SetReadyMarkActive(player2, false);
        HideSameCharacterReadyMark();
        SetCursorVisible(player1, true);
        SetCursorVisible(player2, true);
        UpdateSelectionDisplay(player1, 1);
        UpdateSelectionDisplay(player2, 2);
    }

    // 指定したプレイヤーがこのキャラクターを選択できるか
    bool CanSelect(int characterIndex, int playerNumber)
    {
        if (characterIndex < 0 || characterIndex >= characters.Length) return false;

        switch (characters[characterIndex].selectableBy)
        {
            case SelectablePlayer.Player1Only: return playerNumber == 1;
            case SelectablePlayer.Player2Only: return playerNumber == 2;
            default: return true;
        }
    }

    // startIndexのキャラをそのプレイヤーが選べない場合は、選べる最初のキャラへ切り替える
    int ResolveStartIndex(PlayerSelector p, int playerNumber)
    {
        int start = Mathf.Clamp(p.startIndex, 0, characters.Length - 1);
        if (CanSelect(start, playerNumber)) return start;

        for (int i = 0; i < characters.Length; i++)
        {
            if (CanSelect(i, playerNumber)) return i;
        }

        Debug.LogWarning($"[CharacterSelectController] {playerNumber}P が選択できるキャラクターがありません。characters の selectableBy を確認してください。", this);
        return start;
    }

    void Update()
    {
        if (isTransitioning) return;
        if (characters == null || characters.Length == 0) return;

        HandlePlayer(player1, ReadP1Direction(), ReadP1Decide(), ReadP1Cancel(), ref p1CursorRoutine, 1);
        if (isTransitioning) return; // 1Pの入力で戻る遷移が始まった場合
        HandlePlayer(player2, ReadP2Direction(), ReadP2Decide(), ReadP2Cancel(), ref p2CursorRoutine, 2);
        if (isTransitioning) return;

        // 決定／キャンセルの結果に応じて、通常のREADYマークと同キャラ用READYマークを切り替える
        RefreshReadyMarks();

        // 両者が決定していたら遷移演出へ
        if (player1.decided && player2.decided)
        {
            StartCoroutine(BothReadyAndTransition());
        }
    }

    void HandlePlayer(PlayerSelector p, Vector2Int inputDir, bool decide, bool cancel, ref Coroutine routine, int playerNumber)
    {
        // ルーレット演出中は、このプレイヤーの入力を受け付けない（もう片方のプレイヤーは通常どおり操作できる）
        if (p.isRolling) return;

        if (p.decided)
        {
            // 決定後はキャンセル入力のみ受け付けて選び直しできるようにする
            if (cancel)
            {
                p.decided = false;
                SetReadyMarkActive(p, false);
                SetCursorVisible(p, true);
            }
            return;
        }

        // まだ決定していない状態でBボタン（キャンセル）を押したら前のシーンへ戻る
        if (cancel && !string.IsNullOrEmpty(backSceneName))
        {
            StartCoroutine(BackAndTransition());
            return;
        }

        // 同一フレームで斜め入力が来た場合は左右を優先する（上下と同時に判定すると挙動が分かりづらくなるため）
        Vector2Int navDir = inputDir.x != 0 ? new Vector2Int(inputDir.x, 0) : new Vector2Int(0, inputDir.y);

        if (navDir != Vector2Int.zero)
        {
            int nextIndex = FindNearestInDirection(p.currentIndex, new Vector2(navDir.x, navDir.y), playerNumber);

            if (nextIndex >= 0)
            {
                p.currentIndex = nextIndex;
                PlaySE(moveSE);

                if (p.cursor != null && characters[nextIndex].anchor != null)
                {
                    if (routine != null) StopCoroutine(routine);
                    routine = StartCoroutine(MoveCursorSmooth(p.cursor, characters[nextIndex].anchor.position));
                }

                UpdateSelectionDisplay(p, playerNumber);
            }
        }

        if (decide)
        {
            // 「ランダム枠」を決定した場合：ルーレットで実際のキャラを決めてから確定する
            if (characters[p.currentIndex].isRandomSlot)
            {
                PlaySE(decideSE);
                StartCoroutine(RouletteAndDecide(p, playerNumber));
                return;
            }

            p.decided = true;
            PlaceReadyMarkOnSelectedCharacter(p);
            SetReadyMarkActive(p, true);
            SetCursorVisible(p, false);
            PlaySE(decideSE);
        }
    }

    // 現在位置(fromGlobalIndex)から見て、dir方向にある「そのプレイヤーが選択可能なキャラの中で一番近いもの」の
    // インデックスを返す（selectableByで選べないキャラは飛ばす）。見つからなければ-1。
    // dirが伸びる方向（主軸）の距離を優先しつつ、主軸から外れる（横ズレ・縦ズレ）ほどペナルティを与えることで、
    // 単純なグリッドでなくても自然に「右にある一番近いキャラ」「上にある一番近いキャラ」を選べるようにしている。
    int FindNearestInDirection(int fromGlobalIndex, Vector2 dir, int playerNumber)
    {
        var fromAnchor = characters[fromGlobalIndex].anchor;
        if (fromAnchor == null) return -1;

        Vector2 currentPos = fromAnchor.position;
        Vector2 dirNormalized = dir.normalized;
        Vector2 perpAxis = new Vector2(-dirNormalized.y, dirNormalized.x); // dirに直交する軸

        int bestIndex = -1;
        float bestScore = float.MaxValue;

        for (int idx = 0; idx < characters.Length; idx++)
        {
            if (idx == fromGlobalIndex) continue;
            if (!CanSelect(idx, playerNumber)) continue; // このプレイヤーが選べないキャラは対象外

            var anchor = characters[idx].anchor;
            if (anchor == null) continue;

            Vector2 offset = (Vector2)anchor.position - currentPos;

            float primary = Vector2.Dot(offset, dirNormalized);
            if (primary <= 0.01f) continue; // 指定方向とは逆・同位置にあるものは除外

            float perpendicular = Mathf.Abs(Vector2.Dot(offset, perpAxis));

            // 主軸方向の距離を基本スコアにしつつ、軸ズレには重めのペナルティを掛けて
            // 「まっすぐ近い」候補を優先する
            float score = primary + perpendicular * 2f;

            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = idx;
            }
        }

        return bestIndex;
    }

    // GameObjectの「疑似null（参照は残っているが実体が破棄されている状態）」でも
    // 安全に判定できるよう、?.ではなく明示的なUnityの==比較でチェックする
    void SetReadyMarkActive(PlayerSelector p, bool active)
    {
        if (p != null && p.readyMark != null)
        {
            p.readyMark.SetActive(active);
        }
    }

    // READYマークを、そのプレイヤーが選択しているキャラクターの位置へ移動させる。
    // カーソルと同様にanchor.positionへ合わせるので、同一Canvas内であれば親が違っても位置が揃う。
    void PlaceReadyMarkOnSelectedCharacter(PlayerSelector p)
    {
        if (p == null || p.readyMark == null) return;
        if (characters == null || p.currentIndex < 0 || p.currentIndex >= characters.Length) return;

        var anchor = characters[p.currentIndex].anchor;
        if (anchor == null) return;

        p.readyMark.transform.position = anchor.position + (Vector3)p.readyMarkOffset;

        // 他のUI（キャラアイコンなど）の裏に隠れないよう、同じ親の中で最前面へ持ってくる
        p.readyMark.transform.SetAsLastSibling();
    }

    // 現在の決定状況から、どのREADYマークを出すかを毎回決め直す。
    //  ・1P・2Pが両方決定済み かつ 同じキャラ → 同キャラ用READYマークだけ表示（1P用・2P用は消す）
    //  ・それ以外 → 決定済みのプレイヤーの通常READYマークだけ表示（同キャラ用は消す）
    // 状態から毎回判定する作り（キャンセルで片方が選び直した場合も自動で元に戻る）。
    void RefreshReadyMarks()
    {
        bool sameCharacterReady =
            player1.decided && player2.decided &&
            IsSameCharacter(player1.currentIndex, player2.currentIndex);

        // 専用マークが未設定なら、従来どおり1P・2Pのマークをそのまま出す
        if (sameCharacterReady && sameCharacterReadyMark != null)
        {
            SetReadyMarkActive(player1, false);
            SetReadyMarkActive(player2, false);

            if (!sameMarkShown)
            {
                PlaceSameCharacterReadyMark();
                sameCharacterReadyMark.SetActive(true);
                sameMarkShown = true;
            }
        }
        else
        {
            HideSameCharacterReadyMark();
            SetReadyMarkActive(player1, player1.decided);
            SetReadyMarkActive(player2, player2.decided);
        }
    }

    // 2つのキャラ項目を「同じキャラ」とみなすか。
    // 同じ項目、または sameCharacterGroup が同じ（空以外）なら true。
    bool IsSameCharacter(int indexA, int indexB)
    {
        if (indexA == indexB) return true;
        if (characters == null) return false;
        if (indexA < 0 || indexA >= characters.Length) return false;
        if (indexB < 0 || indexB >= characters.Length) return false;

        string groupA = characters[indexA].sameCharacterGroup;
        string groupB = characters[indexB].sameCharacterGroup;
        return !string.IsNullOrEmpty(groupA) && groupA == groupB;
    }

    void PlaceSameCharacterReadyMark()
    {
        if (characters == null) return;
        if (player1.currentIndex < 0 || player1.currentIndex >= characters.Length) return;
        if (player2.currentIndex < 0 || player2.currentIndex >= characters.Length) return;

        var anchor1 = characters[player1.currentIndex].anchor;
        var anchor2 = characters[player2.currentIndex].anchor;
        if (anchor1 == null && anchor2 == null) return;

        // 同じ項目なら位置はそのまま、別項目（Player1とPlayer2など）なら2つの中間に置く
        Vector3 pos = anchor1 == null ? anchor2.position
                    : anchor2 == null ? anchor1.position
                    : (anchor1.position + anchor2.position) * 0.5f;

        sameCharacterReadyMark.transform.position = pos + (Vector3)sameCharacterReadyMarkOffset;
        sameCharacterReadyMark.transform.SetAsLastSibling(); // 他のUIの裏に隠れないよう最前面へ
    }

    void HideSameCharacterReadyMark()
    {
        sameMarkShown = false;
        if (sameCharacterReadyMark != null)
        {
            sameCharacterReadyMark.SetActive(false);
        }
    }

    // 決定時はカーソルを隠してREADYマークだけを見せ、選び直し時はカーソルを再表示する
    void SetCursorVisible(PlayerSelector p, bool visible)
    {
        if (p != null && p.cursor != null)
        {
            p.cursor.gameObject.SetActive(visible);
        }
    }

    // カーソルが乗っているキャラクターのドアップ画像・名前表示を、そのプレイヤー専用のUIに反映する
    // （1P用UIは画面左、2P用UIは画面右のRectTransformに配置しておく想定）
    // ドアップ表示は1P・2P共通の portraitPrefab を使用し、プレイヤーごとに別インスタンスを生成する。
    void UpdateSelectionDisplay(PlayerSelector p, int playerNumber)
    {
        if (p == null) return;
        if (characters == null || characters.Length == 0) return;

        var entry = characters[p.currentIndex];

        ShowPortrait(p, p.currentIndex, playerNumber);

        if (p.nameImageObject != null)
        {
            var nameSprite = entry.nameImage;
            p.nameImageObject.sprite = nameSprite;

            // nameImage未設定のキャラの場合はImageを非表示にして「空の白い四角」が出ないようにする
            p.nameImageObject.enabled = nameSprite != null;
        }

        UpdateParameterChart(p, entry);
    }

    // カーソルを合わせたキャラのパラメーターを、そのプレイヤー用の場所（PlayerSelector.parameterAnchor）に表示する。
    // 出現場所はプレイヤーごとに固定（1Pは常に1P用の場所、2Pは常に2P用の場所）で、キャラによっては変わらない。
    // チャートはプレイヤーごとに1つだけ生成して使い回し、カーソルが動くたびに中身
    // （ラベル名・値・タイプ名）だけを新しいキャラのものへ切り替える。
    // parameterData が未設定のキャラにカーソルが乗った時は、チャートを非表示にする。
    void UpdateParameterChart(PlayerSelector p, CharacterEntry entry)
    {
        if (p == null) return;

        // 設定が足りない時は、黙って何も起きないのではなく警告を出す
        if (parameterChartPrefab == null || p.parameterAnchor == null)
        {
            Debug.LogWarning($"[CharacterSelectController] {p.playerName}: パラメーターを表示できません。" +
                             $"Parameter Chart Prefab が{(parameterChartPrefab == null ? "【未設定】" : "設定済み")}、" +
                             $"{p.playerName} の Parameter Anchor が{(p.parameterAnchor == null ? "【未設定】" : "設定済み")}です。", this);
            return;
        }

        if (parameterDebugLog)
        {
            string info = entry.parameterData == null
                ? "Parameter Data が未設定（チャートは非表示）"
                : $"{entry.parameterData.name} / 値: {string.Join(", ", entry.parameterData.values)} / ラベル: {string.Join(", ", entry.parameterData.labelNames)}";
            Debug.Log($"[CharacterSelectController] {p.playerName}: キャラ[{p.currentIndex}] {entry.characterName} → {info}", this);
        }

        if (entry.parameterData == null)
        {
            if (p.parameterChartRoot != null) p.parameterChartRoot.SetActive(false);
            return;
        }

        // 初回だけ生成する（破棄済みなら作り直す）。出現場所の下に置くので、場所を動かせばチャートも付いてくる
        if (p.parameterChartRoot == null || p.parameterChartInstance == null)
        {
            if (p.parameterChartRoot != null) Destroy(p.parameterChartRoot);

            GameObject root = Instantiate(parameterChartPrefab, p.parameterAnchor, false);
            root.transform.position = p.parameterAnchor.position;

            // PentagonChart は、プレハブのルートでも子でも見つける
            PentagonChart chart = root.GetComponentInChildren<PentagonChart>(true);
            if (chart == null)
            {
                Debug.LogError("[CharacterSelectController] Parameter Chart Prefab の中に PentagonChart が見つかりません。プレハブに PentagonChart コンポーネントが付いているか確認してください。", this);
                Destroy(root);
                return;
            }

            p.parameterChartRoot = root;
            p.parameterChartInstance = chart;
        }

        p.parameterChartRoot.SetActive(true);
        p.parameterChartInstance.SetLabelColor(p.parameterLabelColor); // プレイヤーごとのラベル色（1P=青、2P=赤）
        p.parameterChartInstance.Show(entry.parameterData); // 中身（ラベル名・値・タイプ名）を切り替える
    }

    // 選択中キャラのドアップ用プレハブを表示する。
    // 初回はportraitRootの子として生成し、2回目以降は生成済みインスタンスのアクティブ切り替えだけを行う。
    void ShowPortrait(PlayerSelector p, int characterIndex, int playerNumber)
    {
        if (p.portraitRoot == null) return;

        // 前に表示していたものは非表示にする（Unity的にnull＝破棄済みの場合は何もしない）
        if (p.currentPortrait != null)
        {
            p.currentPortrait.SetActive(false);
            p.currentPortrait = null;
        }

        var prefab = characters[characterIndex].portraitPrefab;
        if (prefab == null) return; // 未設定のキャラは何も表示しない

        if (p.portraitInstances == null)
        {
            p.portraitInstances = new Dictionary<int, GameObject>();
        }

        // 破棄済み（親ごとDestroyされた等）のキャッシュが残っていたら作り直す
        if (!p.portraitInstances.TryGetValue(characterIndex, out var instance) || instance == null)
        {
            instance = Instantiate(prefab, p.portraitRoot, false);
            p.portraitInstances[characterIndex] = instance;
        }

        // 位置・拡大率は表示のたびに適用する（キャラ別の調整値をInspectorで実行中に変えても反映される）
        PlacePortrait(instance, prefab, p, characters[characterIndex], playerNumber);

        instance.SetActive(true);
        p.currentPortrait = instance;
    }

    // ドアッププレハブを portraitRoot の中心に配置し、拡大率を反映する。
    // 位置 = プレイヤー共通の portraitOffset + キャラ別のオフセット（1P用/2P用）
    // 拡大率 = プレハブ自身のスケール × プレイヤー共通の portraitScale × キャラ別の portraitScaleMultiplier
    // 回転 = プレハブ自身の回転 × Euler(プレイヤー共通の portraitRotation + キャラ別の回転（1P用/2P用）)
    // スケール・回転はプレハブの元の値から毎回計算するので、何度呼んでも積み重ならない。
    void PlacePortrait(GameObject instance, GameObject prefab, PlayerSelector p, CharacterEntry entry, int playerNumber)
    {
        var t = instance.transform;

        Vector3 characterOffset = playerNumber == 1 ? entry.portraitOffsetP1 : entry.portraitOffsetP2;
        Vector3 position = p.portraitOffset + characterOffset;

        if (t is RectTransform rt)
        {
            rt.anchoredPosition3D = position;
        }
        else
        {
            t.localPosition = position;
        }

        float playerScale = p.portraitScale > 0f ? p.portraitScale : 1f;
        float characterScale = entry.portraitScaleMultiplier > 0f ? entry.portraitScaleMultiplier : 1f;
        t.localScale = prefab.transform.localScale * (playerScale * characterScale);

        Vector3 characterRotation = playerNumber == 1 ? entry.portraitRotationP1 : entry.portraitRotationP2;
        t.localRotation = prefab.transform.localRotation * Quaternion.Euler(p.portraitRotation + characterRotation);
    }

    // ---- ドアップ位置の調整補助 ----

    // 再生中にInspectorの値（キャラ別オフセット／拡大率、プレイヤー共通の値）を変えたら、
    // カーソルを動かさなくても今表示中のドアップへ即反映する。
    // ※ここではInstantiateはせず、すでに表示中のインスタンスの位置・スケールだけを更新する。
    void OnValidate()
    {
        if (!Application.isPlaying || !initialized) return;
        RefreshPortraitPlacement(player1, 1);
        RefreshPortraitPlacement(player2, 2);
    }

    void RefreshPortraitPlacement(PlayerSelector p, int playerNumber)
    {
        if (p == null || p.currentPortrait == null || characters == null) return;
        if (p.currentIndex < 0 || p.currentIndex >= characters.Length) return;

        var entry = characters[p.currentIndex];
        if (entry.portraitPrefab == null) return;

        PlacePortrait(p.currentPortrait, entry.portraitPrefab, p, entry, playerNumber);
    }

    // 再生中にSceneビューでドアップをドラッグ／拡縮して見た目を合わせたあと、
    // 右クリックメニュー（Inspectorのコンポーネント名の「︙」）から実行すると、
    // その時の配置を「表示中のキャラ」のキャラ別オフセット／拡大率へ書き戻す。
    // 再生を止めると変更は消えるので、実行後は「Copy Component」→停止→「Paste Component Values」で保存すること。
    [ContextMenu("ドアップ位置: 表示中の配置を設定値へ書き戻す")]
    void WriteBackPortraitPlacement()
    {
        if (!Application.isPlaying || !initialized)
        {
            Debug.LogWarning("[CharacterSelectController] 再生中にのみ実行できます。", this);
            return;
        }

        WriteBackPortraitPlacement(player1, 1);
        WriteBackPortraitPlacement(player2, 2);

        Debug.Log("[CharacterSelectController] 表示中のドアップ配置を設定値へ書き戻しました。再生停止で消えるため、Copy Component → 停止 → Paste Component Values で保存してください。", this);
    }

    void WriteBackPortraitPlacement(PlayerSelector p, int playerNumber)
    {
        if (p == null || p.currentPortrait == null || characters == null) return;
        if (p.currentIndex < 0 || p.currentIndex >= characters.Length) return;

        var entry = characters[p.currentIndex];
        if (entry.portraitPrefab == null) return;

        var t = p.currentPortrait.transform;
        Vector3 current = t is RectTransform rt ? (Vector3)rt.anchoredPosition3D : t.localPosition;
        Vector3 diff = current - p.portraitOffset; // プレイヤー共通分を引いた「キャラ別」の差分

        if (playerNumber == 1) entry.portraitOffsetP1 = diff;
        else entry.portraitOffsetP2 = diff;

        // 回転も同様に、プレハブ自身の回転とプレイヤー共通分を除いた「キャラ別」の差分を書き戻す
        Quaternion relative = Quaternion.Inverse(entry.portraitPrefab.transform.localRotation) * t.localRotation;
        Vector3 rotDiff = NormalizeEuler(relative.eulerAngles) - p.portraitRotation;
        if (playerNumber == 1) entry.portraitRotationP1 = rotDiff;
        else entry.portraitRotationP2 = rotDiff;

        // 拡大率は1P・2P共通の値なので、2Pが同じキャラを表示中の場合は1Pの値を優先して上書きしない
        if (playerNumber == 2 && player1.currentIndex == player2.currentIndex) return;

        float playerScale = p.portraitScale > 0f ? p.portraitScale : 1f;
        float baseScale = entry.portraitPrefab.transform.localScale.x * playerScale;
        if (baseScale > 0f)
        {
            entry.portraitScaleMultiplier = t.localScale.x / baseScale;
        }
    }

    // オイラー角を -180〜180 に収める（書き戻した値が 350 のような見づらい値にならないように）
    static Vector3 NormalizeEuler(Vector3 e)
    {
        return new Vector3(Mathf.DeltaAngle(0f, e.x), Mathf.DeltaAngle(0f, e.y), Mathf.DeltaAngle(0f, e.z));
    }

    // AudioClipがInspectorで未設定の場合にPlayOneShot(null)警告が出るのを防ぐ
    void PlaySE(AudioClip clip)
    {
        if (se != null && clip != null)
        {
            se.PlayOneShot(clip);
        }
    }

    // BGMをループ再生する。すでに同じクリップが鳴っている場合は頭出しし直さない
    void PlayBGM()
    {
        if (bgmSource == null) return;

        if (bgmClip != null && bgmSource.clip != bgmClip)
        {
            bgmSource.clip = bgmClip;
        }
        if (bgmSource.clip == null)
        {
            Debug.LogWarning("[CharacterSelectController] BGMのAudioClipが設定されていません（bgmClip もしくは bgmSource のクリップを設定してください）。", this);
            return;
        }

        bgmSource.loop = true;
        bgmSource.volume = bgmVolume;
        if (!bgmSource.isPlaying) bgmSource.Play();
    }

    void StopBGM()
    {
        if (bgmSource != null && bgmSource.isPlaying) bgmSource.Stop();
    }

    // ---- ルーレット（ランダム枠） ----
    // そのプレイヤーが選べるキャラの間をカーソルが次々に移動し、だんだん遅くなって、最後に抽選結果のキャラで止まって確定する。
    // ランダム枠自身・selectableByで選べないキャラ・アンカー無しのキャラは抽選の対象外。
    IEnumerator RouletteAndDecide(PlayerSelector p, int playerNumber)
    {
        p.isRolling = true;

        var candidates = new List<int>();
        for (int i = 0; i < characters.Length; i++)
        {
            if (CanSelect(i, playerNumber) && !characters[i].isRandomSlot && characters[i].anchor != null) candidates.Add(i);
        }
        if (candidates.Count == 0)
        {
            Debug.LogWarning($"[CharacterSelectController] {p.playerName} が選択できる（ランダム枠以外の）キャラクターがありません。characters の selectableBy / isRandomSlot を確認してください。", this);
            int fallback = 0;
            for (int i = 0; i < characters.Length; i++)
            {
                if (!characters[i].isRandomSlot) { fallback = i; break; }
            }
            candidates.Add(fallback);
        }

        // 最終的に選ばれるキャラは、最初に抽選しておく
        int finalIndex = candidates[Random.Range(0, candidates.Count)];

        // 動いている途中のカーソル移動があれば止める
        if (playerNumber == 1)
        {
            if (p1CursorRoutine != null) { StopCoroutine(p1CursorRoutine); p1CursorRoutine = null; }
        }
        else
        {
            if (p2CursorRoutine != null) { StopCoroutine(p2CursorRoutine); p2CursorRoutine = null; }
        }

        float elapsed = 0f;
        int step = Random.Range(0, candidates.Count);
        while (elapsed < rouletteDuration)
        {
            ShowRouletteCandidate(p, playerNumber, candidates[step % candidates.Count]);
            step++;

            // 時間が経つほど間隔を伸ばして、だんだん減速していく
            float t = rouletteDuration > 0f ? Mathf.Clamp01(elapsed / rouletteDuration) : 1f;
            float wait = Mathf.Max(0.01f, Mathf.Lerp(rouletteStartInterval, rouletteEndInterval, t * t));
            yield return new WaitForSeconds(wait);
            elapsed += wait;
        }

        // 抽選結果のキャラで止めて、そのまま確定する
        ShowRouletteCandidate(p, playerNumber, finalIndex);

        p.decided = true;
        PlaceReadyMarkOnSelectedCharacter(p);
        SetReadyMarkActive(p, true);
        SetCursorVisible(p, false);
        PlaySE(decideSE);

        p.isRolling = false;
    }

    // ルーレット中、カーソルを指定キャラへ瞬間移動させて、ドアップ等の表示も切り替える
    void ShowRouletteCandidate(PlayerSelector p, int playerNumber, int index)
    {
        p.currentIndex = index;

        if (p.cursor != null && characters[index].anchor != null)
        {
            p.cursor.position = characters[index].anchor.position;
        }

        PlaySE(rouletteTickSE != null ? rouletteTickSE : moveSE);
        UpdateSelectionDisplay(p, playerNumber);
    }

    IEnumerator MoveCursorSmooth(RectTransform cursor, Vector3 target)
    {
        while (Vector3.Distance(cursor.position, target) > 0.5f)
        {
            cursor.position = Vector3.MoveTowards(cursor.position, target, cursorMoveSpeed * Time.deltaTime * 1000f);
            yield return null;
        }
        cursor.position = target;
    }

    IEnumerator BothReadyAndTransition()
    {
        isTransitioning = true;

        // 1P・2Pそれぞれの選択結果を、プレイヤー名で明示的に紐付けて保存する。
        // ここで player1 の結果は必ず Player1CharacterIndex/Name に、
        // player2 の結果は必ず Player2CharacterIndex/Name に入れること。
        // （配列やコレクションにまとめてから0番目/1番目で振り分ける、といった
        //   実装に変更すると、また入れ替わりバグが再発するので注意）
        SaveSelectionResult();

        if (stopBgmOnTransition) StopBGM();

        PlaySE(bothReadySE);

        yield return new WaitForSeconds(transitionDelay);

        SceneManager.LoadScene(nextSceneName);
    }

    // 未決定でBボタンが押された時の「戻る」遷移
    IEnumerator BackAndTransition()
    {
        isTransitioning = true;

        // 途中まで選んだ結果が次シーンに残らないようにクリアする
        CharacterSelectionResult.Clear();

        if (stopBgmOnTransition) StopBGM();

        PlaySE(backSE);

        yield return new WaitForSeconds(backTransitionDelay);

        SceneManager.LoadScene(backSceneName);
    }

    // 各プレイヤーが最終的にカーソルを合わせていたキャラクターを、
    // プレイヤーごとに明示的に区別してCharacterSelectionResultへ書き込む。
    void SaveSelectionResult()
    {
        CharacterSelectionResult.Player1CharacterIndex = player1.currentIndex;
        CharacterSelectionResult.Player1CharacterName = characters[player1.currentIndex].characterName;

        CharacterSelectionResult.Player2CharacterIndex = player2.currentIndex;
        CharacterSelectionResult.Player2CharacterName = characters[player2.currentIndex].characterName;
    }

    // ---- 入力読み取り ----
    //
    // PCに接続された2台のコントローラーを同時に使えるように、
    // 1P = Gamepad.all[0]、2P = Gamepad.all[1] とインデックスを固定して割り当てる。
    // （以前の「2台無い場合は1台を共用」という仕様だと、2台繋いでいても
    //   1Pがキーボード固定のため2台目を活かせなかった）
    //
    // 1Pのみキーボードも合わせて受け付ける（コントローラー無しでも1人でテスト可能にするため）。
    // キーボード／ゲームパッドどちらの入力も同一フレームでは併用OK。
    //
    // 各Read〜Direction()はVector2Int(x, y)を返す。x: 右+1/左-1、y: 上+1/下-1。

    // 1P: ゲームパッド0番 + キーボード（矢印キー／WASD、決定：Enter or ボタンSouth、キャンセル：Esc or ボタンEast）
    Vector2Int ReadP1Direction()
    {
        var kb = ReadDirectionFromKeyboard();
        if (kb != Vector2Int.zero) return kb;

        return ReadDirectionFromGamepad(GetGamepad(0));
    }
    bool ReadP1Decide()
    {
        if (Keyboard.current != null && Keyboard.current.enterKey.wasPressedThisFrame) return true;
        var pad = GetGamepad(0);
        return pad != null && pad.buttonSouth.wasPressedThisFrame;
    }
    bool ReadP1Cancel()
    {
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) return true;
        var pad = GetGamepad(0);
        return pad != null && pad.buttonEast.wasPressedThisFrame;
    }

    // 2P: ゲームパッド1番のみ（1Pのゲームパッドとは独立して同時入力を受け付ける）
    Vector2Int ReadP2Direction()
    {
        return ReadDirectionFromGamepad(GetGamepad(1));
    }
    bool ReadP2Decide()
    {
        var pad = GetGamepad(1);
        return pad != null && pad.buttonSouth.wasPressedThisFrame;
    }
    bool ReadP2Cancel()
    {
        var pad = GetGamepad(1);
        return pad != null && pad.buttonEast.wasPressedThisFrame;
    }

    // キーボードの矢印キー／WASDから方向を読み取る
    Vector2Int ReadDirectionFromKeyboard()
    {
        if (Keyboard.current == null) return Vector2Int.zero;

        int x = 0;
        if (Keyboard.current.rightArrowKey.wasPressedThisFrame || Keyboard.current.dKey.wasPressedThisFrame) x = 1;
        else if (Keyboard.current.leftArrowKey.wasPressedThisFrame || Keyboard.current.aKey.wasPressedThisFrame) x = -1;

        int y = 0;
        if (Keyboard.current.upArrowKey.wasPressedThisFrame || Keyboard.current.wKey.wasPressedThisFrame) y = 1;
        else if (Keyboard.current.downArrowKey.wasPressedThisFrame || Keyboard.current.sKey.wasPressedThisFrame) y = -1;

        return new Vector2Int(x, y);
    }

    // ゲームパッドのD-Pad／左スティックから方向を読み取る
    Vector2Int ReadDirectionFromGamepad(Gamepad pad)
    {
        if (pad == null) return Vector2Int.zero;

        int x = 0;
        if (pad.dpad.right.wasPressedThisFrame || pad.leftStick.right.wasPressedThisFrame) x = 1;
        else if (pad.dpad.left.wasPressedThisFrame || pad.leftStick.left.wasPressedThisFrame) x = -1;

        int y = 0;
        if (pad.dpad.up.wasPressedThisFrame || pad.leftStick.up.wasPressedThisFrame) y = 1;
        else if (pad.dpad.down.wasPressedThisFrame || pad.leftStick.down.wasPressedThisFrame) y = -1;

        return new Vector2Int(x, y);
    }

    // index番目に接続されているゲームパッドを返す（未接続ならnull）
    Gamepad GetGamepad(int index)
    {
        return index < Gamepad.all.Count ? Gamepad.all[index] : null;
    }
}
