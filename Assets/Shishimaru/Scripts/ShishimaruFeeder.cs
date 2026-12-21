using System.Collections;
using UnityEngine;

/// <summary>Shishimaru's in-place feeding sequence. Fox continues to use AnimalFeeder.</summary>
[RequireComponent(typeof(AnimalWanderer))]
public class ShishimaruFeeder : AnimalFeeder
{
    [Header("Shishimaru / Facing")]
    [Tooltip("Turn toward this fixed world yaw before eating.")]
    public float feedingYaw = 180f;
    [Min(0.01f)] public float turnToFoodDuration = 1f;
    [Min(0.01f)] public float turnBackDuration = 1f;
    public string turnBodyState = "Walk";

    [Header("Shishimaru / Food")]
    public float foodDropOffsetForward = 0.35f;
    [Tooltip("Offset from the midpoint between Hand.l and Hand.r, in the anchor's local space.")]
    public Vector3 foodAnchorOffset;
    [Tooltip("Apple position inside the runtime food root while it is on the ground.")]
    public Vector3 foodGroundVisualPosition = new Vector3(-0.001663208f, 0f, -4.5f);
    [Tooltip("Apple rotation inside the runtime food root while it is on the ground.")]
    public Vector3 foodGroundVisualRotation;
    [Tooltip("Apple rotation inside the runtime food root after pickup.")]
    public Vector3 foodVisualRotation;
    [Tooltip("Apple position inside the runtime food root after pickup.")]
    public Vector3 foodHeldVisualPosition = new Vector3(-0.001524925f, -0.77f, -2.22f);
    [Tooltip("Seconds to move the grounded apple into the hands, starting at the Eat01 pickup frame.")]
    [Min(0.01f)] public float foodPickupBlendDuration = 0.3f;
    public string leftHandBoneName = "Hand.l";
    public string rightHandBoneName = "Hand.r";
    [Min(1f)] public float eat01AnchorFrame = 85f;
    public bool destroyFoodAfterEat = true;
    [Tooltip("Frame thresholds in Eat02. Each threshold removes 25% of the captured scale.")]
    public float[] eat02ShrinkFrames = { 23f, 46f, 74f, 96f };

    [Header("Shishimaru / Animator States")]
    public string eat01State = "Eat01";
    public string eat02State = "Eat02";
    public string greetingState = "Greeting";

    [Header("Sound Effects")]
    public AudioClip biteSound;
    public AudioClip greetingSound;
    public AudioClip eat01SparkleSound;
    [Min(0f)] public float eat01SparkleFrame = 9f;

    [Header("Shishimaru / Hearts")]
    public string heartHeadBoneName = "head.x";
    [Min(0f)] public float heartSideSpacing = 0.35f;
    [Min(0f)] public float heartTopSpacing = 0.3f;

    GameObject activeFood;
    Transform foodVisual;
    Transform foodAnchor;
    Transform leftHand;
    Transform rightHand;
    Vector3 pickupStartLocalPosition;
    Vector3 pickupStartVisualPosition;
    Quaternion pickupStartVisualRotation;
    float pickupElapsed;
    bool pickingUp;
    int canonicalDirection = 1;
    bool hasCanonicalDirection;
    AudioSource soundSource;

    protected override void Awake()
    {
        base.Awake();
        enableDebugKey = false;
        soundSource = GetComponent<AudioSource>();
        if (soundSource == null) soundSource = gameObject.AddComponent<AudioSource>();
        soundSource.playOnAwake = false;
        soundSource.spatialBlend = 0f;
    }

    public override void GiveFood()
    {
        if (IsBusy) return;
        StartFeedSequence();
    }

    protected override void StartFeedSequence()
    {
        if (foodPrefab == null)
        {
            Debug.LogError($"[ShishimaruFeeder] {name}: foodPrefab is not assigned.", this);
            return;
        }
        if (anim == null || anim.runtimeAnimatorController == null)
        {
            Debug.LogError($"[ShishimaruFeeder] {name}: child Animator/controller is missing.", this);
            return;
        }
        if (!HasState(eat01State) || !HasState(eat02State) || !HasState(greetingState))
        {
            Debug.LogError($"[ShishimaruFeeder] {name}: one or more configured feeding states are missing.", this);
            return;
        }

        StartCoroutine(ShishimaruFeedSequence());
    }

    IEnumerator ShishimaruFeedSequence()
    {
        IsBusy = true;
        if (wanderer != null) wanderer.paused = true;
        try
        {
            yield return FeedBody();
        }
        finally
        {
            CleanupFood();
            IsBusy = false;
            if (wanderer != null) wanderer.paused = false;
        }
    }

    IEnumerator FeedBody()
    {
        canonicalDirection = GetCanonicalDirection();
        hasCanonicalDirection = true;

        // The target is always world yaw 180. DeltaAngle also makes an interrupted turn
        // retarget from its actual current yaw along the shortest path.
        PlayBodyState(turnBodyState);
        yield return RotateToYaw(feedingYaw, turnToFoodDuration);

        Vector3 faceDir = Quaternion.Euler(0f, feedingYaw, 0f) * Vector3.forward;
        Vector3 landPos = transform.position + faceDir * foodDropOffsetForward;
        landPos.y = transform.position.y + landYOffset;
        Vector3 startPos = landPos + Vector3.up * dropHeight;
        activeFood = CreateFoodRoot(startPos);
        if (activeFood == null) yield break;

        float t = 0f;
        while (activeFood != null && t < Mathf.Max(0f, dropDuration))
        {
            t += Time.deltaTime;
            float p = Mathf.Clamp01(t / Mathf.Max(0.0001f, dropDuration));
            activeFood.transform.position = Vector3.Lerp(startPos, landPos, p * p);
            yield return null;
        }
        if (activeFood == null) yield break;
        activeFood.transform.position = landPos;

        t = 0f;
        while (activeFood != null && t < Mathf.Max(0f, bounceDuration))
        {
            t += Time.deltaTime;
            float p = Mathf.Clamp01(t / Mathf.Max(0.0001f, bounceDuration));
            activeFood.transform.position = landPos + Vector3.up * (Mathf.Sin(p * Mathf.PI) * bounceHeight);
            yield return null;
        }
        if (activeFood == null) yield break;
        activeFood.transform.position = landPos;
        if (spawnSparkle) SpawnSparkle(landPos);

        PlayBodyState(eat01State);
        yield return WaitForEatAndGreeting();

        PlayBodyState(turnBodyState);
        yield return RotateToYaw(canonicalDirection > 0 ? 90f : 270f, turnBackDuration);
        if (wanderer != null)
            wanderer.ResumeWandering(canonicalDirection);
        hasCanonicalDirection = false;
    }

    IEnumerator WaitForEatAndGreeting()
    {
        AnimationClip eat01Clip = null;
        AnimationClip eat02Clip = null;
        bool anchored = false;
        bool sparklePlayed = false;
        int shrinkIndex = 0;
        Vector3 capturedFoodScale = Vector3.one;
        float totalWait = 0f;
        float maxWait = 10f;
        string lastState = null;
        string timeoutConfiguredState = null;
        float stateWait = 0f;

        while (totalWait < maxWait)
        {
            yield return null;
            totalWait += Time.deltaTime;
            stateWait += Time.deltaTime;
            if (anim == null) yield break;
            if (anchored)
            {
                UpdateAnchorPose();
                UpdatePickupPose();
            }

            AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
            string currentState = IsState(info, eat01State) ? eat01State
                : IsState(info, eat02State) ? eat02State
                : IsState(info, greetingState) ? greetingState
                : null;
            if (currentState != lastState)
            {
                lastState = currentState;
                timeoutConfiguredState = null;
                stateWait = 0f;
                if (currentState == greetingState && greetingSound != null)
                    soundSource.PlayOneShot(greetingSound);
                if (currentState == greetingState && spawnHearts)
                    SpawnFaceHearts();
            }

            if (currentState == eat01State)
            {
                if (eat01Clip == null) eat01Clip = GetCurrentStateClip();
                if (eat01Clip == null)
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: Animator is not reporting the active clip for state '{eat01State}'.", this);
                    yield break;
                }
                ConfigureStateTimeout(ref maxWait, totalWait, eat01Clip, currentState, ref timeoutConfiguredState);
                if (stateWait > StateTimeout(eat01Clip))
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: timed out in state '{eat01State}'.", this);
                    yield break;
                }
                if (!sparklePlayed && info.normalizedTime >= FrameNormalizedTime(eat01SparkleFrame, eat01Clip))
                {
                    if (eat01SparkleSound != null) soundSource.PlayOneShot(eat01SparkleSound);
                    sparklePlayed = true;
                }
                float anchorThreshold = FrameNormalizedTime(eat01AnchorFrame, eat01Clip);
                if (!anchored && info.normalizedTime >= anchorThreshold)
                {
                    if (!TryAnchorFood()) yield break;
                    capturedFoodScale = activeFood.transform.localScale;
                    anchored = true;
                }
            }
            else if (currentState == eat02State)
            {
                if (eat02Clip == null) eat02Clip = GetCurrentStateClip();
                if (eat02Clip == null)
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: Animator is not reporting the active clip for state '{eat02State}'.", this);
                    yield break;
                }
                ConfigureStateTimeout(ref maxWait, totalWait, eat02Clip, currentState, ref timeoutConfiguredState);
                if (stateWait > StateTimeout(eat02Clip))
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: timed out in state '{eat02State}'.", this);
                    yield break;
                }
                // A low frame rate can skip the Eat01 threshold entirely. Catch up as soon as
                // the chained Eat02 state becomes visible, using the current hand positions.
                if (!anchored)
                {
                    if (!TryAnchorFood()) yield break;
                    anchored = true;
                    capturedFoodScale = activeFood.transform.localScale;
                }
                float normalized = info.normalizedTime;
                while (destroyFoodAfterEat && activeFood != null && eat02ShrinkFrames != null && shrinkIndex < eat02ShrinkFrames.Length &&
                       normalized >= FrameNormalizedTime(eat02ShrinkFrames[shrinkIndex], eat02Clip))
                {
                    shrinkIndex++;
                    float remaining = Mathf.Max(0f, 1f - shrinkIndex / (float)eat02ShrinkFrames.Length);
                    activeFood.transform.localScale = capturedFoodScale * remaining;
                    if (biteSound != null) soundSource.PlayOneShot(biteSound);
                    if (shrinkIndex >= eat02ShrinkFrames.Length)
                    {
                        Destroy(activeFood);
                        activeFood = null;
                        break;
                    }
                }
            }
            else if (currentState == greetingState)
            {
                AnimationClip greetingClip = GetCurrentStateClip();
                if (greetingClip == null)
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: Animator is not reporting the active clip for state '{greetingState}'.", this);
                    yield break;
                }
                ConfigureStateTimeout(ref maxWait, totalWait, greetingClip, currentState, ref timeoutConfiguredState);
                if (stateWait > StateTimeout(greetingClip))
                {
                    Debug.LogError($"[ShishimaruFeeder] {name}: timed out in state '{greetingState}'.", this);
                    yield break;
                }
                // Catch up all Eat02 events if a long frame skipped the final Eat02 update.
                if (destroyFoodAfterEat && activeFood != null && eat02ShrinkFrames != null && shrinkIndex < eat02ShrinkFrames.Length)
                {
                    if (!anchored)
                    {
                        if (!TryAnchorFood()) yield break;
                        anchored = true;
                        capturedFoodScale = activeFood.transform.localScale;
                    }
                    while (shrinkIndex < eat02ShrinkFrames.Length && activeFood != null)
                    {
                        shrinkIndex++;
                        float remaining = Mathf.Max(0f, 1f - shrinkIndex / (float)eat02ShrinkFrames.Length);
                        activeFood.transform.localScale = capturedFoodScale * remaining;
                        if (biteSound != null) soundSource.PlayOneShot(biteSound);
                        if (shrinkIndex >= eat02ShrinkFrames.Length)
                        {
                            Destroy(activeFood);
                            activeFood = null;
                        }
                    }
                }
                if (!anim.IsInTransition(0) && info.normalizedTime >= 1f) yield break;
            }
            else if (stateWait > 10f)
            {
                Debug.LogError($"[ShishimaruFeeder] {name}: timed out waiting for '{eat01State}', '{eat02State}' or '{greetingState}'.", this);
                yield break;
            }
        }

        Debug.LogError($"[ShishimaruFeeder] {name}: timed out waiting for Eat01 → Eat02 → Greeting.", this);
    }

    void SpawnFaceHearts()
    {
        Renderer[] subjectRenderers = GetComponentsInChildren<Renderer>();
        Renderer headMesh = null;
        foreach (Renderer candidate in subjectRenderers)
        {
            if (candidate.enabled && candidate.name.IndexOf("head", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                headMesh = candidate;
                break;
            }
        }

        Transform head = FindChildRecursive(anim != null ? anim.transform : null, heartHeadBoneName);
        if (headMesh == null && head == null)
            Debug.LogWarning($"[ShishimaruFeeder] {name}: head mesh and bone were not found; using the root position.", this);

        Vector3 anchor = headMesh != null ? headMesh.bounds.center : head != null ? head.position : transform.position;
        float faceDepth = 0f;
        if (headMesh != null)
        {
            Vector3 extents = headMesh.bounds.extents;
            // The imported Shishimaru model faces the opposite direction from its root's forward axis.
            Vector3 forward = -transform.forward;
            faceDepth = Mathf.Abs(forward.x) * extents.x + Mathf.Abs(forward.y) * extents.y + Mathf.Abs(forward.z) * extents.z;
        }
        Vector3 center = anchor
                       + transform.right * heartOffset.x
                       + Vector3.up * heartOffset.y
                       - transform.forward * (faceDepth + heartOffset.z);
        Vector3 left = center - transform.right * heartSideSpacing;
        Vector3 top = center + Vector3.up * heartTopSpacing;
        Vector3 right = center + transform.right * heartSideSpacing;
        left = MoveHeartsTowardCamera(left, subjectRenderers);
        top = MoveHeartsTowardCamera(top, subjectRenderers);
        right = MoveHeartsTowardCamera(right, subjectRenderers);
        SpawnHeartsAt(left, 1, 0f, head);
        SpawnHeartsAt(top, 1, 0f, head);
        SpawnHeartsAt(right, 1, 0f, head);
    }

    bool TryResolveHands()
    {
        if (leftHand == null) leftHand = FindChildRecursive(anim.transform, leftHandBoneName);
        if (rightHand == null) rightHand = FindChildRecursive(anim.transform, rightHandBoneName);
        return leftHand != null && rightHand != null;
    }

    bool TryAnchorFood()
    {
        if (activeFood == null || foodVisual == null) return false;
        if (!TryResolveHands())
        {
            Debug.LogError($"[ShishimaruFeeder] {name}: Generic rig hands '{leftHandBoneName}' and/or '{rightHandBoneName}' were not found.", this);
            return false;
        }
        CreateOrUpdateFoodAnchor();
        // Keep the apple on the ground until this frame. Reparent without moving it,
        // then blend toward the hands from the next update onward.
        activeFood.transform.SetParent(foodAnchor, true);
        pickupStartLocalPosition = activeFood.transform.localPosition;
        pickupStartVisualPosition = foodVisual.localPosition;
        pickupStartVisualRotation = foodVisual.localRotation;
        pickupElapsed = 0f;
        pickingUp = true;
        return true;
    }

    void UpdatePickupPose()
    {
        if (!pickingUp || activeFood == null || foodVisual == null) return;
        pickupElapsed += Time.deltaTime;
        float progress = Mathf.Clamp01(pickupElapsed / foodPickupBlendDuration);
        float eased = progress * progress * (3f - 2f * progress);
        activeFood.transform.localPosition = Vector3.Lerp(pickupStartLocalPosition, foodAnchorOffset, eased);
        foodVisual.localPosition = Vector3.Lerp(pickupStartVisualPosition, foodHeldVisualPosition, eased);
        foodVisual.localRotation = Quaternion.Slerp(pickupStartVisualRotation, Quaternion.Euler(foodVisualRotation), eased);
        if (progress >= 1f) pickingUp = false;
    }

    GameObject CreateFoodRoot(Vector3 position)
    {
        // Keep one runtime root for the entire drop → pickup sequence. Its transform
        // stays unrotated; the Apple child has explicit ground and held poses.
        var root = new GameObject($"{foodPrefab.name}_RuntimeFood");
        root.transform.position = position;
        var visual = Instantiate(foodPrefab, root.transform, false);
        visual.name = foodPrefab.name;
        foodVisual = visual.transform;
        // Shishimaru uses foodScale as the target local scale, regardless of the
        // source prefab's scale (Apple is 1; ShishimaruFood_Apple is 2.2).
        visual.transform.localScale = foodScale;
        visual.transform.localPosition = foodGroundVisualPosition;
        visual.transform.localRotation = Quaternion.Euler(foodGroundVisualRotation);

        return root;
    }

    static Transform FindChildRecursive(Transform root, string boneName)
    {
        if (root == null) return null;
        if (root.name == boneName) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindChildRecursive(root.GetChild(i), boneName);
            if (found != null) return found;
        }
        return null;
    }

    void CreateOrUpdateFoodAnchor()
    {
        if (foodAnchor == null)
        {
            var anchorObject = new GameObject("ShishimaruFoodAnchor");
            foodAnchor = anchorObject.transform;
        }
        UpdateAnchorPose();
    }

    void UpdateAnchorPose()
    {
        if (foodAnchor == null || leftHand == null || rightHand == null) return;
        foodAnchor.position = (leftHand.position + rightHand.position) * 0.5f;
        // Keep the food upright in world space; only its position follows the hands.
        foodAnchor.rotation = Quaternion.identity;
    }

    IEnumerator RotateToYaw(float targetYaw, float duration)
    {
        float startYaw = transform.eulerAngles.y;
        float delta = Mathf.DeltaAngle(startYaw, targetYaw);
        if (duration <= 0.0001f || Mathf.Abs(delta) < 0.01f)
        {
            transform.rotation = Quaternion.Euler(0f, targetYaw, 0f);
            yield break;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float p = Mathf.Clamp01(elapsed / duration);
            transform.rotation = Quaternion.Euler(0f, startYaw + delta * p, 0f);
            yield return null;
        }
        transform.rotation = Quaternion.Euler(0f, targetYaw, 0f);
    }

    int GetCanonicalDirection()
    {
        // IsTurning means the transform may be midway between canonical yaws.
        if (wanderer != null) return wanderer.WanderDirection >= 0 ? 1 : -1;
        float yaw = transform.eulerAngles.y;
        return Mathf.Abs(Mathf.DeltaAngle(yaw, 90f)) <= Mathf.Abs(Mathf.DeltaAngle(yaw, 270f)) ? 1 : -1;
    }

    static float FrameNormalizedTime(float frame, AnimationClip clip)
    {
        if (clip == null || clip.frameRate <= 0f || clip.length <= 0f) return 1f;
        return (Mathf.Max(0f, frame) / clip.frameRate) / clip.length;
    }

    AnimationClip GetCurrentStateClip()
    {
        if (anim == null) return null;
        AnimatorClipInfo[] clips = anim.GetCurrentAnimatorClipInfo(0);
        AnimationClip bestClip = null;
        float bestWeight = -1f;
        foreach (AnimatorClipInfo clipInfo in clips)
        {
            if (clipInfo.clip != null && clipInfo.weight > bestWeight)
            {
                bestClip = clipInfo.clip;
                bestWeight = clipInfo.weight;
            }
        }
        return bestClip;
    }

    float StateTimeout(AnimationClip clip)
    {
        return (clip.length * 2f + 3f) / Mathf.Max(0.01f, Mathf.Abs(anim.speed));
    }

    void ConfigureStateTimeout(ref float maxWait, float totalWait, AnimationClip clip, string stateName, ref string configuredState)
    {
        if (configuredState == stateName) return;
        configuredState = stateName;
        // Set this once per newly observed state; it never moves forward every frame.
        maxWait = Mathf.Max(maxWait, totalWait + StateTimeout(clip) + 10f);
    }

    bool HasState(string stateName)
    {
        if (string.IsNullOrEmpty(stateName) || anim == null || anim.layerCount == 0) return false;
        string fullPath = $"{anim.GetLayerName(0)}.{stateName}";
        return anim.HasState(0, Animator.StringToHash(fullPath));
    }

    bool IsState(AnimatorStateInfo stateInfo, string stateName)
    {
        if (string.IsNullOrEmpty(stateName) || anim == null || anim.layerCount == 0) return false;
        int shortHash = Animator.StringToHash(stateName);
        int fullPathHash = Animator.StringToHash($"{anim.GetLayerName(0)}.{stateName}");
        return stateInfo.shortNameHash == shortHash || stateInfo.fullPathHash == fullPathHash;
    }

    void CleanupFood()
    {
        pickingUp = false;
        foodVisual = null;
        if (activeFood != null)
        {
            activeFood.transform.SetParent(null, true);
            Destroy(activeFood);
            activeFood = null;
        }
        if (foodAnchor != null)
        {
            Destroy(foodAnchor.gameObject);
            foodAnchor = null;
        }
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        CleanupFood();
        if (hasCanonicalDirection)
        {
            transform.rotation = Quaternion.Euler(0f, canonicalDirection > 0 ? 90f : 270f, 0f);
            hasCanonicalDirection = false;
        }
        IsBusy = false;
        if (wanderer != null) wanderer.paused = false;
    }
}
