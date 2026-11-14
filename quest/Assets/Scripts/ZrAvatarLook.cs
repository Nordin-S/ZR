using UnityEngine;

/// iris's attention and hands (avatar spec, Behaviour, Attention; The body, Animation): her head and eyes, and a little
/// of her chest, turned to what ZrAvatar says she looks at, and her right arm aimed where she points, by the Animator's
/// own Humanoid IK, and her index finger lined up with it after. On the Animator's object, as OnAnimatorIK is called
/// only there; ZrAvatar adds it.
public class ZrAvatarLook : MonoBehaviour
{
    // How far her body, head and eyes turn toward it (Animator.SetLookAtWeight), and how far the look may turn from
    // where the clip faces (0 none, 1 all the way), so she never cranes like an owl.
    const float Body = 0.2f, Head = 0.7f, Eyes = 1, Clamp = 0.5f;
    // The hand held this much of the arm's length out from the shoulder: not quite straight, as people point.
    const float Reach = 0.92f;

    public Vector3 target;
    /// 0 the clip's own look, 1 at the target; ZrAvatar eases it.
    public float weight;
    /// Where her right index finger points, and how much (0 the clip's arm, 1 aimed); ZrAvatar eases it.
    public Vector3 pointAt;
    public float point;

    Animator animator;
    Transform shoulder, elbow, hand, index, indexTip;

    void Awake()
    {
        animator = GetComponent<Animator>();
        shoulder = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        elbow = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        index = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
        indexTip = animator.GetBoneTransform(HumanBodyBones.RightIndexDistal);
    }

    /// The angle (degrees) between where her index finger points and the line from it to what she points at, as drawn
    /// this frame (A4).
    public float error = 180;

    float Error() => Vector3.Angle(indexTip.position - index.position, pointAt - indexTip.position);

    void OnAnimatorIK(int layer)
    {
        animator.SetLookAtWeight(weight, Body, Head, Eyes, Clamp);
        animator.SetLookAtPosition(target);
        if (shoulder == null || elbow == null || hand == null || index == null || indexTip == null)
            return;
        animator.SetIKPositionWeight(AvatarIKGoal.RightHand, point);
        if (point <= 0)
            return;
        // The arm's line from the shoulder to the target, the hand at its length.
        float arm = (Vector3.Distance(shoulder.position, elbow.position) + Vector3.Distance(elbow.position, hand.position)) * Reach;
        animator.SetIKPosition(AvatarIKGoal.RightHand, shoulder.position + (pointAt - shoulder.position).normalized * arm);
    }

    // After the IK: the hand turned so the index finger lines up with the target. Done on the bone rather than as the
    // IK goal's rotation, which is in the Humanoid's own hand frame, not the bone's: set from the bone's, it aimed the
    // finger 121 degrees off (2026-11-14).
    void LateUpdate()
    {
        if (point <= 0 || hand == null || index == null || indexTip == null)
            return;
        // Twice: turning the hand moves the fingertip, so the line from it to the target with it (one pass left
        // 2.7 degrees, p50).
        for (int i = 0; i < 2; i++)
        {
            var turn = Quaternion.FromToRotation(indexTip.position - index.position, pointAt - indexTip.position);
            hand.rotation = Quaternion.Slerp(Quaternion.identity, turn, point) * hand.rotation;
        }
        error = Error();
    }
}
