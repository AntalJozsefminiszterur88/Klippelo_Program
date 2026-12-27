// Linux global hotkeys: XInput2 raw key events on the root window. They are delivered no
// matter which X11 window has the focus, and nothing is grabbed, so the game still gets
// the key. On Wayland this only sees keys pressed in XWayland windows (most games); for
// native Wayland apps bind a desktop shortcut to the backend's /api/capture/save instead.
#include <poll.h>

#include <atomic>
#include <cerrno>
#include <cstring>
#include <functional>
#include <set>
#include <string>
#include <thread>
#include <vector>

#include "core/common.h"
#include "core/hotkey_names.h"
#include "core/platform.h"

// X11 headers last (macro pollution).
#include <X11/Xlib.h>
#include <X11/extensions/XInput2.h>

namespace kc {

namespace {

struct Binding {
    int id = 0;
    ParsedHotkey keys;
    int evdev = -1;
};

class X11HotkeyListener final : public HotkeyListener {
public:
    ~X11HotkeyListener() override { stop(); }

    bool start(const std::vector<HotkeyBinding>& bindings, std::function<void(int)> callback,
               std::string& error) override {
        stop();
        bindings_.clear();
        for (const HotkeyBinding& binding : bindings) {
            Binding b;
            b.id = binding.id;
            if (!parse_hotkey(binding.keys, b.keys)) {
                continue;
            }
            b.evdev = hotkey_evdev_code(b.keys.key);
            if (b.evdev < 0) {
                KC_WARN("hotkey \"%s\": unknown key", binding.keys.c_str());
                continue;
            }
            bindings_.push_back(b);
        }
        if (bindings_.empty()) {
            error = "No valid hotkey is configured.";
            return false;
        }

        display_ = XOpenDisplay(nullptr);
        if (!display_) {
            error = "No X11 display: global hotkeys need X11 or XWayland.";
            return false;
        }
        int event = 0;
        int first_error = 0;
        if (!XQueryExtension(display_, "XInputExtension", &xi_opcode_, &event, &first_error)) {
            error = "The X server has no XInput extension.";
            XCloseDisplay(display_);
            display_ = nullptr;
            return false;
        }
        // 2.1, not 2.0: only 2.1+ clients keep receiving raw events while another client
        // (a game, a menu) holds a keyboard grab.
        int major = 2;
        int minor = 1;
        if (XIQueryVersion(display_, &major, &minor) != 0) {  // 0 == Success
            error = "XInput 2 is not available.";
            XCloseDisplay(display_);
            display_ = nullptr;
            return false;
        }

        unsigned char mask_bits[XIMaskLen(XI_LASTEVENT)];
        std::memset(mask_bits, 0, sizeof(mask_bits));
        XISetMask(mask_bits, XI_RawKeyPress);
        XISetMask(mask_bits, XI_RawKeyRelease);
        XIEventMask mask;
        mask.deviceid = XIAllMasterDevices;
        mask.mask_len = sizeof(mask_bits);
        mask.mask = mask_bits;
        XISelectEvents(display_, DefaultRootWindow(display_), &mask, 1);
        XFlush(display_);

        callback_ = std::move(callback);
        running_ = true;
        thread_ = std::thread([this] { run(); });
        return true;
    }

    void stop() override {
        running_ = false;
        if (thread_.joinable()) {
            thread_.join();
        }
        if (display_) {
            XCloseDisplay(display_);
            display_ = nullptr;
        }
    }

private:
    bool down(int a, int b) const { return pressed_.count(a) != 0 || pressed_.count(b) != 0; }

    void run() {
        pollfd fd{};
        fd.fd = ConnectionNumber(display_);
        fd.events = POLLIN;

        while (running_) {
            if (XPending(display_) == 0) {
                const int ready = poll(&fd, 1, 200);
                if (ready < 0 && errno != EINTR) {
                    break;
                }
                if (ready > 0 && (fd.revents & (POLLHUP | POLLERR))) {
                    KC_WARN("hotkeys: the X connection closed");
                    break;
                }
                continue;
            }

            XEvent event;
            XNextEvent(display_, &event);
            if (event.xcookie.type != GenericEvent || event.xcookie.extension != xi_opcode_ ||
                !XGetEventData(display_, &event.xcookie)) {
                continue;
            }
            const int type = event.xcookie.evtype;
            if (type == XI_RawKeyPress || type == XI_RawKeyRelease) {
                const XIRawEvent* raw = static_cast<const XIRawEvent*>(event.xcookie.data);
                const int evdev = raw->detail - 8;  // X keycodes are evdev codes + 8
                if (type == XI_RawKeyRelease) {
                    pressed_.erase(evdev);
                } else if (pressed_.insert(evdev).second) {  // ignore auto-repeat
                    on_press(evdev);
                }
            }
            XFreeEventData(display_, &event.xcookie);
        }
    }

    void on_press(int evdev) {
        const bool ctrl = down(29, 97);
        const bool shift = down(42, 54);
        const bool alt = down(56, 100);
        const bool meta = down(125, 126);
        for (const Binding& b : bindings_) {
            if (b.evdev == evdev && b.keys.ctrl == ctrl && b.keys.shift == shift && b.keys.alt == alt &&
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
    Display* display_ = nullptr;
    int xi_opcode_ = 0;
    std::set<int> pressed_;
};

}  // namespace

std::unique_ptr<HotkeyListener> create_hotkey_listener() {
    return std::make_unique<X11HotkeyListener>();
}

}  // namespace kc
