using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Unity.InferenceEngine;

/// <summary>
/// Webカメラ → YOLO26n-pose（Inference Engine）で人物を検出する。
/// 映像は縦横比を保って640×640に収めるレターボックス方式で、検出座標は元の映像に戻して公開する。
/// 検出結果は PersonDetected / PersonCenter（画面内の正規化座標 0〜1、左上が原点）で公開する。
/// ByteTrack相当のID付けは次段階で、この検出結果の上に足す。
/// </summary>
public class YoloPoseDetector : MonoBehaviour
{
    [Header("モデル")]
    [Tooltip("Assets/ThirdParty/YOLO/yolo26n-pose.onnx をドラッグ")]
    public ModelAsset modelAsset;

    [Header("カメラ")]
    [Tooltip("映像確認用のRawImage（任意）")]
    public RawImage preview;
    public int cameraWidth = 1280;
    public int cameraHeight = 720;

    [Header("検出")]
    [Tooltip("この確信度以上の検出だけ採用する")]
    [Range(0f, 1f)] public float confidenceThreshold = 0.5f;
    [Tooltip("推論の間隔（秒）。毎フレームやると重いので少し空ける")]
    public float inferenceInterval = 0.1f;

    // 外から読む用
    public bool PersonDetected { get; private set; }
    public Vector2 PersonCenter { get; private set; } // (0,0)=左上, (1,1)=右下
    public float PersonConfidence { get; private set; }
    public int PersonCount { get; private set; }

    [Tooltip("モデルの入力サイズ。640版なら640、1280版なら1280（モデルファイルと合わせる）")]
    public int inputSize = 640;
    int InputSize => inputSize;
    int NumAnchors => (inputSize / 8) * (inputSize / 8) + (inputSize / 16) * (inputSize / 16) + (inputSize / 32) * (inputSize / 32);
    const int NumChannels = 56; // 枠4 + 確信度1 + 骨格17点×3

    WebCamTexture webcam;
    RenderTexture resized;
    Worker worker;
    Tensor<float> inputTensor;
    float timer;

    struct Detection
    {
        public Rect box; // 正規化座標（左上原点）
        public float confidence;
    }

    void Start()
    {
        if (modelAsset == null)
        {
            Debug.LogError("[YOLO] Model Asset が未設定です。Inspectorで yolo26n-pose.onnx をドラッグしてください。");
            enabled = false;
            return;
        }

        var model = ModelLoader.Load(modelAsset);
        worker = new Worker(model, BackendType.GPUCompute);
        inputTensor = new Tensor<float>(new TensorShape(1, 3, InputSize, InputSize));
        resized = new RenderTexture(InputSize, InputSize, 0);

        webcam = new WebCamTexture(cameraWidth, cameraHeight, 30);
        webcam.Play();
        if (preview != null) preview.texture = webcam;

        Debug.Log("[YOLO] 開始。カメラに人が映ると検出ログが出ます。");
    }

    void Update()
    {
        if (webcam == null || !webcam.isPlaying || webcam.width <= 16) return;

        timer -= Time.deltaTime;
        if (timer > 0f) return;
        timer = inferenceInterval;

        RunInference();
    }

    // レターボックス変換の情報（検出座標を元の映像に戻すために使う）
    float letterboxScale;
    float padX, padY;

    void RunInference()
    {
        // カメラ映像を縦横比を保ったまま640×640に収め、余白をグレーで埋める（レターボックス）
        letterboxScale = Mathf.Min((float)InputSize / webcam.width, (float)InputSize / webcam.height);
        float scaledW = webcam.width * letterboxScale;
        float scaledH = webcam.height * letterboxScale;
        padX = (InputSize - scaledW) / 2f;
        padY = (InputSize - scaledH) / 2f;

        var prev = RenderTexture.active;
        RenderTexture.active = resized;
        GL.Clear(true, true, new Color(114f / 255f, 114f / 255f, 114f / 255f));
        GL.PushMatrix();
        GL.LoadPixelMatrix(0, InputSize, InputSize, 0);
        Graphics.DrawTexture(new Rect(padX, padY, scaledW, scaledH), webcam);
        GL.PopMatrix();
        RenderTexture.active = prev;

        TextureConverter.ToTensor(resized, inputTensor);

        worker.Schedule(inputTensor);
        using var output = worker.PeekOutput() as Tensor<float>;
        float[] data = output.DownloadToArray();

        var detections = Parse(data);
        PersonCount = detections.Count;

        if (detections.Count > 0)
        {
            var best = detections[0];
            PersonDetected = true;
            PersonCenter = best.box.center;
            PersonConfidence = best.confidence;
            Debug.Log($"[YOLO] 人物 {detections.Count}人 / 一番確かな人: 位置=({best.box.center.x:F2}, {best.box.center.y:F2}) 確信度={best.confidence:F2}");
        }
        else
        {
            PersonDetected = false;
            PersonConfidence = 0f;
        }
    }

    List<Detection> Parse(float[] data)
    {
        var candidates = new List<Detection>();

        for (int i = 0; i < NumAnchors; i++)
        {
            float conf = data[4 * NumAnchors + i];
            if (conf < confidenceThreshold) continue;

            // モデル座標（640×640）→ レターボックスの余白を引いて元の映像の正規化座標へ
            float cx = (data[0 * NumAnchors + i] - padX) / (webcam.width * letterboxScale);
            float cy = (data[1 * NumAnchors + i] - padY) / (webcam.height * letterboxScale);
            float w = data[2 * NumAnchors + i] / (webcam.width * letterboxScale);
            float h = data[3 * NumAnchors + i] / (webcam.height * letterboxScale);

            candidates.Add(new Detection
            {
                box = new Rect(cx - w / 2f, cy - h / 2f, w, h),
                confidence = conf,
            });
        }

        // 簡易NMS: 確信度の高い順に、重なりの大きいものを捨てる
        candidates.Sort((a, b) => b.confidence.CompareTo(a.confidence));
        var kept = new List<Detection>();
        foreach (var c in candidates)
        {
            bool overlaps = false;
            foreach (var k in kept)
            {
                if (IoU(c.box, k.box) > 0.45f) { overlaps = true; break; }
            }
            if (!overlaps) kept.Add(c);
        }
        return kept;
    }

    static float IoU(Rect a, Rect b)
    {
        float x1 = Mathf.Max(a.xMin, b.xMin);
        float y1 = Mathf.Max(a.yMin, b.yMin);
        float x2 = Mathf.Min(a.xMax, b.xMax);
        float y2 = Mathf.Min(a.yMax, b.yMax);
        float inter = Mathf.Max(0f, x2 - x1) * Mathf.Max(0f, y2 - y1);
        float union = a.width * a.height + b.width * b.height - inter;
        return union <= 0f ? 0f : inter / union;
    }

    void OnDestroy()
    {
        if (webcam != null) webcam.Stop();
        inputTensor?.Dispose();
        worker?.Dispose();
        if (resized != null) resized.Release();
    }
}
