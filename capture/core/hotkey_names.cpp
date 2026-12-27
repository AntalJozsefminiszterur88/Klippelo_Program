#include "core/hotkey_names.h"

#include <algorithm>
#include <cctype>

namespace kc {

namespace {
std::string lower(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return value;
}

std::string trim(const std::string& value) {
    size_t begin = 0;
    size_t end = value.size();
    while (begin < end && std::isspace(static_cast<unsigned char>(value[begin]))) ++begin;
    while (end > begin && std::isspace(static_cast<unsigned char>(value[end - 1]))) --end;
    return value.substr(begin, end - begin);
}
}  // namespace

bool parse_hotkey(const std::string& text, ParsedHotkey& out) {
    out = ParsedHotkey{};
    size_t start = 0;
    while (start <= text.size()) {
        size_t plus = text.find('+', start);
        // A trailing "+" names the plus key itself ("Ctrl++" is not supported; use NumpadAdd).
        const std::string token =
            trim(text.substr(start, plus == std::string::npos ? std::string::npos : plus - start));
        const std::string l = lower(token);
        if (l == "ctrl" || l == "control") {
            out.ctrl = true;
        } else if (l == "shift") {
            out.shift = true;
        } else if (l == "alt") {
            out.alt = true;
        } else if (l == "meta" || l == "win" || l == "super" || l == "cmd") {
            out.meta = true;
        } else if (!token.empty()) {
            out.key = token;
        }
        if (plus == std::string::npos) {
            break;
        }
        start = plus + 1;
    }
    return !out.key.empty();
}

namespace {
struct KeyCode {
    const char* name;
    int evdev;
};

const KeyCode kKeyCodes[] = {
    {"Escape", 1},        {"Digit1", 2},         {"Digit2", 3},        {"Digit3", 4},
    {"Digit4", 5},        {"Digit5", 6},         {"Digit6", 7},        {"Digit7", 8},
    {"Digit8", 9},        {"Digit9", 10},        {"Digit0", 11},       {"Minus", 12},
    {"Equal", 13},        {"Backspace", 14},     {"Tab", 15},          {"KeyQ", 16},
    {"KeyW", 17},         {"KeyE", 18},          {"KeyR", 19},         {"KeyT", 20},
    {"KeyY", 21},         {"KeyU", 22},          {"KeyI", 23},         {"KeyO", 24},
    {"KeyP", 25},         {"BracketLeft", 26},   {"BracketRight", 27}, {"Enter", 28},
    {"KeyA", 30},         {"KeyS", 31},          {"KeyD", 32},         {"KeyF", 33},
    {"KeyG", 34},         {"KeyH", 35},          {"KeyJ", 36},         {"KeyK", 37},
    {"KeyL", 38},         {"Semicolon", 39},     {"Quote", 40},        {"Backquote", 41},
    {"Backslash", 43},    {"KeyZ", 44},          {"KeyX", 45},         {"KeyC", 46},
    {"KeyV", 47},         {"KeyB", 48},          {"KeyN", 49},         {"KeyM", 50},
    {"Comma", 51},        {"Period", 52},        {"Slash", 53},        {"NumpadMultiply", 55},
    {"Space", 57},        {"CapsLock", 58},      {"F1", 59},           {"F2", 60},
    {"F3", 61},           {"F4", 62},            {"F5", 63},           {"F6", 64},
    {"F7", 65},           {"F8", 66},            {"F9", 67},           {"F10", 68},
    {"NumLock", 69},      {"ScrollLock", 70},    {"Numpad7", 71},      {"Numpad8", 72},
    {"Numpad9", 73},      {"NumpadSubtract", 74},{"Numpad4", 75},      {"Numpad5", 76},
    {"Numpad6", 77},      {"NumpadAdd", 78},     {"Numpad1", 79},      {"Numpad2", 80},
    {"Numpad3", 81},      {"Numpad0", 82},       {"NumpadDecimal", 83},{"IntlBackslash", 86},
    {"F11", 87},          {"F12", 88},           {"NumpadEnter", 96},  {"NumpadDivide", 98},
    {"PrintScreen", 99},  {"Home", 102},         {"ArrowUp", 103},     {"PageUp", 104},
    {"ArrowLeft", 105},   {"ArrowRight", 106},   {"End", 107},         {"ArrowDown", 108},
    {"PageDown", 109},    {"Insert", 110},       {"Delete", 111},      {"Pause", 119},
    {"F13", 183},         {"F14", 184},          {"F15", 185},         {"F16", 186},
    {"F17", 187},         {"F18", 188},          {"F19", 189},         {"F20", 190},
    {"F21", 191},         {"F22", 192},          {"F23", 193},         {"F24", 194},
};
}  // namespace

int hotkey_evdev_code(const std::string& code) {
    for (const KeyCode& entry : kKeyCodes) {
        if (code == entry.name) {
            return entry.evdev;
        }
    }
    return -1;
}

bool hotkey_is_typing_key(const std::string& code) {
    static const char* const kPunctuation[] = {
        "Minus", "Equal", "BracketLeft", "BracketRight", "Semicolon", "Quote",
        "Backquote", "Backslash", "Comma", "Period", "Slash", "IntlBackslash"};
    if (code.rfind("Key", 0) == 0 || code.rfind("Digit", 0) == 0) {
        return true;
    }
    for (const char* name : kPunctuation) {
        if (code == name) {
            return true;
        }
    }
    return false;
}

}  // namespace kc
