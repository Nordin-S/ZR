using UnityEngine;

/// P7's link monitor: how the headset reaches the host (USB or Wi-Fi, band, signal, rate), the ping round trip and
/// the frames' latency over the last 3 s (Stream.kt: Link), and whether that is good enough. Shown on the hand
/// menu's Link page; a link that stays bad gets a toast with what to try, since a slow link otherwise only shows
/// as windows lagging behind.
public class ZrLink : MonoBehaviour
{
    public struct State
    {
        public bool Known, Usb;
        public int Mhz, Dbm, Mbps;
        public float PingP50, PingP95, FrameP50, FrameP95;
        public int Pings, Frames;
        /// What is wrong, worst first, or null; and what to try about it, short enough for a toast line.
        public string Problem, Tip;
        /// The problem is felt now (frames late, ping high), not only a risk (weak signal, 2.4 GHz).
        public bool Felt;
    }

    public static State Current;

    // P2's window latency target over USB (40 ms) plus P7's Wi-Fi allowance (15 ms).
    const float FrameLateMs = 55;
    // Several times the round trip measured with the Wi-Fi lock (p95 under 8 ms), well before typing lags.
    const float PingHighMs = 30;
    // Below this, links typically drop rate and retry; a few metres from a router reads -40 to -60.
    const int WeakSignalDbm = -70;
    const float PollSeconds = 1, WarnEverySeconds = 60;
    const int WarnAfterPolls = 3;

    ZrDesktop desktop;
    float nextPoll, warnedAt = float.NegativeInfinity;
    int badPolls;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create() => new GameObject("zr link").AddComponent<ZrLink>();

    void Start()
    {
        desktop = FindFirstObjectByType<ZrDesktop>();
        if (desktop == null)
            enabled = false;
    }

    void Update()
    {
        if (Time.time < nextPoll)
            return;
        nextPoll = Time.time + PollSeconds;
        Current = Parse(desktop.LinkSummary());
        badPolls = Current.Felt ? badPolls + 1 : 0;
        if (badPolls >= WarnAfterPolls && Time.time - warnedAt >= WarnEverySeconds)
        {
            warnedAt = Time.time;
            ZrToast.Warn($"Link: {Current.Problem}", Current.Tip);
            Debug.LogWarning($"zr: link: {Current.Problem} ({Short(Current)})");
        }
    }

    static float F(string s) => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : -1;

    static int I(string s) => int.TryParse(s, out var v) ? v : 0;

    // `usb|wifi \t MHz \t dBm \t Mb/s \t ping p50 \t p95 \t n \t frames p50 \t p95 \t n` (Stream.kt: Link.summary).
    public static State Parse(string summary)
    {
        var s = new State();
        var f = summary?.Split('\t');
        if (f == null || f.Length < 10)
            return s;
        s.Known = true;
        s.Usb = f[0] == "usb";
        s.Mhz = I(f[1]);
        s.Dbm = I(f[2]);
        s.Mbps = I(f[3]);
        s.PingP50 = F(f[4]);
        s.PingP95 = F(f[5]);
        s.Pings = I(f[6]);
        s.FrameP50 = F(f[7]);
        s.FrameP95 = F(f[8]);
        s.Frames = I(f[9]);
        const string closer = "Move nearer the router, or use USB (./dev.sh usb)";
        if (s.Frames > 0 && s.FrameP95 > FrameLateMs)
        {
            s.Problem = $"windows {s.FrameP95:F0} ms behind (p95)";
            s.Tip = !s.Usb && s.Dbm != 0 && s.Dbm < WeakSignalDbm ? closer : "Stream fewer windows, or use a 5/6 GHz network";
            s.Felt = true;
        }
        else if (s.Pings > 0 && s.PingP95 > PingHighMs)
        {
            s.Problem = $"ping {s.PingP95:F0} ms (p95)";
            s.Tip = "Wi-Fi busy? A 5/6 GHz network just for the headset";
            s.Felt = true;
        }
        else if (!s.Usb && s.Dbm != 0 && s.Dbm < WeakSignalDbm)
        {
            s.Problem = $"weak signal ({s.Dbm} dBm)";
            s.Tip = closer;
        }
        else if (!s.Usb && s.Mhz > 0 && s.Mhz < 3000)
        {
            s.Problem = "on 2.4 GHz";
            s.Tip = "Join a 5 or 6 GHz network: more room, less noise";
        }
        return s;
    }

    static string Band(int mhz) => mhz >= 5925 ? "6 GHz" : mhz >= 4900 ? "5 GHz" : mhz > 0 ? "2.4 GHz" : "Wi-Fi";

    /// One line for the hand menu: the transport and the numbers that matter.
    public static string Short(State s)
    {
        if (!s.Known)
            return "not connected";
        string via = s.Usb ? "USB" : s.Dbm != 0 ? $"{Band(s.Mhz)} {s.Dbm} dBm" : "Wi-Fi";
        string ping = s.Pings > 0 ? $" · {s.PingP50:F0} ms" : "";
        string frames = s.Frames > 0 ? $" · {s.FrameP95:F0} ms" : "";
        return via + ping + frames + (s.Problem != null ? " ⚠" : "");
    }
}
