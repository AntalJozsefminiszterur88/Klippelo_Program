// Windows global hotkeys: a low-level keyboard hook on its own message-loop thread.
// Keys are observed, never swallowed, so the game still receives them.
// Limitation: Windows does not deliver hook events while a window of an elevated
// ("Run as administrator") process has the focus, unless the recorder is elevated too.
#include <windows.h>

#include <atomic>
#include <cstdlib>
#include <cstring>
#include <functional>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "core/common.h"
#include "core/hotkey_names.h"
#include "core/platform.h"

namespace kc {

namespace {

struct VkName {
    const char* name;
    UINT vk;
};

const VkName kVkNames[] = {
    {"PageDown", VK_NEXT},        {"PageUp", VK_PRIOR},        {"Home", VK_HOME},
    {"End", VK_END},              {"Insert", VK_INSERT},       {"Delete", VK_DELETE},
    {"ArrowUp", VK_UP},           {"ArrowDown", VK_DOWN},      {"ArrowLeft", VK_LEFT},
    {"ArrowRight", VK_RIGHT},     {"Pause", VK_PAUSE},         {"ScrollLock", VK_SCROLL},
    {"PrintScreen", VK_SNAPSHOT}, {"Space", VK_SPACE},         {"Tab", VK_TAB},
    {"Enter", VK_RETURN},         {"NumpadEnter", VK_RETURN},  {"Escape", VK_ESCAPE},
    {"Backspace", VK_BACK},       {"CapsLock", VK_CAPITAL},    {"NumLock", VK_NUMLOCK},
    {"Numpad0", VK_NUMPAD0},      {"Numpad1", VK_NUMPAD1},     {"Numpad2", VK_NUMPAD2},
    {"Numpad3", VK_NUMPAD3},      {"Numpad4", VK_NUMPAD4},     {"Numpad5", VK_NUMPAD5},
    {"Numpad6", VK_NUMPAD6},      {"Numpad7", VK_NUMPAD7},     {"Numpad8", VK_NUMPAD8},
    {"Numpad9", VK_NUMPAD9},      {"NumpadAdd", VK_ADD},       {"NumpadSubtract", VK_SUBTRACT},
    {"NumpadMultiply", VK_MULTIPLY}, {"NumpadDivide", VK_DIVIDE}, {"NumpadDecimal", VK_DECIMAL},
};

UINT vk_for(const std::string& code) {
    for (const VkName& entry : kVkNames) {
        if (code == entry.name) {
            return entry.vk;
        }
    }
    // F1..F24
    if (code.size() >= 2 && code[0] == 'F') {
        const int number = std::atoi(code.c_str() + 1);
        if (number >= 1 && number <= 24) {
            return static_cast<UINT>(VK_F1 + number - 1);
        }
    }
    return 0;
}

struct Binding {
    int id = 0;
    ParsedHotkey keys;
    UINT vk = 0;         // matched by virtual key when non-zero...
    DWORD scan_code = 0; // ...otherwise by physical position
};

class WinHotkeyListener final : public HotkeyListener {
public:
    ~WinHotkeyListener() override { stop(); }

    bool start(const std::vector<HotkeyBinding>& bindings, std::function<void(int)> callback,
               std::string& error) override {
        stop();
        bindings_.clear();
        for (const HotkeyBinding& binding : bindings) {
            Binding b;
            b.id = binding.id;
            if (!parse_hotkey(binding.keys, b.keys)) {
                KC_WARN("hotkey \"%s\" has no key", binding.keys.c_str());
                continue;
            }
            if (hotkey_is_typing_key(b.keys.key)) {
                // -1 (unknown name) must stay "no scan code", not wrap to 0xFFFFFFFF.
                const int scan_code = hotkey_evdev_code(b.keys.key);
                if (scan_code > 0) {
                    b.scan_code = static_cast<DWORD>(scan_code);
                }
            } else {
                b.vk = vk_for(b.keys.key);
            }
            if (b.vk == 0 && b.scan_code == 0) {
                KC_WARN("hotkey \"%s\": unknown key", binding.keys.c_str());
                continue;
            }
            bindings_.push_back(b);
        }
        if (bindings_.empty()) {
            error = "No valid hotkey is configured.";
            return false;
        }

        callback_ = std::move(callback);
        std::memset(down_, 0, sizeof(down_));
        running_ = true;
        started_ = false;
        failed_ = false;
        thread_ = std::thread([this] { run(); });
        while (!started_ && !failed_) {
            Sleep(1);
        }
        if (failed_) {
            running_ = false;
            thread_.join();
            error = "Windows refused the keyboard hook.";
            return false;
        }
        return true;
    }

    void stop() override {
        if (!running_.exchange(false)) {
            return;
        }
        if (thread_id_ != 0) {
            PostThreadMessageW(thread_id_, WM_QUIT, 0, 0);
        }
        if (thread_.joinable()) {
            thread_.join();
        }
        thread_id_ = 0;
    }

private:
    void run() {
        thread_id_ = GetCurrentThreadId();
        MSG msg;
        PeekMessageW(&msg, nullptr, WM_USER, WM_USER, PM_NOREMOVE);  // create the message queue

        {
            std::lock_guard<std::mutex> lock(instance_mutex());
            instance() = this;
        }
        HHOOK hook = SetWindowsHookExW(WH_KEYBOARD_LL, &WinHotkeyListener::hook_proc,
                                       GetModuleHandleW(nullptr), 0);
        if (!hook) {
            std::lock_guard<std::mutex> lock(instance_mutex());
            instance() = nullptr;
            failed_ = true;
            return;
        }
        started_ = true;

        while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        UnhookWindowsHookEx(hook);
        std::lock_guard<std::mutex> lock(instance_mutex());
        instance() = nullptr;
    }

    static WinHotkeyListener*& instance() {
        static WinHotkeyListener* value = nullptr;
        return value;
    }
    static std::mutex& instance_mutex() {
        static std::mutex value;
        return value;
    }

    static bool pressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    static LRESULT CALLBACK hook_proc(int code, WPARAM wparam, LPARAM lparam) {
        if (code == HC_ACTION) {
            // The hook runs on the listener thread, the same thread that sets and clears
            // the instance pointer, so no lock is needed here.
            WinHotkeyListener* self = instance();
            if (self) {
                self->on_key(wparam, *reinterpret_cast<const KBDLLHOOKSTRUCT*>(lparam));
            }
        }
        return CallNextHookEx(nullptr, code, wparam, lparam);
    }

    void on_key(WPARAM message, const KBDLLHOOKSTRUCT& key) {
        const DWORD vk = key.vkCode & 0xFF;
        if (message == WM_KEYUP || message == WM_SYSKEYUP) {
            down_[vk] = false;
            return;
        }
        if (message != WM_KEYDOWN && message != WM_SYSKEYDOWN) {
            return;
        }
        if (down_[vk]) {
            return;  // auto-repeat
        }
        down_[vk] = true;

        const bool ctrl = pressed(VK_CONTROL);
        const bool shift = pressed(VK_SHIFT);
        const bool alt = pressed(VK_MENU);
        const bool meta = pressed(VK_LWIN) || pressed(VK_RWIN);
        const bool extended = (key.flags & LLKHF_EXTENDED) != 0;

        for (const Binding& b : bindings_) {
            const bool key_match = b.vk != 0 ? (b.vk == vk) : (!extended && b.scan_code == key.scanCode);
            if (key_match && b.keys.ctrl == ctrl && b.keys.shift == shift && b.keys.alt == alt &&
                b.keys.meta == meta) {
                if (callback_) {
                    callback_(b.id);
                }
                break;
            }
        }
    }

    std::vector<Binding> bindings_;
    std::function<void(int)> callback_;
    std::thread thread_;
    std::atomic<bool> running_{false};
    std::atomic<bool> started_{false};
    std::atomic<bool> failed_{false};
    std::atomic<DWORD> thread_id_{0};
    bool down_[256] = {};
};

}  // namespace

std::unique_ptr<HotkeyListener> create_hotkey_listener() {
    return std::make_unique<WinHotkeyListener>();
}

}  // namespace kc
