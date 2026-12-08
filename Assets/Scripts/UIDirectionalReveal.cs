using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// UIのImageを、指定した向きに沿って少しずつ表示していく（ワイプ）コンポーネント。
/// 例：向き(1,-1)なら、左上から右下に向かって表示され、最後に右下が表示される。
///     向き(1,0) なら、左から右へ表示されていく。
/// 向きは「画面上の向き」で指定する（localScaleで左右反転していても、画面上の向きどおりに表示される）。
/// CutInEffectが自動でImageに追加するので、手動でアタッチする必要はない。
/// </summary>
[RequireComponent(typeof(Graphic))]
public class UIDirectionalReveal : BaseMeshEffect
{
    [Tooltip("表示の進み具合（0=何も表示しない / 1=全部表示）")]
    [Range(0f, 1f)]
    [SerializeField] private float progress = 1f;

    [Tooltip("表示が進んでいく向き（画面上の向き）。(1,-1)で左上→右下、(1,0)で左→右")]
    [SerializeField] private Vector2 direction = Vector2.right;

    public float Progress
    {
        get => progress;
        set
        {
            value = Mathf.Clamp01(value);
            if (Mathf.Approximately(progress, value)) return;
            progress = value;
            Refresh();
        }
    }

    public Vector2 Direction
    {
        get => direction;
        set
        {
            direction = value;
            Refresh();
        }
    }

    private void Refresh()
    {
        if (graphic != null) graphic.SetVerticesDirty();
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
        base.OnValidate();
        Refresh();
    }
#endif

    private static readonly List<UIVertex> triangleStream = new List<UIVertex>(64);
    private static readonly List<UIVertex> outputStream = new List<UIVertex>(64);
    private static readonly List<UIVertex> polySrc = new List<UIVertex>(8);
    private static readonly List<UIVertex> polyDst = new List<UIVertex>(8);

    public override void ModifyMesh(VertexHelper vh)
    {
        if (!IsActive() || progress >= 1f) return; // 全部表示なら何もしない
        if (progress <= 0f)                        // 何も表示しない
        {
            vh.Clear();
            return;
        }

        // 画面上の向き → ローカル座標の向き（localScaleで反転している場合に合わせる）
        Vector2 d = direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector2.right;
        Vector3 ls = graphic.rectTransform.lossyScale;
        d = new Vector2(d.x * Mathf.Sign(ls.x), d.y * Mathf.Sign(ls.y));

        // 画像の4隅を向きに投影して、「最初に表示される側」と「最後に表示される側」を求める
        Rect r = graphic.rectTransform.rect;
        float p0 = Vector2.Dot(new Vector2(r.xMin, r.yMin), d);
        float p1 = Vector2.Dot(new Vector2(r.xMin, r.yMax), d);
        float p2 = Vector2.Dot(new Vector2(r.xMax, r.yMin), d);
        float p3 = Vector2.Dot(new Vector2(r.xMax, r.yMax), d);
        float min = Mathf.Min(Mathf.Min(p0, p1), Mathf.Min(p2, p3));
        float max = Mathf.Max(Mathf.Max(p0, p1), Mathf.Max(p2, p3));
        float threshold = Mathf.Lerp(min, max, progress);

        // 三角形ごとに、threshold以下の部分だけを残す
        vh.GetUIVertexStream(triangleStream);
        outputStream.Clear();
        for (int i = 0; i + 2 < triangleStream.Count; i += 3)
        {
            ClipTriangle(triangleStream[i], triangleStream[i + 1], triangleStream[i + 2], d, threshold);
        }

        vh.Clear();
        vh.AddUIVertexTriangleStream(outputStream);
    }

    // 三角形を「dot(位置, d) <= threshold」の範囲で切り取り、outputStreamへ追加する
    private static void ClipTriangle(UIVertex a, UIVertex b, UIVertex c, Vector2 d, float threshold)
    {
        polySrc.Clear();
        polySrc.Add(a);
        polySrc.Add(b);
        polySrc.Add(c);
        polyDst.Clear();

        for (int i = 0; i < polySrc.Count; i++)
        {
            UIVertex cur = polySrc[i];
            UIVertex nxt = polySrc[(i + 1) % polySrc.Count];
            float dc = Vector2.Dot(cur.position, d) - threshold;
            float dn = Vector2.Dot(nxt.position, d) - threshold;
            bool curIn = dc <= 0f;
            bool nxtIn = dn <= 0f;

            if (curIn) polyDst.Add(cur);
            if (curIn != nxtIn)
            {
                float t = dc / (dc - dn);
                polyDst.Add(LerpVertex(cur, nxt, t));
            }
        }

        // 切り取り後の多角形を三角形に分割して出力
        for (int i = 1; i + 1 < polyDst.Count; i++)
        {
            outputStream.Add(polyDst[0]);
            outputStream.Add(polyDst[i]);
            outputStream.Add(polyDst[i + 1]);
        }
    }

    private static UIVertex LerpVertex(UIVertex a, UIVertex b, float t)
    {
        UIVertex v = a;
        v.position = Vector3.Lerp(a.position, b.position, t);
        v.normal = Vector3.Lerp(a.normal, b.normal, t);
        v.tangent = Vector4.Lerp(a.tangent, b.tangent, t);
        v.color = Color32.Lerp(a.color, b.color, t);
        v.uv0 = Vector4.Lerp(a.uv0, b.uv0, t);
        v.uv1 = Vector4.Lerp(a.uv1, b.uv1, t);
        v.uv2 = Vector4.Lerp(a.uv2, b.uv2, t);
        v.uv3 = Vector4.Lerp(a.uv3, b.uv3, t);
        return v;
    }
}
