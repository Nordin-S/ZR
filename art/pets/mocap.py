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
  simply be scaled with the body. The legs reach them by IK. The dog's paw is one segment from wrist or hock to the
  toes' tip; its tilt from REF turns the pet's paw from the wrist or hock to the ball of the foot, and its toes lie flat
  on the floor while they are down (TOES_DOWN), as an animal's do when its heel lifts or it sits back on its hocks,
  tilting with the paw as they lift.
- The hips turn as the dog's only as far as keeps the tail's root off the floor, the spine taking the rest: sitting,
  the dog's pelvis turns 81 degrees, which on the pet's longer rump put the tail's root 3 cm under the floor.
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
# Takes named Q_ are Quaternius's fox (art/pets/quaternius.py), retargeted from a frame of its own standing.
QREF = ("Q_Idle", 0.0)
# The dog's joints for each of the pet's: torso bones by their rotation, legs by their paws' joints.
TORSO = {"hips": "Hips", "spine": "Spine", "chest": "Spine1", "neck": "Neck", "head": "Head"}
# How much of the dog's nod (its gaze up or down) the pet's head keeps; all of it where the nod is the point.
HEAD_NOD = 0.25
NOD = {"sniff": 1.0, "forage": 1.0, "pounce": 1.0}
# The toes lie flat while their tip is less than the first this far above where it is at rest (metres), and tilt with
# the paw once it is more than the second.
TOES_DOWN = (0.006, 0.03)
PAWS = {"front": ("Arm", "Hand", "Hand_end"), "hind": ("UpLeg", "Foot", "Foot_end")}  # (root, wrist or hock, toes)
# Each clip: (take, from, to in the take's seconds, kind). Kinds:
#   stride  locomotion in place, looped over whole strides; its speed is printed for the pet's kind
#   cycle   as a stride, but keyed as one stride that loops already (Quaternius's): taken whole
#   loop    held (standing, sitting, lying), looped where its ends match best
#   once    a transition, played once; it starts and ends where the clips either side of it are
# The take D1_013 is the dog told to sit, lie down and stand up in turn, so those clips are of one session.
CLIPS = {
    "idle": ("D1_001_KAN01_001", 13.0, 19.5, "loop"),
    # Quaternius's walk (2026-11-14): the captured one looked wrong to the user on the second fox.
    "walk": ("Q_Walk", 0.0, 32 / 30, "cycle"),
    "trot": ("D1_ex03_KAN02_013", 2.6, 7.2, "stride"),
    # The run (2026-11-11, the user's ask: "can we make it possible for the fox to also be able to run?"): Quaternius's
    # gallop since 2026-11-14, set against the captured canter on the headset (the canter's: "D1_010_KAN01_003", 0.5,
    # 2.9, "stride", straight within 5 degrees, 0.45 s strides at 3.2 m/s).
    "run": ("Q_Gallop", 0.0, 17 / 30, "cycle"),
    "sit_down": ("D1_013_KAN01_001", 8.0, 9.4, "once"),
    "sit": ("D1_013_KAN01_001", 9.4, 13.6, "loop"),
    "sit_to_lie": ("D1_013_KAN01_001", 13.5, 15.0, "once"),
    "lie": ("D1_013_KAN01_001", 15.0, 21.3, "loop"),
    "lie_to_sit": ("D1_013_KAN01_001", 21.2, 22.9, "once"),
    "stand_up": ("D1_013_KAN01_001", 26.9, 28.6, "once"),
    "lie_down": ("D1_013_KAN01_001", 31.6, 33.4, "once"),
    "get_up": ("D1_006_KAN01_001", 9.5, 13.3, "once"),
    # Quaternius's, where the capture has nothing (2026-11-14): nose to the ground, eating or nosing at something,
    # a leap from a run to a stand (onto the ball).
    "sniff": ("Q_Idle_2_HeadLow", 0.0, 4.0, "once"),
    "forage": ("Q_Eating", 0.0, 76 / 30, "once"),
    "pounce": ("Q_Jump_ToIdle", 0.0, 40 / 30, "once"),
}
# A cantering paw (the captured canter, the run until 2026-11-14) creeps on at ~0.37 m/s through its stance (8-11 frames low): under the walk's and trot's 0.25 m/s it
# counted as planted for 3-5 frames only, too short for lock, and the clip came out with no speed.
STILL = {"run": 0.6}


def take_path(folder, name):
    """A take's file: the dog's BVH, or Quaternius's sampled joints."""
    return os.path.join(folder, name + (".npz" if name.startswith("Q_") else ".bvh"))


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
        if path.endswith(".npz"):
            z = np.load(path)
            self.dt = float(z["dt"])
            self.j = {k[:-4]: (z[k], z[k[:-4] + ".pos"] / 100) for k in z.files if k.endswith(".rot")}
        else:
            joints, self.dt, data = read(path)
            self.j = kinematics(joints, data)
        self.n = len(self.j["Hips"][1])
        fwd = self.j["Spine1"][1] - self.j["Hips"][1]
        self.yaw = np.unwrap(np.arctan2(fwd[:, 0], fwd[:, 2]))  # about Y, 0 facing +Z

    def at(self, name, t):
        """A joint's (rotation, position) at t seconds, between frames linearly."""
        f = min(max(t / self.dt, 0), self.n - 1.001)
        i, u = int(f), f - int(f)
        r, p = self.j[name]
        return r[i] * (1 - u) + r[i + 1] * u, p[i] * (1 - u) + p[i + 1] * u

    # How slow a low paw must be to count as planted (m/s): the clip's own, from STILL, set before its poses are taken.
    still = 0.25

    def planted(self, toe, t):
        """Whether the paw is on the floor and still: low, and slower than `still`."""
        f = min(max(int(round(t / self.dt)), 1), self.n - 2)
        p = self.j[toe][1]
        v = np.linalg.norm((p[f + 1] - p[f - 1])[[0, 2]]) / (2 * self.dt)
        return bool(p[f, 1] < 0.045 and v < self.still)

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

    def __init__(self, take, t, frame, rig, nod=HEAD_NOD):
        m, o = frame
        self.turn = {}  # pet bone: its rotation from rest, in the pet's frame
        for bone, joint in TORSO.items():
            r, _ = take.at(joint, t)
            self.turn[bone] = orthonormal(m @ r) @ rig.ref_rot[bone].T
        # Where the nod is the point (NOD), the neck and head as they are in the take.
        if nod < 1:
            gaze = self.turn["head"] @ np.array([1.0, 0, 0])
            self.turn["head"] = _axis_angle(np.array([0, 1.0, 0]), -nod * math.asin(max(-1.0, min(1.0, gaze[2]))))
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
        self.feet = {}  # leg: (wrist or hock, ball of the foot, toes), the pet's, set by Body
        self.tilt = {}  # leg: the dog's paw's turn from REF


def _side(leg):
    return "Left" if leg.endswith(".L") else "Right"


class Rig:
    """The dog in REF (or Quaternius's fox in QREF: `ref`, the take and its second) against the pet's rest pose, which
    every Pose is taken from. rest: the pet's rest hips (head of the bone), and per leg its shoulder or hip, wrist or
    hock, the ball of its foot and its toes' tip."""

    def __init__(self, folder, ref, rest_hips, rest_root, rest_joint, rest_ball, rest_toe, tail_bones):
        take = Take(take_path(folder, ref[0]))
        t = ref[1]
        m, o = take.anchor(t, "hips")
        _, oh = take.anchor(t, "hind")
        self.tail_bones = tail_bones
        self.rest_hips, self.rest_root, self.rest_joint, self.rest_toe = rest_hips, rest_root, rest_joint, rest_toe
        self.rest_ball = rest_ball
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
    TOUCH = 0.005  # metres the tail may sink into the floor, laid
    SINK_MOST = 0.02  # metres the body may be lowered for its paws to reach the floor

    def __init__(self, rig, rest, parents, legs, lengths, tail_radius, chain):
        self.rig, self.rest, self.parents, self.legs, self.chain = rig, rest, parents, legs, chain
        self.inv = {b: np.linalg.inv(m) for b, m in rest.items()}
        self.lengths = lengths
        self.reach = {leg: self.REACH * (lengths[u] + lengths[l]) for leg, (u, l, *_) in legs.items()}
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
        """p.feet from p's torso and the dog's legs: per leg its wrist or hock, the ball of its foot and its toes."""
        rig, pose = self.rig, self.pose(p)
        for leg in self.legs:
            joint, toe = p.limb[leg]
            ref_joint, ref_toe = rig.ref_limb[leg]
            toes = self.root(pose, leg) + rig.limb_scale[leg] * toe + rig.limb_offset[leg]
            toes[2] = max(toes[2], rig.rest_toe[leg][2])
            p.tilt[leg] = between(ref_joint - ref_toe, joint - toe)
            p.feet[leg] = (toes, toes, toes)
        self.paws(p)

    def paws(self, p):
        """Each paw's wrist or hock and ball from where its toes are, its toes flat while they are down: again once
        the toes have been planted (lock), as that sets how high they are."""
        rig = self.rig
        for leg in self.legs:
            toes, tilt = p.feet[leg][-1], p.tilt[leg]
            back = rig.rest_ball[leg] - rig.rest_toe[leg]  # from the toes' tip back to the ball
            tilted = tilt @ back
            # Flat: as at rest, turned only by the paw's turn about the vertical (its twist about it).
            flat = _axis_angle(np.array([0, 0, 1.0]), math.atan2(tilt[1, 0] - tilt[0, 1], tilt[0, 0] + tilt[1, 1])) @ back
            lo, hi = TOES_DOWN
            u = min(max((toes[2] - rig.rest_toe[leg][2] - lo) / (hi - lo), 0.0), 1.0)
            u = u * u * (3 - 2 * u)
            to_ball = between(flat, tilted)
            ball = toes + frac(to_ball, u) @ flat
            p.feet[leg] = (ball + tilt @ (rig.rest_joint[leg] - rig.rest_ball[leg]), ball, toes)

    def clamp(self, p):
        """p's legs kept within reach: a wrist or hock too far from its shoulder or hip pulled in, the toes with it; a
        planted paw first turned at the ball of its foot toward the leg as far as it must (the wrist or hock rising
        over flat toes: sitting, the front legs stand straight and fell 2 cm short of the floor), then pulled in along
        the floor, so it stays on it (pulled straight in, a lying fox's front paws were 5 cm up)."""
        pose = self.pose(p)
        for leg in self.legs:
            root = self.root(pose, leg)
            joint, ball, toes = p.feet[leg]
            reach = self.reach[leg]
            if np.linalg.norm(joint - root) <= reach:
                continue
            if p.planted[leg]:
                turn = between(joint - ball, root - ball)

                def at(f):
                    return ball + frac(turn, f) @ (joint - ball)

                if np.linalg.norm(at(1) - root) <= reach:
                    lo, hi = 0.0, 1.0
                    for _ in range(16):
                        mid = (lo + hi) / 2
                        lo, hi = (mid, hi) if np.linalg.norm(at(mid) - root) > reach else (lo, mid)
                    p.feet[leg] = (at(hi), ball, toes)
                    continue
                joint = at(1)
                p.feet[leg] = (joint, ball, toes)
            d = joint - root
            over = np.linalg.norm(d) - reach
            h = np.array([d[0], d[1], 0.0])
            if p.planted[leg] and abs(d[2]) < self.reach[leg] and np.linalg.norm(h) > 1e-6:
                shift = h * (math.sqrt(self.reach[leg] ** 2 - d[2] ** 2) / np.linalg.norm(h) - 1)
            else:
                shift = -d / np.linalg.norm(d) * over
            _shift(p, leg, shift)

    def sink(self, p):
        """The body lowered (at most SINK_MOST) as far as a planted paw's leg falls short of the floor even with the
        paw turned straight toward it: the dog's sit holds one shoulder higher than the pet's straight front leg
        reaches, which left that paw 1.5 cm up."""
        pose = self.pose(p)
        short = 0.0
        for leg in self.legs:
            if not p.planted[leg]:
                continue
            root = self.root(pose, leg)
            joint, ball, _ = p.feet[leg]
            straight = ball + (root - ball) / np.linalg.norm(root - ball) * np.linalg.norm(joint - ball)
            short = max(short, np.linalg.norm(straight - root) - self.reach[leg])
        if short > 0:
            p.hips = p.hips - np.array([0, 0, min(short, self.SINK_MOST)])

    def fit(self, p):
        """p's paws (paws), legs kept within reach and its tail off the floor: the hips turned less where they would put
        the tail's root under it (straighten), and the tail as the hips carry it, blended toward it laid on the floor
        (laid) the deeper the carried tail would sink into it, so it never snaps from frame to frame."""
        self.paws(p)
        self.sink(p)
        self.clamp(p)
        pose = self.pose(p)
        if pose[self.tail[0]][2, 3] < self.tail_radius[self.tail[0]]:
            self.straighten(p)
            self.clamp(p)
            pose = self.pose(p)
        depth = self.depth(p, pose)
        g = min(max(depth / self.SINK, 0.0), 1.0)
        g = g * g * (3 - 2 * g)
        if g <= 0:
            return
        laid = self.laid(pose[self.tail[0]][:3, 3])
        carried = dict(p.turn)

        def blend(g):
            for b in self.tail:
                p.turn[b] = frac(laid[b] @ (carried[b] @ self.rest[b][:3, :3]).T, g) @ carried[b]
            return self.depth(p, self.pose(p))

        # Part way between carried and laid, the curl can swing through the floor (sitting down, 9 cm): laid further
        # until it is out of it.
        if blend(g) > self.TOUCH:
            lo, hi = g, 1.0
            for _ in range(16):
                mid = (lo + hi) / 2
                lo, hi = (mid, hi) if blend(mid) > self.TOUCH else (lo, mid)
            blend(hi)

    def depth(self, p, pose):
        """How far the tail sinks into the floor (metres): the most any of its joints is lower than its thickness."""
        return max(self.tail_radius[b] - min(self._end(pose, b)[2], pose[b][2, 3]) for b in self.tail)

    def straighten(self, p):
        """The hips turned back toward the spine's turn, about the spine's head (so the body ahead of it stays where it
        is), as far as keeps the tail's root its thickness above the floor."""
        first = self.tail[0]
        need = self.tail_radius[first]
        hips, spine = p.turn["hips"], p.turn["spine"]
        at = self.pose(p)["spine"][:3, 3]

        def turned(f):
            q = Pose.__new__(Pose)
            q.__dict__.update(p.__dict__)
            q.turn = dict(p.turn)
            t = frac(hips @ spine.T, f) @ spine
            for b in ["hips"] + self.tail:
                q.turn[b] = t
            q.hips = p.hips + at - self.pose(q)["spine"][:3, 3]
            return q, self.pose(q)[first][2, 3]

        lo, hi = 0.0, 1.0  # the share of the dog's hips turn kept: at lo the root is high enough, at hi it isn't
        q, h = turned(lo)
        if h >= need:
            for _ in range(20):
                mid = (lo + hi) / 2
                if turned(mid)[1] >= need:
                    lo = mid
                else:
                    hi = mid
            q, _ = turned(lo)
        p.turn, p.hips = q.turn, q.hips

    def laid(self, root):
        """The tail laid on the floor from root, each bone's rotation: its first bone running straight back down (or
        up) to the floor's height of the thickest part, the curl beyond as at rest but rolled flat onto its side, round
        the pet's left, as a fox's wraps its feet, level on the floor (rolled about a sloping first bone, it dipped
        18 cm under the floor as the pet stood up)."""
        first = self.tail[0]
        length = self.lengths[first]
        drop = min(max(root[2] - max(self.tail_radius.values()), -length * 0.95), length * 0.95)
        across = np.array([0, 1.0, 0])

        def base(y):
            x = across - y * (across @ y)
            x /= np.linalg.norm(x)
            return np.column_stack([x, y, np.cross(x, y)]) @ self.roll @ self.rest[first][:3, :3].T

        sloped = base(np.array([-math.sqrt(length ** 2 - drop ** 2), 0, -drop]) / length)
        level = base(np.array([-1.0, 0, 0]))
        return {b: (sloped if b == first else level) @ self.rest[b][:3, :3] for b in self.tail}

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
        q.feet = {leg: tuple(sum(wk * x.feet[leg][k] for x, wk in ws) / total for k in range(len(poses[i].feet[leg])))
                  for leg in poses[i].feet}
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
        v = [-(poses[r[-1]].feet[leg][-1][0] - poses[r[0]].feet[leg][-1][0]) / ((len(r) - 1) * dt)
             for leg, rs in runs.items() for r in rs]
        speed = float(np.median(v)) if v else 0.0
    for leg, rs in runs.items():
        for r in rs:
            toes = np.array([poses[i].feet[leg][-1] for i in r])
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
    p.feet[leg] = tuple(x + d for x in p.feet[leg])


def _axis_angle(axis, angle):
    x, y, z = axis
    k = np.array([[0, -z, y], [z, 0, -x], [-y, x, 0]])
    return np.eye(3) + math.sin(angle) * k + (1 - math.cos(angle)) * k @ k
