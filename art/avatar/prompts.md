# Avatar art prompts

Claude's prompts for the avatar's concept art and reference views (2026-11-11; the design is in
`docs/avatar-feature/Avatar — Implementation Spec.md`, The design). The user runs them in Nano Banana.

## 1. Concept art

```
Full-body character concept art of an artificial being, the embodied presence of an AI companion, standing calmly
at human scale (about 1.7 m) in a dark, cinematic sci-fi space: black glossy obsidian floor and walls lit by thin
cyan neon lines, TRON-like, photoreal yet clearly digital. The figure is slender and androgynous with natural human
proportions, but clearly not human: its whole body is a shell of dark smoked glass like polished obsidian, with very
thin lines of warm amber light (#FF9E47) tracing its form along the collarbones, the spine, the outline of the ribs,
every joint, and down the arms to each fingertip. No clothes, no hair, no skin, no mouth, no nose, no ears, no
gender features. The head is a smooth glass ovoid; inside it a soft amber glow gathers into two small bright points
where eyes would be, the only features of its face. In the centre of its chest, behind the glass, a small glowing
amber orb, its heart, with faint concentric rings of light around it. Fully articulated hands with five slender
fingers; one open hand raised gently toward the viewer as if about to speak. Calm, warm, attentive and curious;
gentle, never robotic or menacing. Subtle cyan reflections of the room on its glass. Cinematic lighting, three-
quarter view, eye level, high detail, 16:9.
```

## 2. Reference views for 3D (with the chosen concept attached)

Opaque and flat on purpose: 3D generation rebuilds surfaces from images, and glass and glow mislead it. The glass,
light and pulse come from the `zr/Avatar` shader, the white lines becoming its mask of where the light runs.

```
Character turnaround reference sheet of exactly this figure: front, back, left side, right side and three-quarter
front views, all in a relaxed A-pose (arms about 30 degrees down from horizontal, hands open with fingers slightly
apart, feet shoulder-width apart, head level), all the same scale and standing on one ground line, orthographic,
plain light grey background, flat even studio lighting. No reflections, no glow, no bloom, no transparency, no
shadows on the background: render the body as an opaque matte dark grey sculpture, with the light lines drawn as
thin flat white lines on its surface and the chest orb and eye points as flat white shapes. No props, no text.
```
