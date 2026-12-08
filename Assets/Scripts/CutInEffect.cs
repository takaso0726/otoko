using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 必殺技のカットイン演出。
///   1) 背景  : P1は左上→右下 / P2は右上→左下 に向かって表示されていき、最後に右下（P2は左下）が表示される
///   2) キャラ: 背景を表示し終えたあと、P1は左→右 / P2は右→左 に表示されていく
///   3) キャラ画像が右端（P2は左端）まで表示し終わったら、背景・キャラ画像をすべて非表示にして終了
///      （それまで2つの画像は表示したまま）。終了時にonFinishedが呼ばれるので、そこで技を放つ。
/// 画像の位置・大きさは、シーン上のRectTransformで決める（このスクリプトは動かさない）。
/// </summary>
public class CutInEffect : MonoBehaviour
{
    /// <summary>キャラクター1体分のカットイン用キャラ画像（P1用／P2用）</summary>
    [Serializable]
    public class CharacterCutIn
    {
        [Tooltip("キャラクターの識別名。PlayerのCut In Character Id（空ならプレハブ名）と一致させる。大文字小文字は区別しない")]
        public string characterId;
        [Tooltip("このキャラをP1が使う時のキャラ画像")]
        public Sprite spriteP1;
        [Tooltip("このキャラをP2が使う時のキャラ画像。未設定ならP1用を使う（その場合は左右反転が適用される）")]
        public Sprite spriteP2;
    }

    [Header("UI参照（位置・大きさはシーン上のRectTransformで決める）")]
    [Tooltip("カットイン全体の親（フルスクリーンのRectTransform）")]
    [SerializeField] private RectTransform cutInRoot;
    [Tooltip("後ろのカットイン背景")]
    [SerializeField] private Image backgroundImage;
    [Tooltip("手前のキャラクター画像")]
    [SerializeField] private Image characterImage;

    [Header("キャラクターごと・P1／P2ごとのキャラ画像（キャラ数ぶん追加する。例：5キャラ×P1/P2＝10枚）")]
    [SerializeField] private List<CharacterCutIn> characterCutIns = new List<CharacterCutIn>();

    [Header("P1／P2で再生する画像を分ける（キャラ別の設定が無い時は、ここの画像を使う。未設定ならImageに設定済みの画像）")]
    [Tooltip("P1の時に使う背景画像")]
    [SerializeField] private Sprite bgSpriteP1;
    [Tooltip("P2の時に使う背景画像。未設定ならP1と同じ画像を使う（その場合は下の左右反転が適用される）")]
    [SerializeField] private Sprite bgSpriteP2;
    [Tooltip("P1の時に使うキャラ画像（Playの引数でキャラ画像を渡した場合は、そちらが優先される）")]
    [SerializeField] private Sprite characterSpriteP1;
    [Tooltip("P2の時に使うキャラ画像。未設定ならP1と同じ画像を使う（その場合は下の左右反転が適用される）")]
    [SerializeField] private Sprite characterSpriteP2;

    [Header("再生順")]
    [Tooltip("ON：背景とキャラ画像を同時に表示し始める。OFF：背景を表示し終えてから、キャラ画像を表示する（順番に再生）")]
    [SerializeField] private bool playSimultaneously = false;

    [Header("背景の表示（P1：左上→右下 / P2：右上→左下 に表示されていく）")]
    [Tooltip("背景が全部表示されるまでの時間（秒）")]
    [SerializeField] private float bgRevealDuration = 0.4f;
    [SerializeField] private AnimationCurve bgCurve = AnimationCurve.Linear(0, 0, 1, 1);
    [Tooltip("表示が進む向き（P1基準・画面上の向き）。(1,-1)で左上→右下。P2はXが自動で反転する")]
    [SerializeField] private Vector2 bgRevealDirection = new Vector2(1f, -1f);
    [Tooltip("P2の時に背景画像を左右反転する（P2専用の背景画像を設定した場合は反転しない）")]
    [SerializeField] private bool flipBackgroundForP2 = true;

    [Header("キャラ画像の表示（P1：左→右 / P2：右→左 に表示されていく）")]
    [Tooltip("キャラ画像の表示を始めるまでの待ち時間（秒）。順番に再生（同時再生OFF）：背景を表示し終えてから。同時再生ON：演出の開始から。0なら待たない")]
    [SerializeField] private float characterDelay = 0f;
    [Tooltip("キャラ画像が表示されていく速度（ピクセル/秒）。画像の幅を、この速度で表示し切る")]
    [SerializeField] private float characterSpeed = 2000f;
    [Tooltip("P2の時にキャラ画像を左右反転する（P2専用のキャラ画像を使う場合は反転しない）")]
    [SerializeField] private bool flipCharacterForP2 = true;
    [Tooltip("画像設定時にネイティブサイズへ合わせる")]
    [SerializeField] private bool useNativeSize = false;

    [Header("その他")]
    [Tooltip("ヒットストップ等でTime.timeScaleが0でも再生する")]
    [SerializeField] private bool useUnscaledTime = true;

    private CanvasGroup canvasGroup;
    private UIDirectionalReveal bgReveal;
    private UIDirectionalReveal charReveal;
    private Coroutine playRoutine;
    private Action pendingOnFinished; // 終了時に必ず1回だけ呼ぶコールバック
    private Sprite defaultBgSprite;        // Imageに元々設定されていた画像（P1/P2別の設定が無い時に使う）
    private Sprite defaultCharacterSprite;

    public bool IsPlaying { get; private set; }

    private void Awake()
    {
        if (cutInRoot == null) cutInRoot = transform as RectTransform;
        canvasGroup = cutInRoot.GetComponent<CanvasGroup>();
        if (canvasGroup == null) canvasGroup = cutInRoot.gameObject.AddComponent<CanvasGroup>();

        defaultBgSprite = backgroundImage.sprite;
        defaultCharacterSprite = characterImage.sprite;

        bgReveal = GetOrAddReveal(backgroundImage);
        charReveal = GetOrAddReveal(characterImage);

        // SetActive(false)だと、このスクリプトをCutInRootにアタッチした場合に
        // コルーチンが動かなくなるため、CanvasGroupで非表示にする。
        SetVisible(false);
    }

    private static UIDirectionalReveal GetOrAddReveal(Image image)
    {
        UIDirectionalReveal reveal = image.GetComponent<UIDirectionalReveal>();
        if (reveal == null) reveal = image.gameObject.AddComponent<UIDirectionalReveal>();
        return reveal;
    }

    private void SetVisible(bool visible)
    {
        canvasGroup.alpha = visible ? 1f : 0f;
        canvasGroup.blocksRaycasts = false;
        canvasGroup.interactable = false;
    }

    private float DeltaTime()
    {
        return useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
    }

    /// <summary>
    /// カットイン再生。playerNumberは1か2、characterIdでキャラ別画像（リスト）を選ぶ。
    /// characterSpriteを渡した場合は、それが最優先で使われる。
    /// onFinishedは、2つの画像を表示し終えて非表示にした時（＝技を放つタイミング）に必ず1回だけ呼ばれる。
    /// </summary>
    public void Play(int playerNumber, string characterId = null, Sprite characterSprite = null, Action onFinished = null)
    {
        if (playRoutine != null)
        {
            StopCoroutine(playRoutine);
            FinishNow(); // 前回分の終了処理（コールバック）を先に済ませる
        }
        pendingOnFinished = onFinished;
        playRoutine = StartCoroutine(PlayRoutine(playerNumber, characterId, characterSprite));
    }

    // 終了処理。すべて非表示にして、onFinishedを必ず1回だけ呼ぶ（正常終了・上書き再生・無効化のどの場合でも）。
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

    // characterIdに一致するキャラ別設定を探す（無ければnull）
    private CharacterCutIn FindCharacterCutIn(string characterId)
    {
        if (string.IsNullOrWhiteSpace(characterId)) return null;
        string key = characterId.Trim();
        foreach (CharacterCutIn entry in characterCutIns)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.characterId)) continue;
            if (string.Equals(entry.characterId.Trim(), key, StringComparison.OrdinalIgnoreCase)) return entry;
        }
        return null;
    }

    private IEnumerator PlayRoutine(int playerNumber, string characterId, Sprite characterSprite)
    {
        IsPlaying = true;
        bool isP2 = (playerNumber == 2);
        float dir = isP2 ? -1f : 1f; // P2はX方向を反転

        // 画像セット
        //  背景  ：P1/P2別の設定 ＞ Imageに元々設定されていた画像
        //  キャラ：Playの引数 ＞ キャラ別リスト（P1/P2） ＞ P1/P2別の共通設定 ＞ Imageに元々設定されていた画像
        Sprite bgSprite = isP2 ? (bgSpriteP2 != null ? bgSpriteP2 : bgSpriteP1) : bgSpriteP1;
        backgroundImage.sprite = bgSprite != null ? bgSprite : defaultBgSprite;

        CharacterCutIn entry = FindCharacterCutIn(characterId);
        if (entry == null && !string.IsNullOrWhiteSpace(characterId))
        {
            Debug.LogWarning($"[CutInEffect] キャラ別画像の設定が見つかりません（識別名='{characterId}'）。" +
                             "Playerの「Cut In Character Id」を設定するか、リストの識別名を合わせてください。共通の画像で再生します。", this);
        }

        Sprite entryChar = null;
        if (entry != null) entryChar = isP2 ? (entry.spriteP2 != null ? entry.spriteP2 : entry.spriteP1) : entry.spriteP1;
        Sprite commonChar = isP2 ? (characterSpriteP2 != null ? characterSpriteP2 : characterSpriteP1) : characterSpriteP1;

        Sprite charSprite = characterSprite != null ? characterSprite : (entryChar != null ? entryChar : commonChar);
        characterImage.sprite = charSprite != null ? charSprite : defaultCharacterSprite;
        if (useNativeSize) characterImage.SetNativeSize();

        // P2専用の画像を使う時は反転しない（P1と共通の画像をP2で使う時だけ、左右反転を適用する）
        bool bgDedicatedP2 = isP2 && bgSpriteP2 != null;
        bool charDedicatedP2 = isP2 && (characterSprite != null
                                        || (entry != null && entry.spriteP2 != null)
                                        || (entryChar == null && characterSpriteP2 != null));
        bool flipBg = flipBackgroundForP2 && isP2 && !bgDedicatedP2;
        bool flipChar = flipCharacterForP2 && isP2 && !charDedicatedP2;
        backgroundImage.rectTransform.localScale = new Vector3(flipBg ? -1f : 1f, 1f, 1f);
        characterImage.rectTransform.localScale = new Vector3(flipChar ? -1f : 1f, 1f, 1f);

        // 表示の向き（画面上の向き）。P1：背景は左上→右下 / キャラは左→右、P2はその逆
        bgReveal.Direction = new Vector2(bgRevealDirection.x * dir, bgRevealDirection.y);
        charReveal.Direction = new Vector2(dir, 0f);

        // 初期状態：どちらもまだ何も表示されていない
        bgReveal.Progress = 0f;
        charReveal.Progress = 0f;
        SetVisible(true);

        // 背景の表示時間、キャラ画像の表示時間、キャラ画像の表示開始時刻を求める
        float bgDur = Mathf.Max(bgRevealDuration, 0.01f);
        float width = Mathf.Abs(characterImage.rectTransform.rect.width * characterImage.rectTransform.localScale.x);
        float charTime = Mathf.Max(width / Mathf.Max(characterSpeed, 0.01f), 0.01f);
        // 順番：背景を表示し終えてから（＋待ち時間）／同時：演出の開始から（＋待ち時間）
        float charStart = playSimultaneously ? characterDelay : bgDur + characterDelay;
        float totalTime = Mathf.Max(bgDur, charStart + charTime);

        // 1) 背景を、左上（P2は右上）から右下（P2は左下）へ向かって表示していく
        // 2) キャラ画像を、左から右（P2は右から左）へ表示していく（速度はcharacterSpeed）
        //    順番に再生する場合は、背景を表示し終えてからキャラ画像が表示され始める。
        //    背景が表示し終わるまで、またキャラ画像が表示し終わるまでは、表示したままにする。
        float t = 0f;
        while (t < totalTime)
        {
            t += DeltaTime();
            bgReveal.Progress = bgCurve.Evaluate(Mathf.Clamp01(t / bgDur));
            charReveal.Progress = Mathf.Clamp01((t - charStart) / charTime);
            yield return null;
        }
        bgReveal.Progress = 1f;   // 最後に右下（P2は左下）まで表示し切る
        charReveal.Progress = 1f; // 右端（P2は左端）まで表示し切る

        // 3) 2つの画像を表示し終えたので、すべて非表示にして終了（→ onFinishedで技を放つ）
        FinishNow();
    }

    // Inspectorの右上「︙」からテスト再生できます（再生モード中のみ）
    [ContextMenu("テスト再生 P1")] private void TestP1() { if (Application.isPlaying) Play(1); }
    [ContextMenu("テスト再生 P2")] private void TestP2() { if (Application.isPlaying) Play(2); }
}
