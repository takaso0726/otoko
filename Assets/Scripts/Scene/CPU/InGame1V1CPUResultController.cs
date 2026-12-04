using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities; // Observable<T>.Call拡張メソッド用
using UnityEngine.Serialization;
using UnityEngine.SceneManagement;
using TMPro;

/// <summary>
/// InGame1V1CPU（1P vs CPU対戦）の結果画面の制御。
///
/// 通常の対戦用 InGame1V1ResultController からの変更点：
/// ・勝者は MatchResult.LastWinner（Player1 = 人間プレイヤー、Player2 = CPU）から判定する。
///   CPUが勝った場合は「CPUが使っていたキャラ」を出す（Show Winner Character When Cpu Wins で切り替え可）。
/// ・勝敗に応じて、勝ち／負け／引き分けの表示オブジェクトを出し分ける（Player Win Object / Cpu Win Object / Draw Object）。
/// ・リザルト画面の操作は「人間プレイヤー（1P）のデバイスだけ」受け付ける。
///   CPUが勝った場合でも、1Pは操作できる（通常対戦のように「勝者だけ操作可」だとCPU勝利時に誰も進められなくなるため）。
/// ・結果画面に入った時に、CPUのAI等のコンポーネントを止められる（Disable On Result）。
///
/// ・「HIT ANY BUTTON」を点滅させつつ、押されるたびに画面のひびを段階的に表示し、
///   既定回数連打されたら画面が割れる演出→次のシーン（デフォルトはTitle）へ遷移する。
///   このロジックは GameClearController1.cs / GameOverController2.cs /
///   TitleController.cs と同じ構成。
/// ・ひび画像は新しいものが表示（フェードイン完了）されるたびに、直前の画像を非表示にする。
///   常に最新の1枚だけが見える状態になる。
/// ・インゲームで勝利したプレイヤーが使っていたキャラ（セレクト画面の選択結果）を出現させる。
/// </summary>
public class InGame1V1CPUResultController : MonoBehaviour
{
    [Header("SE")]
    [Tooltip("効果音を鳴らすAudioSource。未設定の場合は、このオブジェクトに付いているAudioSourceを自動で使う。")]
    [SerializeField] AudioSource se;

    [Header("UI")]
    [Tooltip("「HIT ANY BUTTON」のテキスト。Blink Intervalの間隔で点滅し、画面が割れる演出が始まると非表示になる。")]
    [SerializeField] TMP_Text hitAnyButtonText; // 「ボタンを連打して続行しろ！（HIT ANY BUTTON）」
    [Tooltip("規定回数連打された瞬間に有効化される「画面が割れる」演出（パーティクル／アニメーション）のオブジェクト。Inspectorでは非アクティブにしておく。")]
    [SerializeField] GameObject crackEffect;    // 最後のヒットで発動する「画面が割れる」パーティクル／アニメーション（Inspectorで非アクティブにしておく）

    [Header("ひび割れ演出（画像を上から順に表示。直前の画像は消える）")]
    [Tooltip("ひび割れの各段階のSprite。配列の上（Element 0）から順に1枚ずつフェード表示される。新しい画像のフェードインが完了すると、直前の画像は非表示になる。前半（Slow Stage Count枚）はCrack Stage Interval、後半はCrack Stage Interval Fastの間隔で表示する。各ひびごとのSEはCrack Stage SEsで指定する。\n【Use Attack Button For Cracksがオンの時】パンチ／キックが実際に出るたびに1枚ずつ進む（＝攻撃のクールタイムに合わせて切り替わる。下の間隔設定は使われない）。オフの時は、ボタン操作とは無関係に時間経過で進む。")]
    [SerializeField] Sprite[] crackStageSprites;  // ひびの段階Sprite。配列の並び順（上から順）に1枚ずつ表示していく
    [Tooltip("ひび割れの各段階（Crack Stage Sprites）が表示される瞬間に鳴らすSE。\n" +
             "Element番号がCrack Stage Spritesと対応する（Element 0 = 1枚目のひびの表示時に鳴る）。\n" +
             "要素がNone、またはSprites より短い場合、その段階では鳴らさない。")]
    [SerializeField] AudioClip[] crackStageSEs;   // 各ひびSpriteが表示される瞬間に鳴らすSE（Spriteと同じ並び順）
    [Tooltip("ひび割れ用のSpriteRendererを生成する親Transform。未設定ならこのオブジェクト自身の下に生成する。")]
    [SerializeField] Transform crackSpriteParent; // 生成するSpriteRendererの親（未設定ならこのオブジェクト自身の位置に生成）
    [Tooltip("ひび割れ用SpriteRendererのSorting Layer名。プロジェクトに存在するLayer名を指定する。")]
    [SerializeField] string crackSortingLayerName = "Default"; // 生成するSpriteRendererのSorting Layer名
    [Tooltip("1枚目のSorting Order。2枚目以降はインデックスの分だけ加算されるので、配列の後ろの要素ほど手前に重なる。")]
    [SerializeField] int crackBaseSortingOrder = 0; // 1枚目のSorting Order（配列のインデックス分だけ加算して重ね順を作る）
    [Tooltip("前半（Slow Stage Count枚）のひびが、1枚ずつ表示される間隔（秒）。大きいほどゆっくり。")]
    [SerializeField] float crackStageInterval = 0.5f; // 前半（slowStageCount枚）のひびが進む間隔（秒）
    [Tooltip("配列の上から何枚目までを「ゆっくり」（Crack Stage Interval）で表示するか。\n例：8枚のうち前半4枚をゆっくり、後半4枚を速くしたいなら4。\n0なら全部を速い間隔（Crack Stage Interval Fast）で表示する。")]
    [Min(0)]
    [SerializeField] int slowStageCount = 4; // 前半として「ゆっくり」表示する枚数
    [Tooltip("後半（Slow Stage Count枚より後ろ）のひびが、1枚ずつ表示される間隔（秒）。小さいほど速い。")]
    [SerializeField] float crackStageIntervalFast = 0.15f; // 後半のひびが進む間隔（秒）
    [Tooltip("各ひび画像がフェードインして完全に表示されるまでの時間（秒）。0にすると瞬時に表示する。")]
    [SerializeField] float crackFadeDuration = 0.15f; // 各ひび画像がフェードインする時間（秒）。0にすると瞬時に表示
    [Tooltip("ひび画像のフェードインの速度カーブ。横軸=経過割合(0〜1)、縦軸=不透明度(0〜1)。")]
    [SerializeField] AnimationCurve crackFadeCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f); // フェードインの速度カーブ（お好みで調整可）

    [System.Serializable]
    public class TimedTextEntry
    {
        [Tooltip("時間が経つと消すTMPテキスト。結果画面に入った時に表示され、Hide After Seconds秒後に非表示になる。")]
        public TMP_Text text;
        [Tooltip("結果画面に入ってから、このテキストが消えるまでの時間（秒）。")]
        [Min(0f)]
        public float hideAfterSeconds = 3f;
    }

    [Header("時間で消えるテキスト")]
    [Tooltip("結果画面に入ってから一定時間が経つと消えるテキストの一覧。1つずつ消えるまでの時間を設定できる。「HIT ANY BUTTON」は別設定（Hit Any Button Text Duration）。")]
    [SerializeField] TimedTextEntry[] timedTexts;

    [System.Serializable]
    public class WinnerCharacterEntry
    {
        [Tooltip("CharacterSelectCPUController側のCharacterEntry.characterName／GameInputManagerの対応表と完全一致させること")]
        public string characterName;
        [Tooltip("結果画面に出すキャラ。\n" +
                 "・シーン内に置いたオブジェクト → 勝利時にその場で出現（Inspectorでは非アクティブでも可）\n" +
                 "・プロジェクト内のPrefab → Winner Spawn Pointの位置に生成して出現\n" +
                 "※インゲーム用プレハブ（Player/PlayerInput付き）は入力・カメラ・GameMNGに干渉するため使わず、見た目だけのモデル／Prefabを指定すること。")]
        public GameObject displayObject;
    }

    [Header("勝敗表示（1P vs CPU）")]
    [Tooltip("人間プレイヤー（1P）が勝った時だけ表示するオブジェクト（「YOU WIN」など）。Inspectorでは非アクティブにしておく。")]
    [SerializeField] GameObject playerWinObject;
    [Tooltip("CPUが勝った時（＝プレイヤーの負け）だけ表示するオブジェクト（「YOU LOSE」など）。Inspectorでは非アクティブにしておく。")]
    [SerializeField] GameObject cpuWinObject;
    [Tooltip("引き分け／勝者未設定の時だけ表示するオブジェクト（「DRAW」など）。未設定なら何も出さない。")]
    [SerializeField] GameObject drawObject;
    [Tooltip("ONにすると、CPUが勝った時にもCPUが使っていたキャラを勝者として出現させる。OFFなら、CPUが勝った時はキャラを出さない（負け演出だけにしたい場合）。")]
    [SerializeField] bool showWinnerCharacterWhenCpuWins = true;
    [Tooltip("結果画面に入った時に無効化するコンポーネント（CPUのAI・CPU操作用スクリプトなど）。リザルト中にCPUが勝手に動いたり攻撃したりしないようにする。")]
    [SerializeField] Behaviour[] disableOnResult;

    [Header("勝者キャラクター演出")]
    [Tooltip("キャラ名 → 結果画面で出すキャラ の対応表。勝者（1P、またはCPU）が使っていたキャラ名（セレクト画面の選択結果）と一致するものが出現する。")]
    [SerializeField] WinnerCharacterEntry[] winnerCharacters;
    [Tooltip("Prefabを指定した場合に、勝者キャラを生成する位置・向き。シーン内オブジェクトを指定した場合は使われない。")]
    [SerializeField] Transform winnerSpawnPoint;
    [Tooltip("対応表に該当キャラが無かった／デバッグ起動でキャラ名が不明な時に出すキャラ（任意）。")]
    [SerializeField] GameObject fallbackWinnerDisplay;
    [Tooltip("結果画面に入ってから、勝者キャラが出現するまでの待ち時間（秒）。")]
    [SerializeField] float winnerAppearDelay = 0.3f;
    [Tooltip("勝者キャラが 0 → 元の大きさ まで拡大しながら出現する時間（秒）。0にすると瞬時に表示する。")]
    [SerializeField] float winnerPopDuration = 0.4f;
    [Tooltip("勝者キャラが出現する時に鳴らすBGM。未設定なら鳴らさない。\n" +
             "SE用のAudioSourceとは別のAudioSource（自動生成）で再生するので、効果音には影響しない。")]
    [FormerlySerializedAs("winnerAppearSE")] // 旧「Winner Appear SE」に設定済みのクリップを引き継ぐ
    [SerializeField] AudioClip winnerAppearBGM;
    [Tooltip("勝者キャラ出現BGMの音量（0〜1）。Play中にInspectorで動かすとリアルタイムに反映される。")]
    [Range(0f, 1f)]
    [SerializeField] float winnerBGMVolume = 0.6f;
    [Tooltip("ONにすると、勝者キャラ出現BGMをループ再生する。OFFなら1回だけ再生して終わる。")]
    [SerializeField] bool winnerBGMLoop = true;
    [Tooltip("BGMを鳴らすAudioSource。未設定の場合は、子オブジェクトに自動生成する（SE用AudioSourceとは別物）。\n" +
             "AudioMixerのBGMグループに繋ぎたい場合は、そのAudioSourceをここに指定する。")]
    [SerializeField] AudioSource bgmSource;
    [Tooltip("ONにすると、勝者キャラが出現する時にカメラの正面（カメラの方）を向く。シーン内オブジェクト／Prefabどちらにも適用される。")]
    [SerializeField] bool faceCameraOnAppear = true;
    [Tooltip("キャラが向く対象のカメラ。未設定ならCamera.main（MainCameraタグのカメラ）を使う。")]
    [SerializeField] Camera faceTargetCamera;
    [Tooltip("モデルの「正面」がZ+方向と違う場合の補正角度（Y軸回転・度）。通常は0。\n例：モデルが後ろ向きにカメラへ向いてしまう場合は180。")]
    [SerializeField] float faceCameraYawOffset = 0f;
    [Tooltip("【テスト用】1か2を入れると、インゲームの結果に関係なくそのプレイヤーを勝者として扱う（1=人間プレイヤー、2=CPU）。0なら通常どおりMatchResult.LastWinner（GameMNGが書き込む対戦結果）を使う。")]
    [Range(0, 2)]
    [SerializeField] int debugForceWinner = 0;
    [Tooltip("【テスト用】F9キーで出すキャラの名前（Winner Charactersのcharacter Nameと一致させる）。\n" +
             "空欄なら、通常の勝者キャラ（Debug Force Winner／対戦結果）を出す。")]
    [SerializeField] string debugF9CharacterName = "";

    [Header("設定")]
    [Tooltip("ONにすると、ひび割れは「パンチ／キックが実際に出るたびに1枚ずつ」表示され、直前の画像は消える。切り替わる間隔はPlayerの攻撃のクールダウン（Punch Miss Duration／Kick Miss Durationなど）に一致し、クールダウン中の連打は数えない。遷移に数えるのも攻撃が出た回数だけになる。\n" +
             "※シーン内にPlayer（PlayerInput付き）が必要。Playerはこの画面ではリザルト画面モード（攻撃ボタン以外・移動は無効）になる。\n" +
             "OFFにすると従来どおり、ひびは時間経過で自動表示し、どのボタンの連打でも遷移する。")]
    [SerializeField] bool useAttackButtonForCracks = true;
    [Tooltip("画面が割れてシーン遷移するまでに必要なボタン連打回数。キーボード／ゲームパッド／マウスのどのボタンでも1回と数える。\n" +
             "【Use Attack Button For Cracksがオンでひび画像がある時】は使われない。最後のひび画像が出た後に攻撃を1回押すと遷移する。")]
    [SerializeField] int requiredHits = 3;          // 遷移に必要な連打回数
    [Tooltip("ONにすると、シーン遷移の連打としてゲームパッドのAボタン（下ボタン）だけを数える。OFFならキーボード／ゲームパッド／マウスのどのボタンでも1回と数える（キーボードで動作確認する時はOFF）。")]
    [SerializeField] bool aButtonOnly = true;       // 連打としてAボタンだけを数えるか
    [Tooltip("「HIT ANY BUTTON」の文字が点滅する間隔（秒）。")]
    [SerializeField] float blinkInterval = 0.4f;    // 文字の点滅間隔
    [Tooltip("「HIT ANY BUTTON」の文字が、結果画面に入ってから何秒後に消えるか。0以下なら消えずに、画面が割れる演出が始まるまで点滅し続ける。\n消えた後もボタン連打のカウントは続く。")]
    [SerializeField] float hitAnyButtonTextDuration = 5f; // 文字を表示しておく時間（秒）。0以下なら消さない
    [Tooltip("遷移先のシーン名。Build Settingsのシーン一覧に登録されている必要がある。")]
    [SerializeField] string nextSceneName = "Title"; // 遷移先シーン名

    [System.Serializable]
    public class ResultMenuItem
    {
        [Tooltip("項目名（管理用。画面には表示されない。例：もう一度戦う／キャラ選択へ／タイトルへ）")]
        public string label;
        [Tooltip("この項目のアイコン本体。シーン内のオブジェクト、またはプロジェクト内のPrefabを指定できる。\n"
                 + "・Prefabの場合：メニューが出る時にIcon Anchorの位置へ生成されて出現する（Icon Anchorの親の下に生成。未設定ならMenu Rootの下）。\n"
                 + "・シーン内オブジェクトの場合：メニューが出る時にIcon Anchorの位置へ移動する。")]
        public Transform icon;
        [Tooltip("このアイコンを表示する位置を決める空オブジェクト。未設定なら、Iconをシーンに置いた位置のまま表示する。\n※UI（Canvas内）のアイコンなら、同じCanvas内に置いたRectTransformを指定すること。")]
        public Transform iconAnchor;
        [Tooltip("【アイコン本体の位置調整】Icon Anchor（未設定ならアイコンの元の位置）からのずれ（アイコンの親のローカル座標。UIならピクセル単位）。\n"
                 + "X=右＋／左－、Y=上＋／下－、Z=奥行き。光るアウトラインも同じ分だけ追従する。")]
        public Vector3 iconOffset = Vector3.zero;
        [Tooltip("【アイコン本体の大きさ調整】アイコンの元の大きさに掛ける倍率。1=そのまま、1.2=少し大きく。\n"
                 + "光るアウトラインもこの倍率に合わせて拡大縮小される（光る側だけの微調整は Glow Scale）。")]
        public float iconScale = 1f;
#if UNITY_EDITOR
        [Tooltip("遷移先のシーンアセット。ここにシーンをドラッグ＆ドロップすると、下のScene To Loadにシーン名が自動で入る。\n"
                 + "※Build Settings（Scenes In Build）に登録されている必要がある。\n"
                 + "※ゲーム終了の項目は、ここを空にして Scene To Load に QUIT と入力する。")]
        public UnityEditor.SceneAsset sceneAsset;
#endif
        [Tooltip("実際に遷移するシーン名。Scene Assetを設定すると、そのシーン名で自動的に上書きされる（手入力も可）。\n"
                 + "ゲーム終了の項目は、Scene Assetを空にして \"QUIT\" と入力する。")]
        public string sceneToLoad;
        [Tooltip("選択中に光らせる、アイコンの外側に重ねて配置したアウトライン用オブジェクト（Imageなど）。\n"
                 + "シーン内のオブジェクト、またはプロジェクト内のPrefab（メニューが出る時にアイコンと同じ親の下へ生成される）を指定できる。")]
        public GameObject glowOutline;
        [Tooltip("【光る側の位置調整】普通のアイコンと同じ座標からのずれ（光るアイコンの親のローカル座標。UIならピクセル単位）。\n"
                 + "X=右＋／左－、Y=上＋／下－、Z=奥行き。全て0なら同じ座標（Menu Glow Back Offsetの分だけ奥）。")]
        public Vector3 glowOffset = Vector3.zero;
        [Tooltip("【光る側の大きさ調整】光るアイコンの元の大きさに掛ける倍率。1=そのまま、1.2=少し大きく。\n※Icon Scaleとは掛け合わされる（アイコンを大きくすると光る側も自動で大きくなる）。")]
        public float glowScale = 1f;

        // Prefabを指定した場合に、メニューが出る時に生成した実体（実行時のみ。Inspectorには出ない）
        [System.NonSerialized] public Transform iconRuntime;
        [System.NonSerialized] public GameObject glowRuntime;

        // 実際に操作・表示する対象。Prefabアセットそのものは触らない（アセットを書き換えないため）。
        public Transform Icon => iconRuntime != null ? iconRuntime
            : (icon != null && icon.gameObject.scene.IsValid() ? icon : null);
        public GameObject Glow => glowRuntime != null ? glowRuntime
            : (glowOutline != null && glowOutline.scene.IsValid() ? glowOutline : null);
    }

    [Header("リザルトメニュー（指定回数目の攻撃でメニューを出し、選んだ項目のシーンへ遷移）")]
    [Tooltip("メニュー項目の一覧（左から順に並べる）。1つ以上設定すると、遷移の仕方が「メニューで選んだ先へ」に変わる。空のままなら従来どおり、最後のひびの後の攻撃で Next Scene Name へ遷移する。")]
    [SerializeField] ResultMenuItem[] menuItems;
    [Tooltip("メニュー全体の親オブジェクト（各項目のアイコン等をまとめたもの）。Inspectorでは非アクティブにしておく。メニューが出る時にアクティブになる。")]
    [SerializeField] GameObject menuRoot;
    [Tooltip("何回目の攻撃（ボタン）でメニューを出すか。")]
    [Min(1)]
    [SerializeField] int menuOpenHitCount = 4;
    [Tooltip("選択中アイコンの光の明滅の速さ。")]
    [SerializeField] float menuGlowPulseSpeed = 3f;
    [Tooltip("光の明滅の下限（0〜1）。")]
    [SerializeField] float menuGlowMinAlpha = 0.4f;
    [Tooltip("光の明滅の上限（0〜1）。")]
    [SerializeField] float menuGlowMaxAlpha = 1f;
    [Tooltip("光るアイコンを、普通のアイコンより奥（カメラから遠い方向）へずらす距離。0なら同じ座標のまま。\n"
             + "※アイコンと光るアイコンが同じ親の下にある場合は、ヒエラルキー上の並びでも光る側がアイコンの後ろに描画される。\n"
             + "※World Space／3D表示の時にこの距離が効く。Screen Space - OverlayのCanvasでは並び順だけで前後が決まる。")]
    [SerializeField] float menuGlowBackOffset = 0.05f;
    [Tooltip("メニューが出る時に鳴らすSE。未設定なら鳴らさない。")]
    [SerializeField] AudioClip menuOpenSE;
    [Tooltip("メニューの項目を切り替えた時のSE（「ドンッ」）。未設定なら鳴らさない。")]
    [FormerlySerializedAs("menuMoveSE")] // 旧「Menu Move SE」の設定を引き継ぐ
    [SerializeField] AudioClip selectSE;
    [Tooltip("メニューの項目を決定した時のSE（「バシィッ」）。未設定なら鳴らさない。鳴り終わるまで待ってから遷移する。")]
    [FormerlySerializedAs("menuDecideSE")] // 旧「Menu Decide SE」の設定を引き継ぐ
    [SerializeField] AudioClip decideSE;
    [Tooltip("「QUIT」項目を決定した時に出す終了確認ポップアップ（メインメニューと同じもの）。未設定なら確認なしで即終了する。")]
    [SerializeField] QuitConfirmPopup quitPopup;

    [Header("入力の制限")]
    [Tooltip("ONにすると、リザルト画面では人間プレイヤー（1P）のコントローラー（デバイス）の操作だけを受け付ける。\n"
             + "勝敗に関係なく（CPUが勝った場合も）1Pだけが操作でき、CPU側のPlayerは自動で操作を止める（Disable On Resultの設定は不要）。\n"
             + "メニューの選択・決定、攻撃ボタンの連打カウントのどちらにも適用される。\n"
             + "※1PのPlayer（PlayerInputのPlayer Indexが0）やデバイスが取得できない場合は、制限せず全員の操作を受け付ける。")]
    [FormerlySerializedAs("winnerOnlyInput")] // 旧「Winner Only Input」の設定を引き継ぐ
    [SerializeField] bool humanOnlyInput = true;

    // 人間プレイヤー（1P）のPlayer／使用デバイス（humanOnlyInput用）
    Player humanPlayer;
    readonly System.Collections.Generic.List<InputDevice> humanDevices = new System.Collections.Generic.List<InputDevice>();

    float nextPlayerSyncTime; // 次にPlayerへリザルト設定を適用し直す時刻（Time.unscaledTime）
    int hitCount;
    int revealedStageCount; // crackStageSpritesのうち、すでに表示済みの枚数
    bool isTransitioning;
    bool menuOpen;            // リザルトメニューを表示中か
    int menuIndex;            // メニューで選択中の項目
    int menuOpenedFrame;      // メニューを開いたフレーム（開いた攻撃ボタンがそのまま決定にならないようにする）
    Coroutine menuGlowRoutine;
    // 光るアイコンの元の大きさ（メニューを開き直しても倍率が重ならないように保存しておく）
    readonly System.Collections.Generic.Dictionary<Transform, Vector3> glowBaseScales =
        new System.Collections.Generic.Dictionary<Transform, Vector3>();
    // アイコン本体の元の位置・大きさ（メニューを開き直しても調整が重ならないように保存しておく）
    readonly System.Collections.Generic.Dictionary<Transform, Vector3> iconBaseLocalPositions =
        new System.Collections.Generic.Dictionary<Transform, Vector3>();
    readonly System.Collections.Generic.Dictionary<Transform, Vector3> iconBaseScales =
        new System.Collections.Generic.Dictionary<Transform, Vector3>();
    System.IDisposable anyButtonListener;
    Coroutine blinkRoutine;
    Coroutine crackAutoRevealRoutine;
    readonly System.Collections.Generic.List<Coroutine> crackFadeRoutines = new System.Collections.Generic.List<Coroutine>();
    SpriteRenderer[] crackRenderers; // crackStageSpritesから自動生成する表示用SpriteRenderer（内部管理）
    Coroutine winnerRoutine;
    GameObject winnerInstance; // Prefabから生成した勝者キャラ（再入場時に破棄する）
    // シーン内オブジェクトの元の大きさ（出現演出で0に縮めるため、あらかじめ保存しておく）
    readonly System.Collections.Generic.Dictionary<GameObject, Vector3> sceneDisplayBaseScales =
        new System.Collections.Generic.Dictionary<GameObject, Vector3>();

    void Awake()
    {
        if (winnerCharacters != null)
        {
            foreach (var entry in winnerCharacters)
            {
                if (entry == null || entry.displayObject == null) continue;
                if (entry.displayObject.scene.IsValid())
                    sceneDisplayBaseScales[entry.displayObject] = entry.displayObject.transform.localScale;
            }
        }
        if (fallbackWinnerDisplay != null && fallbackWinnerDisplay.scene.IsValid())
            sceneDisplayBaseScales[fallbackWinnerDisplay] = fallbackWinnerDisplay.transform.localScale;
    }

    void OnEnable()
    {
        // シーンに戻ってきた／再アクティブ化された時に必ずリセットする。
        // これが無いと、一度この画面を通過した後にオブジェクトが再利用された場合、
        // 二度と入力を受け付けなくなる（過去に他画面で起きたのと同じ不具合パターン）。
        hitCount = 0;
        revealedStageCount = 0;
        isTransitioning = false;

        // メニューも閉じた状態に戻す（再入場時に前回のメニューが残らないように）
        menuOpen = false;
        if (menuGlowRoutine != null) { StopCoroutine(menuGlowRoutine); menuGlowRoutine = null; }
        if (menuRoot != null) menuRoot.SetActive(false);
        if (menuItems != null)
        {
            foreach (var item in menuItems)
            {
                if (item == null) continue;

                // 前回メニューを出した時にPrefabから生成した実体を破棄する（再入場時に重複しないように）
                if (item.iconRuntime != null) Destroy(item.iconRuntime.gameObject);
                if (item.glowRuntime != null) Destroy(item.glowRuntime);
                item.iconRuntime = null;
                item.glowRuntime = null;

                if (item.Glow != null) item.Glow.SetActive(false);
            }
        }

        if (crackEffect != null) crackEffect.SetActive(false);
        if (hitAnyButtonText != null) hitAnyButtonText.enabled = true;

        // ひび割れの段階表示もリセット（再入場時に前回のひびが残らないように）
        foreach (var routine in crackFadeRoutines)
        {
            if (routine != null) StopCoroutine(routine);
        }
        crackFadeRoutines.Clear();

        EnsureCrackRenderers();

        if (crackRenderers != null)
        {
            foreach (var img in crackRenderers)
            {
                if (img == null) continue;
                img.gameObject.SetActive(false);
                Color c = img.color;
                c.a = 0f;
                img.color = c;
            }
        }

        // この画面にいるPlayerは、攻撃ボタン以外の操作・移動を無効にする（リザルト画面モード）
        foreach (var player in FindObjectsByType<Player>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            player.SetResultMode(true);
        }
        RefreshHumanRestriction();

        if (useAttackButtonForCracks)
        {
            // パンチ／キックが実際に出た時だけ数える（クールダウン中の連打は数えない）
            Player.ResultAttackPressed += OnResultAttackPressed;
        }
        else
        {
            // 「何らかのボタンが押された」を検知（キーボード／ゲームパッド／マウス共通）
            anyButtonListener = InputSystem.onAnyButtonPress.Call(OnAnyButtonPressed);
        }

        if (blinkRoutine != null) StopCoroutine(blinkRoutine);
        blinkRoutine = StartCoroutine(BlinkText());

        // 攻撃ボタンでひびを出さない設定の時だけ、ボタン操作と関係なく時間経過で自動的に1段階ずつ進める
        if (crackAutoRevealRoutine != null) StopCoroutine(crackAutoRevealRoutine);
        if (!useAttackButtonForCracks)
        {
            crackAutoRevealRoutine = StartCoroutine(AutoRevealCrackStages());
        }

        // CPUのAIなど、結果画面で動いてほしくないコンポーネントを止める
        if (disableOnResult != null)
        {
            foreach (var behaviour in disableOnResult)
            {
                if (behaviour != null) behaviour.enabled = false;
            }
        }

        // 勝敗に応じて、勝ち／負け／引き分けの表示を出し分ける
        ApplyResultBanner();

        // 勝者キャラ：前回生成したものを破棄し、シーン内のキャラはいったん全て隠してから、勝者のキャラだけ出現させる
        if (winnerInstance != null)
        {
            Destroy(winnerInstance);
            winnerInstance = null;
        }
        if (winnerCharacters != null)
        {
            foreach (var entry in winnerCharacters)
            {
                if (entry == null || entry.displayObject == null) continue;
                if (entry.displayObject.scene.IsValid()) entry.displayObject.SetActive(false);
            }
        }
        if (fallbackWinnerDisplay != null && fallbackWinnerDisplay.scene.IsValid())
            fallbackWinnerDisplay.SetActive(false);

        if (winnerRoutine != null) StopCoroutine(winnerRoutine);
        winnerRoutine = StartCoroutine(ShowWinnerCharacter());

        // 時間で消えるテキスト：表示してから、それぞれの時間が経ったら消す
        if (timedTexts != null)
        {
            foreach (var entry in timedTexts)
            {
                if (entry == null || entry.text == null) continue;
                entry.text.enabled = true;
                StartCoroutine(HideTextAfter(entry.text, entry.hideAfterSeconds));
            }
        }
    }

    // 勝敗（MatchResult.LastWinner）に応じて、勝ち／負け／引き分けの表示オブジェクトを1つだけ出す。
    void ApplyResultBanner()
    {
        int winner = GetWinnerPlayer();

        if (playerWinObject != null) playerWinObject.SetActive(winner == 1);
        if (cpuWinObject != null) cpuWinObject.SetActive(winner == 2);
        if (drawObject != null) drawObject.SetActive(winner != 1 && winner != 2);
    }

    void Start()
    {
        if (se == null) se = GetComponent<AudioSource>();
        SyncPlayersForResult();
    }

    void OnDisable()
    {
        Player.ResultAttackPressed -= OnResultAttackPressed;
        anyButtonListener?.Dispose();
        anyButtonListener = null;

        // 再入場時に前回のBGMが残らないように止める
        if (bgmSource != null) bgmSource.Stop();
    }

    // Inspectorで音量を動かした時、Play中なら即座にBGMへ反映する
    void OnValidate()
    {
        if (bgmSource != null) bgmSource.volume = winnerBGMVolume;
#if UNITY_EDITOR
        SyncMenuSceneNames();
#endif
    }

#if UNITY_EDITOR
    // メニュー項目のScene Asset（シーンアセット）が設定されていたら、そのシーン名をScene To Loadへ書き込む。
    // Scene Assetが空の項目は何もしない（手入力のシーン名や "QUIT" はそのまま残る）。
    void SyncMenuSceneNames()
    {
        if (menuItems == null) return;

        foreach (var item in menuItems)
        {
            if (item == null || item.sceneAsset == null) continue;

            string sceneName = item.sceneAsset.name;
            if (item.sceneToLoad == sceneName) continue;
            item.sceneToLoad = sceneName;

            // Build Settingsに入っていないと実行時にシーンを読み込めないので、設定した時に一度だけ警告する
            string path = UnityEditor.AssetDatabase.GetAssetPath(item.sceneAsset);
            bool inBuild = false;
            foreach (var scene in UnityEditor.EditorBuildSettings.scenes)
            {
                if (scene.enabled && scene.path == path) { inBuild = true; break; }
            }
            if (!inBuild)
            {
                Debug.LogWarning($"[InGame1V1CPUResultController] シーン'{sceneName}'がBuild Settings（Scenes In Build）に登録されていません。" +
                                 "このままでは実行時に遷移できません。File > Build Settings でシーンを追加してください。", this);
            }
        }
    }
#endif

    /// <summary>勝者キャラ出現BGMの音量を変更する（0〜1）。再生中でも即反映。外部（設定画面のスライダー等）からも呼べる。</summary>
    public void SetWinnerBGMVolume(float volume)
    {
        winnerBGMVolume = Mathf.Clamp01(volume);
        if (bgmSource != null) bgmSource.volume = winnerBGMVolume;
    }

    // BGM用AudioSourceを用意する。未設定なら子オブジェクトに生成する。
    // （このオブジェクト自身に足すと、SE用の GetComponent<AudioSource>() が取り違える恐れがあるため子に作る）
    void EnsureBgmSource()
    {
        if (bgmSource == null)
        {
            var go = new GameObject("WinnerBGM");
            go.transform.SetParent(transform, false);
            bgmSource = go.AddComponent<AudioSource>();
        }
        bgmSource.playOnAwake = false;
        bgmSource.spatialBlend = 0f; // 2D（距離で音量が変わらない）
    }

    // 勝者キャラ出現BGMを再生する。
    void PlayWinnerBGM()
    {
        if (winnerAppearBGM == null) return;

        EnsureBgmSource();
        bgmSource.Stop();
        bgmSource.clip = winnerAppearBGM;
        bgmSource.loop = winnerBGMLoop;
        bgmSource.volume = winnerBGMVolume;
        bgmSource.Play();
    }

    // 押されたボタンが、ゲームパッドのAボタン（下ボタン：XboxならA、PlayStationなら×）かどうか
    static bool IsAButton(InputControl control)
    {
        var pad = control != null ? control.device as Gamepad : null;
        return pad != null && control == pad.buttonSouth;
    }

    // このPlayerがCPU側か（AI操作中、またはこれからAI操作になる予定のキャラか）。
    static bool IsCpuPlayer(Player player, out PlayerCPU cpu)
    {
        cpu = player != null ? player.GetComponent<PlayerCPU>() : null;
        return player != null && (player.IsAiControlled || (cpu != null && cpu.IsCpuSide));
    }

    // 人間プレイヤー（1P）のPlayerと使用デバイスを探し直し、CPU側のPlayerの操作を止める。
    //   ・CPU側：AIの入力を止め（PlayerCPU.FreezeForResult）、リザルトの攻撃入力も受け付けない。
    //   ・人間（1P）：勝敗に関係なく、常に操作できる。CPUが勝った場合でも同じ。
    // 1Pが見つからない場合は、CPU以外のPlayerの操作を全て受け付ける。
    void RefreshHumanRestriction()
    {
        humanPlayer = null;
        humanDevices.Clear();

        var players = FindObjectsByType<Player>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        // 先にCPU側のAIを止める（リザルト中にCPUが動いたり攻撃したりしないようにする）
        foreach (var player in players)
        {
            if (IsCpuPlayer(player, out var cpu) && cpu != null) cpu.FreezeForResult(true);
        }

        if (humanOnlyInput)
        {
            // 人間プレイヤーは1P（PlayerInputのプレイヤー番号が0）。CPUのPlayerは対象外にする。
            foreach (var player in players)
            {
                if (IsCpuPlayer(player, out _)) continue;
                var pi = player.PlayerInputComponent;
                if (pi != null && pi.playerIndex == 0)
                {
                    humanPlayer = player;
                    break;
                }
            }

            // プレイヤー番号で見つからない時は、デバイスが割り当たっているCPU以外のPlayerを1Pとみなす
            if (humanPlayer == null)
            {
                foreach (var player in players)
                {
                    if (IsCpuPlayer(player, out _)) continue;
                    var pi = player.PlayerInputComponent;
                    if (pi != null && pi.enabled && pi.devices.Count > 0)
                    {
                        humanPlayer = player;
                        break;
                    }
                }
            }

            if (humanPlayer != null)
            {
                var pi = humanPlayer.PlayerInputComponent;
                if (pi != null)
                {
                    foreach (var device in pi.devices) humanDevices.Add(device);
                }
            }
        }

        foreach (var player in players)
        {
            bool isCpu = IsCpuPlayer(player, out _);
            bool enabledInput = humanPlayer != null ? player == humanPlayer : !isCpu;
            player.SetResultInputEnabled(enabledInput);
        }
    }

    // リザルト画面で、シーン内のPlayerを「リザルト画面モード＋CPU停止＋1Pだけ操作可」に揃える。
    // CPU戦のリザルトでは、1P／CPUがこの画面の開始後に生成されることがあるため、Update から定期的に呼んで取りこぼさない。
    void SyncPlayersForResult()
    {
        foreach (var player in FindObjectsByType<Player>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!player.IsResultMode) player.SetResultMode(true);
        }
        RefreshHumanRestriction();
    }

    // このデバイスからの操作を受け付けてよいか。人間プレイヤー（1P）のデバイスが特定できていない時は全て許可。
    bool IsAllowedDevice(InputDevice device)
    {
        if (!humanOnlyInput || humanDevices.Count == 0) return true;
        return humanDevices.Contains(device);
    }

    void OnAnyButtonPressed(InputControl control)
    {
        if (isTransitioning || menuOpen) return;
        if (control != null && !IsAllowedDevice(control.device)) return; // 1P以外のデバイスは無視

        // Aボタンのみ有効の設定なら、それ以外のボタンは連打として数えない
        if (aButtonOnly && !IsAButton(control)) return;

        RegisterHit();
    }

    // Player（リザルト画面モード）が、パンチ／キックを実際に出したと通知してきた時に呼ばれる
    // （攻撃のクールダウン中は通知されないので、ひびの切り替え間隔はPlayerの攻撃のクールダウンに一致する）
    void OnResultAttackPressed(Player player)
    {
        if (isTransitioning || menuOpen) return;
        if (humanOnlyInput && humanPlayer != null && player != humanPlayer) return; // 人間プレイヤー（1P）以外の攻撃は数えない
        RegisterHit();
    }

    // 1回分のヒットを数える。
    // 【メニューあり（Menu Items設定済み）】
    //   ・攻撃が出るたびに次のひびを1枚表示し、Menu Open Hit Count回目でメニューを出す。
    //   ・遷移は、メニューで選んだ項目のシーンへ行う。
    // 【メニューなし】
    //   ・攻撃ボタンでひびを出す設定＋ひび画像ありの時：最後の画像が出た後に攻撃を1回押すと、次のシーンへ遷移する。
    //   ・それ以外：Required Hits回の連打で遷移する。
    void RegisterHit()
    {
        bool hasMenu = menuItems != null && menuItems.Length > 0;
        bool hasStages = useAttackButtonForCracks && crackRenderers != null && crackRenderers.Length > 0;
        bool allRevealed = hasStages && revealedStageCount >= crackRenderers.Length;

        hitCount++;

        if (hasMenu)
        {
            if (useAttackButtonForCracks) RevealNextCrackStage();
            if (hitCount >= menuOpenHitCount) OpenMenu();
            return;
        }

        if (allRevealed)
        {
            PlayCrackAndTransition();
            return;
        }

        if (useAttackButtonForCracks) RevealNextCrackStage();

        if (!hasStages && hitCount >= requiredHits)
        {
            PlayCrackAndTransition();
        }
    }

    // 次のひび画像を1枚フェード表示する。フェードイン完了で直前の画像が消える（常に最新の1枚だけが見える）。
    // 連打が速くてフェード中に次が押されても、新しい画像のフェードが完了するたびに1つ前が消えていく。
    // 全て出し切った後は、最後の画像のまま画面が割れるまで待つ。
    void RevealNextCrackStage()
    {
        if (crackRenderers == null || crackRenderers.Length == 0) return;

        int i = revealedStageCount;
        if (i >= crackRenderers.Length) return;

        SpriteRenderer img = crackRenderers[i];
        SpriteRenderer prev = (i > 0) ? crackRenderers[i - 1] : null;

        if (img != null)
        {
            crackFadeRoutines.Add(StartCoroutine(FadeInCrackImage(img, prev)));
        }
        revealedStageCount = i + 1;

        PlayCrackStageSE(i);
    }

    // crackStageSprites（Spriteアセット）から、表示用のSpriteRendererを1回だけ自動生成する。
    // 生成済みなら何もしない（OnEnableのたびに重複生成しないように）
    void EnsureCrackRenderers()
    {
        if (crackStageSprites == null || crackStageSprites.Length == 0) return;
        if (crackRenderers != null && crackRenderers.Length == crackStageSprites.Length) return;

        Transform parent = crackSpriteParent != null ? crackSpriteParent : transform;
        crackRenderers = new SpriteRenderer[crackStageSprites.Length];

        for (int i = 0; i < crackStageSprites.Length; i++)
        {
            var go = new GameObject($"CrackStage_{i}");
            go.transform.SetParent(parent, false);

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = crackStageSprites[i];
            sr.sortingLayerName = crackSortingLayerName;
            sr.sortingOrder = crackBaseSortingOrder + i;

            crackRenderers[i] = sr;
        }
    }

    // crackRenderersを配列の並び順（上から順）に、自動的に1枚ずつフェード表示していく。
    // 新しい画像のフェードインが完了したら、直前の画像を非表示にする（常に最新の1枚だけが見える）。
    // 前半（slowStageCount枚）はcrackStageInterval（ゆっくり）、後半はcrackStageIntervalFast（速い）の間隔で表示する。
    // ※「次の1枚が出るまでの間隔」は、次に出る1枚が前半か後半かで決まる
    //   （例：slowStageCount=4なら、1〜4枚目はゆっくり、5枚目以降は速く出る）。
    // ボタン操作とは無関係に、シーンに入ってから時間経過だけで進む。
    IEnumerator AutoRevealCrackStages()
    {
        if (crackRenderers == null || crackRenderers.Length == 0) yield break;

        for (int i = 0; i < crackRenderers.Length; i++)
        {
            // 既に画面が割れる演出（PlayCrackAndTransition）が始まっていたら、自動表示は打ち切る
            if (isTransitioning) yield break;

            SpriteRenderer img = crackRenderers[i];
            SpriteRenderer prev = (i > 0) ? crackRenderers[i - 1] : null;

            if (img != null)
            {
                // 新しい画像のフェードインが完了したら、直前の画像を消す
                crackFadeRoutines.Add(StartCoroutine(FadeInCrackImage(img, prev)));
            }
            revealedStageCount = i + 1;

            // このひびに対応するSEを鳴らす
            PlayCrackStageSE(i);

            // 最後の1枚を出した後は待つ必要がない
            if (i + 1 >= crackRenderers.Length) yield break;

            // 次に出す1枚（インデックス i+1）が前半ならゆっくり、後半なら速い間隔で待つ
            float interval = (i + 1 < slowStageCount) ? crackStageInterval : crackStageIntervalFast;
            yield return new WaitForSeconds(interval);
        }
    }

    // i枚目のひびSpriteに対応するSE（crackStageSEs[i]）を鳴らす。未設定・範囲外・Noneなら何もしない。
    void PlayCrackStageSE(int index)
    {
        if (crackStageSEs == null || index < 0 || index >= crackStageSEs.Length) return;
        var clip = crackStageSEs[index];
        if (clip == null) return;

        // OnEnable（Startより先に呼ばれる）の中で1枚目が表示される場合に備えて、ここでもAudioSourceを補完する
        if (se == null) se = GetComponent<AudioSource>();
        if (se != null) se.PlayOneShot(clip);
    }

    // imgをフェードインさせ、完了したらprevious（直前の画像）を非表示にする。
    IEnumerator FadeInCrackImage(SpriteRenderer img, SpriteRenderer previous = null)
    {
        img.gameObject.SetActive(true);

        Color c = img.color;

        if (crackFadeDuration <= 0f)
        {
            c.a = 1f;
            img.color = c;
            HidePrevious(previous);
            yield break;
        }

        c.a = 0f;
        img.color = c;

        float t = 0f;
        while (t < crackFadeDuration)
        {
            t += Time.deltaTime;
            float ratio = crackFadeCurve.Evaluate(Mathf.Clamp01(t / crackFadeDuration));
            c.a = ratio;
            img.color = c;
            yield return null;
        }

        c.a = 1f;
        img.color = c;

        // 新しい画像が完全に表示されてから、直前の画像を消す
        HidePrevious(previous);
    }

    // 直前のひび画像を非表示にする
    void HidePrevious(SpriteRenderer previous)
    {
        if (previous == null) return;
        previous.gameObject.SetActive(false);
    }

    // 全てのひび画像を非表示にする（画面が割れる演出に切り替える時に使用）
    void HideAllCrackImages()
    {
        foreach (var routine in crackFadeRoutines)
        {
            if (routine != null) StopCoroutine(routine);
        }
        crackFadeRoutines.Clear();

        if (crackRenderers == null) return;
        foreach (var img in crackRenderers)
        {
            if (img == null) continue;
            img.gameObject.SetActive(false);
        }
    }

    void PlayCrackAndTransition()
    {
        isTransitioning = true;

        // 最後に残っているひび画像を消してから、画面が割れる演出に切り替える
        HideAllCrackImages();

        if (crackEffect != null) crackEffect.SetActive(true);

        SceneManager.LoadScene(nextSceneName);
    }

    //=====================================================
    // リザルトメニュー
    //=====================================================

    // メニューを出す。「HIT ANY BUTTON」は消し、以降は攻撃ボタンを連打として数えない。
    void OpenMenu()
    {
        if (menuOpen || isTransitioning) return;

        RefreshHumanRestriction();

        menuOpen = true;
        menuOpenedFrame = Time.frameCount;
        menuIndex = 0;

        if (hitAnyButtonText != null) hitAnyButtonText.enabled = false;
        if (menuRoot != null) menuRoot.SetActive(true);

        SpawnMenuPrefabs();
        ApplyMenuIconAnchors();

        if (se == null) se = GetComponent<AudioSource>();
        if (se != null && menuOpenSE != null) se.PlayOneShot(menuOpenSE);

        SetMenuSelectedGlow(menuIndex);
    }

    // アイコン／光るアイコンにPrefabが設定されている項目は、ここで生成して出現させる。
    // ・アイコン：Icon Anchorの親の下（未設定ならMenu Rootの下）に生成する。
    // ・光るアイコン：アイコンと同じ親の下に生成する（描画順をアイコンの後ろにするため）。
    // 生成した光るアイコンは、選択されるまで非表示にしておく。
    void SpawnMenuPrefabs()
    {
        if (menuItems == null) return;

        foreach (var item in menuItems)
        {
            if (item == null) continue;

            // アイコン（Prefabアセットが指定されている場合のみ生成）
            if (item.iconRuntime == null && item.icon != null && !item.icon.gameObject.scene.IsValid())
            {
                Transform parent = item.iconAnchor != null ? item.iconAnchor.parent
                                 : (menuRoot != null ? menuRoot.transform : transform);
                var inst = Instantiate(item.icon.gameObject, parent, false);
                inst.name = item.icon.gameObject.name;
                inst.SetActive(true);
                item.iconRuntime = inst.transform;
            }

            // 光るアイコン（Prefabアセットが指定されている場合のみ生成）
            if (item.glowRuntime == null && item.glowOutline != null && !item.glowOutline.scene.IsValid())
            {
                Transform icon = item.Icon;
                Transform parent = icon != null ? icon.parent
                                 : (menuRoot != null ? menuRoot.transform : transform);
                var inst = Instantiate(item.glowOutline, parent, false);
                inst.name = item.glowOutline.name;
                inst.SetActive(false); // 選択されるまで非表示
                item.glowRuntime = inst;
            }
        }
    }

    // 各メニュー項目のアイコンを、Icon Anchor（空オブジェクト）の位置へ移動し、
    // 光るアイコン（Glow Outline）を、普通のアイコンと同じ座標に重ね、少し奥（後ろ）に配置する。
    // Icon Anchor未設定の項目は、アイコンはそのままの位置で、光るアイコンだけをアイコンの座標に合わせる。
    void ApplyMenuIconAnchors()
    {
        if (menuItems == null) return;

        foreach (var item in menuItems)
        {
            Transform icon = item != null ? item.Icon : null;
            if (icon == null) continue;

            // 元の位置・大きさを初回だけ保存（調整が開くたびに累積しないように）
            if (!iconBaseLocalPositions.ContainsKey(icon)) iconBaseLocalPositions[icon] = icon.localPosition;
            if (!iconBaseScales.ContainsKey(icon)) iconBaseScales[icon] = icon.localScale;

            // 位置：Anchorがあればその位置、無ければ元の位置を基準にして、Icon Offsetを足す
            if (item.iconAnchor != null)
                icon.position = item.iconAnchor.position;
            else
                icon.localPosition = iconBaseLocalPositions[icon];
            icon.localPosition += item.iconOffset;

            // 大きさ：元の大きさ × Icon Scale
            float iconMul = item.iconScale > 0f ? item.iconScale : 1f;
            icon.localScale = iconBaseScales[icon] * iconMul;

            GameObject glow = item.Glow;
            if (glow != null)
            {
                var glowTr = glow.transform;

                // 同じ座標に重ねてから、カメラから遠い方向（奥）へ少しだけずらす
                Camera cam = Camera.main;
                Vector3 backDir = cam != null ? cam.transform.forward : Vector3.forward;
                glowTr.position = icon.position + backDir * menuGlowBackOffset;

                // 項目ごとの位置調整（光るアイコンの親のローカル座標で、同じ座標からずらす）
                glowTr.localPosition += item.glowOffset;

                // 項目ごとの大きさ調整（元の大きさ × 倍率）
                if (!glowBaseScales.TryGetValue(glowTr, out var baseScale))
                {
                    baseScale = glowTr.localScale;
                    glowBaseScales[glowTr] = baseScale;
                }
                float scaleMul = item.glowScale > 0f ? item.glowScale : 1f;
                glowTr.localScale = baseScale * scaleMul * iconMul; // アイコンの拡大縮小に追従

                // 同じ親の下なら、描画順もアイコンの1つ後ろ（＝アイコンが手前）にする
                if (glowTr.parent == icon.parent && glowTr != icon)
                {
                    int iconIndex = icon.GetSiblingIndex();
                    int glowIndex = glowTr.GetSiblingIndex();
                    glowTr.SetSiblingIndex(glowIndex < iconIndex ? iconIndex - 1 : iconIndex);
                }
            }
        }
    }

    void Update()
    {
        // 【テスト用】F9キーで、設定したキャラを出現させる
        if (Keyboard.current != null && Keyboard.current.f9Key.wasPressedThisFrame)
        {
            ShowDebugCharacter();
        }

        // 画面の開始後に生成されたPlayer（1P／CPU）にも、リザルト用の設定とCPU停止を適用する
        if (!isTransitioning && Time.unscaledTime >= nextPlayerSyncTime)
        {
            nextPlayerSyncTime = Time.unscaledTime + 0.25f;
            SyncPlayersForResult();
        }

        if (!menuOpen || isTransitioning) return;

        // メニューを開いたフレームは入力を受け付けない（開いた攻撃ボタンがそのまま決定にならないように）
        if (Time.frameCount <= menuOpenedFrame) return;

        int nav = ReadMenuHorizontalNav();
        if (nav != 0) MoveMenuSelection(nav);

        if (ReadMenuDecide()) DecideMenu();
    }

    // 左右入力（キーボード←→/A D、ゲームパッド十字キー／左スティック）。右が+1、左が-1。
    // 接続中の全パッドを見るが、Human Only Inputがオンなら1Pのデバイスの入力だけを受け付ける。
    int ReadMenuHorizontalNav()
    {
        if (Keyboard.current != null && IsAllowedDevice(Keyboard.current))
        {
            if (Keyboard.current.rightArrowKey.wasPressedThisFrame || Keyboard.current.dKey.wasPressedThisFrame) return 1;
            if (Keyboard.current.leftArrowKey.wasPressedThisFrame || Keyboard.current.aKey.wasPressedThisFrame) return -1;
        }
        foreach (var pad in Gamepad.all)
        {
            if (pad == null || !IsAllowedDevice(pad)) continue;
            if (pad.dpad.right.wasPressedThisFrame || pad.leftStick.right.wasPressedThisFrame) return 1;
            if (pad.dpad.left.wasPressedThisFrame || pad.leftStick.left.wasPressedThisFrame) return -1;
        }
        return 0;
    }

    // 決定（Enterキー／ゲームパッドのAボタン）。Human Only Inputがオンなら1Pのデバイスだけ。
    bool ReadMenuDecide()
    {
        if (Keyboard.current != null && IsAllowedDevice(Keyboard.current) && Keyboard.current.enterKey.wasPressedThisFrame) return true;
        foreach (var pad in Gamepad.all)
        {
            if (pad != null && IsAllowedDevice(pad) && pad.buttonSouth.wasPressedThisFrame) return true;
        }
        return false;
    }

    void MoveMenuSelection(int dir)
    {
        menuIndex = (menuIndex + dir + menuItems.Length) % menuItems.Length;

        if (se != null && selectSE != null) se.PlayOneShot(selectSE);
        SetMenuSelectedGlow(menuIndex);
    }

    // 選択中の項目だけアウトラインを表示して明滅させ、他は非表示にする。
    void SetMenuSelectedGlow(int selectedIndex)
    {
        for (int i = 0; i < menuItems.Length; i++)
        {
            var glow = menuItems[i] != null ? menuItems[i].Glow : null;
            if (glow != null) glow.SetActive(i == selectedIndex);
        }

        if (menuGlowRoutine != null) StopCoroutine(menuGlowRoutine);
        menuGlowRoutine = null;

        var selectedGlow = menuItems[selectedIndex] != null ? menuItems[selectedIndex].Glow : null;
        if (selectedGlow != null) menuGlowRoutine = StartCoroutine(MenuGlowPulse(selectedGlow));
    }

    // CanvasGroupのalphaで、選択中アイコンの光をゆっくり明滅させる（無ければ自動で追加する）。
    IEnumerator MenuGlowPulse(GameObject glowObject)
    {
        var canvasGroup = glowObject.GetComponent<CanvasGroup>();
        if (canvasGroup == null) canvasGroup = glowObject.AddComponent<CanvasGroup>();

        while (true)
        {
            float t = (Mathf.Sin(Time.time * menuGlowPulseSpeed) + 1f) * 0.5f;
            canvasGroup.alpha = Mathf.Lerp(menuGlowMinAlpha, menuGlowMaxAlpha, t);
            yield return null;
        }
    }

    // 選択中の項目を決定する。遷移先は、その項目のScene To Load。
    void DecideMenu()
    {
        var item = menuItems[menuIndex];
        if (item == null || string.IsNullOrEmpty(item.sceneToLoad)) return;

        if (se != null && decideSE != null) se.PlayOneShot(decideSE);

        // ゲーム終了項目は、メインメニューと同じ煽りポップアップを出す
        if (item.sceneToLoad == "QUIT" && quitPopup != null)
        {
            quitPopup.Open();
            return;
        }

        isTransitioning = true;
        StartCoroutine(LoadMenuSceneAfterSE(item.sceneToLoad));
    }

    // 決定SEが鳴り切る前にシーンが破棄されて音が切れないよう、SEの長さだけ待ってから遷移する。
    IEnumerator LoadMenuSceneAfterSE(string sceneName)
    {
        float wait = (se != null && decideSE != null) ? decideSE.length : 0f;
        if (wait > 0f) yield return new WaitForSeconds(wait);

        if (sceneName == "QUIT")
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
            yield break;
        }

        SceneManager.LoadScene(sceneName);
    }

    // 勝者のプレイヤー番号（1 = 人間プレイヤー、2 = CPU）。GameMNGが対戦終了時に書き込む MatchResult.LastWinner を読む。
    // 引き分け／未設定の場合は0を返す。
    int GetWinnerPlayer()
    {
        if (debugForceWinner > 0) return debugForceWinner;

        if (MatchResult.LastWinner == MatchResult.Winner.Player1) return 1;
        if (MatchResult.LastWinner == MatchResult.Winner.Player2) return 2;
        return 0;
    }

    // 勝者が使っていたキャラの名前を返す。
    // GameInputManagerが対戦開始時に記録したキャラ名（MatchCharacters）を優先し、
    // 空ならCPU戦のセレクト結果（CpuBattleSession）にフォールバックする。
    string GetWinnerCharacterName()
    {
        switch (GetWinnerPlayer())
        {
            case 1:
                return !string.IsNullOrEmpty(MatchCharacters.Player1Name)
                    ? MatchCharacters.Player1Name
                    : CpuBattleSession.PlayerCharacterName;
            case 2:
                return !string.IsNullOrEmpty(MatchCharacters.Player2Name)
                    ? MatchCharacters.Player2Name
                    : CpuBattleSession.CpuCharacterName;
            default: return null;
        }
    }

    // キャラ名に対応する表示用オブジェクトを探す。無ければfallbackWinnerDisplayを返す。
    GameObject FindWinnerDisplay(string characterName)
    {
        if (!string.IsNullOrEmpty(characterName) && winnerCharacters != null)
        {
            foreach (var entry in winnerCharacters)
            {
                if (entry != null && entry.characterName == characterName && entry.displayObject != null)
                    return entry.displayObject;
            }
        }
        return fallbackWinnerDisplay;
    }

    // キャラをカメラの正面（カメラの方）へ向ける。
    // 上下に傾かないよう、水平方向（Y軸回りの回転）だけを合わせる。
    void FaceCamera(Transform tr)
    {
        Camera cam = faceTargetCamera != null ? faceTargetCamera : Camera.main;
        if (cam == null)
        {
            Debug.LogWarning("[InGame1V1CPUResultController] カメラが見つからないため、キャラをカメラへ向けられません。" +
                             "Face Target Cameraを設定するか、カメラにMainCameraタグを付けてください。");
            return;
        }

        Vector3 toCamera = cam.transform.position - tr.position;
        toCamera.y = 0f; // 水平方向のみ
        if (toCamera.sqrMagnitude < 0.0001f) return; // カメラ真上／真下などで向きが定まらない場合は何もしない

        tr.rotation = Quaternion.LookRotation(toCamera.normalized, Vector3.up) * Quaternion.Euler(0f, faceCameraYawOffset, 0f);
    }

    // 勝者が使っていたキャラを、拡大しながら出現させる。
    // 勝者が決まっていない（引き分け／未設定）場合は何も出さない。
    IEnumerator ShowWinnerCharacter(string overrideCharacterName = null, bool skipDelay = false)
    {
        bool isOverride = !string.IsNullOrEmpty(overrideCharacterName);
        int winner = GetWinnerPlayer();
        if (!isOverride && winner != 1 && winner != 2)
        {
            Debug.LogWarning($"[InGame1V1CPUResultController] 勝者が未設定（MatchResult.LastWinner={MatchResult.LastWinner}）のため、キャラを出しません。" +
                             "InGame1v1シーンを経由せずにこの画面を直接再生していないか確認してください。" +
                             "（単体テストはDebug Force Winnerに1か2を入れると可能）");
            yield break;
        }

        // CPUが勝った時はキャラを出さない設定（負け演出だけにしたい場合）
        if (!isOverride && winner == 2 && !showWinnerCharacterWhenCpuWins) yield break;

        string characterName = isOverride ? overrideCharacterName : GetWinnerCharacterName();
        GameObject source = FindWinnerDisplay(characterName);
        Debug.Log($"[InGame1V1CPUResultController] 勝者={(winner == 2 ? "CPU" : "1P")} / キャラ名='{characterName}' / 表示対象={(source != null ? source.name : "なし")}");

        if (source == null)
        {
            Debug.LogWarning($"[InGame1V1CPUResultController] 勝者（{(winner == 2 ? "CPU" : "1P")}）のキャラ'{characterName}'に" +
                             "対応する表示用オブジェクトが見つかりません。Winner Charactersの対応表（characterNameの一致）と、" +
                             "Fallback Winner Displayの設定を確認してください。");
            yield break;
        }

        if (!skipDelay && winnerAppearDelay > 0f) yield return new WaitForSeconds(winnerAppearDelay);

        GameObject target;
        Vector3 baseScale;

        if (source.scene.IsValid())
        {
            // シーン内に置いたオブジェクト：その場で出現させる
            target = source;
            baseScale = sceneDisplayBaseScales.TryGetValue(source, out var saved) ? saved : source.transform.localScale;
        }
        else
        {
            // Prefab：スポーン位置に生成する
            Vector3 pos = winnerSpawnPoint != null ? winnerSpawnPoint.position : Vector3.zero;
            Quaternion rot = winnerSpawnPoint != null ? winnerSpawnPoint.rotation : source.transform.rotation;
            target = Instantiate(source, pos, rot);
            winnerInstance = target;
            baseScale = source.transform.localScale;
        }

        PlayWinnerBGM();

        Transform tr = target.transform;

        if (faceCameraOnAppear) FaceCamera(tr);

        if (winnerPopDuration <= 0f)
        {
            tr.localScale = baseScale;
            target.SetActive(true);
            yield break;
        }

        tr.localScale = Vector3.zero;
        target.SetActive(true);

        float t = 0f;
        while (t < winnerPopDuration)
        {
            t += Time.deltaTime;
            float ratio = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / winnerPopDuration));
            tr.localScale = baseScale * ratio;
            yield return null;
        }

        tr.localScale = baseScale;
    }

    // 【テスト用】F9キー：今出ているキャラを消して、設定したキャラ（Debug F9 Character Name。空なら通常の勝者キャラ）を出す。
    void ShowDebugCharacter()
    {
        if (winnerRoutine != null) { StopCoroutine(winnerRoutine); winnerRoutine = null; }

        if (winnerInstance != null)
        {
            Destroy(winnerInstance);
            winnerInstance = null;
        }
        if (winnerCharacters != null)
        {
            foreach (var entry in winnerCharacters)
            {
                if (entry == null || entry.displayObject == null) continue;
                if (entry.displayObject.scene.IsValid())
                {
                    entry.displayObject.transform.localScale = sceneDisplayBaseScales.TryGetValue(entry.displayObject, out var sc) ? sc : entry.displayObject.transform.localScale;
                    entry.displayObject.SetActive(false);
                }
            }
        }
        if (fallbackWinnerDisplay != null && fallbackWinnerDisplay.scene.IsValid())
            fallbackWinnerDisplay.SetActive(false);

        winnerRoutine = StartCoroutine(ShowWinnerCharacter(debugF9CharacterName, true));
    }

    // 指定秒数が経ったら、TMPテキストを非表示にする。
    IEnumerator HideTextAfter(TMP_Text target, float seconds)
    {
        if (seconds > 0f) yield return new WaitForSeconds(seconds);
        if (target != null) target.enabled = false;
    }

    // 「HIT ANY BUTTON」を点滅させる。
    // hitAnyButtonTextDurationが0より大きい場合は、その時間が経過した時点で点滅を止めて消す。
    // 画面が割れる演出が始まった場合も、点滅を止めて消す。
    IEnumerator BlinkText()
    {
        if (hitAnyButtonText == null) yield break;

        float elapsed = 0f;

        while (!isTransitioning && !menuOpen)
        {
            bool hasLimit = hitAnyButtonTextDuration > 0f;
            if (hasLimit && elapsed >= hitAnyButtonTextDuration) break;

            hitAnyButtonText.enabled = !hitAnyButtonText.enabled;

            // 時間切れの瞬間に確実に消せるよう、残り時間より長くは待たない
            float wait = blinkInterval;
            if (hasLimit) wait = Mathf.Min(wait, hitAnyButtonTextDuration - elapsed);

            yield return new WaitForSeconds(wait);
            elapsed += wait;
        }
        hitAnyButtonText.enabled = false;
    }
}
