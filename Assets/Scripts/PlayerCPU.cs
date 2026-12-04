using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

//=====================================================
// PlayerCPU：CPU戦用のAI。Player.cs と同じGameObjectに付けて使う。
//
//   ・難易度（CpuBattleSession.Difficulty：0=Easy / 1=Normal / 2=Hard）ごとに「行動パターン」を持つ。
//   ・行動パターン = 「間合い（Z距離）の条件」＋「重み」＋「手順（Step）のリスト」。
//       例）3連コンボ : パンチ(4F後) → パンチ(4F後) → キック(15F後)
//     CPUは、動ける時に間合いに合うパターンを重み付きでランダムに選び、手順を順番に実行する。
//   ・パターンの手順・重み・間合いは、すべてInspectorで難易度ごとに編集できる。
//   ・反応系（ガード／対空／追い打ち／ガード後の反撃）も難易度ごとの確率で設定する。
//   ・Playerへの入力は Player.AiPress / AiSetMove（Player_AI_patch.txt のAPI）を使う。
//   ・移動は「+Z / -Z」の世界軸。相手がZの+側にいれば x=+1 で近づく（Player.csの Move() と同じ）。
//=====================================================
[DefaultExecutionOrder(-10)] // Player.Update より先に入力を決める
[RequireComponent(typeof(Player))]
public class PlayerCPU : MonoBehaviour
{
    //-----------------------------------------------------
    // 行動パターンの部品
    //-----------------------------------------------------
    public enum CpuAction
    {
        Punch,        // パンチ
        Kick,         // キック
        DownPunch,    // 下パンチ（下を軽く倒す）
        CrouchPunch,  // しゃがみパンチ
        UpPunch,      // 上パンチ
        CrouchKick,   // しゃがみ（下）キック
        UpKick,       // 上キック
        Throw,        // 投げ
        Guard,        // 仁王立ち
        Jump,         // その場ジャンプ（framesの間そのまま待つ）
        JumpForward,  // 相手へ向かってジャンプ（framesの間、前入力を保つ）
        AirAttack,    // 空中攻撃（空中にいる時だけ出る。飛び蹴り）
        Special,      // 必殺技（ゲージが足りなければ飛ばす）
        Forward,      // 前進（framesの間）
        Back,         // 後退（framesの間。漢気ゲージが減る）
        Wait          // 待つ（framesの間）
    }

    [System.Serializable]
    public class Step
    {
        public CpuAction action = CpuAction.Punch;
        [Tooltip("Forward/Back/Wait/Jump/JumpForward：その動作を続けるフレーム数。\nそれ以外（攻撃など）：技を出して、動けるようになった後に、次の手順まで空けるフレーム数（小さいほど連続技が速い）。60F=1秒")]
        public int frames = 10;
    }

    [System.Serializable]
    public class Pattern
    {
        public string name = "パターン";
        [Tooltip("選ばれやすさ。大きいほど選ばれやすい。0なら選ばれない。")]
        [Min(0f)] public float weight = 1f;
        [Tooltip("このパターンを選べる最短のZ距離")]
        public float minDistance = 0f;
        [Tooltip("このパターンを選べる最長のZ距離（遠距離用は大きな値）")]
        public float maxDistance = 1.6f;
        [Tooltip("ONなら、必殺技が撃てるゲージがある時だけ選ばれる")]
        public bool requiresSpecialGauge = false;
        public List<Step> steps = new List<Step>();
    }

    [System.Serializable]
    public class Profile
    {
        public string label = "Normal";

        [Header("反応・テンポ")]
        [Tooltip("パターンとパターンの間（やられから復帰した直後も）に空ける最短フレーム数（60F=1秒）。大きいほど動きがゆっくり")]
        public int thinkMinFrames = 15;
        public int thinkMaxFrames = 30;
        [Tooltip("次の行動を選ぶ時に『何もしない』を選ぶ確率（ぼんやり）")]
        [Range(0f, 1f)] public float idleChance = 0.15f;

        [Header("反応系")]
        [Tooltip("攻撃・追い打ちの判定に使う間合い（Z距離）")]
        public float attackRange = 1.6f;
        [Tooltip("相手が攻撃中で、この距離以内の時にガードを考える")]
        public float guardRange = 2.0f;
        [Tooltip("相手が攻撃中・間合い内の時に仁王立ちする確率")]
        [Range(0f, 1f)] public float guardChance = 0.4f;
        [Tooltip("相手が空中にいて間合い内の時に、上パンチで迎撃する確率")]
        [Range(0f, 1f)] public float antiAirChance = 0.3f;
        [Tooltip("相手がやられ中（動けない）で間合い内の時に、すぐ攻めに行く確率（待たずにパターンを選ぶ）")]
        [Range(0f, 1f)] public float pressureChance = 0.4f;
        [Tooltip("ガードを終えた直後に、反撃する確率")]
        [Range(0f, 1f)] public float counterAfterGuardChance = 0.3f;
        public List<Step> counterSteps = new List<Step>();

        [Header("ダウン中の復活連打")]
        [Tooltip("連打の間隔（フレーム）。小さいほど速く連打する。")]
        public int mashIntervalFrames = 9;
        [Tooltip("連打間隔のゆらぎ（フレーム）。間隔を ±この値 の範囲でランダムに変えて、機械的になりすぎないようにする。0なら一定間隔。")]
        public int mashJitterFrames = 2;
        [Tooltip("漢気ゲージが足りている時、何回連打してから漢気復活（L1）を押すか。0なら1回目で即復活。大きいほど、しっかり連打してからゲージを使う。")]
        public int kankiReviveAfterMashes = 4;

        [Header("行動パターン（間合い・重み・手順）")]
        public List<Pattern> patterns = new List<Pattern>();
    }

    [Header("難易度プロファイル（0=Easy / 1=Normal / 2=Hard）")]
    [Tooltip("初期値を入れ直したい時は、コンポーネント右上の︙メニューから Reset を選ぶ。")]
    [SerializeField] Profile[] profiles = DefaultProfiles();

    [Header("有効化の条件（全キャラのプレハブに付けておいても、CPU側だけがAI操作になる）")]
    [Tooltip("ONの間は、CPU戦（CpuBattleSession.IsCpuBattle）で、かつ PlayerName が下の Cpu Player Name と一致するキャラだけがAI操作になる。それ以外（1Pや対人戦）では、このコンポーネントは自動で無効になり何もしない。")]
    [SerializeField] bool onlyInCpuBattle = true;
    public enum CpuIdentifyMode
    {
        SelectedCharacter, // セレクトで選んだキャラ（CpuBattleSession）で判定。同キャラ同士・判定不能な時は PlayerName で判定
        PlayerName         // PlayerName だけで判定
    }
    [Tooltip("CPUかどうかの判定方法。SelectedCharacter＝キャラセレクトで「CPUが選んだキャラ」と一致するものをCPU、「1Pが選んだキャラ」と一致するものを人間とする。1Pとcpuが同じキャラを選んだ場合は、同じキャラのオブジェクトが2体になるので PlayerName で見分ける。")]
    [SerializeField] CpuIdentifyMode identifyMode = CpuIdentifyMode.SelectedCharacter;
    [Tooltip("このキャラの名前。キャラセレクトの Characters の Character Name と同じ文字にする。空なら、オブジェクト名（末尾の (Clone) は除く）を使う。")]
    [SerializeField] string characterName = "";
    [Tooltip("PlayerName で判定する時／同キャラ同士の時に、CPUとして扱うキャラの PlayerName。CPU戦では人間が1P、CPUが2P側なので、通常は \"P2\"。")]
    [SerializeField] string cpuPlayerName = "P2";

    [Header("デバッグ")]
    [Tooltip("ONにすると CpuBattleSession を無視して下の番号で固定する（シーン単体テスト用）。ONの間は上の有効化条件も無視して、必ずAI操作になる。")]
    [SerializeField] bool overrideDifficulty = false;
    [SerializeField, Range(0, 2)] int debugDifficultyIndex = 1;
    [SerializeField] bool logDecisions = false;

    Player player;
    float mashTimer;
    int downMashCount;         // 今回のダウン中に連打した回数
    bool wasDown;              // 前フレームもダウン中だったか
    bool frozenForResult;      // リザルト画面などで、AIの操作を止めているか
    float gapTimer;            // 次の判断／手順までの待ち（フレーム）
    float moveX, moveY;
    bool attackYPending;       // 上/しゃがみ入力は、技を出した次のフレームで戻す
    bool wasHelpless;
    bool prevGuarding;

    // 実行中のパターン
    List<Step> active;
    int stepIndex;
    bool stepStarted;
    float stepTimer;
    float waitCounter;

    bool aiActive;            // AI操作として有効化済みか
    int activationWaitFrames; // PlayerName が決まるのを待ったフレーム数

    int ProfileIndex
    {
        get
        {
            if (overrideDifficulty) return Mathf.Clamp(debugDifficultyIndex, 0, 2);
            return Mathf.Clamp((int)CpuBattleSession.Difficulty, 0, 2);
        }
    }

    Profile Current => profiles[Mathf.Clamp(ProfileIndex, 0, profiles.Length - 1)];

    void Awake()
    {
        player = GetComponent<Player>();
    }

    void OnEnable()
    {
        if (player == null) player = GetComponent<Player>();
        aiActive = false;          // 有効化の判定は、PlayerName が決まった後の最初のUpdateで行う
        activationWaitFrames = 0;
        AbortPattern();
    }

    void OnDisable()
    {
        if (player != null && aiActive) player.SetAiControlled(false);
        aiActive = false;
    }

    // このキャラの名前（Inspectorの Character Name、空ならオブジェクト名から (Clone) を除いたもの）
    string MyCharacterName()
    {
        if (!string.IsNullOrEmpty(characterName)) return characterName;
        string n = gameObject.name;
        int i = n.IndexOf("(Clone)");
        return i >= 0 ? n.Substring(0, i).Trim() : n.Trim();
    }

    // キャラセレクトの結果（CpuBattleSession）と照らして、CPUか人間かを判定する。
    // 1Pとcpuのどちらか片方だけに一致した時だけ true を返す（isCpuに結果を入れる）。
    // 両方に一致（同キャラ同士）／どちらにも一致しない場合は false を返し、PlayerName での判定に任せる。
    bool JudgeBySelectedCharacter(out bool isCpu)
    {
        string me = MyCharacterName();
        string cpuName = CpuBattleSession.CpuCharacterName;
        string humanName = CpuBattleSession.PlayerCharacterName;

        bool matchCpu = !string.IsNullOrEmpty(cpuName) && me == cpuName;
        bool matchHuman = !string.IsNullOrEmpty(humanName) && me == humanName;

        isCpu = matchCpu && !matchHuman;
        return matchCpu != matchHuman;
    }

    // CPU側か人間側かを判定する（副作用なし）。
    //   戻り値：1=CPU／0=人間／-1=まだ判定できない（PlayerName が決まるのを待っている）
    int DecideSide(out string reason)
    {
        reason = "テスト（Override Difficulty）";
        if (overrideDifficulty || !onlyInCpuBattle) return 1;

        if (!CpuBattleSession.IsCpuBattle)
        {
            reason = "CPU戦ではない";
            return 0;
        }

        if (identifyMode == CpuIdentifyMode.SelectedCharacter && JudgeBySelectedCharacter(out bool isCpu))
        {
            reason = isCpu ? "CPUが選んだキャラ" : "1Pが選んだキャラ";
            return isCpu ? 1 : 0;
        }

        // PlayerName で判定（PlayerName は生成側が設定するので、決まるまで少し待つ）
        if (player == null || string.IsNullOrEmpty(player.PlayerName)) return -1;
        reason = $"PlayerName={player.PlayerName}";
        return player.PlayerName == cpuPlayerName ? 1 : 0;
    }

    // このキャラがCPU側か（AI有効化済み、またはこれから有効化される予定か）。リザルト画面の制御が使う。
    public bool IsCpuSide
    {
        get
        {
            if (aiActive) return true;
            return DecideSide(out _) == 1;
        }
    }

    // リザルト画面などで、CPUの操作を止める／再開する。止めている間は、移動・攻撃・連打の入力を一切出さない。
    public void FreezeForResult(bool on)
    {
        frozenForResult = on;
        if (on)
        {
            AbortPattern();
            if (player != null && aiActive) player.AiSetMove(Vector2.zero);
        }
    }

    // このキャラがCPUかどうかを判定し、CPUならAI操作を有効化する。判定できない間は false を返して待つ。
    bool TryActivate()
    {
        int side = DecideSide(out string reason);
        if (side < 0)
        {
            activationWaitFrames++;
            if (activationWaitFrames == 120)
                Debug.LogWarning("[PlayerCPU] PlayerName が空のままです。CPU側のキャラの PlayerName に Cpu Player Name と同じ名前を設定してください。", this);
            return false;
        }

        bool shouldBeCpu = side == 1;
        if (logDecisions) Debug.Log($"[PlayerCPU] 判定：{(shouldBeCpu ? "CPU" : "人間")}（{reason} / キャラ名={MyCharacterName()}）", this);

        if (!shouldBeCpu)
        {
            enabled = false; // 1Pや対人戦のキャラには何もしない
            return false;
        }

        player.SetAiControlled(true);

        // 人間用の入力が混ざらないようにする
        var pi = GetComponent<PlayerInput>();
        if (pi != null) pi.enabled = false;

        aiActive = true;
        gapTimer = Current.thinkMaxFrames; // 開始直後は少し待つ
        if (logDecisions) Debug.Log($"[PlayerCPU:{Current.label}] AI操作を有効化（{player.PlayerName}）", this);
        return true;
    }

    void Reset()
    {
        profiles = DefaultProfiles();
    }

    //-----------------------------------------------------
    // メインループ
    //-----------------------------------------------------
    // 連打の次の間隔（フレーム）。難易度ごとの mashIntervalFrames を基準に、mashJitterFrames ぶんゆらがせる
    float NextMashInterval(Profile p)
    {
        int j = Mathf.Max(0, p.mashJitterFrames);
        float v = p.mashIntervalFrames + (j > 0 ? Random.Range(-j, j + 1) : 0);
        return Mathf.Max(1f, v);
    }

    void Update()
    {
        if (player == null) return;
        if (!aiActive && !TryActivate()) return;
        if (!player.IsAiControlled) return;

        // リザルト画面など：CPUは何も操作しない（移動・攻撃・ダウン中の連打も含めて止める）
        if (frozenForResult)
        {
            player.AiSetMove(Vector2.zero);
            return;
        }

        float frames = Time.deltaTime * Player.FramesPerSecond;
        Profile p = Current;

        // ダウン中：連打で根性復活を目指す
        if (player.HP <= 0)
        {
            AbortPattern();
            player.AiSetMove(Vector2.zero);

            // ダウンした直後：連打数を数え直し、最初の1回は1間隔ぶん待ってから押す
            if (!wasDown)
            {
                wasDown = true;
                downMashCount = 0;
                mashTimer = NextMashInterval(p);
            }

            mashTimer -= frames;
            if (mashTimer <= 0f)
            {
                mashTimer += NextMashInterval(p);   // 余りを引き継いで、フレームレートが変わっても平均速度を保つ
                downMashCount++;

                // 1回の連打につきボタンは1つだけ押す（以前はパンチと必殺技を同時に押して連打数が2倍になっていた）。
                // 漢気ゲージが足りていて、規定回数ぶん連打したあとは、その1回をL1（漢気復活）にする。
                bool useKanki = player.AiCanKankiRevive && downMashCount > Mathf.Max(0, p.kankiReviveAfterMashes);
                player.AiPress(useKanki ? Player.AiButton.Special : Player.AiButton.Punch);
            }
            return;
        }
        wasDown = false;

        // 開始演出・復活演出中は何もしない
        if (Player.IsActionFrozen)
        {
            moveX = moveY = 0f;
            player.AiSetMove(Vector2.zero);
            return;
        }

        if (attackYPending)
        {
            moveY = 0f;
            attackYPending = false;
        }

        // やられ・掴まれ・吹っ飛び中：パターンは中断し、復帰後に少し間を置く（反応遅れ）
        if (player.AiIsHelpless)
        {
            AbortPattern();
            wasHelpless = true;
            prevGuarding = false;
            moveX = moveY = 0f;
            player.AiSetMove(Vector2.zero);
            return;
        }
        if (wasHelpless)
        {
            wasHelpless = false;
            gapTimer = Random.Range(p.thinkMinFrames, p.thinkMaxFrames + 1);
        }

        // ガードを終えた直後の反撃
        bool guarding = player.AiIsGuarding;
        if (prevGuarding && !guarding && active == null && p.counterSteps != null && p.counterSteps.Count > 0
            && Random.value < p.counterAfterGuardChance)
        {
            StartPattern("ガード後の反撃", p.counterSteps);
            gapTimer = 0f;
        }
        prevGuarding = guarding;

        // 攻撃中・ガード中などで動けない間は入力を止める（空中は動ける扱い）
        bool free = player.AiCanAct;
        bool air = player.AiIsInAir;
        if (!free && !air)
        {
            moveX = moveY = 0f;
            player.AiSetMove(Vector2.zero);
            return;
        }

        if (gapTimer > 0f)
        {
            gapTimer -= frames;
            moveX = moveY = 0f;
        }
        else if (active != null)
        {
            RunSteps(p, frames);
        }
        else
        {
            Think(p);
        }

        player.AiSetMove(new Vector2(moveX, moveY));
    }

    //-----------------------------------------------------
    // 次の行動を決める
    //-----------------------------------------------------
    void Think(Profile p)
    {
        moveX = 0f;
        moveY = 0f;

        Transform opp = player.AiOpponent;
        if (opp == null) return;

        float dist = Mathf.Abs(opp.position.z - transform.position.z);
        Player oppPlayer = player.AiOpponentPlayer;

        // 空中にいる間は、間合いに入っていれば空中攻撃
        if (player.AiIsInAir)
        {
            if (dist <= p.attackRange * 1.2f) Press(Player.AiButton.Punch, "空中攻撃");
            return;
        }

        // ① ガード：相手が攻撃中で間合い内
        if (oppPlayer != null && oppPlayer.AiIsBusyAttacking && dist <= p.guardRange
            && Random.value < p.guardChance)
        {
            Press(Player.AiButton.Guard, "ガード");
            gapTimer = Random.Range(p.thinkMinFrames, p.thinkMaxFrames + 1) * 0.5f;
            return;
        }

        // ② 対空：相手が空中で間合い内 → 上パンチ
        if (oppPlayer != null && oppPlayer.AiIsInAir && dist <= p.attackRange * 1.2f
            && Random.value < p.antiAirChance)
        {
            StartPattern("対空", new List<Step> { new Step { action = CpuAction.UpPunch, frames = 20 } });
            return;
        }

        // ③ 追い打ち：相手が動けない間は、待たずにすぐパターンを選ぶ
        bool pressure = oppPlayer != null && oppPlayer.AiIsHelpless && dist <= p.attackRange
                        && Random.value < p.pressureChance;

        // ④ 何もしない（ぼんやり）
        if (!pressure && Random.value < p.idleChance)
        {
            gapTimer = Random.Range(p.thinkMinFrames, p.thinkMaxFrames + 1);
            return;
        }

        // ⑤ 間合いに合うパターンを重み付きで選ぶ
        Pattern picked = PickPattern(p, dist);
        if (picked != null)
        {
            StartPattern(picked.name, picked.steps);
            return;
        }

        // 合うパターンが無い：遠ければ近づき、近すぎれば少し様子を見る
        float dir = opp.position.z >= transform.position.z ? 1f : -1f;
        if (dist > p.attackRange)
        {
            StartPattern("接近", new List<Step> { new Step { action = CpuAction.Forward, frames = 10 } });
        }
        else
        {
            gapTimer = Random.Range(p.thinkMinFrames, p.thinkMaxFrames + 1);
        }
    }

    Pattern PickPattern(Profile p, float dist)
    {
        if (p.patterns == null) return null;

        float total = 0f;
        foreach (var pat in p.patterns)
        {
            if (!IsEligible(pat, dist)) continue;
            total += pat.weight;
        }
        if (total <= 0f) return null;

        float r = Random.value * total;
        foreach (var pat in p.patterns)
        {
            if (!IsEligible(pat, dist)) continue;
            r -= pat.weight;
            if (r <= 0f) return pat;
        }
        return null;
    }

    bool IsEligible(Pattern pat, float dist)
    {
        if (pat == null || pat.weight <= 0f || pat.steps == null || pat.steps.Count == 0) return false;
        if (dist < pat.minDistance || dist > pat.maxDistance) return false;
        if (pat.requiresSpecialGauge && !player.AiCanUseSpecial) return false;
        return true;
    }

    //-----------------------------------------------------
    // パターンの実行
    //-----------------------------------------------------
    void StartPattern(string patternName, List<Step> steps)
    {
        if (steps == null || steps.Count == 0) return;
        active = steps;
        stepIndex = 0;
        stepStarted = false;
        stepTimer = 0f;
        waitCounter = 0f;
        if (logDecisions) Debug.Log($"[PlayerCPU:{Current.label}] パターン開始: {patternName}", this);
    }

    void AbortPattern()
    {
        active = null;
        stepIndex = 0;
        stepStarted = false;
        stepTimer = 0f;
        waitCounter = 0f;
        moveX = moveY = 0f;
    }

    // 1つの手順を終えて次へ進む。gapは次の手順までの待ち。最後の手順なら、通常の間（think）も足す。
    void AdvanceStep(int gap)
    {
        stepIndex++;
        stepStarted = false;
        waitCounter = 0f;
        gapTimer = Mathf.Max(0, gap);

        if (active == null || stepIndex >= active.Count)
        {
            active = null;
            Profile p = Current;
            gapTimer = Mathf.Max(gapTimer, Random.Range(p.thinkMinFrames, p.thinkMaxFrames + 1));
        }
    }

    void RunSteps(Profile p, float frames)
    {
        if (active == null || stepIndex >= active.Count) { AbortPattern(); return; }

        Transform opp = player.AiOpponent;
        float dir = (opp != null && opp.position.z < transform.position.z) ? -1f : 1f;
        Step s = active[stepIndex];
        bool free = player.AiCanAct;

        switch (s.action)
        {
            case CpuAction.Forward:
            case CpuAction.Back:
            case CpuAction.Wait:
                if (!stepStarted) { stepStarted = true; stepTimer = Mathf.Max(1, s.frames); }
                moveY = 0f;
                moveX = s.action == CpuAction.Forward ? dir : s.action == CpuAction.Back ? -dir : 0f;
                stepTimer -= frames;
                if (stepTimer <= 0f) { moveX = 0f; AdvanceStep(0); }
                return;

            case CpuAction.Jump:
            case CpuAction.JumpForward:
                {
                    float jx = s.action == CpuAction.JumpForward ? dir : 0f;
                    if (!stepStarted)
                    {
                        if (!free) { WaitOrAbort(frames); return; }
                        stepStarted = true;
                        stepTimer = Mathf.Max(1, s.frames);
                        moveY = 0f;
                        moveX = jx;
                        Press(Player.AiButton.Jump, "ジャンプ");
                        return;
                    }
                    moveX = jx;
                    stepTimer -= frames;
                    if (stepTimer <= 0f) { moveX = 0f; AdvanceStep(0); }
                    return;
                }

            case CpuAction.AirAttack:
                if (!stepStarted) { stepStarted = true; stepTimer = 40f; }
                if (player.AiIsInAir)
                {
                    moveX = 0f;
                    Press(Player.AiButton.Punch, "空中攻撃");
                    AdvanceStep(s.frames);
                }
                else
                {
                    stepTimer -= frames;
                    if (stepTimer <= 0f) AbortPattern(); // 空中に出られなかった
                }
                return;

            default:
                // 地上のボタン操作：動ける状態になるまで待つ（長く待たされたら中断）
                if (s.action == CpuAction.Special && !player.AiCanUseSpecial) { AdvanceStep(0); return; }
                if (!free) { WaitOrAbort(frames); return; }
                waitCounter = 0f;
                PressGroundAction(s.action);
                AdvanceStep(s.frames);
                return;
        }
    }

    void WaitOrAbort(float frames)
    {
        waitCounter += frames;
        if (waitCounter > 90f) AbortPattern();
    }

    // Playerの技の出し分け：y<=-0.43でしゃがみ系、-0.2〜-0.43で下パンチ、y>0.25で上系（地上のみ）
    void PressGroundAction(CpuAction a)
    {
        moveX = 0f;
        moveY = 0f;
        Player.AiButton btn;
        string label = a.ToString();

        switch (a)
        {
            case CpuAction.Kick:        btn = Player.AiButton.Kick; break;
            case CpuAction.DownPunch:   btn = Player.AiButton.Punch; moveY = -0.3f; break;
            case CpuAction.CrouchPunch: btn = Player.AiButton.Punch; moveY = -1f; break;
            case CpuAction.UpPunch:     btn = Player.AiButton.Punch; moveY = 1f; break;
            case CpuAction.CrouchKick:  btn = Player.AiButton.Kick; moveY = -1f; break;
            case CpuAction.UpKick:      btn = Player.AiButton.Kick; moveY = 1f; break;
            case CpuAction.Throw:       btn = Player.AiButton.Throw; break;
            case CpuAction.Guard:       btn = Player.AiButton.Guard; break;
            case CpuAction.Special:     btn = Player.AiButton.Special; break;
            default:                    btn = Player.AiButton.Punch; break;
        }

        attackYPending = moveY != 0f;
        Press(btn, label);
    }

    void Press(Player.AiButton b, string label)
    {
        player.AiPress(b);
        if (logDecisions) Debug.Log($"[PlayerCPU:{Current.label}] {label}", this);
    }

    //=====================================================
    // 難易度ごとの初期パターン
    //   （数値はあくまで初期値。間合い・重み・手順はInspectorで自由に変えられる）
    //=====================================================
    const float Near = 1.6f;   // 通常攻撃の間合い（キャラの大きさに合わせて調整）
    const float Grab = 1.0f;   // 投げの間合い
    const float Far = 99f;

    static Step S(CpuAction a, int frames) { return new Step { action = a, frames = frames }; }

    static Pattern P(string name, float weight, float min, float max, bool gauge, params Step[] steps)
    {
        return new Pattern
        {
            name = name, weight = weight, minDistance = min, maxDistance = max,
            requiresSpecialGauge = gauge, steps = new List<Step>(steps)
        };
    }

    static Profile[] DefaultProfiles()
    {
        // ---------------- Easy：受け身で単調。単発技が中心で、ほとんど守らない ----------------
        var easy = new Profile
        {
            label = "Easy",
            thinkMinFrames = 30, thinkMaxFrames = 50, idleChance = 0.35f,
            attackRange = Near, guardRange = 2.0f,
            guardChance = 0.10f, antiAirChance = 0.05f, pressureChance = 0.10f,
            counterAfterGuardChance = 0.10f,
            counterSteps = new List<Step> { S(CpuAction.Punch, 20) },
            mashIntervalFrames = 14, mashJitterFrames = 3, kankiReviveAfterMashes = 8,
            patterns = new List<Pattern>
            {
                P("接近",       5f, Near, Far, false, S(CpuAction.Forward, 20)),
                P("様子見",     3f, 0f,   Far, false, S(CpuAction.Wait, 40)),
                P("単発パンチ", 4f, 0f,   Near, false, S(CpuAction.Punch, 30)),
                P("単発キック", 2f, 0f,   Near, false, S(CpuAction.Kick, 40)),
                P("後退",       1f, 0f,   Near, false, S(CpuAction.Back, 20)),
                P("必殺技",     0.5f, 0f, Near, true,  S(CpuAction.Special, 60)),
            }
        };

        // ---------------- Normal：連打・投げ・しゃがみ・飛び込み・ガード固めを混ぜる ----------------
        var normal = new Profile
        {
            label = "Normal",
            thinkMinFrames = 15, thinkMaxFrames = 30, idleChance = 0.15f,
            attackRange = Near, guardRange = 2.0f,
            guardChance = 0.40f, antiAirChance = 0.35f, pressureChance = 0.40f,
            counterAfterGuardChance = 0.40f,
            counterSteps = new List<Step> { S(CpuAction.Punch, 10), S(CpuAction.Kick, 20) },
            mashIntervalFrames = 9, mashJitterFrames = 2, kankiReviveAfterMashes = 5,
            patterns = new List<Pattern>
            {
                P("接近",           4f,   Near, Far, false, S(CpuAction.Forward, 15)),
                P("飛び込み",       1f,   2.0f, Far, false, S(CpuAction.JumpForward, 18), S(CpuAction.AirAttack, 20)),
                P("2連パンチ",      4f,   0f,   Near, false, S(CpuAction.Punch, 10), S(CpuAction.Punch, 25)),
                P("パンチ→キック", 3f,   0f,   Near, false, S(CpuAction.Punch, 8), S(CpuAction.Kick, 25)),
                P("しゃがみパンチ", 2f,   0f,   Near, false, S(CpuAction.CrouchPunch, 20)),
                P("投げ",           1.5f, 0f,   Grab, false, S(CpuAction.Throw, 30)),
                P("差し込み",       1.5f, 0.8f, Near, false, S(CpuAction.Back, 12), S(CpuAction.Forward, 10), S(CpuAction.Kick, 25)),
                P("ガード固め",     1.5f, 0f,   Near, false, S(CpuAction.Guard, 20), S(CpuAction.Wait, 15)),
                P("必殺技",         2f,   0f,   Near, true,  S(CpuAction.Special, 50)),
            }
        };

        // ---------------- Hard：速い反応で連続技・中下段・間合い管理・ガード→反撃を使い分ける ----------------
        var hard = new Profile
        {
            label = "Hard",
            thinkMinFrames = 6, thinkMaxFrames = 14, idleChance = 0.03f,
            attackRange = Near, guardRange = 2.2f,
            guardChance = 0.75f, antiAirChance = 0.80f, pressureChance = 0.85f,
            counterAfterGuardChance = 0.80f,
            counterSteps = new List<Step> { S(CpuAction.Punch, 4), S(CpuAction.Punch, 4), S(CpuAction.Kick, 15) },
            mashIntervalFrames = 6, mashJitterFrames = 1, kankiReviveAfterMashes = 3,
            patterns = new List<Pattern>
            {
                P("接近",           3f,   Near, Far, false, S(CpuAction.Forward, 10)),
                P("飛び込み",       2f,   1.8f, Far, false, S(CpuAction.JumpForward, 15), S(CpuAction.AirAttack, 10)),
                P("3連コンボ",      4f,   0f,   Near, false, S(CpuAction.Punch, 4), S(CpuAction.Punch, 4), S(CpuAction.Kick, 15)),
                P("中下段ミックス", 3f,   0f,   Near, false, S(CpuAction.Punch, 5), S(CpuAction.CrouchPunch, 5), S(CpuAction.UpKick, 12)),
                P("投げ連携",       2.5f, 0f,   Grab, false, S(CpuAction.Throw, 15)),
                P("差し込み",       2.5f, 0.8f, 1.8f, false, S(CpuAction.Back, 10), S(CpuAction.Forward, 8), S(CpuAction.Kick, 10), S(CpuAction.Punch, 12)),
                P("ガード→反撃",    1.5f, 0f,   Near, false, S(CpuAction.Guard, 12), S(CpuAction.Punch, 6), S(CpuAction.Kick, 15)),
                P("必殺技",         4f,   0f,   Near, true,  S(CpuAction.Special, 30)),
            }
        };

        return new[] { easy, normal, hard };
    }
}
