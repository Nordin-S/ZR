using UnityEngine;

/// iris's attention and hands (avatar spec, Behaviour, Attention; The body, Animation): her head and eyes turned to what
/// ZrAvatar says she looks at, and her right arm aimed where she points, by the Animator's own Humanoid IK, and her index
/// finger lined up with it after; a little of her chest bent toward it here, after the IK. Not the IK's body weight:
/// it bent her chest with her arms fixed to it, so looking down at the fox by her feet her arms swung out stiffly with
/// it (the user, 2026-11-17). Bent here, her hanging arms keep hanging, her head keeps the IK's aim and a pointing arm
/// its target. On the Animator's object, as OnAnimatorIK is called only there; ZrAvatar adds it.
public class ZrAvatarLook : MonoBehaviour
{
    // How far her body, head and eyes turn toward it (Animator.SetLookAtWeight for the head and eyes), and how far the
    // look may turn from where the clip faces (0 none, 1 all the way), so she never cranes like an owl. Her body's turn
    // is at most BodyMost degrees, its spine's share SpineShare (the chest takes the rest), and her neck keeps NeckKeep
    // of its own turn from it.
    const float Body = 0.2f, Head = 0.7f, Eyes = 1, Clamp = 0.5f, BodyMost = 20, SpineShare = 0.4f, NeckKeep = 0.5f;
    // An arm hangs fully within HangFull of straight down (cosine), not at all past HangNone (ZrAvatarSway's).
    const float HangFull = 0.9f, HangNone = 0.6f;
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
    Transform spine, chest, neck, head, leftShoulder, leftElbow;

    void Awake()
    {
        animator = GetComponent<Animator>();
        shoulder = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        elbow = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        index = animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
        indexTip = animator.GetBoneTransform(HumanBodyBones.RightIndexDistal);
        spine = animator.GetBoneTransform(HumanBodyBones.Spine);
        chest = animator.GetBoneTransform(HumanBodyBones.UpperChest) ?? animator.GetBoneTransform(HumanBodyBones.Chest);
        neck = animator.GetBoneTransform(HumanBodyBones.Neck);
        head = animator.GetBoneTransform(HumanBodyBones.Head);
        leftShoulder = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        leftElbow = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
    }

    /// The angle (degrees) between where her index finger points and the line from it to what she points at, as drawn
    /// this frame (A4).
    public float error = 180;

    // Her chest bent a share of the way toward what she looks at, her spine and chest taking it between them; then her
    // head given back the IK's aim (her neck keeping some of the bend, so it doesn't kink), each hanging arm its hang
    // and her pointing arm its aim.
    void Bend()
    {
        if (weight <= 0 || spine == null || chest == null || head == null)
            return;
        Vector3 from = chest.position;
        Vector3 to = target - from;
        if (to.sqrMagnitude < 1e-4f)
            return;
        var full = Quaternion.FromToRotation(transform.forward, to);
        full.ToAngleAxis(out float angle, out var axis);
        if (angle > 180)
            angle -= 360;
        float by = Mathf.Clamp(angle * Body * weight, -BodyMost, BodyMost);
        if (Mathf.Abs(by) < 0.01f)
            return;
        var bend = Quaternion.AngleAxis(by, axis);

        var headWas = head.rotation;
        var neckWas = neck != null ? neck.rotation : Quaternion.identity;
        var leftWas = leftShoulder != null ? leftShoulder.rotation : Quaternion.identity;
        var rightWas = shoulder != null ? shoulder.rotation : Quaternion.identity;
        float leftHang = Hang(leftShoulder, leftElbow), rightHang = Mathf.Max(Hang(shoulder, elbow), point);

        var first = Quaternion.Slerp(Quaternion.identity, bend, SpineShare);
        spine.rotation = first * spine.rotation;
        chest.rotation = bend * Quaternion.Inverse(first) * chest.rotation;
        if (neck != null)
            neck.rotation = Quaternion.Slerp(neck.rotation, neckWas, 1 - NeckKeep);
        head.rotation = headWas;
        if (leftShoulder != null)
            leftShoulder.rotation = Quaternion.Slerp(leftShoulder.rotation, leftWas, leftHang);
        if (shoulder != null)
            shoulder.rotation = Quaternion.Slerp(shoulder.rotation, rightWas, rightHang);
    }

    static float Hang(Transform upper, Transform lower) => upper == null || lower == null ? 0
        : Mathf.InverseLerp(HangNone, HangFull, Vector3.Dot((lower.position - upper.position).normalized, Vector3.down));

    float Error() => Vector3.Angle(indexTip.position - index.position, pointAt - indexTip.position);

    void OnAnimatorIK(int layer)
    {
        animator.SetLookAtWeight(weight, 0, Head, Eyes, Clamp);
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
        Bend();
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
