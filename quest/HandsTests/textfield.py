#!/usr/bin/env python3
"""A text field for the hands spec's H2-H4 (docs/wrist-menu-feature/, Acceptance criteria).

A GTK text view full of text, so a click that moves while held selects some, as in any app. Every button press and
release is logged with the host's clock (logs/textfield-<label>-<time>.tsv), and after each release whether text is
now selected. The footer counts as it goes:

- H2: single clicks, and how many of them left a selection (a drag). Click without double-clicking: two quick
  clicks select a word, which is GTK's, not a drag.
- H3: drag to select, then put the hand behind the back. The release must arrive; the headset's own log says when
  tracking went (`zr: hand lost for N ms`), and this log when the release came.
- H4: a press with no release is a stuck button; presses while picking up or putting down a controller are strays.

    ./dev.sh textfield hand     # then stream it: ./dev.sh stream dev.zr.textfield
"""
import os
import sys
import time

import gi

gi.require_version("Gtk", "4.0")
gi.require_version("Gdk", "4.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

TEXT = (
    "The quick brown fox jumps over the lazy dog. " * 6 + "\n\n"
) * 12


def main():
    label = sys.argv[1] if len(sys.argv) > 1 else "hand"
    root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "logs")
    os.makedirs(root, exist_ok=True)
    path = os.path.normpath(os.path.join(root, f"textfield-{label}-{time.strftime('%Y%m%d-%H%M%S')}.tsv"))
    log = open(path, "w", buffering=1)
    log.write("host_time\tevent\tbutton\tx\ty\tselected\n")
    print(f"logging to {path}", flush=True)
    counts = {"clicks": 0, "selected": 0, "down": 0}
    app = Gtk.Application(application_id="dev.zr.textfield")

    def activate(app):
        win = Gtk.ApplicationWindow(application=app, title=f"zr text field ({label})")
        win.set_default_size(1160, 820)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        view = Gtk.TextView(wrap_mode=Gtk.WrapMode.WORD, vexpand=True, left_margin=20, right_margin=20, top_margin=20)
        view.get_buffer().set_text(TEXT)
        status = Gtk.Label(xalign=0, margin_start=20, margin_top=8, margin_bottom=8)
        box.append(view)
        box.append(status)

        def show():
            status.set_text(f"{label}: {counts['clicks']} clicks, {counts['selected']} left a selection, "
                            f"{'button held' if counts['down'] else 'no button held'}")

        def after_release(button, x, y):
            selected = view.get_buffer().get_has_selection()
            if button == 1:
                counts["clicks"] += 1
                counts["selected"] += selected
            log.write(f"{time.time():.3f}\trelease\t{button}\t{x:.1f}\t{y:.1f}\t{int(selected)}\n")
            # Cleared once counted: a press inside selected text starts GTK's drag-and-drop of it, which takes the
            # pointer, so the window never gets that release (H3 lost 3 of 25 that way).
            buffer = view.get_buffer()
            buffer.place_cursor(buffer.get_iter_at_mark(buffer.get_insert()))
            show()
            return False

        # Watches the raw events without taking them, so the text view still handles every click as usual.
        legacy = Gtk.EventControllerLegacy()
        legacy.set_propagation_phase(Gtk.PropagationPhase.CAPTURE)

        def event(c, e):
            # PyGObject hands this signal None for the event; the controller still has it.
            e = e or c.get_current_event()
            kind = e.get_event_type()
            if kind not in (Gdk.EventType.BUTTON_PRESS, Gdk.EventType.BUTTON_RELEASE):
                return False
            ok, x, y = e.get_position()
            button = e.get_button()
            if kind == Gdk.EventType.BUTTON_PRESS:
                counts["down"] += 1
                log.write(f"{time.time():.3f}\tpress\t{button}\t{x:.1f}\t{y:.1f}\t\n")
                show()
            else:
                counts["down"] = max(0, counts["down"] - 1)
                # After the text view has handled it, so the selection is the click's result.
                GLib.idle_add(after_release, button, x, y)
            return False

        legacy.connect("event", event)
        view.add_controller(legacy)
        show()
        win.set_child(box)
        win.present()

    app.connect("activate", activate)
    app.run([])


if __name__ == "__main__":
    main()
