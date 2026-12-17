using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

// 円形ゲージがMAXの間、炎のMP4をゲージの後ろでループ再生する。
// KankiGaugeCircle と同じオブジェクトに付ける。
[RequireComponent(typeof(KankiGaugeCircle))]
public class KankiFlameUI : MonoBehaviour
{
    [SerializeField] VideoClip flameClip;              // 炎のMP4
    [SerializeField] Shader additiveShader;            // UIAdditive.shader（黒背景を透過）
    [SerializeField] float sizeScale = 1.5f;           // ゲージに対する炎の大きさ
    [SerializeField] Vector3 offset = Vector3.zero;    // 位置の微調整（X:左右 / Y:上下 / Z:奥行き）
    [SerializeField] bool flipHorizontal = false;      // 左右反転（2PはON）

    KankiGaugeCircle circle;
    RectTransform flameRect;
    Vector3 basePosition; // Offsetを足す前の位置
    VideoPlayer video;
    RawImage image;
    RenderTexture texture;
    Material material;

    void Start()
    {
        if (flameClip == null)
        {
            Debug.LogError("Flame Clipが未設定です", this);
            enabled = false;
            return;
        }

        circle = GetComponent<KankiGaugeCircle>();
        var arc = circle.ArcRect;
        var go = new GameObject("FlameImage", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
        go.GetComponent<LayoutElement>().ignoreLayout = true;

        // ゲージの最初の子にする（UIは先の順番ほど後ろに描かれるので、Frame/Arc/Maxより後ろになる）
        var rt = (RectTransform)go.transform;
        rt.SetParent(transform, false);
        rt.SetAsFirstSibling();
        rt.sizeDelta = arc.rect.size * sizeScale;
        rt.position = arc.TransformPoint(arc.rect.center);
        flameRect = rt;
        basePosition = rt.anchoredPosition3D;
        rt.anchoredPosition3D = basePosition + offset;

        texture = new RenderTexture((int)flameClip.width, (int)flameClip.height, 0);
        image = go.GetComponent<RawImage>();
        image.texture = texture;
        image.raycastTarget = false;
        if (flipHorizontal) image.uvRect = new Rect(1f, 0f, -1f, 1f); // 映像を左右反転
        image.enabled = false;
        if (additiveShader != null)
        {
            material = new Material(additiveShader);
            image.material = material;
        }

        video = go.AddComponent<VideoPlayer>();
        video.playOnAwake = false;
        video.clip = flameClip;
        video.isLooping = true;
        video.audioOutputMode = VideoAudioOutputMode.None;
        video.renderMode = VideoRenderMode.RenderTexture;
        video.targetTexture = texture;
        video.Prepare();
    }

    void Update()
    {
        if (video == null) return;

        flameRect.anchoredPosition3D = basePosition + offset; // Play中の調整もすぐ反映

        bool show = circle.IsMax;

        if (show && !video.isPlaying) video.Play();
        else if (!show && video.isPlaying) video.Pause();

        image.enabled = show && video.frame > 0;
    }

    void OnDestroy()
    {
        if (texture != null) texture.Release();
        if (material != null) Destroy(material);
    }
}
