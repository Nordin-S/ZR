-- Config for the nested dev Hyprland. Deliberately skips Omarchy's config: loading it would
-- autostart a second Quickshell, which fights the real session over D-Bus names.
-- ALT is the modifier because the outer session swallows SUPER combos.

hl.monitor({
    output   = "",
    mode     = "1600x900",
    position = "auto",
    scale    = 1,
})

hl.bind("ALT + Return", hl.dsp.exec_cmd("foot"))
hl.bind("ALT + Q", hl.dsp.window.close())
hl.bind("ALT + SHIFT + E", hl.dsp.exit())
