// Fallback screen capture for X11: XShm copies the root window, the CPU converts it.
// Used when KMS capture is unavailable (helper permission not granted, exotic driver).
// It costs more CPU and can tear, but it needs no privileges at all.
#include <sys/ipc.h>
#include <sys/shm.h>

#include <algorithm>
#include <cmath>
#include <cstring>
#include <string>
#include <vector>

extern "C" {
#include <libswscale/swscale.h>
}

#include "core/common.h"
#include "linux/linux_common.h"

// X11 headers last (macro pollution).
#include <X11/Xlib.h>
#include <X11/Xutil.h>
#include <X11/extensions/XShm.h>
#include <X11/extensions/Xfixes.h>
#include <X11/extensions/Xrandr.h>

namespace kc::lnx {

namespace {

struct Region {
    int x = 0;
    int y = 0;
    int w = 0;
    int h = 0;
    std::string name;
};

class X11Capture final : public VideoCapture {
public:
    ~X11Capture() override {
        if (sws_) {
            sws_freeContext(sws_);
        }
        if (display_) {
            if (image_) {
                XShmDetach(display_, &shm_);
                image_->data = nullptr;  // the pixels live in the shm segment, not in Xlib's heap
                XDestroyImage(image_);
            }
            if (shm_.shmaddr && shm_.shmaddr != reinterpret_cast<char*>(-1)) {
                shmdt(shm_.shmaddr);
            }
            XCloseDisplay(display_);
        }
    }

    bool open(const VideoConfig& config, std::string& error) override {
        draw_cursor_ = config.draw_cursor;
        display_ = XOpenDisplay(nullptr);
        if (!display_) {
            error = "no X11 display (pure Wayland session?)";
            return false;
        }
        if (!XShmQueryExtension(display_)) {
            error = "the X server has no shared memory extension";
            return false;
        }
        root_ = DefaultRootWindow(display_);

        if (!choose_region(config.monitor)) {
            error = "no monitor found through XRandR";
            return false;
        }

        const int screen = DefaultScreen(display_);
        image_ = XShmCreateImage(display_, DefaultVisual(display_, screen),
                                 static_cast<unsigned>(DefaultDepth(display_, screen)), ZPixmap, nullptr,
                                 &shm_, static_cast<unsigned>(region_.w), static_cast<unsigned>(region_.h));
        if (!image_ || image_->bits_per_pixel != 32) {
            error = "unsupported X11 pixel format";
            return false;
        }
        shm_.shmid = shmget(IPC_PRIVATE, static_cast<size_t>(image_->bytes_per_line) * image_->height,
                            IPC_CREAT | 0600);
        if (shm_.shmid < 0) {
            error = "cannot allocate shared memory";
            return false;
        }
        shm_.shmaddr = static_cast<char*>(shmat(shm_.shmid, nullptr, 0));
        shm_.readOnly = False;
        if (shm_.shmaddr == reinterpret_cast<char*>(-1)) {
            shmctl(shm_.shmid, IPC_RMID, nullptr);
            error = "cannot map shared memory";
            return false;
        }
        image_->data = shm_.shmaddr;
        const Bool attached = XShmAttach(display_, &shm_);
        XSync(display_, False);
        shmctl(shm_.shmid, IPC_RMID, nullptr);  // freed automatically once both sides detach
        // XShmAttach only queues the request, so its return value proves nothing: grab one
        // real frame. A refused segment (remote X, a container without shared IPC) must fail
        // here instead of in every later grab().
        if (!attached || !XShmGetImage(display_, root_, image_, region_.x, region_.y, AllPlanes)) {
            error = "the X server refused the shared memory segment";
            return false;
        }

        int fixes_event = 0;
        int fixes_error = 0;
        have_xfixes_ = XFixesQueryExtension(display_, &fixes_event, &fixes_error) != 0;

        out_w_ = region_.w;
        out_h_ = region_.h;
        if (config.max_height > 0 && region_.h > config.max_height) {
            out_h_ = config.max_height;
            out_w_ = static_cast<int>(std::lround(static_cast<double>(region_.w) * out_h_ / region_.h));
        }
        out_w_ = std::max(2, out_w_ & ~1);
        out_h_ = std::max(2, out_h_ & ~1);

        sws_ = sws_getContext(region_.w, region_.h, AV_PIX_FMT_BGR0, out_w_, out_h_, AV_PIX_FMT_NV12,
                              SWS_FAST_BILINEAR, nullptr, nullptr, nullptr);
        if (!sws_) {
            error = "cannot create the colour converter";
            return false;
        }
        const int* bt709 = sws_getCoefficients(SWS_CS_ITU709);
        sws_setColorspaceDetails(sws_, bt709, 1, bt709, 0, 0, 1 << 16, 1 << 16);

        XWindowAttributes attrs;
        if (XGetWindowAttributes(display_, root_, &attrs)) {
            root_w_ = attrs.width;
            root_h_ = attrs.height;
        }
        KC_INFO("x11: monitor %s, %dx%d+%d+%d -> %dx%d", region_.name.c_str(), region_.w, region_.h,
                region_.x, region_.y, out_w_, out_h_);
        return true;
    }

    int width() const override { return out_w_; }
    int height() const override { return out_h_; }
    std::string backend_name() const override { return "x11"; }

    GrabResult grab(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) override {
        // A resolution change moves or resizes the monitors: start over.
        if (++frame_counter_ % 120 == 0) {
            XWindowAttributes attrs;
            if (XGetWindowAttributes(display_, root_, &attrs) &&
                (attrs.width != root_w_ || attrs.height != root_h_)) {
                return GrabResult::Lost;
            }
        }

        if (!XShmGetImage(display_, root_, image_, region_.x, region_.y, AllPlanes)) {
            return GrabResult::Lost;
        }
        if (draw_cursor_ && have_xfixes_) {
            blend_cursor();
        }

        const uint8_t* src_planes[4] = {reinterpret_cast<const uint8_t*>(image_->data), nullptr, nullptr,
                                        nullptr};
        const int src_strides[4] = {image_->bytes_per_line, 0, 0, 0};
        uint8_t* dst_planes[4] = {y, uv, nullptr, nullptr};
        const int dst_strides[4] = {y_stride, uv_stride, 0, 0};
        sws_scale(sws_, src_planes, src_strides, 0, region_.h, dst_planes, dst_strides);
        return GrabResult::Ok;
    }

private:
    bool choose_region(const std::string& wanted) {
        int count = 0;
        XRRMonitorInfo* monitors = XRRGetMonitors(display_, root_, True, &count);
        if (!monitors || count <= 0) {
            if (monitors) {
                XRRFreeMonitors(monitors);
            }
            // No RandR: capture the whole root window.
            XWindowAttributes attrs;
            if (!XGetWindowAttributes(display_, root_, &attrs)) {
                return false;
            }
            region_.x = 0;
            region_.y = 0;
            region_.w = attrs.width;
            region_.h = attrs.height;
            region_.name = "screen";
            return region_.w > 0 && region_.h > 0;
        }

        // The configured id is a DRM connector name; RandR names often differ slightly
        // ("HDMI-1" vs "HDMI-A-1"), so also try the preferred mode size of that connector.
        std::string wanted_mode;
        for (const MonitorInfo& info : list_drm_monitors()) {
            if (info.id == wanted) {
                wanted_mode = info.mode;
            }
        }

        int chosen = -1;
        int primary = -1;
        int by_mode = -1;
        for (int i = 0; i < count; ++i) {
            char* atom_name = XGetAtomName(display_, monitors[i].name);
            const std::string name = atom_name ? atom_name : "";
            if (atom_name) {
                XFree(atom_name);
            }
            if (!wanted.empty() && name == wanted) {
                chosen = i;
            }
            if (monitors[i].primary && primary < 0) {
                primary = i;
            }
            const std::string mode = std::to_string(monitors[i].width) + "x" + std::to_string(monitors[i].height);
            if (!wanted_mode.empty() && mode == wanted_mode && by_mode < 0) {
                by_mode = i;
            }
        }
        if (chosen < 0) {
            chosen = (!wanted.empty() && by_mode >= 0) ? by_mode : (primary >= 0 ? primary : 0);
        }

        char* atom_name = XGetAtomName(display_, monitors[chosen].name);
        region_.name = atom_name ? atom_name : "monitor";
        if (atom_name) {
            XFree(atom_name);
        }
        region_.x = monitors[chosen].x;
        region_.y = monitors[chosen].y;
        region_.w = monitors[chosen].width;
        region_.h = monitors[chosen].height;
        XRRFreeMonitors(monitors);
        return region_.w > 0 && region_.h > 0;
    }

    void blend_cursor() {
        XFixesCursorImage* cursor = XFixesGetCursorImage(display_);
        if (!cursor) {
            return;
        }
        const int left = cursor->x - cursor->xhot - region_.x;
        const int top = cursor->y - cursor->yhot - region_.y;
        for (int row = 0; row < cursor->height; ++row) {
            const int dy = top + row;
            if (dy < 0 || dy >= region_.h) {
                continue;
            }
            uint8_t* line = reinterpret_cast<uint8_t*>(image_->data) +
                            static_cast<size_t>(dy) * image_->bytes_per_line;
            for (int col = 0; col < cursor->width; ++col) {
                const int dx = left + col;
                if (dx < 0 || dx >= region_.w) {
                    continue;
                }
                // Premultiplied ARGB stored in unsigned longs.
                const unsigned pixel = static_cast<unsigned>(
                    cursor->pixels[static_cast<size_t>(row) * cursor->width + col] & 0xffffffffUL);
                const unsigned a = (pixel >> 24) & 0xff;
                if (a == 0) {
                    continue;
                }
                uint8_t* px = line + static_cast<size_t>(dx) * 4;
                const unsigned inv = 255 - a;
                px[0] = static_cast<uint8_t>(std::min(255u, (pixel & 0xff) + px[0] * inv / 255));
                px[1] = static_cast<uint8_t>(std::min(255u, ((pixel >> 8) & 0xff) + px[1] * inv / 255));
                px[2] = static_cast<uint8_t>(std::min(255u, ((pixel >> 16) & 0xff) + px[2] * inv / 255));
            }
        }
        XFree(cursor);
    }

    Display* display_ = nullptr;
    Window root_ = 0;
    XImage* image_ = nullptr;
    XShmSegmentInfo shm_{};
    SwsContext* sws_ = nullptr;
    Region region_;
    bool draw_cursor_ = true;
    bool have_xfixes_ = false;
    int out_w_ = 0;
    int out_h_ = 0;
    int root_w_ = 0;
    int root_h_ = 0;
    unsigned frame_counter_ = 0;
};

}  // namespace

std::unique_ptr<VideoCapture> create_x11_capture() {
    return std::make_unique<X11Capture>();
}

}  // namespace kc::lnx
