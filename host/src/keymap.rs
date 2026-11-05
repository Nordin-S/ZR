//! Text to key presses through the user's own keymap, so a virtual keyboard types what a real one would.
//!
//! zr's uinput keyboard gets Hyprland's input config like any new keyboard (`input:kb_layout` and the rest), so
//! the keymap is compiled from the same names with libxkbcommon (already on the system for Hyprland) and searched
//! backwards: for each character, the key and Shift state that type it in the first layout group. Characters
//! outside it (å with `us,se`, €) are typed as the user's own Compose sequences, when the keymap has a Compose
//! key (`compose:ralt`). Switching the keyboard's group doesn't work here: an input method such as fcitx5 types
//! with its own layout, whatever group the device is in.

use std::collections::HashMap;
use std::ffi::{CStr, CString, c_char, c_int, c_void};

use anyhow::{Context, bail};

use crate::hyprland;

/// One key press: evdev keycode, and whether Shift is held.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Stroke {
    pub key: u16,
    pub shift: bool,
}

pub struct Keymap {
    /// What each character takes: one stroke, or a Compose sequence.
    chars: HashMap<char, Vec<Stroke>>,
}

pub const KEY_LEFTCTRL: u16 = 29;
pub const KEY_LEFTSHIFT: u16 = 42;
pub const KEY_LEFTALT: u16 = 56;
pub const KEY_LEFTMETA: u16 = 125;

/// A key with the modifiers held for it, e.g. `ctrl+shift+t`.
#[derive(Clone, Debug, PartialEq)]
pub struct Combo {
    pub mods: Vec<u16>,
    pub key: u16,
}

/// Where Compose sequences come from.
pub enum Compose<'a> {
    /// The user's: `XCOMPOSEFILE`, `~/.XCompose`, or the locale's table, as apps and input methods look them up.
    Locale(&'a str),
    #[cfg(test)]
    Text(&'a str),
}

impl Keymap {
    /// The keymap Hyprland gives new keyboards, with the user's Compose sequences.
    pub fn from_hyprland() -> anyhow::Result<Self> {
        let names = ["rules", "model", "layout", "variant", "options"]
            .map(|n| hyprland::option_str(&format!("input:kb_{n}")).unwrap_or_default());
        // The locale as setlocale(LC_CTYPE, "") would pick it.
        let locale = ["LC_ALL", "LC_CTYPE", "LANG"]
            .iter()
            .find_map(|v| std::env::var(v).ok().filter(|l| !l.is_empty()))
            .unwrap_or_else(|| "C".into());
        Self::compile(&names, Compose::Locale(&locale))
    }

    /// From RMLVO names (rules, model, layout, variant, options); empty ones take xkbcommon's defaults.
    pub fn compile(names: &[String; 5], compose: Compose) -> anyhow::Result<Self> {
        let c: Vec<Option<CString>> = names
            .iter()
            .map(|n| {
                (!n.is_empty())
                    .then(|| CString::new(n.as_str()))
                    .transpose()
            })
            .collect::<Result<_, _>>()?;
        let ptr = |i: usize| c[i].as_ref().map_or(std::ptr::null(), |s| s.as_ptr());
        let rules = RuleNames {
            rules: ptr(0),
            model: ptr(1),
            layout: ptr(2),
            variant: ptr(3),
            options: ptr(4),
        };
        // SAFETY: plain libxkbcommon calls; every pointer comes from it and is released before returning.
        unsafe {
            let ctx = xkb_context_new(0);
            if ctx.is_null() {
                bail!("xkb_context_new failed");
            }
            let keymap = xkb_keymap_new_from_names(ctx, &rules, 0);
            if keymap.is_null() {
                xkb_context_unref(ctx);
                bail!("no keymap for {names:?}");
            }
            let keysyms = search(keymap);
            xkb_keymap_unref(keymap);
            let table = match compose {
                Compose::Locale(locale) => {
                    let locale = CString::new(locale)?;
                    xkb_compose_table_new_from_locale(ctx, locale.as_ptr(), 0)
                }
                #[cfg(test)]
                Compose::Text(text) => xkb_compose_table_new_from_buffer(
                    ctx,
                    text.as_ptr().cast(),
                    text.len(),
                    c"C".as_ptr(),
                    1,
                    0,
                ),
            };
            xkb_context_unref(ctx);
            let mut chars: HashMap<char, Vec<Stroke>> = HashMap::new();
            for (&sym, &stroke) in &keysyms {
                if let Some(c) = char_of(sym) {
                    // Where two keysyms type one character, the plainer stroke, as `search` prefers.
                    let better =
                        |old: &Vec<Stroke>| (stroke.shift, stroke.key) < (old[0].shift, old[0].key);
                    if chars.get(&c).is_none_or(better) {
                        chars.insert(c, vec![stroke]);
                    }
                }
            }
            // Without a table (no Compose file), only what the keys type directly.
            if !table.is_null() {
                compose_sequences(table, &keysyms, &mut chars);
                xkb_compose_table_unref(table);
            }
            Ok(Self { chars })
        }
    }

    /// The strokes that type `c`; newlines are Return.
    pub fn strokes(&self, c: char) -> Option<&[Stroke]> {
        self.chars
            .get(&if c == '\n' { '\r' } else { c })
            .map(Vec::as_slice)
    }

    /// The key presses that type `text`, refused before anything is typed if a character has neither a key nor
    /// a Compose sequence.
    pub fn text(&self, text: &str) -> anyhow::Result<Vec<Combo>> {
        let mut taps = Vec::new();
        for c in text.chars() {
            let strokes = self.strokes(c).with_context(|| {
                format!("no key or Compose sequence types {c:?} with this keymap")
            })?;
            taps.extend(strokes.iter().map(|s| Combo {
                mods: if s.shift { vec![KEY_LEFTSHIFT] } else { vec![] },
                key: s.key,
            }));
        }
        Ok(taps)
    }

    /// A combo to send to a window: super combos are refused as the desktop's (Hyprland's bindings), not the
    /// window's.
    pub fn window_combo(&self, spec: &str) -> anyhow::Result<Combo> {
        let combo = self.combo(spec)?;
        if combo.mods.contains(&KEY_LEFTMETA) {
            bail!("{spec:?}: super combos are desktop shortcuts, not the window's");
        }
        Ok(combo)
    }

    /// `ctrl+shift+t`, `Return`, `alt+F4`: modifiers (ctrl, shift, alt, super), then one key: a named key or a
    /// character with a key of its own in the first layout group. Case doesn't matter.
    pub fn combo(&self, spec: &str) -> anyhow::Result<Combo> {
        let parts: Vec<&str> = spec.split('+').collect();
        let (key, mods) = match parts.as_slice() {
            // "ctrl++" is ctrl and the plus key.
            [mods @ .., "", ""] if !mods.is_empty() => ("+", mods),
            [mods @ .., key] if !key.is_empty() => (*key, mods),
            _ => bail!("no key in {spec:?}"),
        };
        let mut held = Vec::new();
        for m in mods {
            held.push(match m.to_ascii_lowercase().as_str() {
                "ctrl" | "control" => KEY_LEFTCTRL,
                "shift" => KEY_LEFTSHIFT,
                "alt" => KEY_LEFTALT,
                "super" | "meta" | "win" => KEY_LEFTMETA,
                other => bail!("unknown modifier {other:?} in {spec:?}"),
            });
        }
        let key = if let Some(code) = named(&key.to_ascii_lowercase()) {
            code
        } else {
            let mut chars = key.chars();
            let (Some(c), None) = (chars.next(), chars.next()) else {
                bail!("unknown key {key:?} in {spec:?}");
            };
            // A letter names its key, as on a keyboard: ctrl+S is ctrl+s, not ctrl+shift+s.
            let lower = c.to_lowercase().next().unwrap_or(c);
            let s = match self.strokes(lower) {
                Some([s]) => *s,
                _ => bail!("no key of its own types {c:?}"),
            };
            if s.shift && !held.contains(&KEY_LEFTSHIFT) {
                held.push(KEY_LEFTSHIFT);
            }
            s.key
        };
        Ok(Combo { mods: held, key })
    }
}

/// Named keys, as evdev codes (linux/input-event-codes.h).
fn named(name: &str) -> Option<u16> {
    Some(match name {
        "esc" | "escape" => 1,
        "backspace" => 14,
        "tab" => 15,
        "enter" | "return" => 28,
        "space" => 57,
        "f1" => 59,
        "f2" => 60,
        "f3" => 61,
        "f4" => 62,
        "f5" => 63,
        "f6" => 64,
        "f7" => 65,
        "f8" => 66,
        "f9" => 67,
        "f10" => 68,
        "f11" => 87,
        "f12" => 88,
        "home" => 102,
        "up" => 103,
        "pageup" => 104,
        "left" => 105,
        "right" => 106,
        "end" => 107,
        "down" => 108,
        "pagedown" => 109,
        "insert" => 110,
        "delete" | "del" => 111,
        _ => return None,
    })
}

/// KEY_MICMUTE: the last key a keyboard has, and the last zr's uinput keyboard declares.
pub const LAST_KEY: u16 = 248;

/// xkb keycodes are evdev's plus 8.
const EVDEV_OFFSET: u32 = 8;

fn char_of(sym: u32) -> Option<char> {
    char::from_u32(unsafe { xkb_keysym_to_utf32(sym) }).filter(|c| *c != '\0')
}

/// Every keysym the first layout group types with no modifier or with Shift alone, preferring no Shift, then the
/// lowest key. Keypad keys are left out: a terminal in keypad mode sends them as escape codes.
unsafe fn search(keymap: *mut c_void) -> HashMap<u32, Stroke> {
    let mut keysyms: HashMap<u32, Stroke> = HashMap::new();
    let shift = unsafe { xkb_keymap_mod_get_index(keymap, c"Shift".as_ptr()) };
    let (min, max) = unsafe {
        (
            xkb_keymap_min_keycode(keymap),
            xkb_keymap_max_keycode(keymap),
        )
    };
    for code in min.max(EVDEV_OFFSET)..=max {
        // Only keys zr's keyboard has; the evdev keymap also puts € on a currency key past them.
        let Ok(key) = u16::try_from(code - EVDEV_OFFSET) else {
            continue;
        };
        if key > LAST_KEY {
            continue;
        }
        for level in 0..unsafe { xkb_keymap_num_levels_for_key(keymap, code, 0) } {
            let mut syms: *const u32 = std::ptr::null();
            let n = unsafe { xkb_keymap_key_get_syms_by_level(keymap, code, 0, level, &mut syms) };
            if n != 1 {
                continue;
            }
            let sym = unsafe { *syms };
            if (KP_FIRST..=KP_LAST).contains(&sym) {
                continue;
            }
            let mut masks = [0u32; 8];
            let found = unsafe {
                xkb_keymap_key_get_mods_for_level(
                    keymap,
                    code,
                    0,
                    level,
                    masks.as_mut_ptr(),
                    masks.len(),
                )
            };
            let plain = masks[..found].contains(&0);
            let shifted = shift != XKB_MOD_INVALID && masks[..found].contains(&(1 << shift));
            if !plain && !shifted {
                continue;
            }
            let s = Stroke { key, shift: !plain };
            let better = |old: &Stroke| (s.shift, s.key) < (old.shift, old.key);
            if keysyms.get(&sym).is_none_or(better) {
                keysyms.insert(sym, s);
            }
        }
    }
    keysyms
}

/// Add, for each character no key types, the shortest Compose sequence whose keysyms the keys do type.
unsafe fn compose_sequences(
    table: *mut c_void,
    keysyms: &HashMap<u32, Stroke>,
    chars: &mut HashMap<char, Vec<Stroke>>,
) {
    let direct: Vec<char> = chars.keys().copied().collect();
    let iter = unsafe { xkb_compose_table_iterator_new(table) };
    if iter.is_null() {
        return;
    }
    loop {
        let entry = unsafe { xkb_compose_table_iterator_next(iter) };
        if entry.is_null() {
            break;
        }
        let utf8 = unsafe { CStr::from_ptr(xkb_compose_table_entry_utf8(entry)) };
        let mut out = utf8.to_str().unwrap_or("").chars();
        let (Some(c), None) = (out.next(), out.next()) else {
            continue;
        };
        if direct.contains(&c) {
            continue;
        }
        let mut len = 0usize;
        let seq = unsafe { xkb_compose_table_entry_sequence(entry, &mut len) };
        let seq = unsafe { std::slice::from_raw_parts(seq, len) };
        let Some(strokes) = seq
            .iter()
            .map(|s| keysyms.get(s).copied())
            .collect::<Option<Vec<_>>>()
        else {
            continue;
        };
        if chars.get(&c).is_none_or(|old| strokes.len() < old.len()) {
            chars.insert(c, strokes);
        }
    }
    unsafe { xkb_compose_table_iterator_free(iter) };
}

/// XKB_KEY_KP_Space ..= XKB_KEY_KP_9 and the keypad's operators between them.
const KP_FIRST: u32 = 0xff80;
const KP_LAST: u32 = 0xffbd;
const XKB_MOD_INVALID: u32 = 0xffff_ffff;

#[repr(C)]
struct RuleNames {
    rules: *const c_char,
    model: *const c_char,
    layout: *const c_char,
    variant: *const c_char,
    options: *const c_char,
}

#[link(name = "xkbcommon")]
unsafe extern "C" {
    fn xkb_context_new(flags: c_int) -> *mut c_void;
    fn xkb_context_unref(ctx: *mut c_void);
    fn xkb_keymap_new_from_names(
        ctx: *mut c_void,
        names: *const RuleNames,
        flags: c_int,
    ) -> *mut c_void;
    fn xkb_keymap_unref(keymap: *mut c_void);
    fn xkb_keymap_min_keycode(keymap: *mut c_void) -> u32;
    fn xkb_keymap_max_keycode(keymap: *mut c_void) -> u32;
    fn xkb_keymap_num_levels_for_key(keymap: *mut c_void, key: u32, layout: u32) -> u32;
    fn xkb_keymap_key_get_syms_by_level(
        keymap: *mut c_void,
        key: u32,
        layout: u32,
        level: u32,
        syms: *mut *const u32,
    ) -> c_int;
    fn xkb_keymap_key_get_mods_for_level(
        keymap: *mut c_void,
        key: u32,
        layout: u32,
        level: u32,
        masks: *mut u32,
        masks_size: usize,
    ) -> usize;
    fn xkb_keymap_mod_get_index(keymap: *mut c_void, name: *const c_char) -> u32;
    fn xkb_keysym_to_utf32(sym: u32) -> u32;
    fn xkb_compose_table_new_from_locale(
        ctx: *mut c_void,
        locale: *const c_char,
        flags: c_int,
    ) -> *mut c_void;
    #[cfg(test)]
    fn xkb_compose_table_new_from_buffer(
        ctx: *mut c_void,
        buffer: *const c_char,
        length: usize,
        locale: *const c_char,
        format: c_int,
        flags: c_int,
    ) -> *mut c_void;
    fn xkb_compose_table_unref(table: *mut c_void);
    fn xkb_compose_table_iterator_new(table: *mut c_void) -> *mut c_void;
    fn xkb_compose_table_iterator_next(iter: *mut c_void) -> *mut c_void;
    fn xkb_compose_table_iterator_free(iter: *mut c_void);
    fn xkb_compose_table_entry_sequence(entry: *mut c_void, len: *mut usize) -> *const u32;
    fn xkb_compose_table_entry_utf8(entry: *mut c_void) -> *const c_char;
}

#[cfg(test)]
mod tests {
    use super::*;

    const COMPOSE: &str = r#"
<Multi_key> <o> <a> : "å"
<Multi_key> <a> <a> <a> : "å"
<Multi_key> <quotedbl> <A> : "Ä"
<Multi_key> <e> <equal> : "€"
<Multi_key> <c> <comma> : "c"
"#;

    fn keymap(options: &str) -> Keymap {
        let names = [
            String::new(),
            String::new(),
            "us,se".into(),
            String::new(),
            options.into(),
        ];
        Keymap::compile(&names, Compose::Text(COMPOSE)).unwrap()
    }

    fn key(key: u16, shift: bool) -> Stroke {
        Stroke { key, shift }
    }

    #[test]
    fn characters_map_to_keys_of_the_first_layout() {
        let k = keymap("");
        let s = |c| k.strokes(c).unwrap().to_vec();
        // KEY_A, KEY_A with Shift, KEY_1, KEY_EQUAL with Shift (not the keypad's plus), KEY_ENTER.
        assert_eq!(s('a'), [key(30, false)]);
        assert_eq!(s('A'), [key(30, true)]);
        assert_eq!(s('1'), [key(2, false)]);
        assert_eq!(s('+'), [key(13, true)]);
        assert_eq!(s('\n'), [key(28, false)]);
        assert_eq!(s(' '), [key(57, false)]);
        // Without a Compose key, å isn't typable: the Swedish group isn't used.
        assert_eq!(k.strokes('å'), None);
        assert_eq!(k.strokes('😀'), None);
        assert_eq!(k.text("aA").unwrap().len(), 2);
        assert_eq!(k.text("aA").unwrap()[1].mods, vec![KEY_LEFTSHIFT]);
        assert!(k.text("aå").is_err());
    }

    #[test]
    fn other_characters_take_the_shortest_compose_sequence() {
        let k = keymap("compose:ralt");
        // KEY_RIGHTALT is Compose.
        let compose = key(100, false);
        assert_eq!(
            k.strokes('å').unwrap(),
            [compose, key(24, false), key(30, false)]
        );
        assert_eq!(
            k.strokes('Ä').unwrap(),
            [compose, key(40, true), key(30, true)]
        );
        assert_eq!(k.strokes('€').unwrap().len(), 3);
        assert_eq!(
            k.strokes('c').unwrap(),
            [key(46, false)],
            "a key of its own beats a sequence"
        );
    }

    #[test]
    fn combos_name_keys_with_their_modifiers() {
        let k = keymap("compose:ralt");
        assert_eq!(
            k.combo("ctrl+shift+T").unwrap(),
            Combo {
                mods: vec![KEY_LEFTCTRL, KEY_LEFTSHIFT],
                key: 20
            }
        );
        assert_eq!(
            k.combo("Return").unwrap(),
            Combo {
                mods: vec![],
                key: 28
            }
        );
        assert_eq!(
            k.combo("alt+F4").unwrap(),
            Combo {
                mods: vec![KEY_LEFTALT],
                key: 62
            }
        );
        assert_eq!(
            k.combo("ctrl++").unwrap(),
            Combo {
                mods: vec![KEY_LEFTCTRL, KEY_LEFTSHIFT],
                key: 13
            }
        );
        assert_eq!(k.combo("super+q").unwrap().mods, vec![KEY_LEFTMETA]);
        assert!(k.combo("hyper+x").is_err());
        assert!(k.combo("ctrl+").is_err());
        assert!(k.combo("ctrl+å").is_err(), "a Compose sequence, not a key");
    }
}
