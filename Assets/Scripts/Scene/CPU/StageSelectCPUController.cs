using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// ステージセレクト画面の制御（CPU戦用・操作は1Pのみ）。
/// CharacterSelectCPUController でキャラを決めた後、1Pがカーソルでステージを選び、
/// 決定ボタンで確定したら、演出→ディレイを挟んで
/// 「そのステージごとにInspectorで設定したCPU戦用のシーン」へ遷移する。
/// カーソルを合わせたステージのプレビュー画像をpreviewImageに表示する。
///
/// 通常の対戦用 StageSelectController からの変更点：
/// ・CPU戦フラグ（CpuBattleSession.IsCpuBattle）を立てる。
/// ・確定したステージを CpuBattleSession.StageIndex / StageName にも保存する
///   （CPU戦用インゲームからは、ここを読めばよい）。
/// ・遷移先のフォールバックと、戻り先のフォールバックをCPU戦用の既定値にした。
///
/// ・カーソル移動のコルーチンとSE再生パターンは MainMenuController.cs を踏襲。
/// ・「条件成立→演出SE→WaitForSeconds→SceneManager.LoadScene」の流れは
///   旧SelectController(SelectController2.cs)のPlayCrackAndTransition()を踏襲。
/// ・全体の構成は CharacterSelect_SFC_Controller1.cs（1P専用キャラセレ）を踏襲。
/// </summary>
public class StageSelectCPUController : MonoBehaviour
{
    [System.Serializable]
    public class StageEntry
    {
        public string stageName;      // 表示名
        public RectTransform anchor;  // グリッド上の位置（各ステージサムネイルのUI要素）
        public Sprite thumbnail;      // 一覧上のサムネイル画像
        public Sprite preview;        // （プレハブ未設定時のフォールバック）プレビュー画像
        public GameObject previewPrefab; // カーソルを合わせた時に出現させるステージのプレハブ
        [Tooltip("このステージのプレハブを出現させる位置用の空オブジェクト。未設定の場合はプレビューを表示しない（プレハブ未設定時はpreviewImageにフォールバック）。")]
        public Transform previewSpawnPoint;
        public string sceneName;      // このステージが決定された時に遷移するシーン名（Inspectorで設定）
        [Tooltip("カーソルでこのステージを選んでいる間、下の「選択中ステージ画像」のImageに表示する画像。未設定ならそのImageは非表示になる。")]
        public Sprite selectedSprite;
    }

    /// <summary>
    /// シーンをアセット（SceneAsset）で管理するための参照。
    /// Inspectorでは「Scene Asset」欄にシーンをドラッグ＆ドロップする。
    /// SceneAssetはエディタ専用でビルドでは使えないため、エディタ上でアセットから
    /// シーンのパス（Assets/.../XXX.unity）を自動取得して保持する。名前ではなくパスなので重複しない。
    /// </summary>
    [System.Serializable]
    public class SceneReference
    {
        [Tooltip("シーンアセットをドラッグ＆ドロップで設定する。Build Settingsに登録しておくこと。")]
        [SerializeField] UnityEngine.Object sceneAsset;
        [SerializeField, HideInInspector] string scenePath;

        public bool IsAssigned => !string.IsNullOrEmpty(scenePath);
        public string ScenePath => scenePath;

#if UNITY_EDITOR
        // アセットから最新のパスを取り込む（リネーム／移動にも追従する）。OnValidateから呼ぶ。
        public void Refresh(Object context)
        {
            if (sceneAsset == null) { scenePath = string.Empty; return; }

            if (!(sceneAsset is UnityEditor.SceneAsset))
            {
                Debug.LogWarning("[StageSelectCPUController] Scene Asset にはシーンアセットを設定してください。", context);
                sceneAsset = null;
                scenePath = string.Empty;
                return;
            }

            scenePath = UnityEditor.AssetDatabase.GetAssetPath(sceneAsset);

            bool inBuild = false;
            foreach (var sc in UnityEditor.EditorBuildSettings.scenes)
            {
                if (sc.path == scenePath) { inBuild = true; break; }
            }
            if (!inBuild)
            {
                Debug.LogWarning($"[StageSelectCPUController] シーン「{sceneAsset.name}」がBuild Settingsに登録されていません。", context);
            }
        }
#endif
    }

    [Header("ステージ一覧（グリッド順）")]
    [SerializeField] StageEntry[] stages;

    [Header("プレイヤー")]
    [Tooltip("1P用カーソルのプレハブ。Start時に1番目のステージのanchorと同じ親の下へ生成される。")]
    [SerializeField] GameObject cursorPrefab;
    [Tooltip("カーソルの表示位置の微調整（アンカー上辺の中央からのずれ）。上に離したい時はYをプラスに。")]
    [SerializeField] Vector2 cursorOffset = Vector2.zero;
    RectTransform cursor;                      // 生成されたカーソル（実体）
    [SerializeField] GameObject readyMark;     // 決定後に表示する「READY」表示（Inspectorで非アクティブにしておく）
    [SerializeField] Image previewImage;       // 選択中ステージのプレビュー表示用UI Image（プレハブ未設定時のフォールバック）
    GameObject previewInstance;                // 現在出現中のプレビュー用プレハブ
    [Tooltip("カーソルで選んでいるステージに合わせて画像が切り替わるUIのImage。各StageEntryのSelected Spriteが表示される。\n" +
             "previewImage（プレハブ未設定時のフォールバック）とは別で、プレハブの有無に関係なく常に切り替わる。")]
    [SerializeField] Image selectedStageImage;
    [SerializeField] float cursorMoveSpeed = 12f;

    [Header("SE")]
    [SerializeField] AudioSource se;
    [SerializeField] AudioClip moveSE;      // カーソル移動時
    [SerializeField] AudioClip decideSE;    // 決定した時（遷移演出のSEも兼ねる）

    [Header("遷移設定")]
    [Tooltip("各StageEntryのsceneNameが未設定（空文字）だった場合に使うフォールバック用のCPU戦インゲームのシーン名。Build Settingsに登録しておくこと。")]
    [SerializeField] string fallbackSceneName = "InGame1v1CPU";
    [SerializeField] float transitionDelay = 0.7f;
    [Tooltip("Bボタン（またはEsc）で戻る時に、一個前のシーンが記録されていなかった場合（このシーンから直接再生した時など）に使う戻り先シーン。")]
    [SerializeField] SceneReference backScene = new SceneReference();

    int currentIndex;
    bool decided;
    bool isTransitioning;
    Coroutine cursorRoutine;

#if UNITY_EDITOR
    // 戻り先シーンのアセットからパスを更新する（Inspectorでの変更時・シーンロード時に呼ばれる）。
    void OnValidate()
    {
        if (backScene != null) backScene.Refresh(this);
    }
#endif

    void OnEnable()
    {
        // シーンに戻ってきた／再アクティブ化された時に必ずリセットする。
        // これが無いと、一度決定した後にこのオブジェクトが再利用された場合、
        // 二度と入力を受け付けなくなる不具合の原因になっていた。
        decided = false;
        isTransitioning = false;
        SetReadyMarkActive(false);

        // OnDisableでプレビューを破棄しているため、再アクティブ化時は作り直す
        if (stages != null && stages.Length > 0) UpdatePreview();
    }

    void Start()
    {
        // このシーンに入った時点でCPU戦として扱う（キャラセレを飛ばして単体テストした場合でも動くように）
        CpuBattleSession.IsCpuBattle = true;
        if (!CpuBattleSession.IsValid)
        {
            Debug.LogWarning("[StageSelectCPUController] CPU戦のキャラ選択結果がありません（CharacterSelectCPUControllerを経由せずに直接再生していませんか？）。", this);
        }

        if (stages == null || stages.Length == 0)
        {
            Debug.LogWarning("[StageSelectCPUController] stages が設定されていません。", this);
            return;
        }

        currentIndex = 0;

        if (cursorPrefab != null && stages[0].anchor != null)
        {
            // anchorと同じ親（同じ座標系）の下にカーソルを生成し、最前面に表示する
            var cursorObj = Instantiate(cursorPrefab, stages[0].anchor.parent, false);
            cursor = cursorObj.GetComponent<RectTransform>();
            if (cursor == null)
            {
                Debug.LogError("[StageSelectCPUController] cursorPrefab のルートに RectTransform がありません（UIオブジェクトにしてください）。", cursorObj);
                return;
            }

            // anchorの親がGridLayoutGroup等でも、レイアウトに位置を上書きされないようにする
            var layoutElement = cursorObj.GetComponent<LayoutElement>();
            if (layoutElement == null) layoutElement = cursorObj.AddComponent<LayoutElement>();
            layoutElement.ignoreLayout = true;

            cursor.pivot = new Vector2(0.5f, 0f); // カーソルの下辺中央を基準にして、アンカーの上に乗せる
            cursor.position = GetCursorTarget(stages[0].anchor);
            cursor.SetAsLastSibling();
        }
        else
        {
            Debug.LogWarning("[StageSelectCPUController] cursorPrefab または stages[0].anchor が未設定です。", this);
        }

        SetReadyMarkActive(false);
        UpdatePreview();
    }

    void Update()
    {
        if (isTransitioning || decided) return;
        if (stages == null || stages.Length == 0) return;

        // Bボタン：一個前のシーンへ戻る
        if (ReadBack())
        {
            GoBack();
            return;
        }

        Vector2Int dir = ReadDirection();
        if (dir != Vector2Int.zero)
        {
            int nextIndex = FindNearestInDirection(currentIndex, new Vector2(dir.x, dir.y));
            if (nextIndex >= 0)
            {
                currentIndex = nextIndex;
                PlaySE(moveSE);

                if (cursor != null && stages[currentIndex].anchor != null)
                {
                    if (cursorRoutine != null) StopCoroutine(cursorRoutine);
                    cursorRoutine = StartCoroutine(MoveCursorSmooth(cursor, GetCursorTarget(stages[currentIndex].anchor)));
                }

                UpdatePreview();
            }
        }

        if (ReadDecide())
        {
            Decide();
        }
    }

    // 現在位置(fromIndex)から見て、dir方向にある「一番近いステージ」のインデックスを返す。
    // 見つからなければ-1。
    // dirが伸びる方向（主軸）の距離を優先しつつ、主軸から外れる（横ズレ・縦ズレ）ほどペナルティを与えることで、
    // 単純な一直線グリッドでなくても自然に「右にある一番近いステージ」「上にある一番近いステージ」を選べるようにしている。
    int FindNearestInDirection(int fromIndex, Vector2 dir)
    {
        var fromAnchor = stages[fromIndex].anchor;
        if (fromAnchor == null) return -1;

        Vector2 currentPos = GetCenter(fromAnchor);
        Vector2 dirNormalized = dir.normalized;
        Vector2 perpAxis = new Vector2(-dirNormalized.y, dirNormalized.x); // dirに直交する軸

        int bestIndex = -1;
        float bestScore = float.MaxValue;

        for (int i = 0; i < stages.Length; i++)
        {
            if (i == fromIndex) continue;

            var anchor = stages[i].anchor;
            if (anchor == null) continue;

            Vector2 offset = (Vector2)GetCenter(anchor) - currentPos;

            float primary = Vector2.Dot(offset, dirNormalized);
            if (primary <= 0.01f) continue; // 指定方向とは逆・同位置にあるものは除外

            float perpendicular = Mathf.Abs(Vector2.Dot(offset, perpAxis));

            // 主軸方向の距離を基本スコアにしつつ、軸ズレには重めのペナルティを掛けて
            // 「まっすぐ近い」候補を優先する
            float score = primary + perpendicular * 2f;

            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    // UI（Image）の見た目上の中心のワールド座標を返す。
    // pivotが中心でないUIでも、rect.center経由で正しく真ん中を取れる。
    static Vector3 GetCenter(RectTransform rt)
    {
        return rt.TransformPoint(rt.rect.center);
    }

    // カーソルの表示位置：アンカー（UI）の「上辺の真ん中」＋cursorOffset。
    // カーソルのpivotは下辺中央なので、アンカーの真ん中の上にカーソルが乗る形になる。
    Vector3 GetCursorTarget(RectTransform rt)
    {
        Vector3 topCenter = rt.TransformPoint(new Vector2(rt.rect.center.x, rt.rect.yMax));
        return topCenter + (Vector3)cursorOffset;
    }

    void Decide()
    {
        decided = true;
        SetReadyMarkActive(true);
        PlaySE(decideSE);

        StartCoroutine(TransitionToInGame());
    }

    IEnumerator MoveCursorSmooth(Transform target, Vector3 pos)
    {
        while (Vector3.Distance(target.position, pos) > 0.5f)
        {
            target.position = Vector3.MoveTowards(target.position, pos, cursorMoveSpeed * Time.deltaTime * 1000f);
            yield return null;
        }
        target.position = pos;
    }

    IEnumerator TransitionToInGame()
    {
        isTransitioning = true;

        var decidedStage = stages[currentIndex];

        // 確定したステージ情報を他シーンから参照できるよう保存しておく。
        // CPU戦用のインゲーム側では CpuBattleSession.StageName（または StageSelectCPUController.SelectedStageName）を読む想定。
        SelectedStageIndex = currentIndex;
        SelectedStageName = decidedStage.stageName;
        CpuBattleSession.StageIndex = currentIndex;
        CpuBattleSession.StageName = decidedStage.stageName;

        // ステージごとにInspectorで設定したsceneNameへ遷移する。
        // 未設定（空文字）の場合はfallbackSceneNameを使う。
        string targetScene = string.IsNullOrEmpty(decidedStage.sceneName)
            ? fallbackSceneName
            : decidedStage.sceneName;

        if (string.IsNullOrEmpty(targetScene))
        {
            Debug.LogWarning($"[StageSelectCPUController] ステージ「{decidedStage.stageName}」の遷移先シーンが設定されていません。", this);
            isTransitioning = false;
            decided = false;
            SetReadyMarkActive(false);
            yield break;
        }

        yield return new WaitForSeconds(transitionDelay);

        SceneManager.LoadScene(targetScene);
    }

    // Bボタンで一個前のシーンへ戻る。
    void GoBack()
    {
        string target = !string.IsNullOrEmpty(SceneHistory.PreviousSceneName)
            ? SceneHistory.PreviousSceneName
            : (backScene != null && backScene.IsAssigned ? backScene.ScenePath : null);
        if (string.IsNullOrEmpty(target))
        {
            Debug.LogWarning("[StageSelectCPUController] 戻り先のシーンがありません（一個前のシーンが未記録で、Back Sceneも未設定です）。", this);
            return;
        }

        isTransitioning = true;
        SceneManager.LoadScene(target);
    }

    // 確定したステージをインゲームシーン側から参照するための静的プロパティ。
    // （PlayerPrefsやGameManagerなど、プロジェクトの既存の受け渡し方法があればそちらに置き換えてOK）
    public static int SelectedStageIndex { get; private set; } = -1;
    public static string SelectedStageName { get; private set; }

    // GameObjectの「疑似null（参照は残っているが実体が破棄されている状態）」でも
    // 安全に判定できるよう、?.ではなく明示的なUnityの==比較でチェックする
    void SetReadyMarkActive(bool active)
    {
        if (readyMark != null)
        {
            readyMark.SetActive(active);
        }
    }

    // カーソルが乗っているステージのプレビュー画像をpreviewImageに反映する
    void UpdatePreview()
    {
        if (stages == null || stages.Length == 0) return;

        var entry = stages[currentIndex];

        // 選択中ステージの画像（selectedStageImage）を切り替える
        UpdateSelectedStageImage(entry);

        // 前のプレビューを消す
        ClearPreviewInstance();

        // プレハブが設定されていれば、それを出現させる
        // 出現先はステージごとの空オブジェクト
        Transform parent = entry.previewSpawnPoint;

        if (entry.previewPrefab != null && parent != null)
        {
            previewInstance = Instantiate(entry.previewPrefab, parent, false);
            if (previewImage != null) previewImage.enabled = false;
            return;
        }

        // プレハブ未設定なら従来の画像表示にフォールバック
        if (previewImage == null) return;
        previewImage.sprite = entry.preview;
        // preview未設定のステージの場合はImageを非表示にして「空の白い四角」が出ないようにする
        previewImage.enabled = entry.preview != null;
    }

    // カーソルで選んでいるステージのselectedSpriteを、selectedStageImageへ反映する。
    // 画像が未設定のステージでは「空の白い四角」が出ないようImageを非表示にする。
    void UpdateSelectedStageImage(StageEntry entry)
    {
        if (selectedStageImage == null) return;
        selectedStageImage.sprite = entry.selectedSprite;
        selectedStageImage.enabled = entry.selectedSprite != null;
    }

    void ClearPreviewInstance()
    {
        if (previewInstance != null)
        {
            Destroy(previewInstance);
            previewInstance = null;
        }
    }

    void OnDisable()
    {
        ClearPreviewInstance();
    }

    // AudioClipがInspectorで未設定の場合にPlayOneShot(null)警告が出るのを防ぐ
    void PlaySE(AudioClip clip)
    {
        if (se != null && clip != null)
        {
            se.PlayOneShot(clip);
        }
    }

    // ---- 入力読み取り ----
    // 1P: キーボード 矢印キー／WASD で移動、Enterで決定
    // （ゲームパッドが繋がっていればそちらの入力も受け付ける）
    // 戻り値のVector2Intは x: 右+1/左-1、y: 上+1/下-1。
    // 同一フレームで斜め入力があった場合は左右を優先する。
    Vector2Int ReadDirection()
    {
        int x = 0;
        int y = 0;

        if (Keyboard.current != null)
        {
            if (Keyboard.current.rightArrowKey.wasPressedThisFrame || Keyboard.current.dKey.wasPressedThisFrame) x = 1;
            else if (Keyboard.current.leftArrowKey.wasPressedThisFrame || Keyboard.current.aKey.wasPressedThisFrame) x = -1;

            if (Keyboard.current.upArrowKey.wasPressedThisFrame || Keyboard.current.wKey.wasPressedThisFrame) y = 1;
            else if (Keyboard.current.downArrowKey.wasPressedThisFrame || Keyboard.current.sKey.wasPressedThisFrame) y = -1;
        }

        if (x == 0 && y == 0 && Gamepad.current != null)
        {
            var pad = Gamepad.current;

            if (pad.dpad.right.wasPressedThisFrame || pad.leftStick.right.wasPressedThisFrame) x = 1;
            else if (pad.dpad.left.wasPressedThisFrame || pad.leftStick.left.wasPressedThisFrame) x = -1;

            if (pad.dpad.up.wasPressedThisFrame || pad.leftStick.up.wasPressedThisFrame) y = 1;
            else if (pad.dpad.down.wasPressedThisFrame || pad.leftStick.down.wasPressedThisFrame) y = -1;
        }

        if (x != 0) y = 0; // 斜め入力は左右を優先

        return new Vector2Int(x, y);
    }

    // Bボタン（ゲームパッドの東ボタン。Xbox系=B／PS系=○）。キーボードはEsc。
    bool ReadBack()
    {
        return (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            || (Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame);
    }

    bool ReadDecide()
    {
        return (Keyboard.current != null && Keyboard.current.enterKey.wasPressedThisFrame)
            || (Gamepad.current != null && Gamepad.current.buttonSouth.wasPressedThisFrame);
    }
}
