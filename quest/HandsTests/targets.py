#!/usr/bin/env python3
"""Click-accuracy window for the hands spec's H1 and H2 (docs/wrist-menu-feature/, Acceptance criteria).

40 targets of 24 px, lit one at a time; click each as it lights. Every press is logged with whether it hit, how far it
landed from the target's centre, and how far the pointer moved before the release (any movement while held is a drag,
which is what selects text: H2). After the 40th, the summary goes to stdout and to logs/hands-<label>-<time>.txt.

    ./dev.sh targets hand          # then stream it: ./dev.sh stream dev.zr.targets
    ./dev.sh targets controller    # the same with the controller, for comparison
    ./dev.sh targets hand 45       # 45 px targets: the spec's 24 px at 1 m is 0.86 deg, 45 px on a panel at 1.87 m
"""
import math
import os
import random
import statistics
import sys
import time

import gi

gi.require_version("Gtk", "4.0")
from gi.repository import Gtk  # noqa: E402

COLS, ROWS = 8, 5
SIZE = int(sys.argv[2]) if len(sys.argv) > 2 else 24
MARGIN, FOOTER = 60, 150
# The headset shows windows at 0.625 mm per logical px (ZrStream.metersPerPixel).
MM_PER_PX = 0.625


class Targets:
    def __init__(self, label):
        self.label = label
        self.width, self.height = 2 * MARGIN + COLS * 130, 2 * MARGIN + ROWS * 110 + FOOTER
        self.order = list(range(COLS * ROWS))
        random.Random(1).shuffle(self.order)
        self.current = 0
        self.press = None
        self.results = []  # (target, hit, miss px, moved px, dx, dy)
        self.summary = None
        self.hover = None  # where the window last got the pointer, drawn as hairlines

    def centre(self, i):
        """Spread over whatever size the window has: on zr-0 it may not keep the size it asked for."""
        cell_w = (self.width - 2 * MARGIN) / COLS
        cell_h = (self.height - 2 * MARGIN - FOOTER) / ROWS
        r, c = divmod(i, COLS)
        return MARGIN + (c + 0.5) * cell_w, MARGIN + (r + 0.5) * cell_h

    def target(self):
        return self.order[self.current] if self.current < len(self.order) else None

    def pressed(self, x, y):
        if self.target() is not None:
            self.press = (x, y)

    def released(self, x, y):
        t = self.target()
        if t is None or self.press is None:
            return
        px, py = self.press
        cx, cy = self.centre(t)
        hit = abs(px - cx) <= SIZE / 2 and abs(py - cy) <= SIZE / 2
        self.results.append((t, hit, math.hypot(px - cx, py - cy), math.hypot(x - px, y - py), px - cx, py - cy))
        self.press = None
        self.current += 1
        if self.target() is None:
            self.finish()

    def finish(self):
        hits = sum(1 for r in self.results if r[1])
        miss = [r[2] for r in self.results]
        moved = [r[3] for r in self.results]

        def pct(values, p):
            s = sorted(values)
            return s[min(len(s) - 1, int(round(p / 100 * (len(s) - 1))))]

        lines = [
            f"zr hands H1/H2 ({self.label}), {time.strftime('%Y-%m-%d %H:%M:%S')}",
            f"targets {SIZE} px ({SIZE * MM_PER_PX:.0f} mm on the panel), {len(self.results)} presses",
            f"hit on the first press: {hits}/{len(self.results)} ({100 * hits / len(self.results):.0f}%)",
            f"distance from the centre: p50 {statistics.median(miss):.1f} px, p95 {pct(miss, 95):.1f} px, max {max(miss):.1f} px"
            f" (p95 {pct(miss, 95) * MM_PER_PX:.1f} mm)",
            # A shared offset is the ray or the mapping, not the aim: subtract it and the rest is the spread.
            f"mean offset (right, down): {statistics.mean(r[4] for r in self.results):+.1f}, "
            f"{statistics.mean(r[5] for r in self.results):+.1f} px",
            f"missed presses: {', '.join(f'{r[2]:.1f}' for r in self.results if not r[1]) or 'none'} px from the centre",
            f"moved while held (a drag): {sum(1 for m in moved if m >= 1)} presses >= 1 px, "
            f"{sum(1 for m in moved if m >= 3)} >= 3 px; max {max(moved):.1f} px",
        ]
        self.summary = "\n".join(lines)
        print(self.summary, flush=True)
        root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "logs")
        os.makedirs(root, exist_ok=True)
        path = os.path.join(root, f"hands-{self.label}-{time.strftime('%Y%m%d-%H%M%S')}.txt")
        with open(path, "w") as f:
            f.write(self.summary + "\n\npress\ttarget\thit\tmiss_px\tmoved_px\tdx_px\tdy_px\n")
            for i, (t, hit, m, mv, dx, dy) in enumerate(self.results):
                f.write(f"{i}\t{t}\t{int(hit)}\t{m:.2f}\t{mv:.2f}\t{dx:.2f}\t{dy:.2f}\n")
        print(f"saved {os.path.normpath(path)}", flush=True)

    def draw(self, area, cr, width, height):
        if self.press is None:
            self.width, self.height = width, height
        cr.set_source_rgb(0.07, 0.08, 0.1)
        cr.paint()
        t = self.target()
        for i in range(COLS * ROWS):
            cx, cy = self.centre(i)
            if i == t:
                cr.set_source_rgb(1, 0.6, 0.1)
            elif any(r[0] == i for r in self.results):
                cr.set_source_rgb(0.15, 0.3, 0.2)
            else:
                cr.set_source_rgb(0.22, 0.24, 0.28)
            cr.rectangle(cx - SIZE / 2, cy - SIZE / 2, SIZE, SIZE)
            cr.fill()
        # Hairlines through where the pointer events land: with the ray held still, the headset's dot should sit
        # on their crossing; an offset is in the pipeline (display or mapping), not the aim.
        if self.hover is not None:
            hx, hy = self.hover
            cr.set_source_rgb(0.2, 0.9, 1.0)
            cr.set_line_width(1)
            cr.move_to(0, int(hy) + 0.5)
            cr.line_to(width, int(hy) + 0.5)
            cr.move_to(int(hx) + 0.5, 0)
            cr.line_to(int(hx) + 0.5, height)
            cr.stroke()
        cr.set_source_rgb(0.85, 0.85, 0.85)
        cr.select_font_face("monospace")
        cr.set_font_size(16)
        text = self.summary or f"{self.label}: click the orange square ({self.current + 1} of {len(self.order)})"
        for n, line in enumerate(text.split("\n")):
            cr.move_to(MARGIN, self.height - FOOTER + 30 + n * 22)
            cr.show_text(line)


def main():
    label = sys.argv[1] if len(sys.argv) > 1 else "hand"
    state = Targets(label)
    app = Gtk.Application(application_id="dev.zr.targets")

    def activate(app):
        win = Gtk.ApplicationWindow(application=app, title=f"zr targets ({label})")
        win.set_default_size(state.width, state.height)
        area = Gtk.DrawingArea()
        area.set_draw_func(state.draw)
        # A drag gesture, not a click: GTK's click gesture cancels itself once the pointer moves past the drag
        # threshold, which would hide exactly the drags H2 counts.
        drag = Gtk.GestureDrag()
        drag.set_button(1)
        drag.connect("drag-begin", lambda g, x, y: state.pressed(x, y))

        def ended(g, dx, dy):
            if state.press is not None:
                state.released(state.press[0] + dx, state.press[1] + dy)
            area.queue_draw()

        drag.connect("drag-end", ended)
        area.add_controller(drag)
        motion = Gtk.EventControllerMotion()

        def moved(c, x, y):
            state.hover = (x, y)
            area.queue_draw()

        motion.connect("motion", moved)
        area.add_controller(motion)
        win.set_child(area)
        win.present()

    app.connect("activate", activate)
    app.run([])


if __name__ == "__main__":
    main()
