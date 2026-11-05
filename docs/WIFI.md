# Wi-Fi setup

The headset reaches `zr-host` over TCP port 7600 (`proto/wire.md`). It can do that through `adb reverse` over USB
(the default) or over the network. Both paths are paired and encrypted. Measured on 2026-11-05 (ROADMAP P7), Wi-Fi
adds 2.9 ms to video p95 for one window and is on par for six. Typing p95 is 28.4 ms over Wi-Fi against 22.9 ms
over USB. Those numbers hold only on a network like the one below.

## The network

- **5 or 6 GHz, with the headset close to the router.** 2.4 GHz is crowded, and the Quest 2's radio slows down
  away from the router. A signal of −40 to −60 dBm (a few metres, router in sight) is good. Below −70 dBm,
  frames start arriving late.
- **The laptop wired to the router, if it can be.** Each frame then crosses the air once instead of twice.
- **A network of its own for the headset helps when others are busy**, for example a router's second SSID
  on 5 GHz. Other devices downloading on the same channel show up as ping spikes.
- **A laptop hotspot is not an option on this laptop.** Its Intel card can't host an access point on 5 GHz
  ("No IR"), and on 2.4 GHz it would share the radio with the laptop's own link.

## One-time host setup

- The firewall lets only the headset in: `ufw allow from <quest-ip> to any port 7600 proto tcp`.
  `zr-host` listens on all interfaces, and pairing keeps others out even so.
- Pair over USB once: `./dev.sh pair` pushes the key to the headset.

## Each session

1. `./dev.sh warp off`. Cloudflare WARP routes the home network into its tunnel, so the laptop can't reach the
   Quest while it's on.
2. `./dev.sh wifi`. Run it while the headset is still on USB: it reads the Quest's address and writes the
   laptop's address to the headset. Then `./dev.sh launch`.
3. Stream as usual (`./dev.sh stream …`). The cable can come out.
4. Afterwards: `./dev.sh usb` (then `./dev.sh launch`) to go back to USB, and `./dev.sh warp on`.

## In the headset

The hand menu's **Link** row shows the transport, band and signal, the ping, and the windows' latency
(p95 over the last 3 s). Its page also says what to try. A link that stays bad for 3 s
(windows p95 over 55 ms, or ping p95 over 30 ms) brings up a toast, at most once a minute.
Over Wi-Fi, the headset holds a low-latency Wi-Fi lock. Without it, the radio sleeps between packets and
typing p95 rises to 70 ms. `./dev.sh wifilock off` turns the lock off, but only for measuring.
