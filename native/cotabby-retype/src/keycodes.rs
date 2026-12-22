//! Linux evdev keycodes and XKB keyboard layout mappings (US QWERTY and Hebrew SI-1452).

use rustc_hash::FxHashMap;

pub const EV_SYN: u16 = 0x00;
pub const EV_KEY: u16 = 0x01;
pub const EV_LED: u16 = 0x11;

pub const SYN_REPORT: u16 = 0;
pub const LED_CAPSL: u16 = 0x01;

pub const KEY_ESC: u16 = 1;
pub const KEY_1: u16 = 2;
pub const KEY_2: u16 = 3;
pub const KEY_3: u16 = 4;
pub const KEY_4: u16 = 5;
pub const KEY_5: u16 = 6;
pub const KEY_6: u16 = 7;
pub const KEY_7: u16 = 8;
pub const KEY_8: u16 = 9;
pub const KEY_9: u16 = 10;
pub const KEY_0: u16 = 11;
pub const KEY_MINUS: u16 = 12;
pub const KEY_EQUAL: u16 = 13;
pub const KEY_BACKSPACE: u16 = 14;
pub const KEY_TAB: u16 = 15;
pub const KEY_Q: u16 = 16;
pub const KEY_W: u16 = 17;
pub const KEY_E: u16 = 18;
pub const KEY_R: u16 = 19;
pub const KEY_T: u16 = 20;
pub const KEY_Y: u16 = 21;
pub const KEY_U: u16 = 22;
pub const KEY_I: u16 = 23;
pub const KEY_O: u16 = 24;
pub const KEY_P: u16 = 25;
pub const KEY_LEFTBRACE: u16 = 26;
pub const KEY_RIGHTBRACE: u16 = 27;
pub const KEY_ENTER: u16 = 28;
pub const KEY_LEFTCTRL: u16 = 29;
pub const KEY_A: u16 = 30;
pub const KEY_S: u16 = 31;
pub const KEY_D: u16 = 32;
pub const KEY_F: u16 = 33;
pub const KEY_G: u16 = 34;
pub const KEY_H: u16 = 35;
pub const KEY_J: u16 = 36;
pub const KEY_K: u16 = 37;
pub const KEY_L: u16 = 38;
pub const KEY_SEMICOLON: u16 = 39;
pub const KEY_APOSTROPHE: u16 = 40;
pub const KEY_GRAVE: u16 = 41;
pub const KEY_LEFTSHIFT: u16 = 42;
pub const KEY_BACKSLASH: u16 = 43;
pub const KEY_Z: u16 = 44;
pub const KEY_X: u16 = 45;
pub const KEY_C: u16 = 46;
pub const KEY_V: u16 = 47;
pub const KEY_B: u16 = 48;
pub const KEY_N: u16 = 49;
pub const KEY_M: u16 = 50;
pub const KEY_COMMA: u16 = 51;
pub const KEY_DOT: u16 = 52;
pub const KEY_SLASH: u16 = 53;
pub const KEY_RIGHTSHIFT: u16 = 54;
pub const KEY_LEFTALT: u16 = 56;
pub const KEY_SPACE: u16 = 57;
pub const KEY_CAPSLOCK: u16 = 58;
pub const KEY_SCROLLLOCK: u16 = 70;
pub const KEY_KPENTER: u16 = 96;
pub const KEY_RIGHTCTRL: u16 = 97;
pub const KEY_RIGHTALT: u16 = 100;
pub const KEY_HOME: u16 = 102;
pub const KEY_UP: u16 = 103;
pub const KEY_PAGEUP: u16 = 104;
pub const KEY_LEFT: u16 = 105;
pub const KEY_RIGHT: u16 = 106;
pub const KEY_END: u16 = 107;
pub const KEY_DOWN: u16 = 108;
pub const KEY_PAGEDOWN: u16 = 109;
pub const KEY_INSERT: u16 = 110;
pub const KEY_DELETE: u16 = 111;
pub const KEY_PAUSE: u16 = 119;
pub const KEY_LEFTMETA: u16 = 125;
pub const KEY_RIGHTMETA: u16 = 126;
pub const KEY_KEYBOARD: u16 = 374;

pub const BTN_LEFT: u16 = 272;
pub const BTN_RIGHT: u16 = 273;
pub const BTN_MIDDLE: u16 = 274;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Layout {
    Us,
    Il,
}

impl Layout {
    pub fn as_str(self) -> &'static str {
        match self {
            Layout::Us => "us",
            Layout::Il => "il",
        }
    }

    pub fn lang(self) -> &'static str {
        match self {
            Layout::Us => "en",
            Layout::Il => "he",
        }
    }

    pub fn from_code(s: &str) -> Option<Self> {
        match s {
            "us" | "en" => Some(Layout::Us),
            "il" | "he" => Some(Layout::Il),
            _ => None,
        }
    }

    pub fn other(self) -> Self {
        match self {
            Layout::Us => Layout::Il,
            Layout::Il => Layout::Us,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct KeyStroke {
    pub code: u16,
    pub shift: bool,
}

impl KeyStroke {
    pub const fn new(code: u16, shift: bool) -> Self {
        Self { code, shift }
    }
}

pub fn is_shift_key(code: u16) -> bool {
    matches!(code, KEY_LEFTSHIFT | KEY_RIGHTSHIFT)
}

pub fn is_ctrl_key(code: u16) -> bool {
    matches!(code, KEY_LEFTCTRL | KEY_RIGHTCTRL)
}

pub fn is_non_shift_modifier(code: u16) -> bool {
    matches!(
        code,
        KEY_LEFTCTRL | KEY_RIGHTCTRL | KEY_LEFTALT | KEY_RIGHTALT | KEY_LEFTMETA | KEY_RIGHTMETA
    )
}

pub fn is_shortcut_switch_modifier(code: u16) -> bool {
    matches!(code, KEY_LEFTCTRL | KEY_RIGHTCTRL | KEY_LEFTALT)
}

pub fn is_shortcut_exclude_modifier(code: u16) -> bool {
    matches!(code, KEY_LEFTMETA | KEY_RIGHTMETA | KEY_RIGHTALT)
}

pub fn is_reset_key(code: u16) -> bool {
    matches!(
        code,
        KEY_ESC
            | KEY_TAB
            | KEY_ENTER
            | KEY_KPENTER
            | KEY_HOME
            | KEY_UP
            | KEY_PAGEUP
            | KEY_LEFT
            | KEY_RIGHT
            | KEY_END
            | KEY_DOWN
            | KEY_PAGEDOWN
            | KEY_INSERT
            | KEY_DELETE
            | KEY_KEYBOARD
    )
}

pub fn is_mouse_button(code: u16) -> bool {
    matches!(code, BTN_LEFT | BTN_RIGHT | BTN_MIDDLE)
}

pub fn is_enter_key(code: u16) -> bool {
    matches!(code, KEY_ENTER | KEY_KPENTER)
}

pub fn is_universal_trigger(code: u16, shift: bool) -> bool {
    code == KEY_SPACE || (shift && matches!(code, KEY_1 | KEY_SLASH))
}

pub fn map_key_us(code: u16) -> Option<(char, char)> {
    Some(match code {
        KEY_GRAVE => ('`', '~'),
        KEY_1 => ('1', '!'),
        KEY_2 => ('2', '@'),
        KEY_3 => ('3', '#'),
        KEY_4 => ('4', '$'),
        KEY_5 => ('5', '%'),
        KEY_6 => ('6', '^'),
        KEY_7 => ('7', '&'),
        KEY_8 => ('8', '*'),
        KEY_9 => ('9', '('),
        KEY_0 => ('0', ')'),
        KEY_MINUS => ('-', '_'),
        KEY_EQUAL => ('=', '+'),
        KEY_Q => ('q', 'Q'),
        KEY_W => ('w', 'W'),
        KEY_E => ('e', 'E'),
        KEY_R => ('r', 'R'),
        KEY_T => ('t', 'T'),
        KEY_Y => ('y', 'Y'),
        KEY_U => ('u', 'U'),
        KEY_I => ('i', 'I'),
        KEY_O => ('o', 'O'),
        KEY_P => ('p', 'P'),
        KEY_LEFTBRACE => ('[', '{'),
        KEY_RIGHTBRACE => (']', '}'),
        KEY_A => ('a', 'A'),
        KEY_S => ('s', 'S'),
        KEY_D => ('d', 'D'),
        KEY_F => ('f', 'F'),
        KEY_G => ('g', 'G'),
        KEY_H => ('h', 'H'),
        KEY_J => ('j', 'J'),
        KEY_K => ('k', 'K'),
        KEY_L => ('l', 'L'),
        KEY_SEMICOLON => (';', ':'),
        KEY_APOSTROPHE => ('\'', '"'),
        KEY_BACKSLASH => ('\\', '|'),
        KEY_Z => ('z', 'Z'),
        KEY_X => ('x', 'X'),
        KEY_C => ('c', 'C'),
        KEY_V => ('v', 'V'),
        KEY_B => ('b', 'B'),
        KEY_N => ('n', 'N'),
        KEY_M => ('m', 'M'),
        KEY_COMMA => (',', '<'),
        KEY_DOT => ('.', '>'),
        KEY_SLASH => ('/', '?'),
        _ => return None,
    })
}

pub fn map_key_il(code: u16) -> Option<(char, char)> {
    Some(match code {
        KEY_GRAVE => (';', '~'),
        KEY_1 => ('1', '!'),
        KEY_2 => ('2', '@'),
        KEY_3 => ('3', '#'),
        KEY_4 => ('4', '$'),
        KEY_5 => ('5', '%'),
        KEY_6 => ('6', '^'),
        KEY_7 => ('7', '&'),
        KEY_8 => ('8', '*'),
        KEY_9 => ('9', '('),
        KEY_0 => ('0', ')'),
        KEY_MINUS => ('-', '_'),
        KEY_EQUAL => ('=', '+'),
        KEY_Q => ('/', 'Q'),
        KEY_W => ('\'', 'W'),
        KEY_E => ('ק', 'E'),
        KEY_R => ('ר', 'R'),
        KEY_T => ('א', 'T'),
        KEY_Y => ('ט', 'Y'),
        KEY_U => ('ו', 'U'),
        KEY_I => ('ן', 'I'),
        KEY_O => ('ם', 'O'),
        KEY_P => ('פ', 'P'),
        KEY_LEFTBRACE => (']', '}'),
        KEY_RIGHTBRACE => ('[', '{'),
        KEY_A => ('ש', 'A'),
        KEY_S => ('ד', 'S'),
        KEY_D => ('ג', 'D'),
        KEY_F => ('כ', 'F'),
        KEY_G => ('ע', 'G'),
        KEY_H => ('י', 'H'),
        KEY_J => ('ח', 'J'),
        KEY_K => ('ל', 'K'),
        KEY_L => ('ך', 'L'),
        KEY_SEMICOLON => ('ף', ':'),
        KEY_APOSTROPHE => (',', '"'),
        KEY_BACKSLASH => ('\\', '|'),
        KEY_Z => ('ז', 'Z'),
        KEY_X => ('ס', 'X'),
        KEY_C => ('ב', 'C'),
        KEY_V => ('ה', 'V'),
        KEY_B => ('נ', 'B'),
        KEY_N => ('מ', 'N'),
        KEY_M => ('צ', 'M'),
        KEY_COMMA => ('ת', '>'),
        KEY_DOT => ('ץ', '<'),
        KEY_SLASH => ('.', '?'),
        _ => return None,
    })
}

pub fn map_key(code: u16, layout: Layout) -> Option<(char, char)> {
    match layout {
        Layout::Us => map_key_us(code),
        Layout::Il => map_key_il(code),
    }
}

pub fn is_printable_key(code: u16) -> bool {
    map_key_us(code).is_some()
}

pub fn is_layout_sensitive_key(code: u16, from: Layout, to: Layout) -> bool {
    match (map_key(code, from), map_key(code, to)) {
        (Some((a, _)), Some((b, _))) => a != b,
        _ => false,
    }
}

pub fn render_keystrokes(keys: &[KeyStroke], layout: Layout) -> String {
    let mut out = String::with_capacity(keys.len() * 2);
    for ks in keys {
        if ks.code == KEY_SPACE {
            out.push(' ');
        } else if let Some((lo, hi)) = map_key(ks.code, layout) {
            out.push(if ks.shift { hi } else { lo });
        }
    }
    out
}

pub fn string_to_keystrokes(text: &str, layout: Layout) -> Option<Vec<KeyStroke>> {
    let mut rev: FxHashMap<char, KeyStroke> = FxHashMap::default();
    rev.insert(' ', KeyStroke::new(KEY_SPACE, false));
    for code in 1..=60u16 {
        if let Some((lo, hi)) = map_key(code, layout) {
            rev.entry(lo).or_insert(KeyStroke::new(code, false));
            rev.entry(hi).or_insert(KeyStroke::new(code, true));
        }
    }
    let mut out = Vec::with_capacity(text.chars().count());
    for ch in text.chars() {
        out.push(*rev.get(&ch)?);
    }
    Some(out)
}
