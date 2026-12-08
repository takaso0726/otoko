using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// メインメニューの制御。
/// ①漢たちの生き様 ②猛者連戦 ③拳の交差点 ④己の鍛錬と衣替え ⑤漢の御法度 ⑥漢の散り際
/// の6項目を、選択中アイコンの「外側の光（アウトライン）」で選択表示する。
/// </summary>
public class MainMenuController : MonoBehaviour
{
    public enum MenuAction
    {
        LoadScene,  // scene に指定したシーンへ遷移
        Quit,       // 終了確認ポップアップを開く
    }

    [System.Serializable]
    public class MenuItem
    {
        public string label;          // 例：「① 漢たちの生き様（ストーリーモード）」
        public RectTransform anchor;  // アイコンの位置（未使用でも将来のために保持）

        [Tooltip("決定時の動作。終了項目は Quit にする")]
        public MenuAction action = MenuAction.LoadScene;

        [Tooltip("action が LoadScene の時の遷移先。シーンファイルをドラッグ&ドロップする（Build Settingsへの登録が必要）")]
        public SceneReference scene;

        [Tooltip("選択中に光らせる、アイコンの外側に重ねて配置したアウトライン用オブジェクト（Imageなど）")]
        public GameObject glowOutline;
    }

    [Header("メニュー項目（上から並べる）")]
    [SerializeField] MenuItem[] items;

    [Header("選択アイコンの光る演出")]
    [SerializeField] float glowPulseSpeed = 3f;   // 明滅の速さ
    [SerializeField] float glowMinAlpha = 0.4f;   // 明滅の下限（0〜1）
    [SerializeField] float glowMaxAlpha = 1f;     // 明滅の上限（0〜1）

    [Header("BGM")]
    [SerializeField] AudioSource bgm;                          // BGM用のAudioSource（Loop推奨）
    [SerializeField, Range(0f, 1f)] float bgmVolume = 0.5f;    // BGM音量（インスペクターでスライダー調整）

    [Header("SE")]
    [SerializeField] AudioSource se;
    [SerializeField, Range(0f, 1f)] float seVolume = 1f;       // SE音量
    [SerializeField] AudioClip moveSE;   // 「ドンッ」項目切り替え時
    [SerializeField] AudioClip decideSE; // 「バシィッ」決定時

    [Header("放置演出（1分放置でデモ/格言）")]
    [SerializeField] IdleShowcaseManager idleShowcase;

    [Header("終了確認ポップアップ（PC版）")]
    [SerializeField] QuitConfirmPopup quitPopup;

    [Header("戻る（Bボタン／Esc 長押し）")]
    [Tooltip("Bボタン（またはEsc）で戻る時に、一個前のシーンが記録されていなかった場合（このシーンから直接再生した時など）に使う戻り先シーン。")]
    [SerializeField] SceneReference backSceneFallback;

    [Tooltip("Bボタン（またはEsc）をこの秒数だけ押し続けると前のシーンに戻る。")]
    [SerializeField, Min(0.1f)] float backHoldDuration = 1f;

    int currentIndex;
    bool inputLocked;
    Coroutine glowPulseRoutine;

    float backHoldTimer;
    bool backHolding;

    /// <summary>Bボタン長押しの進行度（0〜1）。ゲージUIに流し込む用。</summary>
    public float BackHoldProgress => backHolding ? Mathf.Clamp01(backHoldTimer / backHoldDuration) : 0f;

    void OnEnable()
    {
        // シーンに戻ってきた／再アクティブ化されたときに必ず入力ロックを解除する。
        inputLocked = false;
        ResetBackHold();
    }

    void Start()
    {
        // items が未設定でもBGMは鳴らす（先に処理）。
        ApplyVolumes();
        if (bgm != null && !bgm.isPlaying) bgm.Play();

        if (items == null || items.Length == 0)
        {
            Debug.LogWarning("[MainMenuController] items が設定されていません。", this);
            return;
        }

        currentIndex = 0;
        SetSelectedGlow(currentIndex);
    }

    void ApplyVolumes()
    {
        if (bgm != null) bgm.volume = bgmVolume;
        if (se != null) se.volume = seVolume;
    }

    void OnValidate()
    {
        ApplyVolumes();
    }

    public void SetBgmVolume(float value)
    {
        bgmVolume = Mathf.Clamp01(value);
        if (bgm != null) bgm.volume = bgmVolume;
    }

    public void SetSeVolume(float value)
    {
        seVolume = Mathf.Clamp01(value);
        if (se != null) se.volume = seVolume;
    }

    void Update()
    {
        if (inputLocked) return;
        if (items == null || items.Length == 0) return;

        // Bボタン長押し：一個前のシーンへ戻る（終了確認ポップアップが出ている間は無効）
        if (quitPopup != null && quitPopup.gameObject.activeInHierarchy)
        {
            ResetBackHold();
        }
        else if (UpdateBackHold())
        {
            return;
        }

        int nav = ReadHorizontalNav();
        if (nav != 0)
        {
            MoveSelection(nav); // 右入力(+1)でインデックスが進む想定
        }

        if (ReadDecide())
        {
            Decide();
        }
    }

    int ReadHorizontalNav()
    {
        if (Keyboard.current != null)
        {
            if (Keyboard.current.rightArrowKey.wasPressedThisFrame || Keyboard.current.dKey.wasPressedThisFrame) return 1;
            if (Keyboard.current.leftArrowKey.wasPressedThisFrame || Keyboard.current.aKey.wasPressedThisFrame) return -1;
        }
        if (Gamepad.current != null)
        {
            if (Gamepad.current.dpad.right.wasPressedThisFrame || Gamepad.current.leftStick.right.wasPressedThisFrame) return 1;
            if (Gamepad.current.dpad.left.wasPressedThisFrame || Gamepad.current.leftStick.left.wasPressedThisFrame) return -1;
        }
        return 0;
    }

    // Bボタン（ゲームパッドの東ボタン。Xbox系=B／PS系=○）。キーボードはEsc。
    // 押した瞬間
    bool ReadBackDown()
    {
        return (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            || (Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame);
    }

    // 押している間
    bool ReadBackHeld()
    {
        return (Keyboard.current != null && Keyboard.current.escapeKey.isPressed)
            || (Gamepad.current != null && Gamepad.current.buttonEast.isPressed);
    }

    void ResetBackHold()
    {
        backHolding = false;
        backHoldTimer = 0f;
    }

    // 長押しが完了して戻る処理を実行したら true を返す
    bool UpdateBackHold()
    {
        // 押し始めはこのシーンで「押した瞬間」を検出したときだけ。
        // 前のシーンから押しっぱなしで遷移してきた場合に即戻りしないようにする。
        if (ReadBackDown())
        {
            backHolding = true;
            backHoldTimer = 0f;
        }

        if (!backHolding) return false;

        if (!ReadBackHeld())
        {
            ResetBackHold(); // 途中で離したらキャンセル
            return false;
        }

        backHoldTimer += Time.unscaledDeltaTime;
        if (backHoldTimer >= backHoldDuration)
        {
            ResetBackHold();
            GoBack();
            return true;
        }
        return false;
    }

    // 一個前のシーンへ戻る。記録が無ければbackSceneFallbackを使う。
    void GoBack()
    {
        string target = !string.IsNullOrEmpty(SceneHistory.PreviousScenePath)
            ? SceneHistory.PreviousScenePath
            : backSceneFallback?.ScenePath;

        if (string.IsNullOrEmpty(target))
        {
            Debug.LogWarning("[MainMenuController] 戻り先のシーンがありません（一個前のシーンが未記録で、backSceneFallbackも未設定です）。", this);
            return;
        }

        idleShowcase?.NotifyInput();
        inputLocked = true;
        SceneManager.LoadScene(target);
    }

    bool ReadDecide()
    {
        return (Keyboard.current != null && Keyboard.current.enterKey.wasPressedThisFrame)
            || (Gamepad.current != null && Gamepad.current.buttonSouth.wasPressedThisFrame);
    }

    void MoveSelection(int dir)
    {
        currentIndex = (currentIndex + dir + items.Length) % items.Length;

        if (se != null && moveSE != null) se.PlayOneShot(moveSE);
        idleShowcase?.NotifyInput();

        SetSelectedGlow(currentIndex);
    }

    void SetSelectedGlow(int selectedIndex)
    {
        for (int i = 0; i < items.Length; i++)
        {
            var glow = items[i].glowOutline;
            if (glow == null) continue;
            glow.SetActive(i == selectedIndex);
        }

        if (glowPulseRoutine != null) StopCoroutine(glowPulseRoutine);

        var selectedGlow = items[selectedIndex].glowOutline;
        if (selectedGlow != null)
        {
            glowPulseRoutine = StartCoroutine(GlowPulse(selectedGlow));
        }
    }

    IEnumerator GlowPulse(GameObject glowObject)
    {
        var canvasGroup = glowObject.GetComponent<CanvasGroup>();
        if (canvasGroup == null)
        {
            canvasGroup = glowObject.AddComponent<CanvasGroup>();
        }

        while (true)
        {
            float t = (Mathf.Sin(Time.time * glowPulseSpeed) + 1f) * 0.5f;
            canvasGroup.alpha = Mathf.Lerp(glowMinAlpha, glowMaxAlpha, t);
            yield return null;
        }
    }

    void Decide()
    {
        var item = items[currentIndex];

        // ⑥ 漢の散り際（ゲーム終了）は専用の煽りポップアップを出す
        if (item.action == MenuAction.Quit)
        {
            idleShowcase?.NotifyInput();
            if (se != null && decideSE != null) se.PlayOneShot(decideSE);
            quitPopup?.Open();
            return;
        }

        // シーン未設定の項目では、決定音もロックもせずに警告だけ出す。
        if (item.scene == null || !item.scene.IsValid)
        {
            Debug.LogWarning($"[MainMenuController] 「{item.label}」の遷移先シーンが設定されていません。", this);
            return;
        }

        idleShowcase?.NotifyInput();
        if (se != null && decideSE != null) se.PlayOneShot(decideSE);

        inputLocked = true;
        // PlayOneShot直後にLoadSceneすると音が切れるため、SEの再生時間だけ待ってから遷移する。
        StartCoroutine(LoadSceneAfterDecideSE(item.scene.ScenePath));
    }

    IEnumerator LoadSceneAfterDecideSE(string scenePath)
    {
        float wait = (se != null && decideSE != null) ? decideSE.length : 0f;
        if (wait > 0f)
        {
            yield return new WaitForSeconds(wait);
        }
        SceneManager.LoadScene(scenePath);
    }
}
