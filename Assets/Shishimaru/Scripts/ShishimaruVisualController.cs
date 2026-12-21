using UnityEngine;

/// <summary>
/// 獅子丸の表示モデルを管理する。
/// 各アニメーション FBX は表情用 BlendShape を含む独立した表示モデルとして
/// VisualRoot の子に置き、現在の行動に対応するものだけを有効化する。
/// 親の Shishimaru は移動・旋回だけを担当するため、モデル切り替えで座標は変わらない。
/// </summary>
public class ShishimaruVisualController : MonoBehaviour
{
    [Header("VisualRoot children")]
    [SerializeField] GameObject idleModel;
    [SerializeField] GameObject walkModel;
    [SerializeField] GameObject eat01Model;
    [SerializeField] GameObject eat02Model;
    [SerializeField] GameObject greetingModel;

    [Header("State names")]
    [SerializeField] string idleState = "Idle_A";
    [SerializeField] string walkState = "Walk";
    [SerializeField] string eat01State = "Eat01";
    [SerializeField] string eat02State = "Eat02";
    [SerializeField] string greetingState = "Greeting";

    GameObject activeModel;
    string activeState;

    void Awake()
    {
        PlayBodyState(idleState);
    }

    /// <summary>既存の AnimalWanderer / AnimalFeeder が使う body state 名で表示を切り替える。</summary>
    public void PlayBodyState(string stateName)
    {
        var target = ModelForState(stateName);
        if (target == null)
        {
            Debug.LogWarning($"[ShishimaruVisual] 未設定の状態: {stateName}");
            return;
        }

        if (activeModel == target && activeState == stateName)
            return;

        SetOnlyActive(target);
        activeModel = target;
        activeState = stateName;

        var animator = target.GetComponent<Animator>();
        if (animator == null)
        {
            Debug.LogWarning($"[ShishimaruVisual] Animator がありません: {target.name}", target);
            return;
        }

        // 各子は対象クリップだけを持つ 1-state Controller。CrossFade は使わず、
        // 有効化直後に必ず先頭フレームから評価する。
        animator.Play(stateName, 0, 0f);
        animator.Update(0f);
    }

    /// <summary>親の AnimalWanderer が指定する再生速度を全ての表示 Animator に反映する。</summary>
    public void SetAnimatorSpeed(float speed)
    {
        SetAnimatorSpeed(idleModel, speed);
        SetAnimatorSpeed(walkModel, speed);
        SetAnimatorSpeed(eat01Model, speed);
        SetAnimatorSpeed(eat02Model, speed);
        SetAnimatorSpeed(greetingModel, speed);
    }

    GameObject ModelForState(string stateName)
    {
        if (stateName == idleState) return idleModel;
        if (stateName == walkState) return walkModel;
        if (stateName == eat01State) return eat01Model;
        if (stateName == eat02State) return eat02Model;
        if (stateName == greetingState) return greetingModel;
        return null;
    }

    void SetOnlyActive(GameObject target)
    {
        SetActive(idleModel, target);
        SetActive(walkModel, target);
        SetActive(eat01Model, target);
        SetActive(eat02Model, target);
        SetActive(greetingModel, target);
    }

    static void SetActive(GameObject model, GameObject active)
    {
        if (model != null)
            model.SetActive(model == active);
    }

    static void SetAnimatorSpeed(GameObject model, float speed)
    {
        if (model == null)
            return;

        var animator = model.GetComponent<Animator>();
        if (animator != null)
            animator.speed = speed;
    }

#if UNITY_EDITOR
    public void Configure(GameObject idle, GameObject walk, GameObject eat01, GameObject eat02, GameObject greeting)
    {
        idleModel = idle;
        walkModel = walk;
        eat01Model = eat01;
        eat02Model = eat02;
        greetingModel = greeting;
    }
#endif
}
