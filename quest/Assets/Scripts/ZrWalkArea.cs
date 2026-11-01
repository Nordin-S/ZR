using UnityEngine;

/// Where the user may move in an environment: a disc on the floor, centred on this transform and at its height.
/// An environment without one keeps the user where they stand (ZrLocomotion).
public class ZrWalkArea : MonoBehaviour
{
    // Measured to the eyes, so the head stops short of whatever bounds the area (the Hub's consoles).
    public float radius = 6.8f;

    public float Floor => transform.position.y;

    /// Horizontal distance from the centre.
    public float Distance(Vector3 p) => Offset(p).magnitude;

    public bool Contains(Vector3 p) => Distance(p) <= radius;

    /// `p` moved in horizontally to `limit` from the centre if it's farther; its height is kept.
    public Vector3 Clamp(Vector3 p, float limit)
    {
        Vector3 d = Vector3.ClampMagnitude(Offset(p), limit);
        return new Vector3(transform.position.x + d.x, p.y, transform.position.z + d.z);
    }

    Vector3 Offset(Vector3 p) => new Vector3(p.x - transform.position.x, 0, p.z - transform.position.z);
}
