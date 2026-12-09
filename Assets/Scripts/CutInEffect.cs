using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;

/// <summary>
/// 必殺技のカットイン演出。P1用とP2用で、Image・画像・表示の向きを別々に持つ。
///   1) 背景  : P1は左上→右下 / P2は右上→左下 に向かって表示されていく
///   2) キャラ: 背景を表示し終えたあと、P1は左→右 / P2は右→左 に表示されていく
///   3) キャラ画像が表示し終わったら、背景・キャラ画像をすべて非表示にして終了。終了時にonFinishedが呼ばれる。
/// 画像の位置・大きさは、シーン上のRectTransformで決める（このスクリプトは動かさない）。
///
/// ・P2用のImageを設定しない場合は、P1用のImageを共有する（P2の時だけ左右反転して使う）。
/// ・画像が1枚も決まらなかったImageは、白い矩形にならないよう非表示にする。
/// </summary>
public class CutInEffect : MonoBehaviour
{
    /// <summary>キャラクター1体分のカットイン用キャラ画像（P1用／P2用）</summary>
    [Serializable]
    public class CharacterCutIn
    {
        [Tooltip("キャラクターの識別名。PlayerのCut In Character Id（空ならプレハブ名）と一致させる。大文字小文字・「(Clone)」は無視する")]
        public string characterId;
        [Tooltip("このキャラをP1が使う時のキャラ画像")]
        public Sprite spriteP1;
        [Tooltip("このキャラをP2が使う時のキャラ画像。未設定ならP1用を使う（その場合は左右反転が適用される）")]
        public Sprite spriteP2;
    }

    [Header("共通のUI参照")]
    [Tooltip("カットイン全体の親（フルスクリーンのRectTransform）")]
    [SerializeField] private RectTransform cutInRoot;

    [Header("P1用のUI（位置・大きさはシーン上のRectTransformで決める）")]
    [FormerlySerializedAs("backgroundImage")]
    [Tooltip("P1の背景Image")]
    [SerializeField] private Image backgroundImageP1;
    [FormerlySerializedAs("characterImage")]
    [Tooltip("P1のキャラクターImage")]
    [SerializeField] private Image characterImageP1;

    [Header("P2用のUI（未設定ならP1用のImageを共有して左右反転で使う）")]
    [Tooltip("P2の背景Image。P1と位置・大きさを分けたい時に別のImageを設定する")]
    [SerializeField] private Image backgroundImageP2;
    [Tooltip("P2のキャラクターImage。P1と位置・大きさを分けたい時に別のImageを設定する")]
    [SerializeField] private Image characterImageP2;

    [Header("キャラクターごと・P1／P2ごとのキャラ画像（キャラ数ぶん追加する。例：5キャラ×P1/P2＝10枚）")]
    [SerializeField] private List<CharacterCutIn> characterCutIns = new List<CharacterCutIn>();

    [Header("P1／P2の共通画像（キャラ別の設定が無い時に使う。未設定ならImageに設定済みの画像）")]
    [Tooltip("P1の背景画像")]
    [SerializeField] private Sprite bgSpriteP1;
    [Tooltip("P2の背景画像。未設定ならP1と同じ画像を使う（その場合は左右反転が適用される）")]
    [SerializeField] private Sprite bgSpriteP2;
    [Tooltip("P1のキャラ画像（Playの引数でキャラ画像を渡した場合は、そちらが優先される）")]
    [SerializeField] private Sprite characterSpriteP1;
    [Tooltip("P2のキャラ画像。未設定ならP1と同じ画像を使う（その場合は左右反転が適用される）")]
    [SerializeField] private Sprite characterSpriteP2;

    [Header("再生順")]
    [Tooltip("ON：背景とキャラ画像を同時に表示し始める。OFF：背景を表示し終えてから、キャラ画像を表示する（順番に再生）")]
    [SerializeField] private bool playSimultaneously = false;

    [Header("背景の表示")]
    [Tooltip("背景が全部表示されるまでの時間（秒）")]
    [SerializeField] private float bgRevealDuration = 0.4f;
    [SerializeField] private AnimationCurve bgCurve = AnimationCurve.Linear(0, 0, 1, 1);
    [FormerlySerializedAs("bgRevealDirection")]
    [Tooltip("P1の背景が表示されていく向き（画面上の向き）。(1,-1)で左上→右下")]
    [SerializeField] private Vector2 bgRevealDirectionP1 = new Vector2(1f, -1f);
    [Tooltip("P2の背景が表示されていく向き（画面上の向き）。(-1,-1)で右上→左下")]
    [SerializeField] private Vector2 bgRevealDirectionP2 = new Vector2(-1f, -1f);
    [Tooltip("P2の背景をP1と共通の画像で表示する時に左右反転する（P2専用の背景画像がある場合は反転しない）")]
    [SerializeField] private bool flipBackgroundForP2 = true;

    [Header("キャラ画像の表示")]
    [Tooltip("キャラ画像の表示を始めるまでの待ち時間（秒）。順番に再生：背景を表示し終えてから。同時再生：演出の開始から")]
    [SerializeField] private float characterDelay = 0f;
    [Tooltip("キャラ画像が表示されていく速度（ピクセル/秒）。画像の幅を、この速度で表示し切る")]
    [SerializeField] private float characterSpeed = 2000f;
    [Tooltip("P1のキャラ画像が表示されていく向き。(1,0)で左→右")]
    [SerializeField] private Vector2 characterRevealDirectionP1 = new Vector2(1f, 0f);
    [Tooltip("P2のキャラ画像が表示されていく向き。(-1,0)で右→左")]
    [SerializeField] private Vector2 characterRevealDirectionP2 = new Vector2(-1f, 0f);
    [Tooltip("P2のキャラ画像をP1と共通の画像で表示する時に左右反転する（P2専用のキャラ画像を使う場合は反転しない）")]
    [SerializeField] private bool flipCharacterForP2 = true;
    [Tooltip("画像設定時にネイティブサイズへ合わせる")]
    [SerializeField] private bool useNativeSize = false;

    [Header("その他")]
    [Tooltip("ヒットストップ等でTime.timeScaleが0でも再生する")]
    [SerializeField] private bool useUnscaledTime = true;
    [Tooltip("カットイン（背景・キャラ画像を含む）を、UIの表示順で必ず一番前にする")]
    [SerializeField] private bool alwaysOnTop = true;
    [Tooltip("一番前にする時のSorting Order。他のCanvasより大きい値にする（最大32767）")]
    [SerializeField] private int frontSortingOrder = 32767;
    [Tooltip("再生時に、選ばれた画像などをConsoleに出す（画像が出ない時の確認用）")]
    [SerializeField] private bool debugLog = true;

    private CanvasGroup canvasGroup;
    private Coroutine playRoutine;
    private Action pendingOnFinished; // 終了時に必ず1回だけ呼ぶコールバック

    // 実際に使うImage（P2用が未設定ならP1用と同じもの）
    private Image bgImgP1, charImgP1, bgImgP2, charImgP2;
    private UIDirectionalReveal bgRevealP1, charRevealP1, bgRevealP2, charRevealP2;
    // Imageに元々設定されていた画像
    private Sprite defBgP1, defCharP1, defBgP2, defCharP2;

    public bool IsPlaying { get; private set; }

    private void Awake()
    {
        if (cutInRoot == null) cutInRoot = transform as RectTransform;
        canvasGroup = cutInRoot.GetComponent<CanvasGroup>();
        if (canvasGroup == null) canvasGroup = cutInRoot.gameObject.AddComponent<CanvasGroup>();

        SetupSorting();

        if (backgroundImageP1 == null || characterImageP1 == null)
        {
            Debug.LogError("[CutInEffect] P1用のBackground Image / Character Imageが設定されていません。", this);
            enabled = false;
            return;
        }

        bgImgP1 = backgroundImageP1;
        charImgP1 = characterImageP1;
        bgImgP2 = backgroundImageP2 != null ? backgroundImageP2 : backgroundImageP1;
        charImgP2 = characterImageP2 != null ? characterImageP2 : characterImageP1;

        defBgP1 = bgImgP1.sprite;
        defCharP1 = charImgP1.sprite;
        defBgP2 = bgImgP2.sprite;
        defCharP2 = charImgP2.sprite;

        bgRevealP1 = GetOrAddReveal(bgImgP1);
        charRevealP1 = GetOrAddReveal(charImgP1);
        bgRevealP2 = GetOrAddReveal(bgImgP2);
        charRevealP2 = GetOrAddReveal(charImgP2);

        // SetActive(false)だと、このスクリプトをCutInRootにアタッチした場合に
        // コルーチンが動かなくなるため、CanvasGroupで非表示にする。
        SetVisible(false);
    }

    // カットイン全体を、他のUIより前に描画するための設定。
    // cutInRoot配下の背景・キャラ画像は、すべてこのCanvasの中で描画されるので、まとめて最前面になる。
    private void SetupSorting()
    {
        if (!alwaysOnTop) return;

        Canvas canvas = cutInRoot.GetComponent<Canvas>();
        if (canvas == null) canvas = cutInRoot.gameObject.AddComponent<Canvas>();
        if (!canvas.isRootCanvas) canvas.overrideSorting = true; // 親Canvasの中でも独自の順番で描画する
        canvas.sortingOrder = frontSortingOrder;
    }

    // 同じ親の中での並び順も、一番最後（＝一番前）にする
    private void BringToFront()
    {
        if (!alwaysOnTop) return;
        cutInRoot.SetAsLastSibling();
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

    // 識別名を比較用にそろえる（前後の空白、「(Clone)」を除く）
    private static string NormalizeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        string s = id.Trim();
        while (s.EndsWith("(Clone)", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(0, s.Length - "(Clone)".Length).TrimEnd();
        return s;
    }

    // characterIdに一致するキャラ別設定を探す（無ければnull）。完全一致 ＞ 部分一致 の順
    private CharacterCutIn FindCharacterCutIn(string characterId)
    {
        string key = NormalizeId(characterId);
        if (key.Length == 0) return null;

        foreach (CharacterCutIn entry in characterCutIns)
        {
            if (entry == null) continue;
            string id = NormalizeId(entry.characterId);
            if (id.Length == 0) continue;
            if (string.Equals(id, key, StringComparison.OrdinalIgnoreCase)) return entry;
        }
        foreach (CharacterCutIn entry in characterCutIns)
        {
            if (entry == null) continue;
            string id = NormalizeId(entry.characterId);
            if (id.Length == 0) continue;
            if (key.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0 ||
                id.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0) return entry;
        }
        return null;
    }

    private string RegisteredIds()
    {
        List<string> ids = new List<string>();
        foreach (CharacterCutIn e in characterCutIns)
            if (e != null && !string.IsNullOrWhiteSpace(e.characterId)) ids.Add("'" + e.characterId + "'");
        return ids.Count > 0 ? string.Join(", ", ids) : "(登録なし)";
    }

    private IEnumerator PlayRoutine(int playerNumber, string characterId, Sprite characterSprite)
    {
        IsPlaying = true;
        bool isP2 = (playerNumber == 2);

        // このプレイヤーが使うImage・表示用コンポーネント・元々の画像
        Image bgImg = isP2 ? bgImgP2 : bgImgP1;
        Image charImg = isP2 ? charImgP2 : charImgP1;
        UIDirectionalReveal bgReveal = isP2 ? bgRevealP2 : bgRevealP1;
        UIDirectionalReveal charReveal = isP2 ? charRevealP2 : charRevealP1;
        Sprite defBg = isP2 ? defBgP2 : defBgP1;
        Sprite defChar = isP2 ? defCharP2 : defCharP1;
        bool sharedWithP1 = isP2 && (bgImgP2 == bgImgP1); // P1と同じImageを使うか（背景）
        bool charSharedWithP1 = isP2 && (charImgP2 == charImgP1);

        // いったん全部のImageを非表示にして、今回使うものだけ表示する
        bgImgP1.enabled = false; charImgP1.enabled = false;
        bgImgP2.enabled = false; charImgP2.enabled = false;

        // ---- 背景の画像 ----
        //  P1/P2別の共通設定 ＞ Imageに元々設定されていた画像
        Sprite bgSprite;
        bool bgFromP1 = false; // P2がP1用の画像を借りているか
        if (!isP2) bgSprite = bgSpriteP1;
        else if (bgSpriteP2 != null) bgSprite = bgSpriteP2;
        else { bgSprite = bgSpriteP1; bgFromP1 = (bgSpriteP1 != null); }

        bool bgUsedDefault = (bgSprite == null);
        Sprite finalBg = bgUsedDefault ? defBg : bgSprite;
        bgImg.sprite = finalBg;
        bgImg.enabled = (finalBg != null);
        if (finalBg == null)
            Debug.LogWarning("[CutInEffect] 背景画像が設定されていないため、背景は表示しません。", this);

        // ---- キャラの画像 ----
        //  Playの引数 ＞ キャラ別リスト（P1/P2） ＞ P1/P2別の共通設定 ＞ Imageに元々設定されていた画像
        CharacterCutIn entry = FindCharacterCutIn(characterId);
        if (entry == null && !string.IsNullOrWhiteSpace(characterId))
        {
            Debug.LogWarning($"[CutInEffect] キャラ別画像の設定が見つかりません（識別名='{characterId}'）。" +
                             $"登録済みの識別名：{RegisteredIds()}。" +
                             "Playerの「Cut In Character Id」かリストの識別名を合わせてください。共通の画像で再生します。", this);
        }

        Sprite charSprite = null;
        bool charFromP1 = false; // P2がP1用の画像を借りているか
        if (characterSprite != null)
        {
            charSprite = characterSprite;
        }
        else if (entry != null && (isP2 ? (entry.spriteP2 != null || entry.spriteP1 != null) : entry.spriteP1 != null))
        {
            if (!isP2) charSprite = entry.spriteP1;
            else if (entry.spriteP2 != null) charSprite = entry.spriteP2;
            else { charSprite = entry.spriteP1; charFromP1 = true; }
        }
        else if (!isP2)
        {
            charSprite = characterSpriteP1;
        }
        else if (characterSpriteP2 != null)
        {
            charSprite = characterSpriteP2;
        }
        else if (characterSpriteP1 != null)
        {
            charSprite = characterSpriteP1;
            charFromP1 = true;
        }

        bool charUsedDefault = (charSprite == null);
        Sprite finalChar = charUsedDefault ? defChar : charSprite;
        charImg.sprite = finalChar;
        charImg.enabled = (finalChar != null);
        if (finalChar != null)
        {
            if (useNativeSize) charImg.SetNativeSize();
        }
        else
        {
            Debug.LogWarning("[CutInEffect] キャラ画像が設定されていないため、キャラ画像は表示しません。" +
                             "（Playの引数・キャラ別リスト・共通のキャラ画像・Imageの画像のどれも空です）", this);
        }

        // ---- 左右反転 ----
        // P2が「P1用の画像」を借りている時だけ反転する。
        // P2専用の画像、P2専用のImageに元々設定された画像は反転しない。
        bool flipBg = flipBackgroundForP2 && isP2 && (bgFromP1 || (bgUsedDefault && sharedWithP1));
        bool flipChar = flipCharacterForP2 && isP2 && (charFromP1 || (charUsedDefault && charSharedWithP1));
        bgImg.rectTransform.localScale = new Vector3(flipBg ? -1f : 1f, 1f, 1f);
        charImg.rectTransform.localScale = new Vector3(flipChar ? -1f : 1f, 1f, 1f);

        // ---- 表示の向き（画面上の向き）----
        bgReveal.Direction = isP2 ? bgRevealDirectionP2 : bgRevealDirectionP1;
        charReveal.Direction = isP2 ? characterRevealDirectionP2 : characterRevealDirectionP1;

        // 初期状態：どちらもまだ何も表示されていない
        bgReveal.Progress = 0f;
        charReveal.Progress = 0f;
        BringToFront(); // 再生のたびに、他のUIが後から追加されていても最前面に戻す
        SetVisible(true);

        // ---- 時間の計算 ----
        float bgDur = Mathf.Max(bgRevealDuration, 0.01f);
        float width = Mathf.Abs(charImg.rectTransform.rect.width);
        if (width < 1f && finalChar != null) width = finalChar.rect.width; // RectTransformの幅が0の時の保険
        float charTime = Mathf.Max(width / Mathf.Max(characterSpeed, 0.01f), 0.01f);
        // 順番：背景を表示し終えてから（＋待ち時間）／同時：演出の開始から（＋待ち時間）
        float charStart = playSimultaneously ? characterDelay : bgDur + characterDelay;
        float totalTime = Mathf.Max(bgDur, charStart + charTime);

        if (debugLog)
        {
            Debug.Log($"[CutInEffect] P{(isP2 ? 2 : 1)} id='{characterId}' 一致したキャラ別設定='{(entry != null ? entry.characterId : "なし")}' " +
                      $"背景='{(finalBg != null ? finalBg.name : "なし")}' キャラ='{(finalChar != null ? finalChar.name : "なし")}' " +
                      $"キャラ幅={width} 反転(背景/キャラ)={flipBg}/{flipChar} 総時間={totalTime:F2}秒", this);
        }

        // 1) 背景を表示していく  2) キャラ画像を表示していく（順番再生なら背景が終わってから）
        float t = 0f;
        while (t < totalTime)
        {
            t += DeltaTime();
            bgReveal.Progress = bgCurve.Evaluate(Mathf.Clamp01(t / bgDur));
            charReveal.Progress = Mathf.Clamp01((t - charStart) / charTime);
            yield return null;
        }
        bgReveal.Progress = 1f;
        charReveal.Progress = 1f;

        // 3) 2つの画像を表示し終えたので、すべて非表示にして終了（→ onFinishedで技を放つ）
        FinishNow();
    }

    // Inspectorの右上「︙」からテスト再生できます（再生モード中のみ）
    [ContextMenu("テスト再生 P1")] private void TestP1() { if (Application.isPlaying) Play(1); }
    [ContextMenu("テスト再生 P2")] private void TestP2() { if (Application.isPlaying) Play(2); }
}
