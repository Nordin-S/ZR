using UnityEngine;

/// Talking to iris (avatar spec, Listening): while the user holds left X, or makes the phone sign by their head with a
/// tracked hand (the user's calls, 2026-11-14), the microphone records and its PCM goes to the host as HEAR, a tenth
/// of a second at a time; letting go ends the utterance, and the host transcribes it and gives it to her session. The
/// microphone runs only while held. Not while the keyboard is open (its X picks a word).
public class ZrListen : MonoBehaviour
{
    // The host's rate (listen.rs RATE); a piece's samples, under the host's 4 KB a message; the most one utterance
    // records (s), as the host keeps.
    const int Rate = 16000, Piece = 1600, MostSeconds = 60;

    ZrDesktop desktop;
    Transform eyes;
    AudioClip clip;
    readonly PhoneSign phone = new PhoneSign();
    float[] read = new float[0];
    readonly System.Collections.Generic.List<byte> pending = new System.Collections.Generic.List<byte>();
    int utterance, at;
    float began, buzzUntil = -1;
    bool asked;
    string by;

    /// Recording now.
    public bool Listening => clip != null;

    /// Fired as listening starts and ends.
    public event System.Action<bool> Changed;

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        var rig = FindFirstObjectByType<OVRCameraRig>();
        eyes = rig != null ? rig.centerEyeAnchor : null;
        // Seconds since boot, so a restart doesn't reuse the last run's numbers while the host holds them.
        utterance = (int)(Time.realtimeSinceStartupAsDouble * 10) & 0x3fffffff;
    }

    // A short tick in the left controller as listening starts and ends.
    void Buzz(float strength)
    {
        OVRInput.SetControllerVibration(0.4f, strength, OVRInput.Controller.LTouch);
        buzzUntil = Time.time + 0.06f;
    }

    void Update()
    {
        if (buzzUntil >= 0 && Time.time >= buzzUntil)
        {
            OVRInput.SetControllerVibration(0, 0, OVRInput.Controller.LTouch);
            buzzUntil = -1;
        }
        bool x = !ZrKeyboard.Open && OVRInput.Get(OVRInput.RawButton.X);
        bool sign = false;
        string measured = null;
        if (eyes != null)
            for (int h = 0; h < 2 && !sign; h++)
                sign = ZrInput.Phone(h == 0, eyes.position, out measured);
        bool phoneOn = phone.Update(sign, Time.time);
        bool want = x || phoneOn;
        if (want && !Listening)
            Begin(x ? "left X" : $"the phone sign ({measured})");
        else if (!want && Listening || Listening && Time.time - began > MostSeconds)
            End();
        if (Listening)
            Pull(false);
    }

    void Begin(string how)
    {
        if (!asked && !UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
        {
            asked = true;
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
            return;
        }
        if (Microphone.devices.Length == 0)
            return;
        clip = Microphone.Start(null, true, MostSeconds + 2, Rate);
        if (clip == null)
            return;
        utterance++;
        at = 0;
        pending.Clear();
        began = Time.time;
        by = how;
        if (how == "left X")
            Buzz(0.25f);
        Debug.Log($"zr: listening ({utterance}), by {how}");
        Changed?.Invoke(true);
    }

    void End()
    {
        Pull(true);
        Microphone.End(null);
        clip = null;
        if (by == "left X")
            Buzz(0.15f);
        Debug.Log($"zr: listened ({utterance}) {Time.time - began:F1} s");
        Changed?.Invoke(false);
    }

    // What the microphone recorded since the last frame, on to the host in pieces; the rest with `last`.
    void Pull(bool last)
    {
        int now = Microphone.GetPosition(null);
        if (clip != null && now >= 0)
        {
            int n = (now - at + clip.samples) % clip.samples;
            while (n > 0)
            {
                int take = Mathf.Min(n, Rate);
                if (read.Length != take)
                    read = new float[take];
                // GetData wraps round the clip's end itself.
                clip.GetData(read, at);
                for (int i = 0; i < take; i++)
                {
                    short s = (short)Mathf.Clamp(read[i] * 32767f, -32768f, 32767f);
                    pending.Add((byte)s);
                    pending.Add((byte)(s >> 8));
                }
                at = (at + take) % clip.samples;
                n -= take;
            }
        }
        while (pending.Count >= Piece * 2)
        {
            Send(pending.GetRange(0, Piece * 2).ToArray(), false);
            pending.RemoveRange(0, Piece * 2);
        }
        if (last)
        {
            Send(pending.ToArray(), true);
            pending.Clear();
        }
    }

    void Send(byte[] pcm, bool last)
    {
        if (desktop != null)
            desktop.SendHear(utterance, last, pcm);
    }

    void OnDisable()
    {
        if (Listening)
            End();
    }
}
