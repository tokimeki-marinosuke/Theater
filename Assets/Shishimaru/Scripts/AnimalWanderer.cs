using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 動物を X 軸方向にうろうろさせるスクリプト。
/// 一定範囲内をランダムに歩き、たまに立ち止まる。必要なら端で時間をかけて旋回する。
/// 動物プレハブのルートにアタッチする。Animator は同じ GameObject でも、子オブジェクト
/// （Generic Avatar のボーンパス解決のため Animator がモデル自身の子にある場合）でもよい。
/// </summary>
public class AnimalWanderer : MonoBehaviour
{
    [Header("Bounds (World X)")]
    [Tooltip("歩ける左端の X 座標")]
    public float minX = -5f;
    [Tooltip("歩ける右端の X 座標")]
    public float maxX = 5f;

    [Header("Speed")]
    [Tooltip("移動速度（ワールド単位/秒）")]
    public float moveSpeed = 0.5f;
    [Tooltip("Animator 全体の再生速度（Walk/Eat 等すべてに掛かる）")]
    public float animatorSpeed = 0.5f;

    [Header("Walk / Pause Timing")]
    public float minWalkTime = 2f;
    public float maxWalkTime = 5f;
    public float minPauseTime = 1f;
    public float maxPauseTime = 3f;

    [Header("Turn At Bounds")]
    [Tooltip("有効時、端で停止してから指定時間をかけて 180 度旋回する。Walk は再生し続ける")]
    public bool smoothTurnAtBounds = false;
    [Tooltip("端での 180 度旋回にかける秒数")]
    [Min(0.01f)] public float turnDuration = 0.75f;

    [Header("Avoid Overlap")]
    [Tooltip("X 座標上で重なりとみなす距離。見た目に合わせて調整する")]
    [Min(0f)] public float overlapDistance = 1.25f;
    [Tooltip("Eagle の追い抜きで、重なる時間の上限（秒）")]
    [Min(0f)] public float maxOvertakeOverlapTime = 4f;

    [Header("Animator State Names")]
    public string walkState = "Walk";
    public string idleState = "Idle_A";

    [Header("Face (Shapekey Layer)")]
    [Tooltip("Shapekey レイヤーのインデックス（通常 1）")]
    public int faceLayer = 1;
    [Tooltip("通常時の顔の状態名")]
    public string normalFaceState = "Eyes_Normal 0";

    [Tooltip("外からポーズ可能。Wandering を止めて他の処理（餌やり等）に明け渡す時に true にする")]
    public bool paused = false;

    /// <summary>端での旋回中。給餌などはこの間だけ保留できる。</summary>
    public bool IsTurning { get; private set; }

    /// <summary>現在の徘徊方向。旋回中は完了時の方向を返す。</summary>
    public int WanderDirection => IsTurning ? pendingDirection : direction;

    enum Phase { Walking, Pausing }
    static readonly List<AnimalWanderer> Wanderers = new List<AnimalWanderer>(4);
    public static IReadOnlyList<AnimalWanderer> ActiveWanderers => Wanderers;
    Animator anim;
    ShishimaruVisualController shishimaruVisual;
    Phase phase;
    int direction = 1; // +1 = +X 方向, -1 = -X 方向
    float phaseEndTime;
    float turnStartTime;
    float turnStartYaw;
    float turnYawDelta;
    int pendingDirection;
    bool hasStartedWalking;

    public bool IsEagle => name == "Eagle";

    void OnEnable()
    {
        if (!Wanderers.Contains(this)) Wanderers.Add(this);
    }

    void OnDisable()
    {
        Wanderers.Remove(this);
    }

    void Awake()
    {
        shishimaruVisual = GetComponent<ShishimaruVisualController>();
        // includeInactive はあえて false のまま。無効化された旧 VisualRoot 配下にも
        // Animator（各モデル専用の1ステートController）が残っているため、true にすると
        // そちらを先に拾ってしまう可能性がある。アクティブな階層だけを見れば
        // 単一モデル方式の Model 子（または Fox 自身のルート）の Animator に一致する。
        anim = GetComponentInChildren<Animator>();
        // ルートの Animator にも同じ速度を設定する。Shishimaru では VisualRoot 配下の
        // 表示モデルに加えて、ルート自身の Animator（Shishimaru.controller の
        // Eat01→Eat02→Greeting Has Exit Time 遷移）が ShishimaruFeeder の進行タイマーとして
        // 使われるため、表示モデルと同じ速度で進めないと両者がズレる。
        if (anim != null)
            anim.speed = animatorSpeed;
        if (shishimaruVisual != null)
            shishimaruVisual.SetAnimatorSpeed(animatorSpeed);
    }

    void Start()
    {
        // 顔レイヤーを持たない動物でも安全に動かせるようにする。
        CrossFadeFaceIfAvailable(normalFaceState);
        BeginWalking();
    }

    void Update()
    {
        if (paused) return;

        if (IsTurning)
        {
            float progress = Mathf.Clamp01((Time.time - turnStartTime) / turnDuration);
            transform.rotation = Quaternion.Euler(0f, turnStartYaw + turnYawDelta * progress, 0f);
            if (progress >= 1f)
            {
                transform.rotation = Quaternion.Euler(0f, turnStartYaw + turnYawDelta, 0f);
                direction = pendingDirection;
                IsTurning = false;
            }
            return;
        }

        if (Time.time >= phaseEndTime &&
            (phase != Phase.Walking || !IsOverlappingAnotherAnimal()))
        {
            if (phase == Phase.Walking) BeginPausing();
            else BeginWalking();
        }

        // BeginWalking から旋回を始めたフレームは、旋回中と同様に移動しない。
        // これにより端以外での方向転換でも、その場で 180 度回る。
        if (IsTurning)
            return;

        if (phase == Phase.Walking)
        {
            if (ShouldTurnAway())
            {
                TurnAwayForAvoidance();
                if (IsTurning) return;
            }

            // X 方向に移動
            float nextX = Mathf.Clamp(transform.position.x + direction * moveSpeed * Time.deltaTime, minX, maxX);
            // すれ違い中の 2 体は通し、3 体目が重なる一歩だけを待たせる。
            if (WouldAddAnotherOverlap(nextX))
            {
                // すでにすれ違っている 2 体は通す。接近してきた 3 体目だけが譲る。
                if (!IsOverlappingAnotherAnimal()) TurnAwayForAvoidance();
                return;
            }
            transform.Translate(Vector3.right * direction * moveSpeed * Time.deltaTime, Space.World);

            // 範囲を超えないようにクランプ（オーバーシュート防止）
            var pos = transform.position;
            pos.x = Mathf.Clamp(pos.x, minX, maxX);
            transform.position = pos;

            // 端で反転。獅子丸などは瞬時反転ではなく、その場で旋回する。
            if (transform.position.x >= maxX && direction > 0) TurnAtBound(-1);
            else if (transform.position.x <= minX && direction < 0) TurnAtBound(+1);
        }
    }

    void TurnAwayForAvoidance()
    {
        bool turning = TurnAtBound(-direction);
        // 回避旋回の直後に Pause へ移らず、離れる時間を確保する。
        phaseEndTime = Mathf.Max(phaseEndTime,
            Time.time + (turning ? turnDuration : 0f) + minWalkTime);
    }

    bool IsOverlappingAnotherAnimal()
    {
        for (int i = 0; i < Wanderers.Count; i++)
        {
            AnimalWanderer other = Wanderers[i];
            if (other != this && Mathf.Abs(transform.position.x - other.transform.position.x) <
                Mathf.Max(overlapDistance, other.overlapDistance))
                return true;
        }
        return false;
    }

    bool ShouldTurnAway()
    {
        if (overlapDistance <= 0f) return false;

        float x = transform.position.x;
        for (int i = 0; i < Wanderers.Count; i++)
        {
            AnimalWanderer other = Wanderers[i];
            if (other == this) continue;

            float gapAhead = (other.transform.position.x - x) * direction;
            // 同じ位置・同じ速度で歩き出しても、片方だけが譲る。
            if (Mathf.Approximately(gapAhead, 0f) && other.direction == direction &&
                moveSpeed <= other.moveSpeed && GetInstanceID() > other.GetInstanceID())
                return true;
            if (gapAhead <= 0f) continue;

            float distance = Mathf.Max(overlapDistance, other.overlapDistance);
            if (other.IsTurning)
            {
                float remainingTurn = Mathf.Max(0f, other.turnDuration - (Time.time - other.turnStartTime));
                if (gapAhead < distance + moveSpeed * remainingTurn)
                    return true;
                continue;
            }

            float otherSpeed = !other.paused && other.phase == Phase.Walking ? other.moveSpeed : 0f;
            // 動いて向かい合う 2 体は通過させる。停止中の相手は向きに関係なく判定する。
            if (other.direction != direction && otherSpeed > 0f) continue;
            float closingSpeed = moveSpeed - otherSpeed;
            if (closingSpeed < 0f) continue;
            if (Mathf.Approximately(closingSpeed, 0f))
            {
                if (gapAhead < distance) return true;
                continue;
            }

            if (!IsEagle || 2f * distance / closingSpeed > maxOvertakeOverlapTime)
            {
                if (gapAhead < distance + closingSpeed * Time.deltaTime)
                    return true;
            }
        }
        return false;
    }

    bool WouldAddAnotherOverlap(float nextX)
    {
        int currentPairs = 0;
        int nextPairs = 0;
        for (int i = 0; i < Wanderers.Count; i++)
        {
            AnimalWanderer a = Wanderers[i];
            for (int j = i + 1; j < Wanderers.Count; j++)
            {
                AnimalWanderer b = Wanderers[j];
                float distance = Mathf.Max(a.overlapDistance, b.overlapDistance);
                if (Mathf.Abs(a.transform.position.x - b.transform.position.x) < distance)
                    currentPairs++;
                float ax = a == this ? nextX : a.transform.position.x;
                float bx = b == this ? nextX : b.transform.position.x;
                if (Mathf.Abs(ax - bx) < distance)
                    nextPairs++;
            }
        }
        return nextPairs > 1 && nextPairs > currentPairs;
    }

    void BeginWalking(bool preserveDirection = false)
    {
        phase = Phase.Walking;
        // 希望する向きは一度だけ決める。端付近の補正はランダム選択より優先する。
        int desiredDirection = direction;
        if (!preserveDirection && Random.value < 0.5f)
            desiredDirection = -desiredDirection;

        // 端付近にいる場合は内側を向くように強制（壁の方を向くバグ防止）
        const float edgeMargin = 0.5f;
        if (transform.position.x >= maxX - edgeMargin) desiredDirection = -1;
        else if (transform.position.x <= minX + edgeMargin) desiredDirection = +1;

        PlayBodyState(walkState);

        // 初回は現在の Transform の向きに依存させず、歩き出す方向を正しく向ける。
        // 2 回目以降は獅子丸だけ Walk を保ったままその場旋回する。
        bool startsTurn = false;
        if (!hasStartedWalking)
        {
            direction = desiredDirection;
            FaceDirection();
            hasStartedWalking = true;
        }
        else if (desiredDirection != direction)
        {
            startsTurn = TurnAtBound(desiredDirection);
        }
        else if (!smoothTurnAtBounds)
        {
            // 給餌などでルートの向きが変わっても、再開時に後ろ歩きしない。
            FaceDirection();
        }

        // 旋回で Walk 時間が短縮されないよう、旋回時間を別途確保する。
        float walkTime = Random.Range(minWalkTime, maxWalkTime);
        phaseEndTime = Time.time + walkTime + (startsTurn ? turnDuration : 0f);
    }

    void BeginPausing()
    {
        phase = Phase.Pausing;
        PlayBodyState(idleState);
        phaseEndTime = Time.time + Random.Range(minPauseTime, maxPauseTime);
    }

    void Turn(int newDirection)
    {
        direction = newDirection;
        FaceDirection();
    }

    bool TurnAtBound(int newDirection)
    {
        if (!smoothTurnAtBounds)
        {
            Turn(newDirection);
            return false;
        }

        pendingDirection = newDirection;
        turnStartYaw = transform.eulerAngles.y;
        // +X -> -X は 90 -> 180 -> 270、-X -> +X は 270 -> 180 -> 90 と、
        // どちらもカメラ側（world -Z）を経由する。
        turnYawDelta = direction > 0 ? 180f : -180f;
        turnStartTime = Time.time;
        IsTurning = true;
        return true;
    }

    void FaceDirection()
    {
        // モデルが +Z を向いている前提で、+X / -X に向ける
        transform.rotation = Quaternion.LookRotation(new Vector3(direction, 0, 0));
    }

    /// <summary>
    /// 外部制御から徘徊へ戻す。停止中の残り時間を使わないため、直後に Idle へ
    /// 戻ってしまうことを防ぐ。
    /// </summary>
    public void ResumeWandering()
    {
        paused = false;
        IsTurning = false;
        BeginWalking();
    }

    /// <summary>指定方向を保ったまま徘徊へ復帰する（個別演出からの復帰用）。</summary>
    public void ResumeWandering(int desiredDirection)
    {
        paused = false;
        IsTurning = false;
        direction = desiredDirection >= 0 ? 1 : -1;
        BeginWalking(true);
    }

    void CrossFadeFaceIfAvailable(string stateName)
    {
        if (anim == null || string.IsNullOrEmpty(stateName) || faceLayer < 0 || faceLayer >= anim.layerCount)
            return;

        // Animator.HasState は短縮名ではなく「レイヤー名.状態名」のフルパス hash を
        // 要求する。短縮名で確認すると既存 Fox の Shapekey 状態を false と誤判定する。
        int stateHash = Animator.StringToHash($"{anim.GetLayerName(faceLayer)}.{stateName}");
        if (!anim.HasState(faceLayer, stateHash))
            return;

        anim.CrossFadeInFixedTime(stateHash, 0.15f, faceLayer);
    }

    void PlayBodyState(string stateName)
    {
        if (shishimaruVisual != null)
        {
            shishimaruVisual.PlayBodyState(stateName);
            return;
        }

        if (anim != null)
            anim.CrossFadeInFixedTime(stateName, 0.15f, 0);
    }

    // Scene ビューで歩ける範囲を可視化
    void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.yellow;
        Vector3 left = new Vector3(minX, transform.position.y, transform.position.z);
        Vector3 right = new Vector3(maxX, transform.position.y, transform.position.z);
        Gizmos.DrawLine(left, right);
        Gizmos.DrawWireSphere(left, 0.2f);
        Gizmos.DrawWireSphere(right, 0.2f);
    }
}
