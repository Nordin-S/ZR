using UnityEngine;

/// Where the user may move in an environment: a disc on the floor, centred on this transform and at its height, less
/// a disc in its middle (the Hub's core). An environment without one for the user keeps them where they stand
/// (ZrLocomotion); the pet walks it too (ZrPet).
public class ZrWalkArea : MonoBehaviour
{
    // Measured to the eyes, so the head stops short of whatever bounds the area (the Hub's parapet, its core's ledge).
    public float radius = 6.8f;
    public float inner = 0f;
    // Off, the area is the pet's only: the Void's endless floor gives the pet a deck round the user and keeps the user
    // where they stand.
    public bool user = true;

    public float Floor => transform.position.y;

    /// Horizontal distance from the centre.
    public float Distance(Vector3 p) => Offset(p).magnitude;

    public bool Contains(Vector3 p) => Distance(p) <= radius && Distance(p) >= inner;

    /// `p` moved horizontally to between `low` and `limit` from the centre if it's outside them; its height is kept.
    public Vector3 Clamp(Vector3 p, float limit, float low = 0)
    {
        Vector3 d = Vector3.ClampMagnitude(Offset(p), limit);
        if (d.magnitude < low && d.sqrMagnitude > 1e-8f)
            d = d.normalized * low;
        return new Vector3(transform.position.x + d.x, p.y, transform.position.z + d.z);
    }

    Vector3 Offset(Vector3 p) => new Vector3(p.x - transform.position.x, 0, p.z - transform.position.z);
}
