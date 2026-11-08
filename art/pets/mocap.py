"""The dog motion capture of Zhang, Starke, Komura and Saito, "Mode-Adaptive Neural Networks for Quadruped Motion
Control" (SIGGRAPH 2018), retargeted onto a pet's rig: its clips are cut from the takes, so the pet moves as a real
dog does rather than as sine waves. The data isn't in the repo (83 MB; its licence is for non-commercial use): it is
AI4Animation's SIGGRAPH_2018 MotionCapture.zip, unzipped, a folder of BVH files; art/pets/fox.py `mocap` takes that
folder. Used from Blender's Python, but the reading and the maths are numpy only.

The dog: 21 joints, 60 frames a second, centimetres, Y up; a medium-sized dog (the hips 0.47 m up). The pet's rig has
the names every kind shares (fox.py rig). How a frame becomes the pet's pose:

- Everything is taken relative to the dog's own frame: its heading (hips to mid-back, level) and a point on the floor,
  either under its hips (moving) or between its hind paws (standing, sitting, lying and the moves between), each
  followed through the clip and smoothed (Take.follow). Followed, not fixed at the clip's start: the dog shuffles its
  paws as it settles, and a frame fixed where they were left a clip ending centimetres from where the next begins,
  which the headset showed as the pet gliding.
- The torso turns as the dog's turns away from how it was in REF, a frame of it standing still: the pet's rest pose is
  a stand too, so the dog's standing is the pet's rest, whatever the two skeletons' proportions. The head is held
  facing ahead and nearly level, as an animal steadies its gaze, with a little of the dog's nod (HEAD_NOD), the neck
  between it and the chest: where the dog looked was at its handler (walking, back over its shoulder, up to 119
  degrees; sitting 34 to the side and 48 up), and where the pet looks is the headset's (ZrPet's look-at).
- Each paw is placed from its own shoulder or hip as the dog's is, scaled by the leg (the pet's shoulder- or
  hip-to-toes against the dog's in REF) and offset so that in REF it is where the pet's rest has it: the two stand
  differently under their bodies (the fox's front paws ahead of its shoulders, the dog's behind), so the paws can't
  simply be scaled with the body. The legs reach them by IK; the paw's tilt from wrist or hock to toes is the dog's
  change from REF on the pet's own paw, which differs in length.
- A paw the dog has planted (low and still) is held still on the floor (lock): in place, or for locomotion sliding
  back at the clip's speed, so that the headset moving the pet at that speed leaves it planted. Legs are kept within
  reach.
- The hips are placed from the dog's, scaled by the two animals' heights (SCALE, the hips' height in REF).
- Time runs faster by 1 / sqrt(SCALE): a smaller animal steps quicker (equal Froude number), so the pet moves at
  sqrt(SCALE) of the dog's speed.

The ears aren't in the capture; they and the rest of the secondary motion are the headset's (ZrPet).
"""

import math
import os

import numpy as np

# A frame of the dog standing still and square, head up: the pet's rest pose.
REF = ("D1_001_KAN01_001", 20.0)
# The dog's joints for each of the pet's: torso bones by their rotation, legs by their paws' joints.
TORSO = {"hips": "Hips", "spine": "Spine", "chest": "Spine1", "neck": "Neck", "head": "Head"}
# How much of the dog's nod (its gaze up or down) the pet's head keeps.
HEAD_NOD = 0.25
PAWS = {"front": ("Arm", "Hand", "Hand_end"), "hind": ("UpLeg", "Foot", "Foot_end")}  # (root, wrist or hock, toes)
# Each clip: (take, from, to in the take's seconds, kind). Kinds:
#   stride  locomotion in place, looped over whole strides; its speed is printed for the pet's kind
#   loop    held (standing, sitting, lying), looped where its ends match best
#   once    a transition, played once; it starts and ends where the clips either side of it are
# The take D1_013 is the dog told to sit, lie down and stand up in turn, so those clips are of one session.
CLIPS = {
    "idle": ("D1_001_KAN01_001", 13.0, 19.5, "loop"),
    "walk": ("D1_ex03_KAN02_012", 23.3, 26.4, "stride"),
    "trot": ("D1_ex03_KAN02_013", 2.6, 7.2, "stride"),
    "sit_down": ("D1_013_KAN01_001", 8.0, 9.4, "once"),
    "sit": ("D1_013_KAN01_001", 9.4, 13.6, "loop"),
    "sit_to_lie": ("D1_013_KAN01_001", 13.5, 15.0, "once"),
    "lie": ("D1_013_KAN01_001", 15.0, 21.3, "loop"),
    "lie_to_sit": ("D1_013_KAN01_001", 21.2, 22.9, "once"),
    "stand_up": ("D1_013_KAN01_001", 26.9, 28.6, "once"),
    "lie_down": ("D1_013_KAN01_001", 31.6, 33.4, "once"),
    "get_up": ("D1_006_KAN01_001", 9.5, 13.3, "once"),
}


def read(path):
    """A BVH file: its joints (name, parent index, offset, channels), seconds per frame and the frames' values."""
    words = open(path).read().split()
    i, joints, stack = 0, [], []
    while words[i] != "MOTION":
        w = words[i]
        if w in ("ROOT", "JOINT", "End"):
            name = words[i + 1] if w != "End" else joints[stack[-1]]["name"] + "_end"
            joints.append(dict(name=name, parent=stack[-1] if stack else -1, chans=[]))
            i += 2
        elif w == "{":
            stack.append(len(joints) - 1)
            i += 1
        elif w == "}":
            stack.pop()
            i += 1
        elif w == "OFFSET":
            joints[stack[-1]]["offset"] = np.array([float(x) for x in words[i + 1:i + 4]])
            i += 4
        elif w == "CHANNELS":
            n = int(words[i + 1])
            joints[stack[-1]]["chans"] = words[i + 2:i + 2 + n]
            i += 2 + n
        else:
            i += 1
    frames, dt = int(words[i + 2]), float(words[i + 5])
    return joints, dt, np.array(words[i + 6:], dtype=float).reshape(frames, -1)


def _rot(axis, degrees):
    a = np.radians(degrees)
    c, s = np.cos(a), np.sin(a)
    r = np.zeros((len(a), 3, 3))
    r[:, 0, 0] = r[:, 1, 1] = r[:, 2, 2] = 1
    i, j = {"X": (1, 2), "Y": (2, 0), "Z": (0, 1)}[axis]
    r[:, i, i], r[:, j, j], r[:, i, j], r[:, j, i] = c, c, -s, s
    return r


def kinematics(joints, data):
    """Each joint's rotation (n, 3, 3) and position (n, 3), metres, in the capture's frame, by name. Rotations apply
    in the order of the channels (Z, X, Y), each about the joint's axes as turned by the ones before."""
    n, col, out = len(data), 0, {}
    for j in joints:
        r, p = np.tile(np.eye(3), (n, 1, 1)), np.tile(j["offset"], (n, 1))
        for c in j["chans"]:
            if c.endswith("position"):
                p[:, "XYZ".index(c[0])] = data[:, col]
            else:
                r = r @ _rot(c[0], data[:, col])
            col += 1
        if j["parent"] >= 0:
            pr, pp = out[joints[j["parent"]]["name"]]
            p, r = pp + np.einsum("nij,nj->ni", pr, p), pr @ r
        out[j["name"]] = (r, p)
    return {k: (r, p / 100) for k, (r, p) in out.items()}


def smooth(x, k):
    """A moving average over k frames along the first axis, the ends held."""
    k = max(1, k) | 1
    pad = np.concatenate([np.repeat(x[:1], k // 2, 0), x, np.repeat(x[-1:], k // 2, 0)])
    c = np.cumsum(np.concatenate([np.zeros((1,) + x.shape[1:]), pad]), 0)
    return (c[k:] - c[:-k]) / k


class Take:
    """One BVH take: its joints and the dog's heading per frame."""

    def __init__(self, path):
        joints, self.dt, data = read(path)
        self.j = kinematics(joints, data)
        self.n = len(data)
        fwd = self.j["Spine1"][1] - self.j["Hips"][1]
        self.yaw = np.unwrap(np.arctan2(fwd[:, 0], fwd[:, 2]))  # about Y, 0 facing +Z

    def at(self, name, t):
        """A joint's (rotation, position) at t seconds, between frames linearly."""
        f = min(max(t / self.dt, 0), self.n - 1.001)
        i, u = int(f), f - int(f)
        r, p = self.j[name]
        return r[i] * (1 - u) + r[i + 1] * u, p[i] * (1 - u) + p[i + 1] * u

    def planted(self, toe, t):
        """Whether the paw is on the floor and still: low, and slower than 0.25 m/s."""
        f = min(max(int(round(t / self.dt)), 1), self.n - 2)
        p = self.j[toe][1]
        v = np.linalg.norm((p[f + 1] - p[f - 1])[[0, 2]]) / (2 * self.dt)
        return bool(p[f, 1] < 0.045 and v < 0.25)

    def frame(self, yaw, origin):
        """The pet's axes (x forward, y left, z up) in the capture's as rows, and its origin: M @ (p - origin)."""
        f = np.array([math.sin(yaw), 0, math.cos(yaw)])
        up = np.array([0, 1.0, 0])
        return np.array([f, np.cross(up, f), up]), origin

    def follow(self, origin, seconds):
        """The frame at t (a function of t) following the floor point `origin` (n, 3) and the heading, both averaged
        over `seconds`, so what's left is the body's motion about it."""
        k = round(seconds / self.dt)
        o = smooth(origin, k)
        yaw = smooth(self.yaw[:, None], k)[:, 0]

        def frame(t):
            f = min(max(t / self.dt, 0), self.n - 1.001)
            i, u = int(f), f - int(f)
            at = o[i] * (1 - u) + o[i + 1] * u
            at[1] = 0
            return self.frame(yaw[i] * (1 - u) + yaw[i + 1] * u, at)
        return frame

    def hind(self):
        """The point between the hind paws, per frame."""
        return (self.j["LeftFoot_end"][1] + self.j["RightFoot_end"][1]) / 2

    def anchor(self, t, kind):
        """The frame the clip is taken in at t: under the hips, or between the hind paws when settling."""
        f = min(int(round(t / self.dt)), self.n - 1)
        if kind == "hind":
            o = self.hind()[f].copy()
        else:
            o = self.j["Hips"][1][f].copy()
        o[1] = 0
        return self.frame(self.yaw[f], o)


def orthonormal(r):
    u, _, vt = np.linalg.svd(r)
    return u @ vt


def frac(r, f):
    """The rotation r taken a fraction f of the way from none."""
    angle = math.acos(max(-1.0, min(1.0, (np.trace(r) - 1) / 2)))
    if angle < 1e-6:
        return np.eye(3)
    axis = np.array([r[2, 1] - r[1, 2], r[0, 2] - r[2, 0], r[1, 0] - r[0, 1]]) / (2 * math.sin(angle))
    x, y, z = axis
    k = np.array([[0, -z, y], [z, 0, -x], [-y, x, 0]])
    a = angle * f
    return np.eye(3) + math.sin(a) * k + (1 - math.cos(a)) * k @ k


def between(a, b):
    """The smallest rotation turning direction a to b."""
    a, b = a / np.linalg.norm(a), b / np.linalg.norm(b)
    v, c = np.cross(a, b), float(np.dot(a, b))
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3)
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + k + k @ k / (1 + c)


class Pose:
    """What the pet's rig needs from the dog at one moment, in the pet's frame (x forward, y left, z up)."""

    def __init__(self, take, t, frame, rig):
        m, o = frame
        self.turn = {}  # pet bone: its rotation from rest, in the pet's frame
        for bone, joint in TORSO.items():
            r, _ = take.at(joint, t)
            self.turn[bone] = orthonormal(m @ r) @ rig.ref_rot[bone].T
        gaze = self.turn["head"] @ np.array([1.0, 0, 0])
        nod = math.asin(max(-1.0, min(1.0, gaze[2])))
        self.turn["head"] = _axis_angle(np.array([0, 1.0, 0]), -HEAD_NOD * nod)
        self.turn["neck"] = frac(self.turn["head"] @ self.turn["chest"].T, 0.5) @ self.turn["chest"]
        # The tail is carried by the hips; how it swings is the headset's (ZrPet's springs). The dog's two tail
        # joints are no guide to it: in REF's take they never move, walking they turn 30-100 degrees, and on the
        # pet's big curl that throws it about.
        for k in range(1, rig.tail_bones + 1):
            self.turn[f"tail.{k}"] = self.turn["hips"]
        self.hips = rig.scale * (m @ (take.at("Hips", t)[1] - o) - rig.ref_hips) + rig.rest_hips
        # Each leg's wrist or hock and toes from its shoulder or hip, the dog's, in metres; and whether its paw is
        # planted.
        self.limb, self.planted = {}, {}
        for leg in rig.legs:
            root, joint, toe = (_side(leg) + n for n in PAWS[leg.split(".")[0]])
            pr = take.at(root, t)[1]
            self.limb[leg] = (m @ (take.at(joint, t)[1] - pr), m @ (take.at(toe, t)[1] - pr))
            self.planted[leg] = take.planted(toe, t)
        self.feet = {}  # leg: (wrist or hock, toes), the pet's, set by Body


def _side(leg):
    return "Left" if leg.endswith(".L") else "Right"


class Rig:
    """The dog in REF against the pet's rest pose, which every Pose is taken from. rest: the pet's rest hips (head of
    the bone), and per leg its shoulder or hip, wrist or hock, and toes."""

    def __init__(self, folder, rest_hips, rest_root, rest_joint, rest_toe, tail_bones):
        take = Take(os.path.join(folder, REF[0] + ".bvh"))
        t = REF[1]
        m, o = take.anchor(t, "hips")
        _, oh = take.anchor(t, "hind")
        self.tail_bones = tail_bones
        self.rest_hips, self.rest_root, self.rest_joint, self.rest_toe = rest_hips, rest_root, rest_joint, rest_toe
        self.legs = list(rest_toe)
        # Each torso joint's rotation in REF, in the pet's frame: a turn from REF is its rotation since times this
        # one's inverse.
        self.ref_rot = {b: orthonormal(m @ take.at(j, t)[0]) for b, j in TORSO.items()}
        hips = take.at("Hips", t)[1]
        self.ref_by = {"hips": m @ (hips - o), "hind": m @ (hips - oh)}
        self.ref_hips = self.ref_by["hips"]
        self.scale = rest_hips[2] / hips[1]
        self.speedup = 1 / math.sqrt(self.scale)
        # Per leg: the dog's wrist or hock and toes from its shoulder or hip in REF; the leg's scale, the pet's
        # shoulder- or hip-to-toes against the dog's; and what is left over in REF, so REF gives the pet's rest.
        self.ref_limb, self.limb_scale, self.limb_offset = {}, {}, {}
        for leg in self.legs:
            root, joint, toe = (_side(leg) + n for n in PAWS[leg.split(".")[0]])
            pr = take.at(root, t)[1]
            self.ref_limb[leg] = (m @ (take.at(joint, t)[1] - pr), m @ (take.at(toe, t)[1] - pr))
            pet = rest_toe[leg] - rest_root[leg]
            self.limb_scale[leg] = np.linalg.norm(pet) / np.linalg.norm(self.ref_limb[leg][1])
            self.limb_offset[leg] = pet - self.limb_scale[leg] * self.ref_limb[leg][1]
        left = [self.ref_limb[leg][1][1] + (m @ (take.at(_side(leg) + PAWS[leg[:-2]][0], t)[1] - o))[1]
                for leg in self.legs if leg.endswith(".L")]
        if min(left) <= 0:
            raise SystemExit(f"mocap: the dog's left paws aren't on its left in REF: {left}")

    def use(self, kind):
        """The same, with the reference hips for clips taken from the given anchor."""
        r = Rig.__new__(Rig)
        r.__dict__.update(self.__dict__)
        r.ref_hips = self.ref_by[kind]
        return r


def loop_cut(take, a, b, stride=None):
    """The start and length (seconds) within [a, b] whose ends match best: the paws, head and hips against the hips'
    heading. With stride, lengths of whole strides; otherwise as long as the window allows, at least 60% of it."""
    dt = take.dt
    names = ["LeftHand_end", "RightHand_end", "LeftFoot_end", "RightFoot_end", "Head", "LeftHand", "RightHand",
             "LeftFoot", "RightFoot"]
    i0, i1 = int(a / dt), int(b / dt)
    feats = []
    for i in range(i0, i1):
        m = take.frame(take.yaw[i], None)[0]
        h = take.j["Hips"][1][i]
        x = [m @ (take.j[n][1][i] - h) for n in names] + [np.array([0, 0, h[1]])]
        feats.append(np.concatenate(x))
    feats = np.array(feats)
    vel = np.gradient(feats, axis=0) / dt
    if stride:
        lengths = [round(k * stride / dt) for k in (1, 2, 3) if k * stride / dt < (i1 - i0) - 5]
        lengths = [n + d for n in lengths for d in range(-6, 7)]
    else:
        lengths = range(int(0.6 * (i1 - i0)), i1 - i0 - 1)
    best = (1e9, 0, 0)
    for n in lengths:
        if n <= 0 or n >= len(feats):
            continue
        d = np.linalg.norm(feats[:-n] - feats[n:], axis=1) + 0.1 * np.linalg.norm(vel[:-n] - vel[n:], axis=1)
        k = int(np.argmin(d))
        score = d[k] / math.sqrt(n)  # longer loops may differ a little more
        if score < best[0]:
            best = (score, k, n)
    _, k, n = best
    return a + k * dt, n * dt, best[0] * math.sqrt(n)


def stride_period(take, a, b):
    """The stride's period (seconds) in [a, b], from how the left front paw's height repeats."""
    dt = take.dt
    y = take.j["LeftHand_end"][1][int(a / dt):int(b / dt), 1]
    y = y - y.mean()
    ac = np.correlate(y, y, "full")[len(y) - 1:]
    lo = int(0.3 / dt)
    return (lo + int(np.argmax(ac[lo:int(1.3 / dt)]))) * dt


class Body:
    """The pet's rig, posed from a Pose: the torso and tail turned as the dog's, each paw placed from its own shoulder
    or hip as the dog's is, scaled by the leg (the pet's legs stand differently under it: its front paws ahead of the
    shoulders, the dog's behind), then planted paws held still (lock), legs kept within reach, and the tail laid on
    the floor as far as the hips would sink it into it (fit).

    rest: bone -> its 4x4 rest matrix in the rig's space; parents: bone -> parent or None; legs: leg -> (upper,
    lower, paw); lengths: bone -> length; tail_radius: tail bone -> the tail's thickness round it."""

    REACH = 0.97  # of a leg's length, the most it is asked to reach: straighter snaps
    SINK = 0.12  # metres the carried tail would sink into the floor where it is laid on it fully

    def __init__(self, rig, rest, parents, legs, lengths, tail_radius, chain):
        self.rig, self.rest, self.parents, self.legs, self.chain = rig, rest, parents, legs, chain
        self.inv = {b: np.linalg.inv(m) for b, m in rest.items()}
        self.lengths = lengths
        self.reach = {leg: self.REACH * (lengths[u] + lengths[l]) for leg, (u, l, _) in legs.items()}
        self.tail_radius = tail_radius
        self.tail = [b for b in chain if b.startswith("tail.")]
        # The roll that lays the curl to the pet's left (+y), about the first bone's length.
        for angle in (math.pi / 2, -math.pi / 2):
            self.roll = _axis_angle(np.array([0, 1.0, 0]), angle)
            laid = self.laid(np.array([0, 0, 0.3]))
            tip = sum(laid[b][:, 1] * lengths[b] for b in self.tail)
            if tip[1] > 0:
                break

    def pose(self, p):
        out = {}
        for b in self.chain:
            par = self.parents[b]
            m = np.eye(4)
            m[:3, :3] = p.turn[b] @ self.rest[b][:3, :3]
            m[:3, 3] = p.hips if par is None else (out[par] @ self.inv[par] @ self.rest[b])[:3, 3]
            out[b] = m
        return out

    def root(self, pose, leg):
        upper = self.legs[leg][0]
        par = self.parents[upper]
        return (pose[par] @ self.inv[par] @ self.rest[upper])[:3, 3]

    def place(self, p):
        """p.feet from p's torso and the dog's legs."""
        rig, pose = self.rig, self.pose(p)
        for leg in self.legs:
            joint, toe = p.limb[leg]
            ref_joint, ref_toe = rig.ref_limb[leg]
            toes = self.root(pose, leg) + rig.limb_scale[leg] * toe + rig.limb_offset[leg]
            toes[2] = max(toes[2], rig.rest_toe[leg][2])
            tilt = between(ref_joint - ref_toe, joint - toe)
            p.feet[leg] = (toes + tilt @ (rig.rest_joint[leg] - rig.rest_toe[leg]), toes)

    def clamp(self, p):
        """p's legs kept within reach: a wrist or hock too far from its shoulder or hip pulled in, the toes with it; a
        planted paw pulled in along the floor, so it stays on it (pulled straight in, a lying fox's front paws were
        5 cm up)."""
        pose = self.pose(p)
        for leg in self.legs:
            root = self.root(pose, leg)
            joint, toes = p.feet[leg]
            d = joint - root
            over = np.linalg.norm(d) - self.reach[leg]
            if over <= 0:
                continue
            h = np.array([d[0], d[1], 0.0])
            if p.planted[leg] and abs(d[2]) < self.reach[leg] and np.linalg.norm(h) > 1e-6:
                shift = h * (math.sqrt(self.reach[leg] ** 2 - d[2] ** 2) / np.linalg.norm(h) - 1)
            else:
                shift = -d / np.linalg.norm(d) * over
            p.feet[leg] = (joint + shift, toes + shift)

    def fit(self, p):
        """p's legs kept within reach and its tail off the floor: the tail as the hips carry it, blended toward it laid
        on the floor (laid) the deeper the carried tail would sink into it, so it never snaps from frame to frame."""
        self.clamp(p)
        pose = self.pose(p)
        depth = max(self.tail_radius[b] - self._end(pose, b)[2] for b in self.tail)
        g = min(max(depth / self.SINK, 0.0), 1.0)
        g = g * g * (3 - 2 * g)
        if g <= 0:
            return
        laid = self.laid(pose[self.tail[0]][:3, 3])
        for b in self.tail:
            carried = p.turn[b] @ self.rest[b][:3, :3]
            p.turn[b] = frac(laid[b] @ carried.T, g) @ p.turn[b]

    def laid(self, root):
        """The tail laid on the floor from root, each bone's rotation: its first bone running straight back down to
        the floor's height of the thickest part, the curl beyond as at rest but rolled flat onto its side, round the
        pet's left, as a fox's wraps its feet."""
        first = self.tail[0]
        length = self.lengths[first]
        drop = min(max(root[2] - max(self.tail_radius.values()), 0.0), length * 0.95)
        y = np.array([-math.sqrt(length ** 2 - drop ** 2), 0, -drop]) / length
        x = np.array([0, 1.0, 0])  # crosswise, level: the curl's plane once rolled
        x = x - y * (x @ y)
        x /= np.linalg.norm(x)
        base = np.column_stack([x, y, np.cross(x, y)])
        rest1 = self.rest[first][:3, :3]
        return {b: base @ self.roll @ rest1.T @ self.rest[b][:3, :3] for b in self.tail}

    def _end(self, pose, b):
        return (pose[b] @ np.array([0, self.lengths[b], 0, 1]))[:3]


def settle(poses, cyclic, sigma=1.0):
    """The poses smoothed over time, a Gaussian of sigma frames, round the loop when cyclic: what the fitting steps
    leave of sudden turns and kinks (legs pulled into reach, paws locked and let go) is eased out."""
    n = len(poses)
    r = int(math.ceil(2.5 * sigma))
    w = [math.exp(-0.5 * (k / sigma) ** 2) for k in range(-r, r + 1)]

    def near(i):
        for k, wk in zip(range(-r, r + 1), w):
            j = i + k
            if cyclic:
                yield poses[j % n], wk
            elif 0 <= j < n:
                yield poses[j], wk

    out = []
    for i in range(n):
        ws = list(near(i))
        total = sum(wk for _, wk in ws)
        q = Pose.__new__(Pose)
        q.__dict__.update(poses[i].__dict__)
        q.turn = {b: orthonormal(sum(wk * x.turn[b] for x, wk in ws)) for b in poses[i].turn}
        q.hips = sum(wk * x.hips for x, wk in ws) / total
        q.feet = {leg: tuple(sum(wk * x.feet[leg][k] for x, wk in ws) / total for k in (0, 1)) for leg in poses[i].feet}
        out.append(q)
    return out


def lock(poses, dt, cyclic, moving, floor):
    """Planted paws held still on the floor: over each run of frames a paw is planted, its toes stay where they are
    on average at their height at rest (floor: leg -> it; scaled from the dog's, a sitting fox's front paws were 5 cm
    up), or, moving, slide back at the clip's speed, which is returned (metres a second; the median of the planted paws'
    own). A few frames either side ease into and out of it. poses: one a frame, with feet placed (Body.place); for a
    loop without its last frame, the first again."""
    n = len(poses)
    speed = 0.0
    runs = {}
    for leg in poses[0].feet:
        on = [p.planted[leg] for p in poses]
        rs, i = [], 0
        if cyclic and all(on):
            rs = [list(range(n))]
        else:
            first = on.index(False) if cyclic and False in on else 0
            idx = [(first + k) % n for k in range(n)] if cyclic else list(range(n))
            run = []
            for i in idx:
                if on[i]:
                    run.append(i)
                elif run:
                    rs.append(run)
                    run = []
            if run:
                rs.append(run)
        runs[leg] = [r for r in rs if len(r) >= 3]
    if moving:
        v = [-(poses[r[-1]].feet[leg][1][0] - poses[r[0]].feet[leg][1][0]) / ((len(r) - 1) * dt)
             for leg, rs in runs.items() for r in rs]
        speed = float(np.median(v)) if v else 0.0
    for leg, rs in runs.items():
        for r in rs:
            toes = np.array([poses[i].feet[leg][1] for i in r])
            back = np.array([[speed * k * dt, 0, 0] for k in range(len(r))])
            held = (toes + back).mean(axis=0)
            held[2] = floor[leg]
            shifts = [held - back[k] - toes[k] for k in range(len(r))]
            for k, i in enumerate(r):
                _shift(poses[i], leg, shifts[k])
            for j in (1, 2, 3):
                w = 1 - j / 4
                for i, s in ((r[0] - j, shifts[0]), (r[-1] + j, shifts[-1])):
                    if cyclic:
                        i %= n
                    elif not 0 <= i < n:
                        continue
                    if not poses[i].planted[leg]:
                        _shift(poses[i], leg, s * w - np.array([0, 0, 0]))
    return speed


def _shift(p, leg, d):
    joint, toes = p.feet[leg]
    p.feet[leg] = (joint + d, toes + d)


def _axis_angle(axis, angle):
    x, y, z = axis
    k = np.array([[0, -z, y], [z, 0, -x], [-y, x, 0]])
    return np.eye(3) + math.sin(angle) * k + (1 - math.cos(angle)) * k @ k
