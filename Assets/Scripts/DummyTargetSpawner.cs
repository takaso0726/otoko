using UnityEngine;
using UnityEngine.InputSystem;

// Pキーで「的（ダミー）」を出現させるデバッグ用スクリプト。
//   ・Pキー：ダミーを生成（すでにいる場合は消して作り直す）
//   ・↑キー：ダミーが行動できる最速のタイミングでジャンプ
//   ・←キー：ダミーが行動できる最速のタイミングでパンチ
//   ・ダミーの頭上にHPをテキスト表示する（IMGUI。Canvas等の準備は不要）
// シーン上の適当なGameObject（GameMNGなど）にアタッチして、Dummy PrefabにPlayerのプレハブを設定してください。
public class DummyTargetSpawner : MonoBehaviour
{
    [Header("生成設定")]
    [Tooltip("ダミーとして出すPlayerのプレハブ（P2用のプレハブなど）。")]
    [SerializeField] Player dummyPrefab;
    [Tooltip("ダミーを出す／作り直すキー。")]
    [SerializeField] Key spawnKey = Key.P;
    [Tooltip("ダミーのtag/layerに使う名前（例：P2 → 親=P2、各部位=P2Attack、layer=P2）。")]
    [SerializeField] string dummyLabel = "P2";
    [Tooltip("基準にするプレイヤーの名前（Player.PlayerName）。見つからなければシーン内の最初のPlayerを使う。")]
    [SerializeField] string ownerPlayerName = "P1";
    [Tooltip("基準プレイヤーからダミーを出す方向（ワールド座標。横スクロールのZ軸なら (0,0,1)）。")]
    [SerializeField] Vector3 spawnDirection = new Vector3(0f, 0f, 1f);
    [Tooltip("基準プレイヤーからダミーまでの距離。")]
    [SerializeField] float spawnDistance = 3f;
    [Tooltip("ONにすると、GameMNGの2P枠（p2）が空の時だけ、ダミーを2Pとして登録する。\n" +
             "（フレームメーター・HPバー・カメラ追従は、GameMNGのp1/p2を見ているため。本物の2Pがいる時は差し替えない）")]
    [SerializeField] bool registerAsP2WhenEmpty = true;

    [Header("ダミーを操作するキー（押すと行動を予約し、動ける最速のフレームで実行）")]
    [SerializeField] Key jumpKey = Key.UpArrow;
    [SerializeField] Key punchKey = Key.LeftArrow;

    [Header("HPテキスト表示")]
    [SerializeField] bool showHpText = true;
    [Tooltip("ダミーの足元からテキストまでの高さ（ワールド座標）。")]
    [SerializeField] float hpTextHeight = 2.8f;
    [SerializeField, Range(10, 80)] int hpTextFontSize = 28;
    [SerializeField] Color hpTextColor = Color.white;

    Player dummy;
    GUIStyle hpStyle;

    void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null) return;

        if (kb[spawnKey].wasPressedThisFrame) Spawn();

        if (dummy == null) return;
        if (kb[jumpKey].wasPressedThisFrame) dummy.ReserveDummyAction(Player.DummyAction.Jump);
        if (kb[punchKey].wasPressedThisFrame) dummy.ReserveDummyAction(Player.DummyAction.Punch);
    }

    void Spawn()
    {
        if (dummyPrefab == null)
        {
            Debug.LogWarning("[DummyTargetSpawner] Dummy Prefab が未設定です。Inspectorで Player のプレハブを設定してください。", this);
            return;
        }

        if (dummy != null) Destroy(dummy.gameObject);

        Player owner = FindOwner();
        GameMNG mng = FindAnyObjectByType<GameMNG>();
        // 2P枠が空（または前回のダミー）の時だけ、ダミーを2Pとして登録する
        bool takeP2Slot = registerAsP2WhenEmpty && owner != null && mng != null
                          && (mng.p2 == null || mng.p2.IsDummy);
        Vector3 dir = spawnDirection.sqrMagnitude > 0.0001f ? spawnDirection.normalized : Vector3.forward;
        Vector3 pos = owner != null ? owner.transform.position + dir * spawnDistance : transform.position;
        Quaternion rot = owner != null ? Quaternion.LookRotation(-dir, Vector3.up) : Quaternion.identity; // 基準プレイヤーの方を向く

        // 非アクティブな親の下で生成する。
        // こうするとPlayerInputのOnEnableが走る前に無効化でき、他プレイヤーのコントローラー／キーボードを奪わない。
        GameObject holder = new GameObject("DummyHolder");
        holder.SetActive(false);

        Player d = Instantiate(dummyPrefab, holder.transform);
        PlayerInput pi = d.GetComponent<PlayerInput>();
        if (pi != null) pi.enabled = false;
        d.SetDummyMode(true);
        d.PlayerName = takeP2Slot ? "P2" : "Dummy"; // GameMNGは"P1"/"P2"の名前でHPバー等を振り分けている
        if (takeP2Slot) d.PLayerTagName = "P2";
        d.transform.SetPositionAndRotation(pos, rot);

        d.transform.SetParent(null, true); // ここでAwakeが走る
        Destroy(holder);

        d.name = "Dummy";
        d.ApplyPlayerTagAndLayer(dummyLabel); // 親を外した後でないと、transform.rootが正しく取れない

        if (owner != null)
        {
            d.enemyPlayer = owner;
            if (owner.enemyPlayer == null) owner.enemyPlayer = d; // 相手が未設定の時だけ、ダミーを相手にする
        }

        dummy = d;

        if (takeP2Slot)
        {
            var cam = FindAnyObjectByType<FightingCameraController>();
            if (cam != null)
            {
                d.fightingCamera = cam;
                cam.RegisterTarget(d.transform);
            }
            mng.SetPlayers(owner, d, cam); // フレームメーター・HPバーなどがダミーを2Pとして扱えるようにする
        }
    }

    Player FindOwner()
    {
        Player first = null;
        foreach (Player p in FindObjectsByType<Player>(FindObjectsSortMode.None))
        {
            if (p == dummy || p.IsDummy || !p.gameObject.activeInHierarchy) continue;
            if (p.PlayerName == ownerPlayerName) return p;
            if (first == null) first = p;
        }
        return first;
    }

    void OnGUI()
    {
        if (!showHpText || dummy == null) return;

        Camera cam = Camera.main;
        if (cam == null) return;

        Vector3 sp = cam.WorldToScreenPoint(dummy.transform.position + Vector3.up * hpTextHeight);
        if (sp.z < 0f) return; // カメラの後ろ

        if (hpStyle == null)
        {
            hpStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold,
            };
        }
        hpStyle.fontSize = hpTextFontSize;

        string text = $"HP {dummy.HP} / {dummy.maxHP}";
        Rect r = new Rect(sp.x - 200f, Screen.height - sp.y - 25f, 400f, 50f);

        // 見やすいように黒い縁取りを付ける
        Color prev = GUI.color;
        GUI.color = Color.black;
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, hpStyle);
        GUI.color = hpTextColor;
        GUI.Label(r, text, hpStyle);
        GUI.color = prev;
    }
}
