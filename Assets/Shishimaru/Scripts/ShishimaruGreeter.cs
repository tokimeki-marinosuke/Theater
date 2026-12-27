using UnityEngine;

/// <summary>
/// しし丸の行動制御（シアター用）。
/// - 人がいない間: 受付台の周りをランダムに歩く（体の向きと進む方向を一致させる）
/// - 人を検出したら: 受付台に戻って、人の方向を向いてグリーティングする
/// - 人がいなくなったら: また歩き回る
/// AnimalWanderer と競合しないよう、このスクリプトが動きを一括管理する。
/// Shishimaru プレハブのルートに付ける。初期位置が「受付台の定位置」になる。
/// </summary>
public class ShishimaruGreeter : MonoBehaviour
{
    [Header("検出")]
    [Tooltip("YoloDetector オブジェクトの YoloPoseDetector をドラッグ")]
    public YoloPoseDetector detector;

    [Header("歩き回り")]
    [Tooltip("左の壁（Room/LeftWall）をドラッグ。未設定なら定位置からの範囲を使う")]
    public Transform leftWall;
    [Tooltip("右の壁（Room/RightWall）をドラッグ")]
    public Transform rightWall;
    [Tooltip("壁からどれだけ内側まで歩くか（m）")]
    public float wallMargin = 0.5f;
    [Tooltip("壁が未設定の時、定位置から左右どちらまで歩くか（m）")]
    public float wanderRangeX = 1.5f;
    [Tooltip("後ろの壁（Room/BackWall）をドラッグ。未設定なら定位置の奥行きのまま歩く")]
    public Transform backWall;

    [Header("受付台")]
    [Tooltip("受付台（Counter）をドラッグ。貫通しないようにする")]
    public Transform counter;
    [Tooltip("受付台の横幅の半分（m）")]
    public float counterHalfWidth = 0.9f;
    [Tooltip("受付台の奥行きの半分（m）")]
    public float counterHalfDepth = 0.35f;
    [Tooltip("前のライン：受付台の中心からどれだけ手前まで行ってよいか（m）。符号で前後が逆になる")]
    public float frontLineOffset = 0.6f;
    [Tooltip("歩く速さ（m/秒）")]
    public float walkSpeed = 0.4f;
    [Tooltip("立ち止まる時間（秒）の範囲")]
    public float minPause = 1.5f;
    public float maxPause = 4f;

    [Header("向き")]
    [Tooltip("画面の端に人がいる時に、正面から左右どちらまで向くか（度）")]
    public float maxYaw = 50f;
    [Tooltip("向き直る速さ（度/秒）")]
    public float turnSpeedDeg = 60f;
    [Tooltip("検出位置のブレをならす強さ")]
    public float smoothing = 3f;
    [Tooltip("向きが逆だったらチェックを入れる")]
    public bool invertDirection = false;

    [Header("グリーティング")]
    public string greetingState = "Greeting";
    [Tooltip("次にグリーティングできるまでの待ち秒数")]
    public float greetingCooldown = 15f;
    [Tooltip("グリーティング表示を続ける秒数")]
    public float greetingSeconds = 4f;
    [Tooltip("人がいなくなってから歩き回りに戻るまでの秒数")]
    public float resumeDelay = 3f;

    ShishimaruVisualController visual;
    Animator animator;
    string currentState;
    Vector3 homePosition;
    float homeYaw;

    Vector3 wanderTarget;
    float pauseTimer;
    bool isPausing;

    float smoothedOffset;
    float lostTimer;
    float greetingTimer;
    float greetingReturnTimer;
    float detectedDuration;
    bool wasDetected;
    bool greetingPending;

    void Awake()
    {
        // 既存の徘徊スクリプトと二重に動かすと競合するので止める
        var wanderer = GetComponentInChildren<AnimalWanderer>(true);
        if (wanderer != null) wanderer.enabled = false;

        visual = GetComponentInChildren<ShishimaruVisualController>(true);
        animator = GetComponentInChildren<Animator>();
        if (visual == null && animator == null)
            Debug.LogWarning("[しし丸] AnimatorもVisualControllerも見つかりません。アニメーションは再生されません。");
        homePosition = transform.position;
        homeYaw = transform.eulerAngles.y;
        PickWanderTarget();
    }

    void Update()
    {
        if (detector == null) return;

        if (greetingTimer > 0f) greetingTimer -= Time.deltaTime;
        if (greetingReturnTimer > 0f)
        {
            greetingReturnTimer -= Time.deltaTime;
            if (greetingReturnTimer <= 0f) SetState("Idle_A");
        }

        if (detector.PersonDetected)
        {
            lostTimer = 0f;
            detectedDuration += Time.deltaTime;
            if (!wasDetected && greetingTimer <= 0f) greetingPending = true;

            // まず受付台まで歩いて戻り、着いてから人の方を向く（同時にやると横滑りする）
            bool atHome = MoveToward(homePosition);
            bool facing = atHome && FacePerson();

            if (greetingReturnTimer <= 0f)
                SetState(!atHome || !facing ? "Walk" : "Idle_A");

            if (greetingPending && atHome && (facing || detectedDuration > 3f))
            {
                SetState(greetingState);
                greetingPending = false;
                greetingTimer = greetingCooldown;
                greetingReturnTimer = greetingSeconds;
                Debug.Log("[しし丸] 受付台でグリーティング");
            }
        }
        else
        {
            greetingPending = false;
            detectedDuration = 0f;
            lostTimer += Time.deltaTime;

            if (lostTimer >= resumeDelay && greetingReturnTimer <= 0f)
                Wander();
        }

        wasDetected = detector.PersonDetected;
    }

    // ---- 歩き回り ----

    void Wander()
    {
        if (isPausing)
        {
            SetState("Idle_A");
            pauseTimer -= Time.deltaTime;
            if (pauseTimer <= 0f)
            {
                isPausing = false;
                PickWanderTarget();
            }
            return;
        }

        bool arrived = MoveToward(wanderTarget);
        SetState(arrived ? "Idle_A" : "Walk");

        if (arrived)
        {
            isPausing = true;
            pauseTimer = Random.Range(minPause, maxPause);
        }
    }

    void PickWanderTarget()
    {
        float minX, maxX;
        if (leftWall != null && rightWall != null)
        {
            minX = Mathf.Min(leftWall.position.x, rightWall.position.x) + wallMargin;
            maxX = Mathf.Max(leftWall.position.x, rightWall.position.x) - wallMargin;
        }
        else
        {
            minX = homePosition.x - wanderRangeX;
            maxX = homePosition.x + wanderRangeX;
        }

        // 奥行き：後ろの壁から、受付台より前のラインまで
        float minZ = homePosition.z, maxZ = homePosition.z;
        if (backWall != null && counter != null)
        {
            float backZ = backWall.position.z + Mathf.Sign(homePosition.z - backWall.position.z) * wallMargin;
            float frontZ = counter.position.z + frontLineOffset;
            minZ = Mathf.Min(backZ, frontZ);
            maxZ = Mathf.Max(backZ, frontZ);
        }

        for (int i = 0; i < 10; i++)
        {
            wanderTarget = new Vector3(
                Random.Range(minX, maxX), homePosition.y, Random.Range(minZ, maxZ));
            if (!InsideCounter(wanderTarget)) break;
        }
    }

    bool InsideCounter(Vector3 pos)
    {
        if (counter == null) return false;
        return Mathf.Abs(pos.x - counter.position.x) < counterHalfWidth
            && Mathf.Abs(pos.z - counter.position.z) < counterHalfDepth;
    }

    /// <summary>受付台の中に入っていたら、一番近い外側へ押し出す。</summary>
    void PushOutOfCounter()
    {
        if (!InsideCounter(transform.position)) return;
        var pos = transform.position;
        float dx = counterHalfWidth - Mathf.Abs(pos.x - counter.position.x);
        float dz = counterHalfDepth - Mathf.Abs(pos.z - counter.position.z);
        if (dx < dz)
            pos.x = counter.position.x + Mathf.Sign(pos.x - counter.position.x) * counterHalfWidth;
        else
            pos.z = counter.position.z + Mathf.Sign(pos.z - counter.position.z) * counterHalfDepth;
        transform.position = pos;
    }

    /// <summary>目標位置へ歩く。体の向きは進む方向に合わせる。到着したら true。</summary>
    bool MoveToward(Vector3 target)
    {
        Vector3 to = target - transform.position;
        to.y = 0f;
        float distance = to.magnitude;
        if (distance < 0.05f) return true;

        // 進む方向を向く。向きが合うまではゆっくり進む（横滑り防止）
        float moveYaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
        float yawDiff = Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, moveYaw));
        TurnToward(moveYaw);

        float facingFactor = Mathf.Clamp01(Mathf.Cos(yawDiff * Mathf.Deg2Rad));
        float step = walkSpeed * facingFactor * Time.deltaTime;
        transform.position += to.normalized * Mathf.Min(step, distance);
        PushOutOfCounter();
        return distance <= step;
    }

    // ---- 人の方を向く ----

    /// <summary>検出位置の方へ向き直る。向きが合ったら true。</summary>
    bool FacePerson()
    {
        float offset = (detector.PersonCenter.x - 0.5f) * 2f; // -1〜1
        if (invertDirection) offset = -offset;
        smoothedOffset = Mathf.Lerp(smoothedOffset, offset,
            1f - Mathf.Exp(-smoothing * Time.deltaTime));

        float targetYaw = homeYaw + smoothedOffset * maxYaw;
        float diff = Mathf.Abs(Mathf.DeltaAngle(transform.eulerAngles.y, targetYaw));
        TurnToward(targetYaw);
        return diff < 10f;
    }

    void TurnToward(float targetYaw)
    {
        float nextYaw = Mathf.MoveTowardsAngle(
            transform.eulerAngles.y, targetYaw, turnSpeedDeg * Time.deltaTime);
        var euler = transform.eulerAngles;
        euler.y = nextYaw;
        transform.eulerAngles = euler;
    }

    void SetState(string state)
    {
        if (state == currentState) return;
        currentState = state;

        if (visual != null)
        {
            visual.PlayBodyState(state);
        }
        else if (animator != null)
        {
            if (animator.HasState(0, Animator.StringToHash(state)))
                animator.CrossFade(state, 0.2f);
            else
                Debug.LogWarning($"[しし丸] Animatorに状態 '{state}' がありません");
        }
    }
}
