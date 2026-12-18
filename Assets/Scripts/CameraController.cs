using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering; // 被写界深度(背景ボケ)用のVolume制御に使用

/// <summary>
/// 3D格闘ゲーム用カメラコントローラー
/// 出場中の全キャラクターの中心点（重心）を自動算出し、
/// カメラがその座標へスムーズに移動する。
/// キャラクター同士の距離に応じてズーム（カメラ距離）も自動調整する。
/// </summary>
/// <summary>
/// ガードインパクトカメラが、被弾したキャラクターのどちら側から捉えるかの基準
/// </summary>
public enum GuardImpactCameraSide
{
    MainCameraView, // 被弾直前にメインカメラに映っていた側（プレイヤーの向きに関わらず、見えていた顔側を映す）
    PlayerFront,    // 常にキャラクターのForward側
    PlayerBack,     // 常にキャラクターの背後側
}

/// <summary>
/// キャラクターがジャンプしている間のカメラ演出の種類（設定画面のドロップダウン順 0/1/2 と対応）
/// </summary>
public enum JumpCameraMode
{
    Off = 0,      // 何もしない（従来どおり）
    ZoomOut = 1,  // カメラ距離を引く
    Overhead = 2, // 俯瞰視点（カメラが上がり、見下ろす角度になる）
}

public class FightingCameraController : MonoBehaviour
{
    // ★追加：仁王立ちで攻撃を受け止めた瞬間に発火するイベント。
    //   引数は「受け止めたキャラのTransform」「連続ガード成功回数」。
    //   観客スクリプト等、カメラ以外のスクリプトからこの瞬間を購読したい場合に使う。
    public event Action<Transform, int> OnGuardImpactStart;

    [Header("追従対象")]
    [Tooltip("現在出場中のキャラクターのTransformリスト。動的に増減してOK")]
    public List<Transform> targets = new List<Transform>();

    [Header("自動ターゲット登録（CPU戦用の保険・任意）")]
    [Tooltip("ONなら、下の2つのタグを持つオブジェクトを定期的に探して targets へ自動登録する。\n" +
             "CPU戦でエネミー側の RegisterTarget() / SetVersusTargets() 呼び出しが漏れている場合の保険。\n" +
             "※タグはTag Managerに定義済みであること。子オブジェクト（当たり判定など）に同じタグを付けていると、それも登録されてしまうので注意。")]
    public bool autoRegisterByTag = false;

    [Tooltip("プレイヤーのタグ")]
    public string autoRegisterPlayerTag = "Player";

    [Tooltip("エネミー（CPU）のタグ")]
    public string autoRegisterEnemyTag = "Enemy";

    [Tooltip("タグ検索を行う間隔（秒）")]
    public float autoRegisterInterval = 0.5f;

    [Header("中心点の高さ調整")]
    [Tooltip("中心点の高さ位置。0=足元、1=頭とした比率で指定する（0.5なら腰〜胸あたり）")]
    [Range(0f, 1f)]
    public float centerHeightRatio = 0f;

    [Tooltip("中心点の高さ計算に使う身長の目安（メートル）。targets内の全キャラクターで共通の値として扱う")]
    public float characterHeightEstimate = 1.8f;

    [Header("カメラ追従設定")]
    [Tooltip("中心点への移動速度（大きいほど速く追従）")]
    public float followSmoothTime = 0.25f;

    [Tooltip("中心点から見たカメラの基本オフセット（ローカル方向）")]
    public Vector3 baseOffset = new Vector3(0f, 3f, -8f);

    [Header("ズーム固定設定")]
    [Tooltip("ONなら、キャラクター間の距離に関係なくカメラ距離を常に一定にする（下の固定距離を使う）。OFFなら従来どおり距離に応じてズームする。CPU戦の開始時に SetFixedZoom(true)、1v1では SetFixedZoom(false) を呼んで切り替える")]
    public bool fixedZoomEnabled = false;

    [Tooltip("ズーム固定時のカメラ距離")]
    public float fixedZoomDistance = 10f;

    [Header("ズーム（距離）調整設定")]
    [Tooltip("キャラクター間の最大距離がこの値のときの最小カメラ距離倍率")]
    public float minZoomDistance = 6f;

    [Tooltip("キャラクター間の最大距離がこの値のときの最大カメラ距離倍率")]
    public float maxZoomDistance = 16f;

    [Tooltip("キャラクター間の距離とカメラ距離の対応を調整する係数")]
    public float spreadToDistanceMultiplier = 1.5f;

    [Tooltip("ズーム変化のスムーズさ")]
    public float zoomSmoothTime = 0.3f;

    [Header("ジャンプ時のカメラ演出（設定で切り替え可能）")]
    [Tooltip("ジャンプ中のカメラ演出。Off=何もしない / ZoomOut=カメラを引く / Overhead=俯瞰視点。実行中は SetJumpCameraMode() で切り替える")]
    public JumpCameraMode jumpCameraMode = JumpCameraMode.ZoomOut;

    [Tooltip("ONなら、設定をPlayerPrefsに保存し、次回起動時に復元する（保存済みの値がある場合はインスペクターの値より優先される）")]
    public bool persistJumpCameraSetting = true;

    [Tooltip("ONなら、キャラクターの高さ（接地時のYからの上昇量）でジャンプを自動検出する。OFFなら SetTargetJumping() で通知した場合のみジャンプ扱いになる")]
    public bool autoDetectJump = true;

    [Tooltip("接地時のYからこの高さ（m）を超えたらジャンプ中とみなす（自動検出時）")]
    public float jumpHeightThreshold = 0.6f;

    [Tooltip("着地後、この時間（秒）は演出を維持してから元に戻す（小ジャンプ連打でのカメラのバタつき防止）")]
    public float jumpEndDelay = 0.1f;

    [Tooltip("ZoomOut時：通常のズーム距離に上乗せして引く距離（m）。maxZoomDistanceを超えて引いてよい")]
    public float jumpZoomOutExtraDistance = 3f;

    [Tooltip("Overhead時：俯瞰時のカメラの見下ろし角（度）。90に近いほど真上から見る。通常の角度がこれより大きい場合は通常の角度を使う")]
    [Range(20f, 89f)]
    public float jumpOverheadPitch = 60f;

    [Tooltip("Overhead時：俯瞰時に追加で引く距離（m）。0なら角度だけが変わる")]
    public float jumpOverheadExtraDistance = 2f;

    [Tooltip("ジャンプ演出への切り替わり／復帰のスムーズさ（秒）")]
    public float jumpBlendSmoothTime = 0.25f;

    [Header("注視点設定")]
    [Tooltip("キャラクターの足元ではなく少し上を見るためのYオフセット")]
    public float lookAtHeightOffset = 1.0f;

    [Tooltip("注視点の回転スムーズさ")]
    public float rotationSmoothTime = 0.2f;

    [Header("カメラ回転の固定")]
    [Tooltip("ONにすると、通常追従・勝利フォーカス中のカメラ回転を固定する（位置だけが追従する）。演出カメラ（ガードインパクト／根性復活）は従来どおり対象を向く")]
    public bool lockRotation = true;

    [Tooltip("ONなら、ゲーム開始時のカメラの向きを固定回転として使う。OFFなら下のlockedEulerAnglesを使う")]
    public bool useInitialRotationAsLocked = true;

    [Tooltip("固定するカメラの向き（オイラー角）。useInitialRotationAsLockedがOFFのときのみ有効")]
    public Vector3 lockedEulerAngles = new Vector3(20f, 0f, 0f);

    [Header("カメラ追従の移動範囲制限")]
    [Tooltip("ONにすると、カメラが指定した座標範囲より外へは進まなくなる（通常追従・勝利フォーカス演出に適用）")]
    public bool cameraBoundsEnabled = false;

    [Tooltip("カメラが移動できる範囲の最小座標（X/Y/Z）")]
    public Vector3 cameraBoundsMin = new Vector3(-10f, 1f, -15f);

    [Tooltip("カメラが移動できる範囲の最大座標（X/Y/Z）")]
    public Vector3 cameraBoundsMax = new Vector3(10f, 8f, -3f);

    [Header("勝利演出（フォーカス）設定")]
    [Tooltip("勝利したキャラクターにズームする際のカメラ距離")]
    public float focusZoomDistance = 4f;

    [Tooltip("フォーカス演出時、対象を見る高さオフセット")]
    public float focusLookAtHeightOffset = 1.2f;

    [Header("仁王立ち被弾演出（ガードインパクトカメラ）")]
    [Tooltip("仁王立ちで攻撃を受け止めた際に、カメラがローアングルの近距離へ寄る演出を行うかどうか。OFFにすると通常の追従カメラのまま位置は変化しない（OnGuardImpactStartイベントの発火やVolume演出には影響しない）")]
    public bool guardImpactCameraMoveEnabled = true;

    [Tooltip("被弾した瞬間、対象からどれだけ離れるか（かなり近距離にして威圧感を出す）")]
    public float guardImpactDistance = 2.2f;

    [Tooltip("カメラの高さ（地面に近いほどローアングルになる）")]
    public float guardImpactCamHeight = 0.4f;

    [Tooltip("正面に対してどれだけ横に回り込むか（度）。斜めからの見上げ画角になる")]
    public float guardImpactHorizontalAngle = 35f;

    [Tooltip(
        "ガードインパクトカメラがどちら側から捉えるかの基準。\n" +
        "MainCameraView：被弾直前にメインカメラに映っていた側を基準にする（推奨。左右どちらを向いていても、直前まで見えていた顔側を映す）\n" +
        "PlayerFront：常にキャラクターのForward側を基準にする\n" +
        "PlayerBack：常にキャラクターの背後側を基準にする（モデルのForwardが逆向きの場合の調整用）")]
    public GuardImpactCameraSide guardImpactCameraSide = GuardImpactCameraSide.MainCameraView;

    [Tooltip("見上げる注視点の高さ（頭上あたりを見ることで見上げ角が強調される）")]
    public float guardImpactLookAtHeight = 1.9f;

    [Tooltip("注視点を、メインカメラに向いていた側面方向へどれだけずらすか（m）。0だと体の中心を見るだけになり、大きいほど側面（顔の輪郭側）を強く見る画になる")]
    public float guardImpactLookAtSideOffset = 0.3f;

    [Tooltip("突入時のカメラ移動の速さ（小さいほど素早くグッと寄る）")]
    public float guardImpactMoveInSmoothTime = 0.08f;

    [Tooltip("新たな被弾が無い場合、この演出を継続する時間（秒）。連続被弾時はリセットされ続く")]
    public float guardImpactHoldDuration = 0.6f;

    [Header("仁王立ち成功時のスロー演出")]
    [Tooltip("仁王立ちで受け止めた瞬間に、ゲーム全体をスローにするかどうか")]
    public bool guardImpactSlowEnabled = true;

    [Tooltip("スロー中の時間の進み方（0.1で1/10速度）。0に近いほど強く止まって見える")]
    [Range(0.01f, 1f)]
    public float guardImpactSlowTimeScale = 0.1f;

    [Tooltip("スローを保つ時間（フレーム数。60F=1秒）。実時間で計測されるため、timeScaleの影響を受けない")]
    [Min(0)]
    public int guardImpactSlowDurationFrames = 9;

    [Tooltip("スロー終了後、通常速度に戻るまでの時間（秒）")]
    public float guardImpactSlowRecoverDuration = 0.2f;

    [Header("背景ボケ（被写界深度）連携")]
    [Tooltip("被写界深度(Depth of Field)を設定したVolumeを割り当てる（URP/HDRP共通）。未設定でも動作する")]
    public Volume guardImpactVolume;

    [Tooltip("演出中に持っていくVolumeのWeight（1でDOFの効果が全開になる）")]
    public float guardImpactVolumeWeight = 1f;

    [Tooltip("Volumeの重みが切り替わる速さ")]
    public float volumeWeightSmoothSpeed = 8f;

    [Header("投げ飛ばし演出（キャラ周回カメラ）")]
    [Tooltip("投げ飛ばした瞬間に、投げたキャラクターを中心にカメラが弧を描いて回り込む演出を行うかどうか")]
    public bool throwOrbitEnabled = true;

    [Tooltip("ONなら、投げたキャラと投げられたキャラの中間点を中心に回り、二人が画面に収まる距離まで自動で引く。OFFなら投げたキャラだけを中心にする")]
    public bool throwOrbitFrameBoth = true;

    [Tooltip("二人を収める距離の係数。（二人の間隔の半分）×この値 が最低限のカメラ距離になる。大きいほど余裕を持って引く")]
    public float throwOrbitFitMultiplier = 1.8f;

    [Tooltip("回り込みにかける時間（秒）")]
    public float throwOrbitDuration = 1.0f;

    [Tooltip("回り込む角度（度）。180＝キャラの正面側を通って反対側まで")]
    public float throwOrbitAngle = 180f;

    [Tooltip("回り込みで、元のメインカメラ正面から左右に何度まで行けるか。90未満なら、どちらのキャラが投げても必ず元のカメラ側に留まる")]
    [Range(0f, 90f)]
    public float throwOrbitMaxSideAngle = 80f;

    [Tooltip("回り込み終了時のキャラからの水平距離（m）。0以下なら演出開始時のカメラ距離のまま")]
    public float throwOrbitRadius = 0f;

    [Tooltip("回り込み中のカメラの高さ（キャラの足元からの高さ）。マイナスなら演出開始時の高さのまま")]
    public float throwOrbitHeight = -1f;

    [Tooltip("注視する高さ（キャラの足元からの高さ）")]
    public float throwOrbitLookAtHeight = 1.2f;

    [Tooltip("ONなら、回り込み中は煽り（ローアングル）にする。カメラを低い位置へ下げ、上を見上げる画角になる。throwOrbitHeight の設定よりこちらが優先される")]
    public bool throwOrbitLowAngle = true;

    [Tooltip("煽り時のカメラの高さ（二人のうち低い方の足元からの高さ）。小さいほど地面すれすれのローアングルになる")]
    public float throwOrbitLowAngleHeight = 0.3f;

    [Tooltip("煽り時に見上げる高さ（足元からの高さ）。カメラの高さとの差が大きいほど見上げる角度が強くなる")]
    public float throwOrbitLowAngleLookAtHeight = 1.8f;

    [Tooltip("回り込みで指定の角度の位置に着いたあと、カメラをその場で止めておく時間（秒）。0なら止めずにすぐ戻りへ移る")]
    public float throwOrbitHoldDuration = 1.0f;

    [Tooltip("★追加：ONなら、回り込み後にカメラを止めている間も、カメラの向き（注視点）を二人の中間点へ追従させ続ける（位置は止めたまま）。OFFなら従来どおり向きも固定。")]
    public bool throwHoldTrackMidpoint = true;

    [Tooltip("回り込みの緩急。ONなら加速→減速（イーズイン・アウト）、OFFなら等速")]
    public bool throwOrbitEase = true;

    [Tooltip("回り込みが終わったあと、引きながら通常の追従位置へ戻るのにかける時間（秒）。0なら戻り演出なし")]
    public float throwReturnDuration = 0.8f;

    [Tooltip("ONなら、戻るときは来た弧を逆向きにたどって通常位置へ戻る（行きと同じ軌跡）。OFFなら位置を直線的に補間して戻る")]
    public bool throwReturnOrbit = true;

    [Tooltip("戻る途中でいちばん引く距離（m）。通常のカメラ距離に上乗せされ、戻り終わるまでに0へ収束する")]
    public float throwReturnPullBackDistance = 3f;

    [Header("根性復活演出（リバースカム：クローズアップ〜引き）")]
    [Tooltip("ダウン直後、顔や拳へ寄る最短距離")]
    public float rebornCloseUpDistance = 0.8f;

    [Tooltip("復活レベルが最大まで上がったときの距離（ここまで徐々に引く）")]
    public float rebornPullBackDistance = 4.0f;

    [Tooltip("クローズアップする高さ（顔・拳あたり）")]
    public float rebornCloseUpHeight = 1.4f;

    [Tooltip("正面から見た角度のズレ（度）。真正面すぎない見せ方にする")]
    public float rebornCloseUpAngle = 15f;

    [Tooltip("復活レベル(0〜rebornMaxLevel)に応じて距離が変化する際のスムーズさ")]
    public float rebornZoomSmoothTime = 0.35f;

    [Tooltip("復活演出の最大レベル（このレベルで最も引いた画になる）")]
    public int rebornMaxLevel = 3;

    [Header("根性復活演出（立ち上がり180度バレットタイム）")]
    [Tooltip("180度回り込むのにかかる時間。短いほど高速でキレのある回り込みになる")]
    public float rebornOrbitDuration = 0.45f;

    [Tooltip("回り込み時にキャラを中心にとる半径")]
    public float rebornOrbitRadius = 3.5f;

    [Tooltip("回り込み時のカメラの高さ")]
    public float rebornOrbitHeight = 1.8f;

    [Tooltip("咆哮するキャラクターのどのあたりを見るか（高さ）")]
    public float rebornRoarLookAtHeight = 1.6f;

    [Header("根性復活演出（復活後の引きカメラ停止）")]
    [Tooltip("OFF（既定）：復活時に後方へ回り込まず、復活したキャラの正面の引きの画をそのまま映し続ける。\n" +
             "ON：従来どおり、立ち上がりの瞬間に180度回り込む（上の「立ち上がり180度バレットタイム」の設定を使う）。")]
    public bool rebornStandUpOrbitEnabled = false;

    [Header("根性復活演出（カメラ角度）")]
    [Tooltip("ダウン中（連打中）のカメラ角度（度）。\n" +
             "X：上下（＋で上から見下ろす／−で下から見上げる）\n" +
             "Y：左右の回り込み（rebornCloseUpAngleに加算）\n" +
             "Z：画面の傾き")]
    public Vector3 rebornDownCameraAngle = Vector3.zero;

    [Tooltip("復活後の引きの画のカメラ角度（度）。X/Y/Zの意味はダウン中と同じ")]
    public Vector3 rebornHoldCameraAngle = Vector3.zero;

    [Header("根性復活演出（専用カメラ）")]
    [Tooltip("ON：根性復活の演出中だけ専用カメラを生成して映し、終わったら破棄してメインカメラに戻す。\n" +
             "OFF：従来どおりメインカメラ自体を動かす。")]
    public bool rebornUseSeparateCamera = true;

    /// <summary>根性復活用に生成したカメラ。演出中でなければnull</summary>
    public Camera ActiveRebornCamera => _rebornCamera != null && _rebornCamera.enabled ? _rebornCamera : null;

    private Camera _rebornCamera;

    // 復活演出で動かすTransform（専用カメラがあればそれ、無ければメインカメラ自身）
    private Transform RebornView => _rebornCamera != null ? _rebornCamera.transform : transform;

    // 内部状態
    private Vector3 _velocityPos;   // SmoothDamp用
    private float _velocityZoom;    // SmoothDamp用（float）
    private float _currentDistance; // 現在のカメラ距離
    private Vector3 _currentLookAtVelocity;
    private Vector3 _smoothedLookAt;
    private Quaternion _lockedRotation; // 回転固定時に使う向き
    private float _homeCameraAngle;     // 開始時にメインカメラがあった側の方位（度。Atan2(x,z)基準）

    // フォーカス（勝者ズーム）関連
    private bool _isFocusMode = false;
    private Transform _focusTarget;

    // 仁王立ち被弾（ガードインパクト）関連
    private bool _isGuardImpactMode = false;
    private Transform _guardImpactTarget;
    private int _guardImpactComboCount = 0;
    private float _guardImpactHoldTimer = 0f;
    private Vector3 _guardImpactVelocityPos;
    private float _currentVolumeWeight = 0f;
    private Vector3 _guardImpactBaseDir; // 被弾直前（まだ通常モードの位置）に確定させた、映すべき水平方向

    // 投げ飛ばし（キャラ周回）演出関連
    private bool _isThrowOrbitMode = false;
    private Transform _throwOrbitTarget;
    private Transform _throwOrbitOther;    // 投げられた側（二人を映すための2人目）
    private float _throwOrbitTimer;
    private float _throwOrbitHoldTimer;   // 到着後にカメラを止めている経過時間
    private float _throwCameraStartTime;  // 投げのカメラ演出を開始した時刻（Time.unscaledTime。入力ロックの保険用）
    private float _throwOrbitStartAngle;   // 開始時のカメラ方位（度。Atan2(x,z)基準）
    private float _throwOrbitSweep;        // 回り込む角度（符号付き。正面側を通る向きに決定済み）
    private float _throwOrbitStartRadius;
    private float _throwOrbitEndRadius;
    private float _throwOrbitStartHeight;  // 対象の足元からの高さ
    private Transform _throwFlyTarget;     // 飛ぶ方向を調べる相手（投げられた側）
    private Vector3 _throwFlyStartPos;     // 投げた瞬間の相手の位置
    private float _throwOrbitGoalSweep;    // 向かうべき回り込み角度
    private float _throwOrbitEndHeight;

    // 投げ回り込み後の「引きながら通常位置へ戻る」演出関連
    private bool _isThrowReturnMode = false;
    private float _throwReturnTimer;
    private float _throwReturnK;            // 0〜1の戻り進行度（イーズ済み）
    private float _throwReturnExtra;        // 通常距離に上乗せする引き量
    private Vector3 _throwReturnStartPos;
    private Quaternion _throwReturnStartRot;
    private Transform _throwReturnPivot;       // 戻りでも中心にするキャラ（回り込みと同じ）
    private Transform _throwReturnOther;       // 戻りでも映す2人目
    private float _throwReturnOrbitSweep;      // 行きで回った角度（符号付き）。戻りはこれを逆にたどる
    private float _throwReturnStartAngle;      // 戻り開始時のpivotから見た方位（度）
    private float _throwReturnStartRadius;
    private float _throwReturnStartHeight;

    // 根性復活演出（リバースカム）関連
    private bool _isRebornCloseUpMode = false;
    private bool _isRebornOrbitMode = false;
    private bool _isRebornHoldMode = false;      // 復活後の「正面・引き」停止カメラ
    private float _rebornHoldTimer;
    private float _rebornHoldDuration;
    private Vector3 _rebornHoldDir;              // 復活した瞬間に確定させた、キャラ正面方向（水平）
    private Transform _rebornTarget;
    private int _rebornLevel = 0;
    private float _rebornCurrentDistance;
    private float _rebornVelocityZoom;
    private Vector3 _rebornVelocityPos;
    private float _rebornOrbitTimer;
    private float _rebornOrbitStartAngle;

    // 自動ターゲット登録関連
    // 一度登録したものは記録しておき、撃破で UnregisterTarget された後に再登録されないようにする
    private readonly HashSet<Transform> _autoRegisteredOnce = new HashSet<Transform>();
    private float _autoRegisterTimer;

    // スロー演出関連
    private Coroutine _slowCoroutine;
    private float _normalTimeScale = 1f;

    // ジャンプ時カメラ演出関連
    private const string JumpModePrefsKey = "FightingCamera.JumpCameraMode";
    private readonly Dictionary<Transform, float> _groundY = new Dictionary<Transform, float>(); // キャラごとの接地Y
    private readonly HashSet<Transform> _manualJumpers = new HashSet<Transform>();                // 外部から「ジャンプ中」と通知されたキャラ
    private readonly List<Transform> _tempRemoveList = new List<Transform>();
    private float _jumpEndTimer;
    private float _jumpBlend;          // 0=通常 / 1=ジャンプ演出が完全に効いている状態
    private float _jumpBlendVelocity;

    void Awake()
    {
        // 演出で動く前の向きから、メインカメラが置かれていた側を記録する（向きの逆側にカメラがある）
        _homeCameraAngle = transform.eulerAngles.y + 180f;

        if (persistJumpCameraSetting && PlayerPrefs.HasKey(JumpModePrefsKey))
        {
            jumpCameraMode = (JumpCameraMode)Mathf.Clamp(PlayerPrefs.GetInt(JumpModePrefsKey), 0, 2);
        }
    }

    void Start()
    {
        _currentDistance = fixedZoomEnabled
            ? fixedZoomDistance
            : (maxZoomDistance + minZoomDistance) * 0.5f;
        _smoothedLookAt = CalculateCenterPoint();

        // 回転固定用の向きを確定する
        _lockedRotation = useInitialRotationAsLocked
            ? transform.rotation
            : Quaternion.Euler(lockedEulerAngles);

        // 「元のメインカメラ側」の方位を、実際に通常追従で使われるカメラの方位から確定する。
        // （Awakeの時点の向きと、固定回転／baseOffsetが食い違っていても、投げ回り込みが反対側へ回らないように）
        _homeCameraAngle = lockRotation
            ? _lockedRotation.eulerAngles.y + 180f
            : Mathf.Atan2(baseOffset.x, baseOffset.z) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// 通常追従・フォーカス時のカメラ目標位置を返す。
    /// 回転固定時は「向きの逆方向に距離ぶん下がった位置」にすることで、注視点が常に画面中央に来る。
    /// </summary>
    private Vector3 GetDesiredCameraPosition()
    {
        float distance = _currentDistance + GetJumpExtraDistance() + _throwReturnExtra;

        if (lockRotation)
        {
            return _smoothedLookAt - (GetEffectiveLockedRotation() * Vector3.forward) * distance;
        }

        // 回転固定OFF：オフセット方向を、俯瞰時は上向きへ寄せる
        Vector3 dir = baseOffset.normalized;
        float pitchBlend = GetOverheadBlend();
        if (pitchBlend > 0.0001f)
        {
            Vector3 horizontal = baseOffset;
            horizontal.y = 0f;
            horizontal = horizontal.sqrMagnitude < 0.0001f ? Vector3.back : horizontal.normalized;

            float basePitch = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            float rad = Mathf.Max(jumpOverheadPitch, basePitch) * Mathf.Deg2Rad;
            Vector3 overheadDir = horizontal * Mathf.Cos(rad) + Vector3.up * Mathf.Sin(rad);
            dir = Vector3.Slerp(dir, overheadDir, pitchBlend);
        }
        return _smoothedLookAt + dir * distance;
    }

    /// <summary>ジャンプ演出による追加のカメラ距離（ZoomOut / Overhead時のみ）</summary>
    private float GetJumpExtraDistance()
    {
        switch (jumpCameraMode)
        {
            case JumpCameraMode.ZoomOut:   return jumpZoomOutExtraDistance * _jumpBlend;
            case JumpCameraMode.Overhead:  return jumpOverheadExtraDistance * _jumpBlend;
            default:                       return 0f;
        }
    }

    /// <summary>俯瞰への傾き具合（Overhead以外は常に0）</summary>
    private float GetOverheadBlend()
    {
        return jumpCameraMode == JumpCameraMode.Overhead ? _jumpBlend : 0f;
    }

    /// <summary>
    /// 回転固定時の向き。俯瞰時は、固定回転の「ヨー（左右の向き）」はそのままに、ピッチだけを見下ろし角へ寄せる。
    /// </summary>
    private Quaternion GetEffectiveLockedRotation()
    {
        float pitchBlend = GetOverheadBlend();
        if (pitchBlend <= 0.0001f) return _lockedRotation;

        Vector3 e = _lockedRotation.eulerAngles;
        float basePitch = Mathf.DeltaAngle(0f, e.x);
        Quaternion overhead = Quaternion.Euler(Mathf.Max(jumpOverheadPitch, basePitch), e.y, e.z);
        return Quaternion.Slerp(_lockedRotation, overhead, pitchBlend);
    }

    /// <summary>
    /// 通常追従・フォーカス時のカメラ回転を反映する。
    /// 回転固定ON：固定回転へ（演出カメラから戻った直後だけなめらかに収束）。OFF：従来どおり注視点を向く。
    /// </summary>
    private void ApplyFollowRotation()
    {
        if (lockRotation)
        {
            float t = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.0001f, rotationSmoothTime));
            transform.rotation = Quaternion.Slerp(transform.rotation, GetEffectiveLockedRotation(), t);
        }
        else
        {
            transform.LookAt(_smoothedLookAt);
        }
    }

    void LateUpdate()
    {
        // Volumeの重みは常にスムーズに追従させる（演出のON/OFFに関わらず処理）
        UpdateGuardImpactVolume();

        // CPU戦などで登録漏れがあっても、タグでプレイヤー／エネミーを拾えるようにする（OFFなら何もしない）
        AutoRegisterTick();

        // 被弾カメラはメインカメラを使うので、その間は復活用カメラを一時的に切る
        if (_rebornCamera != null) _rebornCamera.enabled = !_isGuardImpactMode;

        // 仁王立ちで攻撃を受け止めた直後は、最優先でローアングルの被弾カメラを処理する
        if (_isGuardImpactMode)
        {
            UpdateGuardImpactCamera();
            return;
        }

        // 投げ飛ばし：元のカメラ側の範囲内で弧を描く
        if (_isThrowOrbitMode)
        {
            UpdateThrowOrbitCamera();
            return;
        }

        // 根性復活：立ち上がった瞬間の180度バレットタイム回り込み
        if (_isRebornOrbitMode)
        {
            UpdateRebornOrbitCamera();
            // 専用カメラ使用中は、裏でメインカメラの通常追従を続ける（戻った時にズレないように）
            if (_rebornCamera == null) return;
        }

        // 根性復活：復活後、キャラ正面の引きの画を数秒間映し続ける（回り込まない）
        if (_isRebornHoldMode)
        {
            UpdateRebornHoldCamera();
            // 専用カメラ使用中は、裏でメインカメラの通常追従を続ける（戻った時にズレないように）
            if (_rebornCamera == null) return;
        }

        // 根性復活：ダウン中の連打演出（顔・拳クローズアップ〜引き）
        if (_isRebornCloseUpMode)
        {
            UpdateRebornCloseUpCamera();
            // 専用カメラ使用中は、裏でメインカメラの通常追従を続ける（戻った時にズレないように）
            if (_rebornCamera == null) return;
        }

        // 勝敗が決まり、勝者へのフォーカス演出中の場合は専用の処理を行う
        if (_isFocusMode)
        {
            // 勝利演出中はジャンプ演出を解除して、フォーカス距離を優先する
            CancelThrowReturn();
            UpdateJumpBlend(false);
            UpdateFocusCamera();
            return;
        }

        // 出場キャラクターがいない場合は何もしない
        CleanupNullTargets();
        if (targets.Count == 0) return;

        // ジャンプ中ならズームアウト／俯瞰の度合いを更新（ここで決まった値が位置・回転の算出に反映される）
        UpdateJumpBlend(true);

        // 1. 中心点（重心）を算出
        Vector3 centerPoint = CalculateCenterPoint();

        // 2. キャラクター間の広がり（最大距離）を算出してズーム量を決定
        float targetDistance;
        if (fixedZoomEnabled)
        {
            // 距離に関係なく一定（ジャンプ演出の追加距離は別途加算される）
            targetDistance = fixedZoomDistance;
        }
        else
        {
            float spread = CalculateMaxSpread(centerPoint);
            targetDistance = Mathf.Clamp(
                spread * spreadToDistanceMultiplier,
                minZoomDistance,
                maxZoomDistance
            );
        }

        _currentDistance = Mathf.SmoothDamp(
            _currentDistance,
            targetDistance,
            ref _velocityZoom,
            zoomSmoothTime
        );

        // 3. 注視点をスムーズに更新
        Vector3 lookAtTarget = centerPoint + Vector3.up * lookAtHeightOffset;
        _smoothedLookAt = Vector3.SmoothDamp(
            _smoothedLookAt,
            lookAtTarget,
            ref _currentLookAtVelocity,
            rotationSmoothTime
        );

        // 投げ回り込み後の戻り中なら、引き量と進行度を更新する（目標位置の算出より前に行う）
        if (_isThrowReturnMode) AdvanceThrowReturn();

        // 4. カメラ目標位置を算出（回転固定時は固定の向きを基準にする）
        Vector3 desiredCameraPos = GetDesiredCameraPosition();

        if (_isThrowReturnMode)
        {
            // 5'. 回り込み終了位置から、（引きを挟みつつ）通常の追従位置へ補間して戻す
            ApplyThrowReturn(desiredCameraPos);
            return;
        }

        // 5. カメラ位置をスムーズに移動
        transform.position = ClampToCameraBounds(
            Vector3.SmoothDamp(
                transform.position,
                desiredCameraPos,
                ref _velocityPos,
                followSmoothTime
            )
        );

        // 6. 回転（固定ON：向きを固定 / OFF：中心点を見る）
        ApplyFollowRotation();
    }

    /// <summary>
    /// 出場中の全キャラクターの中心点（重心）を算出する
    /// centerHeightRatio（0=足元、1=頭）に応じて、中心点の高さを上下に調整できる
    /// </summary>
    private Vector3 CalculateCenterPoint()
    {
        if (targets.Count == 0) return transform.position;

        // キャラクターのTransformの原点（足元想定）から、頭方向へどれだけ持ち上げるか
        Vector3 heightOffset = Vector3.up * (characterHeightEstimate * centerHeightRatio);

        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (var t in targets)
        {
            if (t == null) continue;
            sum += t.position + heightOffset;
            count++;
        }

        return count > 0 ? sum / count : transform.position;
    }

    /// <summary>
    /// 中心点から最も離れているキャラクターまでの距離（広がり具合）を算出する
    /// キャラクター同士が離れているほどカメラを引く（ズームアウト）ために使用
    /// </summary>
    private float CalculateMaxSpread(Vector3 center)
    {
        float maxDist = 0f;
        foreach (var t in targets)
        {
            if (t == null) continue;
            float dist = Vector3.Distance(center, t.position);
            if (dist > maxDist) maxDist = dist;
        }
        return maxDist;
    }

    /// <summary>
    /// リストからnull（撃破・非表示等で消えたキャラクター）を除去する
    /// </summary>
    private void CleanupNullTargets()
    {
        targets.RemoveAll(t => t == null);
        _manualJumpers.RemoveWhere(t => t == null);
        _autoRegisteredOnce.RemoveWhere(t => t == null);

        // 破棄されたキャラの接地Y記録も掃除する（毎フレームの無駄を避けるため、件数がずれたときだけ）
        if (_groundY.Count > targets.Count)
        {
            _tempRemoveList.Clear();
            foreach (var key in _groundY.Keys)
            {
                if (key == null || !targets.Contains(key)) _tempRemoveList.Add(key);
            }
            foreach (var key in _tempRemoveList) _groundY.Remove(key);
            _tempRemoveList.Clear();
        }
    }

    /// <summary>
    /// 出場中のキャラクターのうち、誰か1人でもジャンプ中ならtrue。
    /// 自動検出：接地時のYからjumpHeightThresholdを超えて浮いていればジャンプ中。
    ///   接地Yは「しきい値以内にいる間は現在のYに追従」させるので、坂や段差でも誤検出しにくい。
    /// 手動通知：SetTargetJumping()でtrueにされているキャラがいればジャンプ中。
    /// </summary>
    private bool DetectJumping()
    {
        bool jumping = _manualJumpers.Count > 0;

        if (autoDetectJump)
        {
            foreach (var t in targets)
            {
                if (t == null) continue;

                float y = t.position.y;
                float ground;
                if (!_groundY.TryGetValue(t, out ground)) ground = y;

                if (y - ground > jumpHeightThreshold)
                {
                    jumping = true;      // 空中：接地Yは据え置き
                }
                else
                {
                    ground = y;          // 地上：接地Yを現在位置に追従
                }
                _groundY[t] = ground;
            }
        }

        return jumping;
    }

    /// <summary>
    /// ジャンプ演出の度合い（_jumpBlend：0〜1）を毎フレーム更新する
    /// </summary>
    /// <param name="allowJumpEffect">falseなら演出を強制的に解除方向へ戻す（勝利フォーカス中など）</param>
    private void UpdateJumpBlend(bool allowJumpEffect)
    {
        // 設定がOffのときも接地Yの追従は続けておく（ONへ切り替えた瞬間の誤検出防止）
        bool detected = DetectJumping();
        bool active = allowJumpEffect && jumpCameraMode != JumpCameraMode.Off;

        if (active && detected)
        {
            _jumpEndTimer = jumpEndDelay;
        }
        else
        {
            _jumpEndTimer = Mathf.Max(0f, _jumpEndTimer - Time.deltaTime);
        }

        float target = (active && _jumpEndTimer > 0f) ? 1f : 0f;
        _jumpBlend = Mathf.SmoothDamp(
            _jumpBlend,
            target,
            ref _jumpBlendVelocity,
            Mathf.Max(0.0001f, jumpBlendSmoothTime)
        );
    }

    /// <summary>
    /// ジャンプ時のカメラ演出を切り替える（設定画面から呼び出す）。
    /// persistJumpCameraSettingがONならPlayerPrefsへ保存する。
    /// </summary>
    public void SetJumpCameraMode(JumpCameraMode mode)
    {
        jumpCameraMode = mode;

        if (persistJumpCameraSetting)
        {
            PlayerPrefs.SetInt(JumpModePrefsKey, (int)mode);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// UIのDropdown等から呼ぶ用。0=Off / 1=ZoomOut / 2=Overhead
    /// （DropdownのOn Value Changedに直接登録できる）
    /// </summary>
    public void SetJumpCameraModeByIndex(int index)
    {
        SetJumpCameraMode((JumpCameraMode)Mathf.Clamp(index, 0, 2));
    }

    /// <summary>現在のジャンプ演出設定を返す（Dropdownの初期値表示用に (int) キャストして使える）</summary>
    public JumpCameraMode GetJumpCameraMode()
    {
        return jumpCameraMode;
    }

    /// <summary>
    /// キャラクターのジャンプ開始／着地をカメラへ通知する。
    /// autoDetectJumpをOFFにした場合や、高さ判定では拾えないジャンプ（高い足場からの飛び降り等）を
    /// 明示したい場合に、キャラクターのスクリプトから呼ぶ。
    /// 例）ジャンプ開始時：SetTargetJumping(transform, true) / 着地時：SetTargetJumping(transform, false)
    /// </summary>
    public void SetTargetJumping(Transform target, bool isJumping)
    {
        if (target == null) return;

        if (isJumping) _manualJumpers.Add(target);
        else _manualJumpers.Remove(target);
    }

    /// <summary>
    /// cameraBoundsEnabledがONの場合、指定した座標をcameraBoundsMin〜cameraBoundsMaxの範囲に収める。
    /// OFFの場合は何もせずそのまま返す。
    /// </summary>
    private Vector3 ClampToCameraBounds(Vector3 position)
    {
        if (!cameraBoundsEnabled) return position;

        position.x = Mathf.Clamp(position.x, cameraBoundsMin.x, cameraBoundsMax.x);
        position.y = Mathf.Clamp(position.y, cameraBoundsMin.y, cameraBoundsMax.y);
        position.z = Mathf.Clamp(position.z, cameraBoundsMin.z, cameraBoundsMax.z);
        return position;
    }

    /// <summary>
    /// フォーカスモード中のカメラ更新処理
    /// 指定した勝者キャラクターにズームして注視する
    /// </summary>
    private void UpdateFocusCamera()
    {
        // フォーカス対象が消えていたら何もしない
        if (_focusTarget == null) return;

        // 注視点（勝者の少し上）をスムーズに更新
        Vector3 lookAtTarget = _focusTarget.position + Vector3.up * focusLookAtHeightOffset;
        _smoothedLookAt = Vector3.SmoothDamp(
            _smoothedLookAt,
            lookAtTarget,
            ref _currentLookAtVelocity,
            rotationSmoothTime
        );

        // カメラ距離をフォーカス用の距離までスムーズに詰める
        _currentDistance = Mathf.SmoothDamp(
            _currentDistance,
            focusZoomDistance,
            ref _velocityZoom,
            zoomSmoothTime
        );

        // カメラ目標位置を算出（回転固定時は固定の向きを基準にする）
        Vector3 desiredCameraPos = GetDesiredCameraPosition();

        // カメラ位置をスムーズに移動
        transform.position = ClampToCameraBounds(
            Vector3.SmoothDamp(
                transform.position,
                desiredCameraPos,
                ref _velocityPos,
                followSmoothTime
            )
        );

        // 回転（固定ON：向きを固定 / OFF：勝者を見る）
        ApplyFollowRotation();
    }

    /// <summary>
    /// 仁王立ち中に攻撃を受け止めた瞬間、GameMNGやプレイヤースクリプトから呼び出す。
    /// 対象キャラの斜め下からのローアングルにグッとズームし、
    /// 連続で耐えるほどシェイクが強くなる（comboCountを都度加算して渡すこと）。
    /// </summary>
    /// <param name="target">受け止めたキャラクターのTransform</param>
    /// <param name="comboCount">現在の連続ガード成功回数（1回目なら1）</param>
    public void OnGuardImpact(Transform target, int comboCount)
    {
        if (target == null) return;

        // ★追加：観客スクリプト等、外部へ「仁王立ちで受け止めた瞬間」を通知するイベント。
        //   comboCountを渡すので、連続で耐えるほど盛り上がりを強くする、といった演出に使える。
        //   カメラ位置変更のオンオフに関わらず、この通知だけは常に行う。
        OnGuardImpactStart?.Invoke(target, Mathf.Max(1, comboCount));

        // ★追加：一瞬スローになる演出（カメラ移動のON/OFFに関わらず実行）
        if (guardImpactSlowEnabled)
        {
            TriggerSlowMotion(
                guardImpactSlowTimeScale,
                guardImpactSlowDurationFrames / 60f, // フレーム数(60F=1秒)を秒へ換算して渡す
                guardImpactSlowRecoverDuration
            );
        }

        // カメラ位置が変わる演出がOFFの場合は、通常の追従カメラのまま何もしない
        if (!guardImpactCameraMoveEnabled) return;

        _isGuardImpactMode = true;
        _guardImpactTarget = target;
        _guardImpactComboCount = Mathf.Max(1, comboCount);
        _guardImpactHoldTimer = guardImpactHoldDuration;

        // ここで確定させる（毎フレーム計算し直すと、カメラ自身が対象へ寄っていく途中の位置を
        // 基準にしてしまい、向きの基準がズレていく）
        _guardImpactBaseDir = CalculateGuardImpactBaseDirection(target);
    }

    /// <summary>
    /// ガードインパクトカメラがどちら側から捉えるかを、guardImpactCameraSideの設定に応じて算出する。
    /// プレイヤーの向き（Forward）そのものを使うか、被弾直前にメインカメラへ映っていた側を使うかを切り替える。
    /// </summary>
    /// <param name="target">被弾したキャラクターのTransform</param>
    private Vector3 CalculateGuardImpactBaseDirection(Transform target)
    {
        switch (guardImpactCameraSide)
        {
            case GuardImpactCameraSide.PlayerFront:
                return target.forward;

            case GuardImpactCameraSide.PlayerBack:
                return -target.forward;

            case GuardImpactCameraSide.MainCameraView:
            default:
                // このスクリプトはメインカメラに付いている想定。まだ通常追従モードの位置にいるうちに、
                // 「カメラから見て対象がどちら向きに見えているか」を水平方向だけで算出する
                Vector3 toCamera = transform.position - target.position;
                toCamera.y = 0f;

                // 真上・至近距離などでベクトルが潰れてしまった場合は、プレイヤーの正面側にフォールバックする
                if (toCamera.sqrMagnitude < 0.01f)
                {
                    return target.forward;
                }
                return toCamera.normalized;
        }
    }

    /// <summary>
    /// ガードインパクト演出を強制的に終了し、通常の追従モードへ戻す
    /// </summary>
    public void ClearGuardImpact()
    {
        _isGuardImpactMode = false;
        _guardImpactTarget = null;
        _guardImpactComboCount = 0;
        _guardImpactBaseDir = Vector3.zero;
    }

    /// <summary>
    /// ガードインパクトカメラの毎フレーム更新処理
    /// </summary>
    private void UpdateGuardImpactCamera()
    {
        // 対象が消えていたら演出を打ち切って通常モードへ戻す
        if (_guardImpactTarget == null)
        {
            ClearGuardImpact();
            return;
        }

        // 新たな被弾が無いまま時間が経過したら通常モードへ戻す
        _guardImpactHoldTimer -= Time.deltaTime;
        if (_guardImpactHoldTimer <= 0f)
        {
            ClearGuardImpact();
            return;
        }

        // 1. 見上げる注視点（対象の頭上あたり）を設定
        //    さらに、メインカメラに向いていた側面方向（_guardImpactBaseDir）へ少しずらすことで、
        //    体の中心ではなく「見えている側面」を注視するようにする
        Vector3 lookAtTarget = _guardImpactTarget.position
            + Vector3.up * guardImpactLookAtHeight
            + _guardImpactBaseDir * guardImpactLookAtSideOffset;

        // 2. 被弾直前に確定させておいた向き（_guardImpactBaseDir）を基準に、
        //    斜め横・低い位置へ回り込んだカメラ位置を算出する
        Vector3 diagonalDir = Quaternion.AngleAxis(guardImpactHorizontalAngle, Vector3.up) * _guardImpactBaseDir;
        Vector3 desiredCameraPos = _guardImpactTarget.position + diagonalDir.normalized * guardImpactDistance;
        desiredCameraPos.y = _guardImpactTarget.position.y + guardImpactCamHeight;

        // 3. グッと素早く寄るように、通常より短いスムーズタイムで移動
        Vector3 smoothedPos = Vector3.SmoothDamp(
            transform.position,
            desiredCameraPos,
            ref _guardImpactVelocityPos,
            guardImpactMoveInSmoothTime
        );

        // 4. 最終位置を反映し、見上げる注視点を向く
        transform.position = smoothedPos;
        transform.LookAt(lookAtTarget);

        // 通常モードに戻ったときに違和感が出ないよう、注視点の内部状態も合わせておく
        _smoothedLookAt = lookAtTarget;
    }

    /// <summary>
    /// 背景ボケ用VolumeのWeightを、演出中は1、通常時は0へスムーズに追従させる
    /// </summary>
    private void UpdateGuardImpactVolume()
    {
        if (guardImpactVolume == null) return;

        float targetWeight = _isGuardImpactMode ? guardImpactVolumeWeight : 0f;
        _currentVolumeWeight = Mathf.MoveTowards(
            _currentVolumeWeight,
            targetWeight,
            volumeWeightSmoothSpeed * Time.deltaTime
        );
        guardImpactVolume.weight = _currentVolumeWeight;
    }

    /// <summary>
    /// 指定時間だけゲーム全体をスローにし、その後なめらかに通常速度へ戻す
    /// </summary>
    /// <param name="slowScale">スロー中のTime.timeScale（0.1で1/10速度）</param>
    /// <param name="holdDuration">スローを保つ時間（実時間・秒）</param>
    /// <param name="recoverDuration">通常速度へ戻すまでの時間（実時間・秒）</param>
    public void TriggerSlowMotion(float slowScale, float holdDuration, float recoverDuration)
    {
        if (_slowCoroutine != null)
        {
            // 既にスロー中なら、元の速度を保ったまま再スタート（連続で受け止めた場合など）
            StopCoroutine(_slowCoroutine);
        }
        else
        {
            _normalTimeScale = Time.timeScale;
        }

        _slowCoroutine = StartCoroutine(SlowMotionRoutine(slowScale, holdDuration, recoverDuration));
    }

    private IEnumerator SlowMotionRoutine(float slowScale, float holdDuration, float recoverDuration)
    {
        // すぐにスロー速度へ
        Time.timeScale = slowScale;
        yield return new WaitForSecondsRealtime(holdDuration);

        // 通常速度へなめらかに戻す（実時間で計測することで、スロー中でも正確に進む）
        float elapsed = 0f;
        while (elapsed < recoverDuration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / recoverDuration);
            // イーズアウトで、戻り始めは緩やか・終盤で自然に収束させる
            float eased = 1f - Mathf.Pow(1f - t, 2f);
            Time.timeScale = Mathf.Lerp(slowScale, _normalTimeScale, eased);
            yield return null;
        }

        Time.timeScale = _normalTimeScale;
        _slowCoroutine = null;
    }

    /// <summary>
    /// スロー中にこのオブジェクトが無効化・破棄されても、時間の速さが戻らなくなるのを防ぐ
    /// </summary>
    private void OnDisable()
    {
        DestroyRebornCamera();

        if (_slowCoroutine != null)
        {
            StopCoroutine(_slowCoroutine);
            _slowCoroutine = null;
            Time.timeScale = _normalTimeScale;
        }
    }

    /// <summary>
    /// 根性復活用のカメラを生成する（生成済みなら何もしない）。
    /// メインカメラと同じ位置・設定で作るので、そこから寄っていく動きになる。
    /// </summary>
    private void CreateRebornCamera()
    {
        if (!rebornUseSeparateCamera || _rebornCamera != null) return;

        Camera main = GetComponent<Camera>();
        if (main == null) main = GetComponentInChildren<Camera>();
        if (main == null) return; // コピー元が無ければ従来どおりの動き

        GameObject go = new GameObject("RebornCamera");
        _rebornCamera = go.AddComponent<Camera>();
        _rebornCamera.CopyFrom(main);
        _rebornCamera.depth = main.depth + 1; // メインカメラより手前に描画する
        go.transform.SetPositionAndRotation(transform.position, transform.rotation);

        // URP/HDRPの追加設定（ポストプロセス等）はCopyFromでは写らないので個別にコピーする
        foreach (var src in main.GetComponents<MonoBehaviour>())
        {
            if (src == null) continue;
            System.Type type = src.GetType();
            if (type.Name != "UniversalAdditionalCameraData" && type.Name != "HDAdditionalCameraData") continue;

            Component dst = go.GetComponent(type);
            if (dst == null) dst = go.AddComponent(type);
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(src), dst);
        }

        _rebornVelocityPos = Vector3.zero;
    }

    private void DestroyRebornCamera()
    {
        if (_rebornCamera == null) return;

        _rebornCamera.enabled = false; // Destroyはフレーム末なので、先に描画を止める
        Destroy(_rebornCamera.gameObject);
        _rebornCamera = null;
    }

    /// <summary>
    /// HPが0になり「根性復活システム」が発動した瞬間に呼び出す。
    /// ダウンしたキャラの顔・拳への超クローズアップを開始する。
    /// </summary>
    public void StartRebornCloseUp(Transform target)
    {
        if (target == null) return;

        CreateRebornCamera();
        _isRebornCloseUpMode = true;
        _isRebornOrbitMode = false;
        _isRebornHoldMode = false;
        _rebornTarget = target;
        _rebornLevel = 0;
        _rebornCurrentDistance = rebornCloseUpDistance;
    }

    /// <summary>
    /// 連打の進捗（復活レベル）を更新する。0〜rebornMaxLevelの範囲で渡すこと。
    /// レベルが上がるほどカメラが自動的に引いていく。
    /// </summary>
    public void SetRebornLevel(int level)
    {
        _rebornLevel = Mathf.Clamp(level, 0, rebornMaxLevel);
    }

    /// <summary>
    /// 根性復活が成功した瞬間に呼び出す。
    /// 後方へは回り込まず、復活したキャラクターの正面（ダウン中と同じ側）から引きの画を
    /// holdSeconds秒だけ映し続け、その後は通常の追従カメラへ戻る。
    /// rebornStandUpOrbitEnabledがONの場合は、従来どおり180度回り込む演出になる。
    /// </summary>
    public void TriggerRebornStandUpHold(Transform target, float holdSeconds)
    {
        if (target == null) return;

        if (rebornStandUpOrbitEnabled)
        {
            TriggerRebornStandUpOrbit(target);
            return;
        }

        CreateRebornCamera();
        _isRebornCloseUpMode = false;
        _isRebornOrbitMode = false;
        _isRebornHoldMode = true;
        _rebornTarget = target;
        _rebornHoldTimer = 0f;
        _rebornHoldDuration = Mathf.Max(0f, holdSeconds);

        // 復活した瞬間のキャラ正面（水平）を確定させる。以降キャラが向きを変えてもカメラは振られない。
        Vector3 dir = Quaternion.AngleAxis(rebornCloseUpAngle, Vector3.up) * target.forward;
        dir.y = 0f;
        _rebornHoldDir = dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.back;
    }

    /// <summary>
    /// 根性復活が成功し、キャラが立ち上がった瞬間に呼び出す。
    /// 咆哮するキャラクターを中心に、現在のカメラ位置から180度高速で回り込む。
    /// </summary>
    public void TriggerRebornStandUpOrbit(Transform target)
    {
        if (target == null) return;

        CreateRebornCamera();
        _isRebornCloseUpMode = false;
        _isRebornOrbitMode = true;
        _isRebornHoldMode = false;
        _rebornTarget = target;
        _rebornOrbitTimer = 0f;

        // 現在のカメラ位置を基準にした角度からスタートすることで、クローズアップから違和感なく繋がる
        Vector3 toCam = RebornView.position - target.position;
        toCam.y = 0f;
        _rebornOrbitStartAngle = Mathf.Atan2(toCam.x, toCam.z) * Mathf.Rad2Deg;
    }

    /// <summary>
    /// 根性復活演出を強制終了し、通常の追従モードへ戻す
    /// （復活失敗で死亡した場合や、シーン遷移前のリセット等に使用）
    /// </summary>
    public void ClearReborn()
    {
        _isRebornCloseUpMode = false;
        _isRebornOrbitMode = false;
        _isRebornHoldMode = false;
        _rebornTarget = null;
        _rebornLevel = 0;
        DestroyRebornCamera();
    }

    /// <summary>
    /// 注視点を中心に、angle.x（上下）とangle.y（左右）だけ回り込んだカメラ位置を返す。
    /// 注視点までの距離はdistanceのまま変わらない。
    /// </summary>
    private Vector3 CalculateRebornCameraPosition(Vector3 baseDir, float distance, Vector3 angle)
    {
        baseDir.y = 0f;
        Vector3 horizontal = Quaternion.AngleAxis(angle.y, Vector3.up) * baseDir.normalized;

        // 真上・真下ではLookAtが不安定になるので±89度まで
        float pitch = Mathf.Clamp(angle.x, -89f, 89f) * Mathf.Deg2Rad;
        Vector3 dir = horizontal * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);

        return _rebornTarget.position + Vector3.up * rebornCloseUpHeight + dir * distance;
    }

    /// <summary>
    /// 連打中のクローズアップ〜引き画の毎フレーム更新処理
    /// </summary>
    private void UpdateRebornCloseUpCamera()
    {
        if (_rebornTarget == null)
        {
            ClearReborn();
            return;
        }

        // レベルに応じて、クローズアップ〜引きの距離を補間
        float t = rebornMaxLevel > 0 ? (float)_rebornLevel / rebornMaxLevel : 0f;
        float targetDistance = Mathf.Lerp(rebornCloseUpDistance, rebornPullBackDistance, t);

        _rebornCurrentDistance = Mathf.SmoothDamp(
            _rebornCurrentDistance,
            targetDistance,
            ref _rebornVelocityZoom,
            rebornZoomSmoothTime
        );

        // 真正面すぎない角度から、顔・拳あたりへ寄る
        Vector3 dir = Quaternion.AngleAxis(rebornCloseUpAngle, Vector3.up) * _rebornTarget.forward;
        Vector3 desiredPos = CalculateRebornCameraPosition(dir, _rebornCurrentDistance, rebornDownCameraAngle);

        RebornView.position = Vector3.SmoothDamp(
            RebornView.position,
            desiredPos,
            ref _rebornVelocityPos,
            rebornZoomSmoothTime
        );

        Vector3 lookAtTarget = _rebornTarget.position + Vector3.up * rebornCloseUpHeight;
        RebornView.LookAt(lookAtTarget);
        RebornView.Rotate(0f, 0f, rebornDownCameraAngle.z, Space.Self);
        if (_rebornCamera == null) _smoothedLookAt = lookAtTarget;
    }

    /// <summary>
    /// 復活後の「正面・引き」停止カメラの毎フレーム更新処理。
    /// ダウン中の最大レベル（rebornPullBackDistance）と同じ距離・高さを保ち、指定秒数が過ぎたら通常カメラへ戻る。
    /// </summary>
    private void UpdateRebornHoldCamera()
    {
        if (_rebornTarget == null)
        {
            ClearReborn();
            return;
        }

        _rebornHoldTimer += Time.deltaTime;

        Vector3 desiredPos = CalculateRebornCameraPosition(_rebornHoldDir, rebornPullBackDistance, rebornHoldCameraAngle);

        RebornView.position = Vector3.SmoothDamp(
            RebornView.position,
            desiredPos,
            ref _rebornVelocityPos,
            rebornZoomSmoothTime
        );

        Vector3 lookAtTarget = _rebornTarget.position + Vector3.up * rebornCloseUpHeight;
        RebornView.LookAt(lookAtTarget);
        RebornView.Rotate(0f, 0f, rebornHoldCameraAngle.z, Space.Self);
        if (_rebornCamera == null) _smoothedLookAt = lookAtTarget;

        if (_rebornHoldTimer >= _rebornHoldDuration)
        {
            ClearReborn();
        }
    }

    /// <summary>
    /// 立ち上がった瞬間の180度バレットタイム回り込みの毎フレーム更新処理
    /// </summary>
    private void UpdateRebornOrbitCamera()
    {
        if (_rebornTarget == null)
        {
            ClearReborn();
            return;
        }

        _rebornOrbitTimer += Time.deltaTime;
        float t = Mathf.Clamp01(_rebornOrbitTimer / rebornOrbitDuration);

        // イーズアウトで勢いよく回り込み、終盤でスッと止まる（バレットタイム感）
        float eased = 1f - Mathf.Pow(1f - t, 3f);
        float angle = _rebornOrbitStartAngle + 180f * eased;
        float rad = angle * Mathf.Deg2Rad;

        Vector3 orbitOffset = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad)) * rebornOrbitRadius;
        Vector3 pos = _rebornTarget.position + orbitOffset;
        pos.y = _rebornTarget.position.y + rebornOrbitHeight;

        RebornView.position = pos;

        Vector3 lookAtTarget = _rebornTarget.position + Vector3.up * rebornRoarLookAtHeight;
        RebornView.LookAt(lookAtTarget);
        if (_rebornCamera == null) _smoothedLookAt = lookAtTarget;

        if (t >= 1f)
        {
            ClearReborn();
        }
    }

    /// <summary>
    /// 投げ飛ばした瞬間に呼び出す。pivot（投げたキャラ）を中心に、現在のカメラ位置から
    /// 元のメインカメラ側の範囲内で、pivotの正面寄りへthrowOrbitDuration秒かけて弧を描くように移動する。
    /// throwOrbitFrameBothがONで other を渡した場合は、二人の中間点を中心に回り、二人が収まる距離まで引く。
    /// 呼び出し例（Player.ResolveThrowLaunch内）：fightingCamera.StartThrowOrbit(transform, grabbedTarget.transform, isBackThrow);
    /// </summary>
    /// <param name="pivot">回り込みの基準にするキャラクター（通常は投げた側。「正面」の判定に使う）</param>
    /// <param name="other">投げられた側のキャラクター（nullなら pivot だけを映す）</param>
    /// <param name="isBackThrow">後ろ投げならtrue。飛ぶ方向の予測に使う</param>
    public void StartThrowOrbit(Transform pivot, Transform other, bool isBackThrow = false)
    {
        if (!throwOrbitEnabled || pivot == null)
        {
            Debug.LogWarning("[FightingCameraController] StartThrowOrbit が呼ばれましたが、throwOrbitEnabled がOFFか pivot が null のため実行しません。");
            return;
        }
        Debug.Log("[FightingCameraController] 投げ回り込み開始：" + pivot.name);

        // 現在のカメラ位置を、pivotから見た水平方位・距離・高さとして記録する
        Transform framed = throwOrbitFrameBoth ? other : null;
        Vector3 toCam = transform.position - GetThrowOrbitCenter(pivot, framed);
        Vector3 flat = new Vector3(toCam.x, 0f, toCam.z);
        if (flat.sqrMagnitude < 0.01f)
        {
            // 真上などで方位が定まらない場合は、通常の基準方向（後方）から始める
            flat = -pivot.forward * Mathf.Max(0.5f, _currentDistance);
        }

        float startAngle = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
        float frontAngle = Mathf.Atan2(pivot.forward.x, pivot.forward.z) * Mathf.Rad2Deg;

        // 弧の出発点を「元のメインカメラ側」の範囲（正面から左右 throwOrbitMaxSideAngle 度以内）に収める。
        // 開始時のカメラが何らかの理由で元の側から外れていても、奥側を回らず、必ず元のカメラ側から弧を描く
        float startOffset = Mathf.Clamp(
            Mathf.DeltaAngle(_homeCameraAngle, startAngle),
            -throwOrbitMaxSideAngle,
            throwOrbitMaxSideAngle
        );
        startAngle = _homeCameraAngle + startOffset;

        // 相手が動き出すまでの予測：前投げは正面、後ろ投げは背後へ飛ぶ
        Vector3 flyDir = isBackThrow ? -pivot.forward : pivot.forward;

        _isThrowOrbitMode = true;
        _throwOrbitTarget = pivot;
        _throwOrbitOther = framed;
        _throwOrbitTimer = 0f;
        _throwOrbitHoldTimer = 0f;
        _throwCameraStartTime = Time.unscaledTime;
        _throwOrbitStartAngle = startAngle;
        _throwFlyTarget = other;
        _throwFlyStartPos = other != null ? other.position : Vector3.zero;
        _throwOrbitGoalSweep = GetThrowSweep(startAngle, flyDir);
        _throwOrbitSweep = _throwOrbitGoalSweep;

        _throwOrbitStartRadius = flat.magnitude;
        _throwOrbitEndRadius = throwOrbitRadius > 0f ? throwOrbitRadius : _throwOrbitStartRadius;
        _throwOrbitStartHeight = toCam.y;
        _throwOrbitEndHeight = throwOrbitLowAngle
            ? throwOrbitLowAngleHeight
            : (throwOrbitHeight >= 0f ? throwOrbitHeight : _throwOrbitStartHeight);
    }

    /// <summary>
    /// 飛ぶ方向の側（画面の左右）へカメラが動く回り込み角度を返す。
    /// 行き先は元のカメラ正面から throwOrbitMaxSideAngle 度以内なので、奥側へは回らない。
    /// </summary>
    private float GetThrowSweep(float startAngle, Vector3 flyDir)
    {
        float side = Vector3.Dot(flyDir, GetHomeRight());
        float endOffset = (side >= 0f ? -1f : 1f) * Mathf.Min(Mathf.Abs(throwOrbitAngle), throwOrbitMaxSideAngle);
        return endOffset - Mathf.DeltaAngle(_homeCameraAngle, startAngle);
    }

    /// <summary>元のカメラ位置から見た画面の右方向（水平）</summary>
    private Vector3 GetHomeRight()
    {
        float rad = (_homeCameraAngle - 90f) * Mathf.Deg2Rad;
        return new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
    }

    /// <summary>
    /// 投げのカメラ演出（回り込み → 到着後の停止 → 通常位置へ戻る）の最中ならtrue。
    /// Player側が「この間は入力を受け付けない」判定に使う。
    /// 万一演出が終わらなかった場合に操作不能のままにならないよう、想定時間＋余裕を超えたらfalseを返す。
    /// </summary>
    public bool IsThrowCameraPlaying
    {
        get
        {
            if (!_isThrowOrbitMode && !_isThrowReturnMode) return false;
            float limit = throwOrbitDuration + throwOrbitHoldDuration + throwReturnDuration + 3f;
            return Time.unscaledTime - _throwCameraStartTime <= limit;
        }
    }

    /// <summary>投げ飛ばし回り込み演出を中断し、通常の追従モードへ戻す</summary>
    public void ClearThrowOrbit()
    {
        _isThrowOrbitMode = false;
        _throwOrbitTarget = null;
        _throwOrbitOther = null;
        _velocityPos = Vector3.zero; // 通常追従へ戻った時、SmoothDampの速度が残って跳ねないように
    }

    /// <summary>回り込みの中心。otherがあれば二人の中間点、無ければpivotの位置</summary>
    private static Vector3 GetThrowOrbitCenter(Transform pivot, Transform other)
    {
        if (pivot == null) return other != null ? other.position : Vector3.zero;
        if (other == null) return pivot.position;

        // 水平は中間点。高さは低い方の足元に合わせる（投げられたキャラが宙を飛んでも、カメラの高さ基準が持ち上がらない）
        Vector3 mid = (pivot.position + other.position) * 0.5f;
        mid.y = Mathf.Min(pivot.position.y, other.position.y);
        return mid;
    }

    /// <summary>回り込み終了時に見る高さ（煽りONなら見上げる高さ）</summary>
    private float GetThrowOrbitEndLookHeight()
    {
        return throwOrbitLowAngle ? throwOrbitLowAngleLookAtHeight : throwOrbitLookAtHeight;
    }

    /// <summary>二人を画面に収めるために最低限必要な水平距離。other無しなら0（制限なし）</summary>
    private float GetThrowOrbitRequiredRadius(Transform pivot, Transform other)
    {
        if (pivot == null || other == null) return 0f;
        float halfGap = Vector3.Distance(pivot.position, other.position) * 0.5f;
        return halfGap * throwOrbitFitMultiplier;
    }

    /// <summary>
    /// 投げ飛ばし回り込みの毎フレーム更新処理
    /// </summary>
    private void UpdateThrowOrbitCamera()
    {
        if (_throwOrbitTarget == null)
        {
            ClearThrowOrbit();
            return;
        }

        // 指定の角度の位置に着いたら、throwOrbitHoldDuration 秒だけカメラを止める（位置も向きも触らない）
        if (_throwOrbitTimer >= throwOrbitDuration)
        {
            _throwOrbitHoldTimer += Time.deltaTime;

            // ★追加：停止中もカメラの位置はそのままで、注視点だけ二人の中間点へ追従させる。
            //   （投げられた側が飛んで中間点が動いても、常に画面の中心に捉え続ける。戻りへ移る瞬間も向きが連続する）
            if (throwHoldTrackMidpoint)
            {
                Vector3 holdCenter = GetThrowOrbitCenter(_throwOrbitTarget, _throwOrbitOther);
                Vector3 holdLookAt = holdCenter + Vector3.up * GetThrowOrbitEndLookHeight();
                transform.LookAt(holdLookAt);
                _smoothedLookAt = holdLookAt;
            }

            if (_throwOrbitHoldTimer >= throwOrbitHoldDuration) BeginThrowReturn();
            return;
        }

        _throwOrbitTimer += Time.deltaTime;
        float t = Mathf.Clamp01(_throwOrbitTimer / Mathf.Max(0.0001f, throwOrbitDuration));
        float k = throwOrbitEase ? Mathf.SmoothStep(0f, 1f, t) : t;

        // 相手が左右に0.3m以上動いたら、実際に飛んでいる方向を優先する
        if (_throwFlyTarget != null)
        {
            Vector3 moved = _throwFlyTarget.position - _throwFlyStartPos;
            if (Mathf.Abs(Vector3.Dot(moved, GetHomeRight())) > 0.3f)
            {
                _throwOrbitGoalSweep = GetThrowSweep(_throwOrbitStartAngle, moved);
                _throwFlyTarget = null; // 向きは一度だけ決める（跳ね返りで振り回されないように）
            }
        }
        // 予測と逆だった場合も、カメラが飛ばないように素早く滑らかに切り替える
        _throwOrbitSweep = Mathf.MoveTowards(_throwOrbitSweep, _throwOrbitGoalSweep, 720f * Time.deltaTime);

        float angle = _throwOrbitStartAngle + _throwOrbitSweep * k;
        float rad = angle * Mathf.Deg2Rad;
        float radius = Mathf.Lerp(_throwOrbitStartRadius, _throwOrbitEndRadius, k);
        float height = Mathf.Lerp(_throwOrbitStartHeight, _throwOrbitEndHeight, k);

        // 二人の間隔が開いたら、画面からはみ出さない距離まで引く
        radius = Mathf.Max(radius, GetThrowOrbitRequiredRadius(_throwOrbitTarget, _throwOrbitOther));

        Vector3 pivotPos = GetThrowOrbitCenter(_throwOrbitTarget, _throwOrbitOther);
        transform.position = new Vector3(
            pivotPos.x + Mathf.Sin(rad) * radius,
            pivotPos.y + height,
            pivotPos.z + Mathf.Cos(rad) * radius
        );

        // 煽りONなら、回り込みが進むにつれて注視点が上がり、見上げる角度がついていく
        float lookHeight = Mathf.Lerp(throwOrbitLookAtHeight, GetThrowOrbitEndLookHeight(), k);
        Vector3 lookAtTarget = pivotPos + Vector3.up * lookHeight;
        transform.LookAt(lookAtTarget);

        // 通常追従へ戻った時に注視点が飛ばないよう、内部状態も合わせておく
        _smoothedLookAt = lookAtTarget;

        // 止める時間が0なら、到着した瞬間に戻りへ。そうでなければ次フレームから停止に入る
        if (t >= 1f && throwOrbitHoldDuration <= 0f)
        {
            BeginThrowReturn();
        }
    }

    /// <summary>
    /// 回り込み終了。戻り演出が有効なら、いまのカメラ位置・向きを起点に戻りフェーズへ移る。
    /// </summary>
    private void BeginThrowReturn()
    {
        Vector3 startPos = transform.position;
        Quaternion startRot = transform.rotation;
        Transform pivot = _throwOrbitTarget;
        Transform other = _throwOrbitOther;
        float orbitSweep = _throwOrbitSweep;

        ClearThrowOrbit();

        if (throwReturnDuration <= 0f) return;

        _isThrowReturnMode = true;
        _throwReturnTimer = 0f;
        _throwReturnK = 0f;
        _throwReturnExtra = 0f;
        _throwReturnStartPos = startPos;
        _throwReturnStartRot = startRot;
        _currentLookAtVelocity = Vector3.zero;

        // 来た弧を逆にたどるための起点（行きの終点）を記録する
        _throwReturnPivot = pivot;
        _throwReturnOther = other;
        _throwReturnOrbitSweep = orbitSweep;
        if (pivot != null)
        {
            Vector3 rel = startPos - GetThrowOrbitCenter(pivot, other);
            _throwReturnStartAngle = Mathf.Atan2(rel.x, rel.z) * Mathf.Rad2Deg;
            _throwReturnStartRadius = new Vector2(rel.x, rel.z).magnitude;
            _throwReturnStartHeight = rel.y;
        }
    }

    /// <summary>戻りフェーズを中断し、引き量を元に戻す</summary>
    private void CancelThrowReturn()
    {
        _isThrowReturnMode = false;
        _throwReturnExtra = 0f;
        _throwReturnK = 0f;
        _throwReturnPivot = null;
        _throwReturnOther = null;
    }

    /// <summary>
    /// 戻りフェーズの進行度と引き量を更新する。
    /// 引き量は sin(π・t) で「0 → 最大 → 0」と動くので、離れながら戻り、戻り終わる頃には通常の距離になる。
    /// </summary>
    private void AdvanceThrowReturn()
    {
        _throwReturnTimer += Time.deltaTime;
        float t = Mathf.Clamp01(_throwReturnTimer / Mathf.Max(0.0001f, throwReturnDuration));

        _throwReturnK = Mathf.SmoothStep(0f, 1f, t);
        _throwReturnExtra = throwReturnPullBackDistance * Mathf.Sin(t * Mathf.PI);
    }

    /// <summary>
    /// 戻りフェーズの位置・回転を反映する。目標（通常の追従位置）はキャラの動きに合わせて毎フレーム変わるので、
    /// 開始位置から「いまの目標位置」へ補間する。
    /// </summary>
    private void ApplyThrowReturn(Vector3 desiredCameraPos)
    {
        float k = _throwReturnK;

        if (throwReturnOrbit && _throwReturnPivot != null)
        {
            ApplyThrowReturnOrbit(desiredCameraPos, k);
        }
        else
        {
            transform.position = ClampToCameraBounds(
                Vector3.Lerp(_throwReturnStartPos, desiredCameraPos, k)
            );

            Quaternion targetRot = lockRotation
                ? GetEffectiveLockedRotation()
                : Quaternion.LookRotation(_smoothedLookAt - transform.position, Vector3.up);
            transform.rotation = Quaternion.Slerp(_throwReturnStartRot, targetRot, k);
        }

        if (_throwReturnTimer >= throwReturnDuration)
        {
            // 通常追従へ引き継ぐ（SmoothDampの速度が残って跳ねないように）
            CancelThrowReturn();
            _velocityPos = Vector3.zero;
        }
    }

    /// <summary>
    /// 戻りフェーズを「来た軌跡の逆再生」として実行する。
    /// 行きで回った角度を逆向きにたどって、行きの出発点の方位へ戻る。
    /// 距離・高さは通常の追従位置へ補間する。
    /// 行きの出発点と、いまの通常追従位置の方位がずれていた場合（キャラが動いた等）は、そのずれを戻りの間にならして吸収する。
    /// </summary>
    private void ApplyThrowReturnOrbit(Vector3 desiredCameraPos, float k)
    {
        Vector3 pivotPos = GetThrowOrbitCenter(_throwReturnPivot, _throwReturnOther);

        // 戻り先（通常の追従位置）を、中心から見た方位・距離・高さで表す
        Vector3 relTarget = desiredCameraPos - pivotPos;
        float targetAngle = Mathf.Atan2(relTarget.x, relTarget.z) * Mathf.Rad2Deg;
        float targetRadius = new Vector2(relTarget.x, relTarget.z).magnitude;
        float targetHeight = relTarget.y;

        // 行きの出発点の方位。戻りは、行きの終点（_throwReturnStartAngle）からここへ逆向きに戻る
        float originAngle = _throwReturnStartAngle - _throwReturnOrbitSweep;
        float drift = Mathf.DeltaAngle(originAngle, targetAngle);

        float angle = _throwReturnStartAngle - _throwReturnOrbitSweep * k + drift * k;
        float rad = angle * Mathf.Deg2Rad;
        float radius = Mathf.Lerp(_throwReturnStartRadius, targetRadius, k);
        float height = Mathf.Lerp(_throwReturnStartHeight, targetHeight, k);

        // 戻り始めも二人が収まる距離を保ち、戻るにつれて通常カメラの距離へ明け渡す
        radius = Mathf.Max(radius, GetThrowOrbitRequiredRadius(_throwReturnPivot, _throwReturnOther) * (1f - k));

        Vector3 pos = new Vector3(
            pivotPos.x + Mathf.Sin(rad) * radius,
            pivotPos.y + height,
            pivotPos.z + Mathf.Cos(rad) * radius
        );
        transform.position = ClampToCameraBounds(pos);

        // 向き：最初はpivotを見続け、終盤にかけて通常の追従カメラの向きへ移行する
        Vector3 pivotLook = pivotPos + Vector3.up * GetThrowOrbitEndLookHeight();
        Vector3 lookPoint = Vector3.Lerp(pivotLook, _smoothedLookAt, k);
        Vector3 toLook = lookPoint - transform.position;
        Quaternion lookRot = toLook.sqrMagnitude > 0.0001f
            ? Quaternion.LookRotation(toLook, Vector3.up)
            : transform.rotation;

        Quaternion followRot = lockRotation
            ? GetEffectiveLockedRotation()
            : Quaternion.LookRotation(_smoothedLookAt - transform.position, Vector3.up);

        transform.rotation = Quaternion.Slerp(lookRot, followRot, k);
    }

    /// <summary>
    /// 勝敗決定時に呼び出す。指定したキャラクターにカメラをズームさせる
    /// （GameMNG等、勝敗を管理するスクリプトから呼び出す想定）
    /// </summary>
    public void FocusOnTarget(Transform target)
    {
        if (target == null) return;

        _isFocusMode = true;
        _focusTarget = target;
    }

    /// <summary>
    /// フォーカス演出を終了し、通常の追従モードへ戻す
    /// （リマッチやシーン遷移前のリセット等で使用）
    /// </summary>
    public void ClearFocus()
    {
        _isFocusMode = false;
        _focusTarget = null;
    }

    /// <summary>
    /// キャラクター出現時に呼び出して追従対象に追加する
    /// </summary>
    public void RegisterTarget(Transform t)
    {
        if (t != null && !targets.Contains(t))
        {
            targets.Add(t);
        }
    }

    /// <summary>
    /// キャラクター退場（撃破・リタイア等）時に呼び出して追従対象から除外する
    /// </summary>
    public void UnregisterTarget(Transform t)
    {
        if (targets.Contains(t))
        {
            targets.Remove(t);
        }

        if (t != null)
        {
            _groundY.Remove(t);
            _manualJumpers.Remove(t);
        }
    }

    /// <summary>
    /// ズーム固定のON/OFFを切り替える（CPU戦限定で固定したい場合に使う）。
    /// CPU戦の開始時：SetFixedZoom(true) / 1v1の開始時：SetFixedZoom(false)
    /// 距離を変えたいときは distance も渡す（省略時はインスペクターの fixedZoomDistance のまま）。
    /// </summary>
    public void SetFixedZoom(bool enabled, float distance = -1f)
    {
        fixedZoomEnabled = enabled;
        if (distance > 0f) fixedZoomDistance = distance;
    }

    /// <summary>
    /// 1v1・CPU戦どちらでも使える「対戦する2人をカメラに映す」ための登録メソッド。
    /// 現在の追従対象をいったん空にして、プレイヤーとエネミー（相手）だけを登録し直す。
    /// 試合開始時（キャラ生成後）やリマッチ時に、GameMNG等から1回呼べばOK。
    /// 例）cameraController.SetVersusTargets(playerTransform, cpuTransform);
    /// </summary>
    public void SetVersusTargets(Transform player, Transform enemy)
    {
        targets.Clear();
        _groundY.Clear();
        _manualJumpers.Clear();

        RegisterTarget(player);
        RegisterTarget(enemy);

        // タグ自動登録が後から同じキャラを重複登録しないよう記録しておく
        if (player != null) _autoRegisteredOnce.Add(player);
        if (enemy != null) _autoRegisteredOnce.Add(enemy);
    }

    /// <summary>
    /// 自動登録の記録をリセットする（リマッチ等で、撃破済みだったキャラを再び自動登録の対象に戻したいとき用）
    /// </summary>
    public void ResetAutoRegisterHistory()
    {
        _autoRegisteredOnce.Clear();
        _autoRegisterTimer = 0f;
    }

    /// <summary>
    /// autoRegisterByTagがONのとき、一定間隔でプレイヤー／エネミーのタグを持つオブジェクトを探して登録する
    /// </summary>
    private void AutoRegisterTick()
    {
        if (!autoRegisterByTag) return;

        _autoRegisterTimer -= Time.unscaledDeltaTime;
        if (_autoRegisterTimer > 0f) return;
        _autoRegisterTimer = Mathf.Max(0.1f, autoRegisterInterval);

        AutoRegisterWithTag(autoRegisterPlayerTag);
        AutoRegisterWithTag(autoRegisterEnemyTag);
    }

    private void AutoRegisterWithTag(string tagName)
    {
        if (string.IsNullOrEmpty(tagName)) return;

        GameObject[] found;
        try
        {
            found = GameObject.FindGameObjectsWithTag(tagName);
        }
        catch (UnityException)
        {
            // Tag Managerに存在しないタグ名を指定した場合に発生する
            Debug.LogWarning("[FightingCameraController] タグ '" + tagName + "' が定義されていないため、自動登録をOFFにしました。");
            autoRegisterByTag = false;
            return;
        }

        foreach (var go in found)
        {
            if (go == null) continue;

            Transform t = go.transform;
            if (_autoRegisteredOnce.Contains(t)) continue; // 撃破後に再登録されるのを防ぐ

            _autoRegisteredOnce.Add(t);
            RegisterTarget(t);
        }
    }

    // デバッグ用：シーンビューに中心点と広がり範囲を可視化
    private void OnDrawGizmosSelected()
    {
        // カメラの移動可能範囲を箱状に可視化
        if (cameraBoundsEnabled)
        {
            Gizmos.color = Color.cyan;
            Vector3 boundsCenter = (cameraBoundsMin + cameraBoundsMax) * 0.5f;
            Vector3 size = cameraBoundsMax - cameraBoundsMin;
            Gizmos.DrawWireCube(boundsCenter, size);
        }

        if (targets == null || targets.Count == 0) return;

        Vector3 center = CalculateCenterPoint();

        Gizmos.color = Color.red;
        Gizmos.DrawSphere(center, 0.3f);

        Gizmos.color = Color.yellow;
        foreach (var t in targets)
        {
            if (t == null) continue;
            Gizmos.DrawLine(center, t.position);
        }
    }
}
