using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 必殺技のカットイン演出。
/// 背景 : P1は左上→右下 / P2は右上→左下 に流れる
/// キャラ: 背景の手前に、P1は左→右 / P2は右→左 に流れる
/// </summary>
public class CutInEffect : MonoBehaviour
{
    [Header("UI参照")]
    [Tooltip("カットイン全体の親（フルスクリーンのRectTransform。RectMask2D推奨）")]
    [SerializeField] private RectTransform cutInRoot;
    [Tooltip("後ろのカットイン背景")]
    [SerializeField] private Image backgroundImage;
    [Tooltip("手前のキャラクター画像")]
    [SerializeField] private Image characterImage;

    [Header("背景の流れ（P1基準。P2はX座標が自動で反転）")]
    [Tooltip("開始位置（P1：左上）")]
    [SerializeField] private Vector2 bgStartPos = new Vector2(-1400f, 700f);
    [Tooltip("終了位置（P1：右下）")]
    [SerializeField] private Vector2 bgEndPos = new Vector2(1400f, -700f);
    [Tooltip("背景が流れ切るまでの時間（秒）")]
    [SerializeField] private float bgDuration = 1.2f;
    [SerializeField] private AnimationCurve bgCurve = AnimationCurve.Linear(0, 0, 1, 1);
    [Tooltip("P2の時に背景画像を左右反転する")]
    [SerializeField] private bool flipBackgroundForP2 = true;

    [Header("キャラ画像の演出")]
    [Tooltip("演出開始から、キャラ画像を出すまでの時間（秒）")]
    [SerializeField] private float characterDelay = 0.2f;
    [Tooltip("キャラ画像が流れる速度（ピクセル/秒）")]
    [SerializeField] private float characterSpeed = 1500f;
    [Tooltip("開始X位置（P1：左側）")]
    [SerializeField] private float characterStartX = -1200f;
    [Tooltip("終了X位置（P1：右側）")]
    [SerializeField] private float characterEndX = 1200f;
    [Tooltip("キャラ画像のY位置")]
    [SerializeField] private float characterY = 0f;
    [Tooltip("P2の時にキャラ画像を左右反転する")]
    [SerializeField] private bool flipCharacterForP2 = true;
    [Tooltip("画像設定時にネイティブサイズへ合わせる")]
    [SerializeField] private bool useNativeSize = false;

    [Header("その他")]
    [Tooltip("終了時のフェードアウト時間（秒）")]
    [SerializeField] private float fadeOutTime = 0.15f;
    [Tooltip("ヒットストップ等でTime.timeScaleが0でも再生する")]
    [SerializeField] private bool useUnscaledTime = true;

    private CanvasGroup canvasGroup;
    private Coroutine playRoutine;
    private Action pendingOnFinished; // 終了時に必ず1回だけ呼ぶコールバック

    public bool IsPlaying { get; private set; }

    private void Awake()
    {
        if (cutInRoot == null) cutInRoot = transform as RectTransform;
        canvasGroup = cutInRoot.GetComponent<CanvasGroup>();
        if (canvasGroup == null) canvasGroup = cutInRoot.gameObject.AddComponent<CanvasGroup>();

        // SetActive(false)だと、このスクリプトをCutInRootにアタッチした場合に
        // コルーチンが動かなくなるため、CanvasGroupで非表示にする。
        SetVisible(false);
    }

    private void SetVisible(bool visible)
    {
        canvasGroup.alpha = visible ? 1f : 0f;
        canvasGroup.blocksRaycasts = false;
        canvasGroup.interactable = false;
    }

    /// <summary>カットイン再生。playerNumberは1か2、spriteを渡すとキャラ画像を差し替える</summary>
    public void Play(int playerNumber, Sprite characterSprite = null, Action onFinished = null)
    {
        if (playRoutine != null)
        {
            StopCoroutine(playRoutine);
            FinishNow(); // 前回分の終了処理（コールバック）を先に済ませる
        }
        pendingOnFinished = onFinished;
        playRoutine = StartCoroutine(PlayRoutine(playerNumber, characterSprite));
    }

    // 終了処理。onFinishedは、正常終了・上書き再生・無効化のどの場合でも必ず1回だけ呼ばれる。
    private void FinishNow()
    {
        SetVisible(false);
        IsPlaying = false;
        playRoutine = null;
        Action callback = pendingOnFinished;
        pendingOnFinished = null;
        callback?.Invoke();
    }

    private void OnDisable()
    {
        if (!IsPlaying) return;
        if (playRoutine != null) StopCoroutine(playRoutine);
        FinishNow();
    }

    private IEnumerator PlayRoutine(int playerNumber, Sprite characterSprite)
    {
        IsPlaying = true;
        float dir = (playerNumber == 2) ? -1f : 1f; // P2はX方向を反転

        // 画像セット
        if (characterSprite != null)
        {
            characterImage.sprite = characterSprite;
            if (useNativeSize) characterImage.SetNativeSize();
        }

        bool flipBg = flipBackgroundForP2 && playerNumber == 2;
        bool flipChar = flipCharacterForP2 && playerNumber == 2;
        backgroundImage.rectTransform.localScale = new Vector3(flipBg ? -1f : 1f, 1f, 1f);
        characterImage.rectTransform.localScale = new Vector3(flipChar ? -1f : 1f, 1f, 1f);

        // 座標
        Vector2 bgStart = new Vector2(bgStartPos.x * dir, bgStartPos.y);
        Vector2 bgEnd = new Vector2(bgEndPos.x * dir, bgEndPos.y);
        Vector2 chStart = new Vector2(characterStartX * dir, characterY);
        Vector2 chEnd = new Vector2(characterEndX * dir, characterY);

        float charDistance = Mathf.Abs(chEnd.x - chStart.x);
        float charMoveTime = charDistance / Mathf.Max(characterSpeed, 0.01f);
        float totalTime = Mathf.Max(bgDuration, characterDelay + charMoveTime);

        // 初期状態
        backgroundImage.rectTransform.anchoredPosition = bgStart;
        characterImage.rectTransform.anchoredPosition = chStart;
        characterImage.enabled = false; // 出現タイミングまで非表示
        SetVisible(true);

        float t = 0f;
        while (t < totalTime)
        {
            t += useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;

            // 背景
            float bgP = bgCurve.Evaluate(Mathf.Clamp01(t / Mathf.Max(bgDuration, 0.01f)));
            backgroundImage.rectTransform.anchoredPosition = Vector2.LerpUnclamped(bgStart, bgEnd, bgP);

            // キャラ（出現タイミング後に等速で流れる）
            if (t >= characterDelay)
            {
                characterImage.enabled = true;
                float chP = Mathf.Clamp01((t - characterDelay) / Mathf.Max(charMoveTime, 0.01f));
                characterImage.rectTransform.anchoredPosition = Vector2.Lerp(chStart, chEnd, chP);
            }
            yield return null;
        }

        // フェードアウト
        float f = 0f;
        while (f < fadeOutTime)
        {
            f += useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
            canvasGroup.alpha = 1f - Mathf.Clamp01(f / fadeOutTime);
            yield return null;
        }

        FinishNow();
    }

    // Inspectorの右上「︙」からテスト再生できます（再生モード中のみ）
    [ContextMenu("テスト再生 P1")] private void TestP1() { if (Application.isPlaying) Play(1); }
    [ContextMenu("テスト再生 P2")] private void TestP2() { if (Application.isPlaying) Play(2); }
}
