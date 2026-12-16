using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// フレームメーターに表示する「このフレームの状態」
public enum MeterState
{
    Idle,      // 灰：何もしていない（初期状態）
    Startup,   // 緑：発生（技を出してから当たり判定がONになるまで）
    Active,    // 赤：攻撃用の当たり判定がONの間
    Recovery,  // 青：当たり判定が終わった後の硬直
    Stun,      // 黄：やられ硬直（掴まれ中・投げ飛ばされ中も含む）
    Grab,      // 紫：相手を掴んでいる間
}

// SF6風のフレームメーター（デバッグ用）。
// ・Canvasやイメージの設定は不要。空のGameObjectに付けるだけで、画面に描画される（OnGUI方式）。
// ・P1/P2はGameMNGのp1/p2から自動で取得する（Inspectorで手動指定も可）。
// ・F11キーで表示ON/OFF。
public class FrameMeter : MonoBehaviour
{
    [Header("対象（autoAssignがONならGameMNGのp1/p2を自動で使う）")]
    public bool autoAssign = true;
    public Player p1;
    public Player p2;

    [Header("表示設定")]
    public bool visible = true;
    [Tooltip("ONにすると、対戦開始時はフレームメーターを非表示にする（F11キーで表示できる）")]
    public bool hideOnStart = true;
    [Tooltip("0=非表示 1=小 2=中 3=大。F11で切り替え")]
    [Range(0, 3)] public int sizeLevel = 2;
    public float[] sizeScales = { 0f, 0.5f, 0.75f, 1f }; // 各段階の倍率（大＝Inspectorの値そのまま）
    public int maxFrames = 80;          // 横に並べるフレーム数
    public float cellWidth = 12f;       // 1フレームのマスの幅
    public float cellHeight = 12f;      // 1フレームのマスの高さ
    public float cellSpacing = 0f;      // マス同士の隙間（0でぴったりつなげる）
    public bool showCursor = true;      // 今書き込んでいる位置を示す白い線を出すか
    public int fontSize = 18;
    [Range(0f, 1f)] public float yRatio = 0.80f; // 画面の上から何割の位置に出すか
    [Tooltip("両者が何もしていない状態がこのフレーム数続いたら、次の行動が始まった時に表示をリセットする")]
    public int holdIdleFrames = 30;

    [Header("画像（未設定の項目は色の四角で代用される）")]
    public Texture2D texFrame;     // 黒枠
    public Texture2D texIdle;      // グレー箱（待機）
    public Texture2D texStartup;   // 緑箱（発生）
    public Texture2D texActive;    // 赤箱（当たり判定ON）
    public Texture2D texRecovery;  // 青箱（硬直）
    public Texture2D texStun;      // 黄箱（やられ）
    public Texture2D texExtra;     // 紫箱（掴み中）
    [Header("背景")]
    public Color backgroundColor = new Color(0f, 0f, 0f, 0.9f); // 一番後ろの板の色（アルファで透明度も変えられる）
    public float backgroundPadding = 8f;                        // 背景の余白

    [Header("文字")]
    public bool showText = true;   // 「発生/全体/硬直差」の文字を出すか

    static readonly Color cIdle     = new Color(0.55f, 0.55f, 0.55f);
    static readonly Color cStartup  = new Color(0.10f, 0.85f, 0.45f);
    static readonly Color cActive   = new Color(1.00f, 0.20f, 0.25f);
    static readonly Color cRecovery = new Color(0.20f, 0.50f, 1.00f);
    static readonly Color cStun     = new Color(1.00f, 0.95f, 0.10f);
    static readonly Color cGrab     = new Color(0.70f, 0.30f, 0.95f);
    static readonly Color cEmpty    = new Color(0.12f, 0.12f, 0.12f);

    readonly List<MeterState> log1 = new List<MeterState>();
    readonly List<MeterState> log2 = new List<MeterState>();
    GameMNG gm;
    // 表示用のリング（最大フレームまで来たら先頭に戻って上書きする）。-1＝まだ何も書かれていないマス
    int[] disp1, disp2;
    int head;                           // 次に書き込むマスの番号
    const int CalcLogLimit = 600;       // 発生/全体/硬直差の計算用ログの上限
    int lastFrame = -1;
    int idleCount;
    GUIStyle style;

    // 対戦開始時はフレームメーターを消しておく（F11で 非表示→大→中→小 と切り替え）
    void Awake()
    {
        if (hideOnStart)
        {
            sizeLevel = 0;
            visible = false;
        }
    }

    void Update()
    {
        if (Keyboard.current != null && Keyboard.current.f11Key.wasPressedThisFrame)
        {
            // F11：非表示 → 大 → 中 → 小 → 非表示…
            sizeLevel = (sizeLevel + 3) % 4; // 0→3→2→1→0
            visible = sizeLevel > 0;
        }

        if (autoAssign)
        {
            if (gm == null) gm = FindAnyObjectByType<GameMNG>();
            if (gm != null) { p1 = gm.p1; p2 = gm.p2; }
        }
    }

    // Playerが論理フレームを進めた後（全PlayerのUpdate後）に記録する
    void LateUpdate()
    {
        int now = Player.CurrentFrame;
        if (lastFrame < 0) lastFrame = now;
        int steps = Mathf.Min(now - lastFrame, 4); // 描画が極端に遅い時の暴走防止
        lastFrame = now;

        if (p1 == null || p2 == null) return;
        for (int i = 0; i < steps; i++) Record();
    }

    void Record()
    {
        // ヒットストップ中・演出中は、SF6と同じくメーターを進めない
        if (p1.IsHitStopping || p2.IsHitStopping) return;
        if (Player.IsActionFrozen) return;

        MeterState s1 = p1.CurrentMeterState;
        MeterState s2 = p2.CurrentMeterState;

        if (s1 == MeterState.Idle && s2 == MeterState.Idle)
        {
            idleCount++;
            if (idleCount > holdIdleFrames) return; // 結果を表示したまま保持
        }
        else
        {
            if (idleCount > holdIdleFrames) { log1.Clear(); log2.Clear(); ClearDisplay(); } // 新しい攻防が始まったのでリセット
            idleCount = 0;
        }

        // 計算用ログ（発生/全体/硬直差用）
        log1.Add(s1);
        log2.Add(s2);
        if (log1.Count > CalcLogLimit) { log1.RemoveAt(0); log2.RemoveAt(0); }

        // 表示用リング：最後のマスまで来たら先頭に戻り、古いフレームを上書きしていく
        EnsureDisplay();
        disp1[head] = (int)s1;
        disp2[head] = (int)s2;
        head = (head + 1) % maxFrames;
    }

    void EnsureDisplay()
    {
        if (disp1 != null && disp1.Length == maxFrames) return;
        disp1 = new int[maxFrames];
        disp2 = new int[maxFrames];
        ClearDisplay();
    }

    void ClearDisplay()
    {
        if (disp1 == null || disp1.Length != maxFrames) { disp1 = new int[maxFrames]; disp2 = new int[maxFrames]; }
        for (int i = 0; i < maxFrames; i++) { disp1[i] = -1; disp2[i] = -1; }
        head = 0;
    }

    //------------------------------------------------------
    // 描画
    //------------------------------------------------------
    void OnGUI()
    {
        if (!visible || sizeLevel <= 0 || p1 == null || p2 == null) return;

        float sc = sizeScales[Mathf.Clamp(sizeLevel, 0, sizeScales.Length - 1)];

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { richText = true };
            style.normal.textColor = Color.white;
        }
        style.fontSize = Mathf.Max(8, Mathf.RoundToInt(fontSize * sc));
        style.wordWrap = false;                      // 折り返さない（見切れ防止）
        style.clipping = TextClipping.Overflow;      // はみ出しても切らない

        EnsureDisplay();
        float cw = cellWidth * sc;
        float ch = cellHeight * sc;
        float pitch = cw + cellSpacing * sc;
        float rowWidth = maxFrames * pitch;
        float rowH = ch + 10f * sc;
        float pad = backgroundPadding * sc;

        string legend = "<color=#8c8c8c>■灰 待機</color>  <color=#1ad973>■緑 発生</color>  <color=#ff3340>■赤 判定ON</color>  " +
                        "<color=#3380ff>■青 硬直</color>  <color=#fff21a>■黄 やられ</color>  <color=#b34df2>■紫 掴み</color>";
        string info1 = "P1  " + BuildInfo(log1, log2);
        string info2 = "P2  " + BuildInfo(log2, log1);

        // 文字の実寸に合わせて枠の幅と高さを決める
        float textH = Mathf.Ceil(style.lineHeight) + 4f;
        float textW = Mathf.Max(style.CalcSize(new GUIContent(legend)).x,
                      Mathf.Max(style.CalcSize(new GUIContent(info1)).x,
                                style.CalcSize(new GUIContent(info2)).x));
        float panelW = Mathf.Max(rowWidth, textW);

        float x = (Screen.width - panelW) * 0.5f;
        float y = Screen.height * yRatio;
        float totalH = textH * 3f + rowH * 2f + pad * 2f;
        float rowX = x + (panelW - rowWidth) * 0.5f; // マス目は中央寄せ

        // 一番後ろの黒い枠
        DrawRect(new Rect(x - pad, y - pad, panelW + pad * 2f, totalH), backgroundColor);

        // 色の凡例
        DrawLabel(new Rect(x, y, panelW, textH), legend, style);
        y += textH;

        // P1
        DrawLabel(new Rect(x, y, panelW, textH), info1, style);
        y += textH;
        DrawRow(rowX, y, disp1, pitch, cw, ch, sc);
        y += rowH;

        // P2
        DrawRow(rowX, y, disp2, pitch, cw, ch, sc);
        y += rowH;
        DrawLabel(new Rect(x, y, panelW, textH), info2, style);
    }

    void DrawLabel(Rect r, string text, GUIStyle st)
    {
        if (showText) GUI.Label(r, text, st);
    }

    void DrawRow(float x, float y, int[] disp, float pitch, float cw, float ch, float sc)
    {
        float rowWidth = maxFrames * pitch;
        float m = 4f * sc;
        if (texFrame != null)
            GUI.DrawTexture(new Rect(x - m, y - m, rowWidth + m * 2f, ch + m * 2f), texFrame, ScaleMode.StretchToFill);

        for (int i = 0; i < maxFrames; i++)
        {
            float cx = x + i * pitch;
            Rect cell = new Rect(cx, y, cw, ch);
            if (disp[i] >= 0) DrawCell(cell, (MeterState)disp[i]);
            else if (texFrame == null) DrawRect(cell, cEmpty); // 黒枠画像がある時は空きマスは黒枠のまま見せる
        }

        // 今どこまで書いたかを示す白い線（次に上書きされるマスの左端）
        if (showCursor)
            DrawRect(new Rect(x + head * pitch - 1f, y - 2f * sc, 2f, ch + 4f * sc), Color.white);
    }

    void DrawCell(Rect r, MeterState st)
    {
        Texture2D tex = null;
        switch (st)
        {
            case MeterState.Startup:  tex = texStartup;  break;
            case MeterState.Active:   tex = texActive;   break;
            case MeterState.Recovery: tex = texRecovery; break;
            case MeterState.Stun:     tex = texStun;     break;
            case MeterState.Grab:     tex = texExtra;    break;
            default:                  tex = texIdle;     break;
        }
        if (tex != null) GUI.DrawTexture(r, tex, ScaleMode.StretchToFill);
        else DrawRect(r, ColorOf(st));
    }

    static void DrawRect(Rect r, Color c)
    {
        Color prev = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = prev;
    }

    static Color ColorOf(MeterState s)
    {
        switch (s)
        {
            case MeterState.Startup:  return cStartup;
            case MeterState.Active:   return cActive;
            case MeterState.Recovery: return cRecovery;
            case MeterState.Stun:     return cStun;
            case MeterState.Grab:     return cGrab;
            default:                  return cIdle;
        }
    }

    //------------------------------------------------------
    // 発生 / 全体 / 硬直差 の計算
    //------------------------------------------------------
    static int FirstAction(List<MeterState> l)
    {
        for (int i = 0; i < l.Count; i++) if (l[i] != MeterState.Idle) return i;
        return -1;
    }

    static int LastAction(List<MeterState> l)
    {
        for (int i = l.Count - 1; i >= 0; i--) if (l[i] != MeterState.Idle) return i;
        return -1;
    }

    static int FirstActive(List<MeterState> l)
    {
        for (int i = 0; i < l.Count; i++) if (l[i] == MeterState.Active || l[i] == MeterState.Grab) return i;
        return -1;
    }

    static string BuildInfo(List<MeterState> self, List<MeterState> other)
    {
        int start = FirstAction(self);
        int act = FirstActive(self);
        int lastSelf = LastAction(self);
        int lastOther = LastAction(other);

        // 硬直差 = 相手が動けるようになるフレーム − 自分が動けるようになるフレーム（プラスなら自分が先に動ける）
        string diff = (lastSelf >= 0 && lastOther >= 0)
            ? string.Format("{0:+0;-0;±0}F", lastOther - lastSelf)
            : "--";

        if (act < 0) return "発生 -- / 全体 -- / 硬直差 " + diff; // 攻撃していない側
        return "発生 " + (act - start + 1) + "F / 全体 " + (lastSelf - start + 1) + "F / 硬直差 " + diff;
    }
}
