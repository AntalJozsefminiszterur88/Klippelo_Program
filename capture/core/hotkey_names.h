// Cross-platform hotkey description. Key names follow the browser's KeyboardEvent.code
// ("PageDown", "F9", "KeyK", "Digit1", "Numpad0"), so the web UI can record them directly.
#pragma once

#include <string>

namespace kc {

struct ParsedHotkey {
    bool ctrl = false;
    bool shift = false;
    bool alt = false;
    bool meta = false;
    std::string key;  // KeyboardEvent.code of the non-modifier key
};

// Parses "Ctrl+Shift+PageDown". Returns false if there is no non-modifier key.
bool parse_hotkey(const std::string& text, ParsedHotkey& out);

// Linux evdev key code (KEY_* from <linux/input-event-codes.h>) for a KeyboardEvent.code,
// or -1 if unknown. For the main typing block (letters, digits, punctuation) this number
// is also the PC "set 1" scan code, which is what Windows reports.
int hotkey_evdev_code(const std::string& code);

// True for keys of the main typing block, whose meaning depends on the keyboard layout
// and which therefore must be matched by physical position (scan code).
bool hotkey_is_typing_key(const std::string& code);

}  // namespace kc
