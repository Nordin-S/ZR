using UnityEngine;

/// iris's attention (avatar spec, Behaviour, Attention): her head and eyes, and a little of her chest, turned to what
/// ZrAvatar says she looks at, by the Animator's own Humanoid look-at. On the Animator's object, as OnAnimatorIK is
/// called only there; ZrAvatar adds it.
public class ZrAvatarLook : MonoBehaviour
{
    // How far her body, head and eyes turn toward it (Animator.SetLookAtWeight), and how far the look may turn from
    // where the clip faces (0 none, 1 all the way), so she never cranes like an owl.
    const float Body = 0.2f, Head = 0.7f, Eyes = 1, Clamp = 0.5f;

    public Vector3 target;
    /// 0 the clip's own look, 1 at the target; ZrAvatar eases it.
    public float weight;

    Animator animator;

    void Awake() => animator = GetComponent<Animator>();

    void OnAnimatorIK(int layer)
    {
        animator.SetLookAtWeight(weight, Body, Head, Eyes, Clamp);
        animator.SetLookAtPosition(target);
    }
}
