using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 動物に餌をあげる一連のシーケンスを管理するステートマシン。
/// AnimalWanderer と同じ GameObject にアタッチする。
/// 外部（Joy-Con トリガー or デバッグキー）から GiveFood() を呼ぶと餌やりが始まる。
/// </summary>
[RequireComponent(typeof(AnimalWanderer))]
public class AnimalFeeder : MonoBehaviour
{
    const float FoodApproachSpeedMultiplier = 1.6f;
    const float FeedingPositionMargin = 0.25f;
    const float FeedingPositionEpsilon = 0.01f;

    [Header("Food")]
    [Tooltip("スポーンする餌の Prefab（Fruit Pack の Apple など）")]
    public GameObject foodPrefab;

    [Tooltip("動物の前方何 m に餌を出すか")]
    public float foodOffsetForward = 1f;

    [Tooltip("着地位置の Y オフセット。0 = 動物の足元と同じ高さ。値を増やすと餌が高めに浮く")]
    public float landYOffset = 0f;

    [Tooltip("餌のスケール倍率（Fruit Pack は小さいので拡大する）")]
    public Vector3 foodScale = new Vector3(5f, 5f, 5f);

    [Tooltip("餌に近づく速度（Wandering と同じくらいに）")]
    public float walkToFoodSpeed = 0.5f;

    [Tooltip("食べる距離。これ以下に近づいたら到達とみなす")]
    public float reachDistance = 0.2f;

    [Header("Timing (秒)")]
    [Tooltip("Eat アニメを再生する時間。Animator.speed が 0.5x なのを考慮")]
    public float eatDuration = 4f;

    [Tooltip("Celebrate（Idle_C + Eyes_Happy）を再生する時間")]
    public float celebrateDuration = 3f;

    [Header("Sound Effect")]
    [Tooltip("Eat アニメーションの各ループが 21.5% に達したときに再生する効果音")]
    public AudioClip eatBiteSound;
    [Tooltip("食後に Idle_C を再生するときの効果音")]
    public AudioClip celebrateSound;

    [Header("Animator State Names")]
    public string walkState = "Walk";
    public string idleState = "Idle_A";
    public string eatState = "Eat";
    public string celebrateBodyState = "Idle_C";
    public string happyFaceState = "Eyes_Happy";
    public string normalFaceState = "Eyes_Annoyed"; // 修正済み: Motion None で素の顔

    [Header("Drop / Bounce")]
    [Tooltip("餌が落ちてくる高さ（m）")]
    public float dropHeight = 2f;
    [Tooltip("落下にかける時間（秒）")]
    public float dropDuration = 0.4f;
    [Tooltip("着地後のバウンドの高さ（m）")]
    public float bounceHeight = 0.3f;
    [Tooltip("バウンドにかける時間（秒）")]
    public float bounceDuration = 0.25f;
    [Tooltip("落下中も少し回転させると見栄えが良くなる")]
    public Vector3 spinDuringDrop = new Vector3(0, 360, 180);

    [Header("Sparkle Particle")]
    [Tooltip("着地時にキラキラパーティクルを出す")]
    public bool spawnSparkle = true;
    [Tooltip("パーティクルの粒数")]
    public int sparkleCount = 25;
    [Tooltip("パーティクルの色")]
    public Color sparkleColor = new Color(1f, 0.9f, 0.3f, 1f); // 黄色系

    [Header("Celebration Hearts")]
    [Tooltip("Celebrate 時に動物の頭上にハートを出す")]
    public bool spawnHearts = true;
    [Tooltip("ハートの粒数")]
    public int heartCount = 8;
    [Tooltip("モデルの上半身を基準にしたハートの位置調整（ワールド単位）")]
    public Vector3 heartOffset = Vector3.zero;
    [Tooltip("ハートの色")]
    public Color heartColor = new Color(1f, 0.5f, 0.7f, 1f); // ピンク
    [Tooltip("ハートのサイズ")]
    public float heartSize = 0.25f;

    [Header("Debug")]
    [Tooltip("F キーで GiveFood() をテスト発火（Step 4 で Joy-Con に置き換え）")]
    public bool enableDebugKey = true;
    public KeyCode debugKey = KeyCode.F;

    [Header("Layers")]
    public int faceLayer = 1;

    public bool IsBusy { get; protected set; }

    protected AnimalWanderer wanderer;
    protected Animator anim;
    protected ShishimaruVisualController shishimaruVisual;
    protected bool foodRequestedWhileTurning;
    AudioSource feedingSoundSource;
    static readonly List<AnimalFeeder> FoodReservations = new List<AnimalFeeder>(3);
    float reservedFoodX;
    float reservedEatingX;
    float animatorSpeedBeforeApproach;
    bool approachAnimatorSpeedApplied;

    protected virtual void OnDisable()
    {
        RestoreApproachAnimatorSpeed();
        FoodReservations.Remove(this);
    }

    void RestoreApproachAnimatorSpeed()
    {
        if (!approachAnimatorSpeedApplied) return;
        if (anim != null) anim.speed = animatorSpeedBeforeApproach;
        approachAnimatorSpeedApplied = false;
    }

    protected virtual void Awake()
    {
        wanderer = GetComponent<AnimalWanderer>();
        // AnimalWanderer と同じ理由で子オブジェクトの Animator も許容する（includeInactive
        // を使わない理由は AnimalWanderer.Awake のコメントを参照）。
        anim = GetComponentInChildren<Animator>();
        shishimaruVisual = GetComponent<ShishimaruVisualController>();
        if (eatBiteSound != null || celebrateSound != null)
        {
            feedingSoundSource = GetComponent<AudioSource>();
            if (feedingSoundSource == null) feedingSoundSource = gameObject.AddComponent<AudioSource>();
            feedingSoundSource.playOnAwake = false;
            feedingSoundSource.spatialBlend = 0f;
        }
    }

    protected virtual void Update()
    {
        if (enableDebugKey && Input.GetKeyDown(debugKey))
            GiveFood();

        // 旋回中の要求は 1 件だけ保持し、Walk のまま旋回を終えてから開始する。
        if (foodRequestedWhileTurning && !IsBusy && wanderer != null && !wanderer.IsTurning)
        {
            foodRequestedWhileTurning = false;
            StartFeedSequence();
        }
    }

    /// <summary>
    /// 餌やりシーケンスを開始する。Eat / Celebrate 中の追加呼び出しは無視。
    /// </summary>
    public virtual void GiveFood()
    {
        if (IsBusy)
        {
            Debug.Log($"[AnimalFeeder] {name} は食事中。無視。");
            return;
        }
        if (wanderer != null && wanderer.IsTurning)
        {
            foodRequestedWhileTurning = true;
            Debug.Log($"[AnimalFeeder] {name}: 旋回終了後に給餌を開始します。");
            return;
        }
        StartFeedSequence();
    }

    protected virtual void StartFeedSequence()
    {
        if (foodPrefab == null)
        {
            Debug.LogError($"[AnimalFeeder] {name}: foodPrefab が未設定。");
            return;
        }
        if (eatBiteSound == null)
            Debug.LogWarning($"[AnimalFeeder] {name}: Eat Bite Sound が未設定のため、食事の効果音を再生できません。", this);
        StartCoroutine(FeedSequence());
    }

    IEnumerator FeedSequence()
    {
        IsBusy = true;
        if (wanderer != null)
            wanderer.paused = true;

        // 通常時の前方距離を、移動して食べる場合も保つ。
        Vector3 landPos = transform.position + transform.forward * foodOffsetForward;
        landPos.y = transform.position.y + landYOffset;
        if (!TryChooseFeedingPosition(landPos.x, out float eatingX, out float foodX, out bool relocated))
        {
            Debug.LogWarning($"[AnimalFeeder] {name}: 他の動物から離れた給餌位置が範囲内にありません。", this);
            if (wanderer != null) wanderer.paused = false;
            IsBusy = false;
            yield break;
        }
        landPos.x = foodX;
        reservedFoodX = foodX;
        reservedEatingX = eatingX;
        FoodReservations.Add(this);
        Vector3 startPos = landPos + Vector3.up * dropHeight;

        // 餌の方を向く（落下を見上げる）
        Vector3 dirToFood = relocated
            ? Vector3.right * Mathf.Sign(foodX - eatingX)
            : landPos - transform.position;
        dirToFood.y = 0;
        if (dirToFood.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(dirToFood);
        PlayBodyState(idleState);

        // 餌スポーン（高い位置）
        GameObject food = Instantiate(foodPrefab, startPos, Quaternion.identity);
        food.transform.localScale = Vector3.Scale(food.transform.localScale, foodScale);
        Debug.Log($"🍎 {name}: 餌スポーン（落下開始）");

        // 落下（重力風 ease-in: t^2）
        Quaternion startRot = food.transform.rotation;
        Quaternion endRot = startRot * Quaternion.Euler(spinDuringDrop);
        float t = 0f;
        while (t < dropDuration)
        {
            t += Time.deltaTime;
            float p = Mathf.Clamp01(t / dropDuration);
            food.transform.position = Vector3.Lerp(startPos, landPos, p * p);
            food.transform.rotation = Quaternion.Slerp(startRot, endRot, p);
            yield return null;
        }
        food.transform.position = landPos;
        food.transform.rotation = endRot;

        // バウンド（sin 山型）
        t = 0f;
        while (t < bounceDuration)
        {
            t += Time.deltaTime;
            float p = Mathf.Clamp01(t / bounceDuration);
            float h = Mathf.Sin(p * Mathf.PI) * bounceHeight;
            food.transform.position = landPos + Vector3.up * h;
            yield return null;
        }
        food.transform.position = landPos;

        // キラキラパーティクル
        if (spawnSparkle) SpawnSparkle(landPos);

        // Walk で接近
        PlayBodyState(walkState);
        if (anim != null)
        {
            animatorSpeedBeforeApproach = anim.speed;
            anim.speed = animatorSpeedBeforeApproach * FoodApproachSpeedMultiplier;
            approachAnimatorSpeedApplied = true;
        }
        Vector3 approachTarget = relocated
            ? new Vector3(eatingX, transform.position.y, transform.position.z)
            : landPos;
        float approachReachDistance = relocated ? FeedingPositionEpsilon : reachDistance;
        while (Vector3.Distance(transform.position, approachTarget) > approachReachDistance)
        {
            transform.position = Vector3.MoveTowards(
                transform.position, approachTarget, walkToFoodSpeed * FoodApproachSpeedMultiplier * Time.deltaTime);
            yield return null;
        }
        if (relocated) transform.position = approachTarget;
        RestoreApproachAnimatorSpeed();

        // Eat
        Debug.Log($"🍴 {name}: 食事開始");
        PlayBodyState(eatState);
        float eatElapsed = 0f;
        int lastBiteLoop = -1;
        int eatStateHash = Animator.StringToHash(eatState);
        while (eatElapsed < eatDuration)
        {
            yield return null;
            eatElapsed += Time.deltaTime;
            if (eatBiteSound != null && anim != null)
            {
                AnimatorStateInfo state = anim.GetCurrentAnimatorStateInfo(0);
                if (anim.IsInTransition(0) && state.shortNameHash != eatStateHash)
                    state = anim.GetNextAnimatorStateInfo(0);
                int loop = Mathf.FloorToInt(state.normalizedTime);
                float loopProgress = state.normalizedTime - loop;
                if (state.shortNameHash == eatStateHash && loop > lastBiteLoop && loopProgress >= 0.215f)
                {
                    feedingSoundSource.PlayOneShot(eatBiteSound);
                    lastBiteLoop = loop;
                }
            }
        }

        // 餌を削除
        if (food != null) Destroy(food);

        // Celebrate
        Debug.Log($"😄 {name}: 喜び");
        PlayBodyState(celebrateBodyState);
        if (celebrateSound != null) feedingSoundSource.PlayOneShot(celebrateSound);
        CrossFadeFaceIfAvailable(happyFaceState);
        if (spawnHearts) SpawnHearts();
        yield return new WaitForSeconds(celebrateDuration);

        // 顔を素に戻す
        CrossFadeFaceIfAvailable(normalFaceState);

        // Wandering 復帰
        if (wanderer != null)
            wanderer.ResumeWandering();
        FoodReservations.Remove(this);
        IsBusy = false;
        Debug.Log($"🚶 {name}: Wandering 再開");
    }

    bool TryChooseFeedingPosition(float usualFoodX, out float eatingX, out float foodX, out bool relocated)
    {
        eatingX = transform.position.x;
        foodX = usualFoodX;
        relocated = false;
        if (wanderer == null) return true;

        var animals = AnimalWanderer.ActiveWanderers;
        bool overlapping = false;
        for (int i = 0; i < animals.Count; i++)
        {
            AnimalWanderer other = animals[i];
            if (other == wanderer || IgnoreForFoodPlacement(other)) continue;
            if (Mathf.Abs(transform.position.x - other.transform.position.x) <
                Mathf.Max(wanderer.overlapDistance, other.overlapDistance))
            {
                overlapping = true;
                break;
            }
        }

        // 重なりがなく、従来の落下位置にも動物がいなければ位置を変えない。
        if (!overlapping && IsFoodXSafe(usualFoodX)) return true;
        relocated = true;

        float currentX = transform.position.x;
        float bestDistance = float.PositiveInfinity;
        // 食べる位置と落下位置の両方が空く、最も近い位置を選ぶ。
        for (int facing = -1; facing <= 1; facing += 2)
        {
            TryFeedingCandidate(currentX, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
            TryFeedingCandidate(wanderer.minX, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
            TryFeedingCandidate(wanderer.maxX, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
            for (int i = 0; i < animals.Count; i++)
            {
                AnimalWanderer other = animals[i];
                if (other == wanderer || IgnoreForFoodPlacement(other)) continue;
                float clearance = Mathf.Max(wanderer.overlapDistance, other.overlapDistance)
                    + FeedingPositionMargin;
                TryFeedingCandidate(other.transform.position.x - clearance, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.transform.position.x + clearance, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.transform.position.x - clearance - facing * foodOffsetForward,
                    facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.transform.position.x + clearance - facing * foodOffsetForward,
                    facing, currentX, ref eatingX, ref foodX, ref bestDistance);
            }
            for (int i = 0; i < FoodReservations.Count; i++)
            {
                AnimalFeeder other = FoodReservations[i];
                if (other == this || IgnoreForFoodPlacement(other.wanderer)) continue;
                float clearance = Mathf.Max(wanderer.overlapDistance, other.wanderer.overlapDistance)
                    + FeedingPositionMargin;
                TryFeedingCandidate(other.reservedEatingX - clearance, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.reservedEatingX + clearance, facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.reservedFoodX - clearance - facing * foodOffsetForward,
                    facing, currentX, ref eatingX, ref foodX, ref bestDistance);
                TryFeedingCandidate(other.reservedFoodX + clearance - facing * foodOffsetForward,
                    facing, currentX, ref eatingX, ref foodX, ref bestDistance);
            }
        }
        return !float.IsPositiveInfinity(bestDistance);
    }

    void TryFeedingCandidate(float candidate, int facing, float currentX,
        ref float bestEatingX, ref float bestFoodX, ref float bestDistance)
    {
        if (candidate < wanderer.minX || candidate > wanderer.maxX) return;
        if ((candidate - currentX) * facing < -FeedingPositionEpsilon) return;
        float candidateFoodX = candidate + facing * foodOffsetForward;
        if (!IsEatingXSafe(candidate) || !IsFoodXSafe(candidateFoodX)) return;
        float distance = Mathf.Abs(candidate - currentX);
        if (distance < bestDistance)
        {
            bestDistance = distance;
            bestEatingX = candidate;
            bestFoodX = candidateFoodX;
        }
    }

    bool IsEatingXSafe(float eatingX)
    {
        var animals = AnimalWanderer.ActiveWanderers;
        for (int i = 0; i < animals.Count; i++)
        {
            AnimalWanderer other = animals[i];
            if (other == wanderer || IgnoreForFoodPlacement(other)) continue;
            float clearance = Mathf.Max(wanderer.overlapDistance, other.overlapDistance)
                + FeedingPositionMargin;
            if (Mathf.Abs(eatingX - other.transform.position.x) < clearance) return false;
        }
        for (int i = 0; i < FoodReservations.Count; i++)
        {
            AnimalFeeder other = FoodReservations[i];
            if (other == this || IgnoreForFoodPlacement(other.wanderer)) continue;
            float clearance = Mathf.Max(wanderer.overlapDistance, other.wanderer.overlapDistance)
                + FeedingPositionMargin;
            if (Mathf.Abs(eatingX - other.reservedEatingX) < clearance) return false;
        }
        return true;
    }

    bool IsFoodXSafe(float foodX)
    {
        var animals = AnimalWanderer.ActiveWanderers;
        for (int i = 0; i < animals.Count; i++)
        {
            AnimalWanderer other = animals[i];
            if (other == wanderer || IgnoreForFoodPlacement(other)) continue;
            float distance = Mathf.Max(wanderer.overlapDistance, other.overlapDistance)
                + FeedingPositionMargin;
            if (Mathf.Abs(foodX - other.transform.position.x) < distance) return false;
        }
        for (int i = 0; i < FoodReservations.Count; i++)
        {
            AnimalFeeder other = FoodReservations[i];
            if (other == this || IgnoreForFoodPlacement(other.wanderer)) continue;
            float distance = Mathf.Max(wanderer.overlapDistance, other.wanderer.overlapDistance)
                + FeedingPositionMargin;
            if (Mathf.Abs(foodX - other.reservedFoodX) < distance) return false;
        }
        return true;
    }

    bool IgnoreForFoodPlacement(AnimalWanderer other)
    {
        if (wanderer == null || other == null) return false;
        if (wanderer.IsEagle) return other.GetComponent<ShishimaruFeeder>() == null;
        return other.IsEagle;
    }

    // Fox の Shapekey レイヤーは任意。獅子丸のように顔レイヤーを持たない
    // Animator で CrossFade してもエラーにならないよう、存在確認してから再生する。
    void CrossFadeFaceIfAvailable(string stateName)
    {
        if (anim == null || string.IsNullOrEmpty(stateName) || faceLayer < 0 || faceLayer >= anim.layerCount)
            return;

        // HasState はフルパス hash で照会する。Fox の Shapekey レイヤーを短縮名で
        // 誤判定しないようにする。
        int stateHash = Animator.StringToHash($"{anim.GetLayerName(faceLayer)}.{stateName}");
        if (!anim.HasState(faceLayer, stateHash))
            return;

        anim.CrossFadeInFixedTime(stateHash, 0.15f, faceLayer);
    }

    protected void PlayBodyState(string stateName)
    {
        if (shishimaruVisual != null)
        {
            shishimaruVisual.PlayBodyState(stateName);
            return;
        }

        if (anim != null)
            anim.CrossFadeInFixedTime(stateName, 0.15f, 0);
    }

    /// <summary>
    /// 着地位置にキラキラパーティクルを発生させる（コードで簡易生成、URP 互換）
    /// </summary>
    protected void SpawnSparkle(Vector3 pos)
    {
        var go = new GameObject("FoodSparkle");
        go.transform.position = pos + Vector3.up * 0.1f;

        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.startLifetime = 0.7f;
        main.startSpeed = 1.5f;
        main.startSize = 0.08f;
        main.startColor = sparkleColor;
        main.gravityModifier = -0.3f; // ふわっと上方向

        var emission = ps.emission;
        emission.rateOverTime = 0;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, sparkleCount) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.15f;

        // URP 互換のシンプルマテリアル
        var renderer = go.GetComponent<ParticleSystemRenderer>();
        var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        if (shader == null) shader = Shader.Find("Sprites/Default"); // フォールバック
        var mat = new Material(shader);
        mat.color = sparkleColor;
        renderer.material = mat;

        Destroy(go, 2f);
    }

    static Texture2D _heartTex;
    /// <summary>ハート形のテクスチャを動的生成（一度作ったらキャッシュ）</summary>
    static Texture2D GetHeartTexture()
    {
        if (_heartTex != null) return _heartTex;
        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.filterMode = FilterMode.Bilinear;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // [-1.2, 1.2] にマッピング
                float nx = (x / (float)size) * 2.4f - 1.2f;
                float ny = (y / (float)size) * 2.4f - 1.2f;
                // Heart implicit equation: (x²+y²-1)³ - x²y³ ≤ 0
                float lhs = Mathf.Pow(nx * nx + ny * ny - 1f, 3f);
                float rhs = nx * nx * ny * ny * ny;
                bool inside = (lhs - rhs) <= 0f;
                tex.SetPixel(x, y, inside ? Color.white : new Color(0, 0, 0, 0));
            }
        }
        tex.Apply();
        _heartTex = tex;
        return _heartTex;
    }

    /// <summary>動物の頭上にピンクのハートをふわふわ上昇させる</summary>
    protected void SpawnHearts()
    {
        Transform head = null;
        foreach (Transform child in GetComponentsInChildren<Transform>())
        {
            if (child.name == "head")
            {
                head = child;
                break;
            }
        }

        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        Bounds bodyBounds = default;
        bool hasBounds = false;
        foreach (Renderer bodyRenderer in renderers)
        {
            if (!bodyRenderer.enabled) continue;
            if (!hasBounds)
            {
                bodyBounds = bodyRenderer.bounds;
                hasBounds = true;
            }
            else bodyBounds.Encapsulate(bodyRenderer.bounds);
        }

        if (head != null)
        {
            float faceDistance = hasBounds
                ? Mathf.Max(0.15f, Mathf.Min(bodyBounds.extents.x, bodyBounds.extents.z) * 0.6f)
                : 0.3f;
            // Older scene instances used (5, 3, 3), which places the effect meters away.
            Vector3 faceOffset = heartOffset.sqrMagnitude <= 1f ? heartOffset : Vector3.zero;
            Vector3 worldPos = head.position + head.forward * faceDistance
                             + head.right * faceOffset.x
                             + head.up * faceOffset.y
                             + head.forward * faceOffset.z;
            worldPos = MoveHeartsTowardCamera(worldPos, renderers);
            SpawnHeartsAt(worldPos, heartCount, 0.15f, head);
            return;
        }

        Vector3 fallback = hasBounds
            ? bodyBounds.center + Vector3.up * (bodyBounds.extents.y * 0.5f)
            : transform.position + Vector3.up * 0.8f;
        fallback += transform.right * heartOffset.x
                  + Vector3.up * heartOffset.y + transform.forward * heartOffset.z;
        SpawnHeartsAt(MoveHeartsTowardCamera(fallback, renderers), heartCount, 0.15f);
    }

    protected Vector3 MoveHeartsTowardCamera(Vector3 facePosition, Renderer[] subjectRenderers)
    {
        Camera camera = Camera.main;
        if (camera == null) return facePosition;

        float nearestSurfaceDepth = float.PositiveInfinity;
        foreach (Renderer subjectRenderer in subjectRenderers)
        {
            if (!subjectRenderer.enabled) continue;

            Bounds bounds = subjectRenderer.bounds;
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = new Vector3(
                    (corner & 1) == 0 ? min.x : max.x,
                    (corner & 2) == 0 ? min.y : max.y,
                    (corner & 4) == 0 ? min.z : max.z);
                float depth = Vector3.Dot(point - camera.transform.position, camera.transform.forward);
                nearestSurfaceDepth = Mathf.Min(nearestSurfaceDepth, depth);
            }
        }

        if (float.IsInfinity(nearestSurfaceDepth))
            nearestSurfaceDepth = Vector3.Dot(facePosition - camera.transform.position, camera.transform.forward) - 0.5f;

        Vector3 screenPosition = camera.WorldToScreenPoint(facePosition);
        screenPosition.z = Mathf.Max(camera.nearClipPlane + 0.01f, nearestSurfaceDepth - 0.15f);
        return camera.ScreenToWorldPoint(screenPosition);
    }

    protected void SpawnHeartsAt(Vector3 worldPos, int count, float radius, Transform followTarget = null)
    {
        var go = new GameObject("CelebrationHearts");
        go.transform.position = worldPos;
        if (followTarget != null) go.transform.SetParent(followTarget, true);

        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = false;
        main.startLifetime = 1.0f;
        main.startSpeed = 0.2f;
        main.startSize = heartSize;
        main.startColor = heartColor;
        main.gravityModifier = -0.1f; // ほんの少しだけ上昇
        main.simulationSpace = followTarget == null
            ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
        main.scalingMode = ParticleSystemScalingMode.Shape;

        var emission = ps.emission;
        emission.rateOverTime = 0;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, count) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = radius;

        // 横方向にちょっとだけゆらゆら（X/Y/Z 全て同じ TwoConstants モードで揃える必要あり）
        var velocity = ps.velocityOverLifetime;
        velocity.enabled = true;
        velocity.x = new ParticleSystem.MinMaxCurve(-0.1f, 0.1f);
        velocity.y = new ParticleSystem.MinMaxCurve(0.15f, 0.3f);
        velocity.z = new ParticleSystem.MinMaxCurve(0f, 0f);

        // 徐々に消える
        var colorOverLifetime = ps.colorOverLifetime;
        colorOverLifetime.enabled = true;
        var grad = new Gradient();
        grad.SetKeys(
            new[] { new GradientColorKey(heartColor, 0f), new GradientColorKey(heartColor, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.6f), new GradientAlphaKey(0f, 1f) }
        );
        colorOverLifetime.color = grad;

        // ハートテクスチャを使う（Sprites/Default は透過がデフォで動く）
        var renderer = go.GetComponent<ParticleSystemRenderer>();
        var mat = new Material(Shader.Find("Sprites/Default"));
        mat.mainTexture = GetHeartTexture();
        mat.color = heartColor;
        renderer.material = mat;
        renderer.renderMode = ParticleSystemRenderMode.Billboard;

        ps.Play(true);
        Destroy(go, 3f);
    }
}
