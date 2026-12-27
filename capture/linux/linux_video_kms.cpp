// Linux screen capture through KMS: the framebuffer that is being scanned out is imported
// as a DMA-BUF into EGL, converted to NV12 by a small GLES shader (scaling included) and
// only the NV12 result is read back. Nothing is copied through X11, so there is no
// XShm-style flicker or tearing fix-up, and it works on X11 and on Wayland alike.
//
// Reading the framebuffer needs CAP_SYS_ADMIN, which lives in klipper-kms-helper.
#include <fcntl.h>
#include <signal.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <sys/wait.h>
#include <unistd.h>

#include <algorithm>
#include <cerrno>
#include <cmath>
#include <cstring>
#include <string>
#include <vector>

#include "core/common.h"
#include "linux/kms_protocol.h"
#include "linux/linux_common.h"

// X11/EGL headers come last: Xlib defines macros (None, Bool, Status...) that must not
// leak into the headers above.
#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES3/gl3.h>
#include <X11/Xlib.h>

#ifndef EGL_OPENGL_ES3_BIT
#define EGL_OPENGL_ES3_BIT 0x00000040
#endif

#ifndef EGL_LINUX_DMA_BUF_EXT
#define EGL_LINUX_DMA_BUF_EXT 0x3270
#define EGL_LINUX_DRM_FOURCC_EXT 0x3271
#define EGL_DMA_BUF_PLANE0_FD_EXT 0x3272
#define EGL_DMA_BUF_PLANE0_OFFSET_EXT 0x3273
#define EGL_DMA_BUF_PLANE0_PITCH_EXT 0x3274
#define EGL_DMA_BUF_PLANE1_FD_EXT 0x3275
#define EGL_DMA_BUF_PLANE1_OFFSET_EXT 0x3276
#define EGL_DMA_BUF_PLANE1_PITCH_EXT 0x3277
#define EGL_DMA_BUF_PLANE2_FD_EXT 0x3278
#define EGL_DMA_BUF_PLANE2_OFFSET_EXT 0x3279
#define EGL_DMA_BUF_PLANE2_PITCH_EXT 0x327A
#endif
#ifndef EGL_DMA_BUF_PLANE3_FD_EXT
#define EGL_DMA_BUF_PLANE3_FD_EXT 0x3440
#define EGL_DMA_BUF_PLANE3_OFFSET_EXT 0x3441
#define EGL_DMA_BUF_PLANE3_PITCH_EXT 0x3442
#define EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT 0x3443
#define EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT 0x3444
#define EGL_DMA_BUF_PLANE1_MODIFIER_LO_EXT 0x3445
#define EGL_DMA_BUF_PLANE1_MODIFIER_HI_EXT 0x3446
#define EGL_DMA_BUF_PLANE2_MODIFIER_LO_EXT 0x3447
#define EGL_DMA_BUF_PLANE2_MODIFIER_HI_EXT 0x3448
#define EGL_DMA_BUF_PLANE3_MODIFIER_LO_EXT 0x3449
#define EGL_DMA_BUF_PLANE3_MODIFIER_HI_EXT 0x344A
#endif
#ifndef EGL_PLATFORM_SURFACELESS_MESA
#define EGL_PLATFORM_SURFACELESS_MESA 0x31DD
#endif
#ifndef GL_TEXTURE_EXTERNAL_OES
#define GL_TEXTURE_EXTERNAL_OES 0x8D65
#endif

namespace kc::lnx {

namespace {

constexpr uint64_t kModifierInvalid = 0x00ffffffffffffffULL;
constexpr int kMaxFds = KMS_MAX_PLANES * KMS_MAX_FB_PLANES;

using CreateImageFn = void* (*)(EGLDisplay, EGLContext, EGLenum, EGLClientBuffer, const EGLint*);
using DestroyImageFn = EGLBoolean (*)(EGLDisplay, void*);
using ImageTargetFn = void (*)(GLenum, void*);

const char* kVertexShader =
    "attribute vec2 a_pos;\n"
    "uniform vec4 u_src;\n"
    "uniform vec4 u_dst;\n"
    "varying vec2 v_uv;\n"
    "void main() {\n"
    "  vec2 t = a_pos * 0.5 + 0.5;\n"
    "  v_uv = u_src.xy + t * u_src.zw;\n"
    "  gl_Position = vec4(u_dst.xy + t * u_dst.zw, 0.0, 1.0);\n"
    "}\n";

// u_overlay = 0: opaque screen content. u_overlay = 1: premultiplied-alpha cursor.
// u_chroma = 0 writes Y to the red channel, 1 writes Cb/Cr to red/green. BT.709 limited.
const char* kFragmentBody =
    "#ifdef GL_FRAGMENT_PRECISION_HIGH\n"
    "precision highp float;\n"
    "#else\n"
    "precision mediump float;\n"
    "#endif\n"
    "varying vec2 v_uv;\n"
    "uniform float u_overlay;\n"
    "uniform float u_chroma;\n"
    "void main() {\n"
    "  vec4 c = texture2D(u_tex, v_uv);\n"
    "  float a = mix(1.0, c.a, u_overlay);\n"
    "  float y = dot(c.rgb, vec3(0.1826, 0.6142, 0.0620)) + (16.0 / 255.0) * a;\n"
    "  float cb = dot(c.rgb, vec3(-0.1006, -0.3386, 0.4392)) + (128.0 / 255.0) * a;\n"
    "  float cr = dot(c.rgb, vec3(0.4392, -0.3989, -0.0403)) + (128.0 / 255.0) * a;\n"
    "  gl_FragColor = mix(vec4(y, 0.0, 0.0, a), vec4(cb, cr, 0.0, a), u_chroma);\n"
    "}\n";

struct Program {
    GLuint id = 0;
    GLint src = -1;
    GLint dst = -1;
    GLint overlay = -1;
    GLint chroma = -1;
    GLint tex = -1;
};

GLuint compile(GLenum type, const std::string& source, std::string& log) {
    const GLuint shader = glCreateShader(type);
    const char* text = source.c_str();
    glShaderSource(shader, 1, &text, nullptr);
    glCompileShader(shader);
    GLint ok = GL_FALSE;
    glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
    if (!ok) {
        char buffer[512] = {0};
        glGetShaderInfoLog(shader, sizeof(buffer), nullptr, buffer);
        log = buffer;
        glDeleteShader(shader);
        return 0;
    }
    return shader;
}

bool build_program(bool external, Program& out, std::string& log) {
    const std::string fragment =
        std::string(external ? "#extension GL_OES_EGL_image_external : require\n"
                               "uniform lowp samplerExternalOES u_tex;\n"
                             : "uniform lowp sampler2D u_tex;\n") +
        kFragmentBody;
    const GLuint vs = compile(GL_VERTEX_SHADER, kVertexShader, log);
    if (!vs) {
        return false;
    }
    const GLuint fs = compile(GL_FRAGMENT_SHADER, fragment, log);
    if (!fs) {
        glDeleteShader(vs);
        return false;
    }
    const GLuint program = glCreateProgram();
    glAttachShader(program, vs);
    glAttachShader(program, fs);
    glBindAttribLocation(program, 0, "a_pos");
    glLinkProgram(program);
    glDeleteShader(vs);
    glDeleteShader(fs);
    GLint ok = GL_FALSE;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (!ok) {
        char buffer[512] = {0};
        glGetProgramInfoLog(program, sizeof(buffer), nullptr, buffer);
        log = buffer;
        glDeleteProgram(program);
        return false;
    }
    out.id = program;
    out.src = glGetUniformLocation(program, "u_src");
    out.dst = glGetUniformLocation(program, "u_dst");
    out.overlay = glGetUniformLocation(program, "u_overlay");
    out.chroma = glGetUniformLocation(program, "u_chroma");
    out.tex = glGetUniformLocation(program, "u_tex");
    return true;
}

bool has_extension(const char* list, const char* name) {
    if (!list) {
        return false;
    }
    const size_t length = std::strlen(name);
    for (const char* p = list; (p = std::strstr(p, name)) != nullptr; p += length) {
        const bool starts = p == list || p[-1] == ' ';
        const bool ends = p[length] == ' ' || p[length] == '\0';
        if (starts && ends) {
            return true;
        }
    }
    return false;
}

class KmsCapture final : public VideoCapture {
public:
    explicit KmsCapture(std::string helper_path) : helper_path_(std::move(helper_path)) {}

    ~KmsCapture() override {
        destroy_gl();
        stop_helper();
    }

    bool open(const VideoConfig& config, std::string& error) override {
        draw_cursor_ = config.draw_cursor;
        wanted_monitor_ = config.monitor;

        if (!start_helper(error)) {
            return false;
        }

        kms_response resp{};
        int fds[kMaxFds];
        int fd_count = 0;
        if (!request(resp, fds, fd_count, error)) {
            return false;
        }
        close_fds(fds, fd_count);
        if (resp.status != 0) {
            error = resp.message[0] ? resp.message : "the KMS helper reported an error";
            return false;
        }

        const kms_plane_info* target = pick_target(resp);
        if (!target) {
            error = "no monitor plane found";
            return false;
        }
        target_crtc_ = target->crtc_id;
        connector_name_ = target->connector[0] ? target->connector : "?";
        const int src_w = static_cast<int>(target->crtc_w ? target->crtc_w : target->src_w);
        const int src_h = static_cast<int>(target->crtc_h ? target->crtc_h : target->src_h);
        if (src_w <= 0 || src_h <= 0) {
            error = "the monitor reports an empty mode";
            return false;
        }
        crtc_w_ = src_w;
        crtc_h_ = src_h;

        out_w_ = src_w;
        out_h_ = src_h;
        if (config.max_height > 0 && src_h > config.max_height) {
            out_h_ = config.max_height;
            out_w_ = static_cast<int>(std::lround(static_cast<double>(src_w) * out_h_ / src_h));
        }
        out_w_ = std::max(2, out_w_ & ~1);
        out_h_ = std::max(2, out_h_ & ~1);

        if (!init_gl(error)) {
            return false;
        }

        // Prove the whole path with one real frame, so that a driver that cannot import
        // the screen buffer makes open() fail and the next capture method gets its turn.
        std::vector<uint8_t> test_y(static_cast<size_t>(out_w_) * out_h_);
        std::vector<uint8_t> test_uv(static_cast<size_t>(out_w_) * (out_h_ / 2));
        if (grab(test_y.data(), out_w_, test_uv.data(), out_w_) != GrabResult::Ok) {
            error = "the graphics driver refused the screen buffer (DMA-BUF import failed)";
            return false;
        }
        failed_frames_ = 0;
        empty_frames_ = 0;

        KC_INFO("kms: monitor %s, %dx%d -> %dx%d", connector_name_.c_str(), src_w, src_h, out_w_, out_h_);
        return true;
    }

    int width() const override { return out_w_; }
    int height() const override { return out_h_; }
    std::string backend_name() const override { return "kms"; }

    GrabResult grab(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) override {
        kms_response resp{};
        int fds[kMaxFds];
        int fd_count = 0;
        std::string error;
        if (!request(resp, fds, fd_count, error)) {
            KC_WARN("kms: %s", error.c_str());
            return GrabResult::Lost;
        }
        if (resp.status != 0) {
            close_fds(fds, fd_count);
            // Typical while the display is off or during a mode switch.
            return ++empty_frames_ > 180 ? GrabResult::Lost : GrabResult::NoSignal;
        }

        const kms_plane_info* target = nullptr;
        const kms_plane_info* cursor = nullptr;
        int target_fd = 0;
        int cursor_fd = 0;
        int fd_index = 0;
        for (uint32_t i = 0; i < resp.num_planes && i < KMS_MAX_PLANES; ++i) {
            const kms_plane_info& plane = resp.planes[i];
            if (plane.crtc_id == target_crtc_) {
                if (plane.flags & KMS_PLANE_FLAG_CURSOR) {
                    cursor = &plane;
                    cursor_fd = fd_index;
                } else if (!target) {
                    target = &plane;
                    target_fd = fd_index;
                }
            }
            fd_index += static_cast<int>(plane.num_fds);
        }
        if (!target || fd_index > fd_count) {
            close_fds(fds, fd_count);
            return ++empty_frames_ > 180 ? GrabResult::Lost : GrabResult::NoSignal;
        }

        const int now_w = static_cast<int>(target->crtc_w ? target->crtc_w : target->src_w);
        const int now_h = static_cast<int>(target->crtc_h ? target->crtc_h : target->src_h);
        if (now_w != crtc_w_ || now_h != crtc_h_) {
            close_fds(fds, fd_count);
            KC_INFO("kms: display mode changed to %dx%d", now_w, now_h);
            return GrabResult::Lost;
        }
        empty_frames_ = 0;

        const bool ok = render(*target, fds + target_fd, cursor, cursor ? fds + cursor_fd : nullptr, y,
                               y_stride, uv, uv_stride);
        close_fds(fds, fd_count);
        if (!ok) {
            return ++failed_frames_ > 30 ? GrabResult::Lost : GrabResult::NoSignal;
        }
        failed_frames_ = 0;
        return GrabResult::Ok;
    }

private:
    // ------------------------------------------------------------- helper process
    bool start_helper(std::string& error) {
        if (access(helper_path_.c_str(), X_OK) != 0) {
            error = "klipper-kms-helper not found at " + helper_path_;
            return false;
        }
        int sv[2];
        if (socketpair(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0, sv) != 0) {
            error = std::string("socketpair failed: ") + std::strerror(errno);
            return false;
        }
        const std::string fd_text = std::to_string(sv[1]);

        const pid_t pid = fork();
        if (pid < 0) {
            error = std::string("fork failed: ") + std::strerror(errno);
            close(sv[0]);
            close(sv[1]);
            return false;
        }
        if (pid == 0) {
            // Child: only async-signal-safe calls from here on.
            fcntl(sv[1], F_SETFD, 0);  // keep the socket across exec
            execl(helper_path_.c_str(), helper_path_.c_str(), fd_text.c_str(), static_cast<char*>(nullptr));
            _exit(127);
        }

        close(sv[1]);
        socket_ = sv[0];
        helper_pid_ = pid;

        timeval timeout{};
        timeout.tv_sec = 2;
        setsockopt(socket_, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof(timeout));
        setsockopt(socket_, SOL_SOCKET, SO_SNDTIMEO, &timeout, sizeof(timeout));
        return true;
    }

    void stop_helper() {
        if (socket_ >= 0) {
            close(socket_);  // the helper exits when its socket closes
            socket_ = -1;
        }
        if (helper_pid_ > 0) {
            for (int i = 0; i < 50; ++i) {
                if (waitpid(helper_pid_, nullptr, WNOHANG) != 0) {
                    helper_pid_ = -1;
                    break;
                }
                usleep(10000);
            }
            if (helper_pid_ > 0) {
                kill(helper_pid_, SIGKILL);
                waitpid(helper_pid_, nullptr, 0);
                helper_pid_ = -1;
            }
        }
    }

    bool request(kms_response& resp, int* fds, int& fd_count, std::string& error) {
        fd_count = 0;
        kms_request req{};
        req.version = KMS_PROTOCOL_VERSION;
        req.type = KMS_REQUEST_GET_FRAME;
        if (send(socket_, &req, sizeof(req), MSG_NOSIGNAL) != static_cast<ssize_t>(sizeof(req))) {
            error = std::string("the KMS helper is gone: ") + std::strerror(errno);
            return false;
        }

        iovec iov{};
        iov.iov_base = &resp;
        iov.iov_len = sizeof(resp);
        alignas(cmsghdr) char control[CMSG_SPACE(sizeof(int) * kMaxFds)];
        msghdr msg{};
        msg.msg_iov = &iov;
        msg.msg_iovlen = 1;
        msg.msg_control = control;
        msg.msg_controllen = sizeof(control);

        ssize_t n;
        do {
            n = recvmsg(socket_, &msg, MSG_CMSG_CLOEXEC);
        } while (n < 0 && errno == EINTR);

        for (cmsghdr* cmsg = CMSG_FIRSTHDR(&msg); n >= 0 && cmsg != nullptr; cmsg = CMSG_NXTHDR(&msg, cmsg)) {
            if (cmsg->cmsg_level == SOL_SOCKET && cmsg->cmsg_type == SCM_RIGHTS) {
                const int count = static_cast<int>((cmsg->cmsg_len - CMSG_LEN(0)) / sizeof(int));
                for (int i = 0; i < count; ++i) {
                    int fd = -1;
                    std::memcpy(&fd, CMSG_DATA(cmsg) + i * sizeof(int), sizeof(int));
                    if (fd_count < kMaxFds) {
                        fds[fd_count++] = fd;
                    } else {
                        close(fd);
                    }
                }
            }
        }

        if (n != static_cast<ssize_t>(sizeof(resp)) || resp.version != KMS_PROTOCOL_VERSION) {
            close_fds(fds, fd_count);
            fd_count = 0;
            error = n == 0   ? "the KMS helper exited (is it executable and does it have cap_sys_admin?)"
                    : n < 0 ? std::string("no answer from the KMS helper: ") + std::strerror(errno)
                            : "unexpected answer from the KMS helper (version mismatch?)";
            return false;
        }
        resp.message[sizeof(resp.message) - 1] = '\0';
        for (kms_plane_info& plane : resp.planes) {
            plane.connector[sizeof(plane.connector) - 1] = '\0';
            if (plane.num_fds > KMS_MAX_FB_PLANES) {
                plane.num_fds = KMS_MAX_FB_PLANES;
            }
        }
        if (resp.num_planes > KMS_MAX_PLANES) {
            resp.num_planes = KMS_MAX_PLANES;
        }
        return true;
    }

    static void close_fds(int* fds, int count) {
        for (int i = 0; i < count; ++i) {
            if (fds[i] >= 0) {
                close(fds[i]);
                fds[i] = -1;
            }
        }
    }

    const kms_plane_info* pick_target(const kms_response& resp) const {
        const kms_plane_info* first = nullptr;
        for (uint32_t i = 0; i < resp.num_planes; ++i) {
            const kms_plane_info& plane = resp.planes[i];
            if (plane.flags & KMS_PLANE_FLAG_CURSOR) {
                continue;
            }
            if (!first) {
                first = &plane;
            }
            if (!wanted_monitor_.empty() && wanted_monitor_ == plane.connector) {
                return &plane;
            }
        }
        if (!wanted_monitor_.empty() && first) {
            KC_WARN("kms: monitor %s not found, using %s", wanted_monitor_.c_str(),
                    first->connector[0] ? first->connector : "the first one");
        }
        return first;
    }

    // ------------------------------------------------------------------- EGL/GL
    bool init_gl(std::string& error) {
        // An X11 connection gives the most compatible EGL display (NVIDIA included);
        // without X (pure Wayland/TTY) fall back to Mesa's surfaceless platform.
        x_display_ = XOpenDisplay(nullptr);
        if (x_display_) {
            display_ = eglGetDisplay(reinterpret_cast<EGLNativeDisplayType>(x_display_));
        }
        if (display_ == EGL_NO_DISPLAY) {
            const char* client = eglQueryString(EGL_NO_DISPLAY, EGL_EXTENSIONS);
            if (has_extension(client, "EGL_MESA_platform_surfaceless")) {
                using GetPlatformDisplayFn = EGLDisplay (*)(EGLenum, void*, const EGLint*);
                auto get_platform_display =
                    reinterpret_cast<GetPlatformDisplayFn>(eglGetProcAddress("eglGetPlatformDisplayEXT"));
                if (get_platform_display) {
                    display_ = get_platform_display(EGL_PLATFORM_SURFACELESS_MESA,
                                                    reinterpret_cast<void*>(EGL_DEFAULT_DISPLAY), nullptr);
                }
            }
        }
        if (display_ == EGL_NO_DISPLAY) {
            display_ = eglGetDisplay(EGL_DEFAULT_DISPLAY);
        }
        if (display_ == EGL_NO_DISPLAY || !eglInitialize(display_, nullptr, nullptr)) {
            error = "EGL is not available";
            display_ = EGL_NO_DISPLAY;
            return false;
        }
        egl_initialized_ = true;

        const char* extensions = eglQueryString(display_, EGL_EXTENSIONS);
        if (!has_extension(extensions, "EGL_EXT_image_dma_buf_import")) {
            error = "the graphics driver cannot import DMA-BUF images (EGL_EXT_image_dma_buf_import)";
            return false;
        }
        have_modifiers_ = has_extension(extensions, "EGL_EXT_image_dma_buf_import_modifiers");

        create_image_ = reinterpret_cast<CreateImageFn>(eglGetProcAddress("eglCreateImageKHR"));
        destroy_image_ = reinterpret_cast<DestroyImageFn>(eglGetProcAddress("eglDestroyImageKHR"));
        image_target_ = reinterpret_cast<ImageTargetFn>(eglGetProcAddress("glEGLImageTargetTexture2DOES"));
        if (!create_image_ || !destroy_image_ || !image_target_) {
            error = "EGL image functions are missing";
            return false;
        }

        if (!eglBindAPI(EGL_OPENGL_ES_API)) {
            error = "OpenGL ES is not available";
            return false;
        }

        const EGLint with_pbuffer[] = {EGL_SURFACE_TYPE, EGL_PBUFFER_BIT, EGL_RENDERABLE_TYPE,
                                       EGL_OPENGL_ES3_BIT, EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8,
                                       EGL_BLUE_SIZE, 8, EGL_NONE};
        const EGLint any_surface[] = {EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT, EGL_NONE};
        EGLConfig egl_config = nullptr;
        EGLint count = 0;
        bool pbuffer = eglChooseConfig(display_, with_pbuffer, &egl_config, 1, &count) && count > 0;
        if (!pbuffer &&
            !(eglChooseConfig(display_, any_surface, &egl_config, 1, &count) && count > 0)) {
            error = "no OpenGL ES 3 configuration";
            return false;
        }

        const EGLint context_attribs[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
        context_ = eglCreateContext(display_, egl_config, EGL_NO_CONTEXT, context_attribs);
        if (context_ == EGL_NO_CONTEXT) {
            error = "cannot create an OpenGL ES 3 context";
            return false;
        }
        if (pbuffer) {
            const EGLint surface_attribs[] = {EGL_WIDTH, 16, EGL_HEIGHT, 16, EGL_NONE};
            surface_ = eglCreatePbufferSurface(display_, egl_config, surface_attribs);
        }
        if (!eglMakeCurrent(display_, surface_, surface_, context_)) {
            // Surfaceless context (EGL_KHR_surfaceless_context).
            if (!eglMakeCurrent(display_, EGL_NO_SURFACE, EGL_NO_SURFACE, context_)) {
                error = "cannot activate the OpenGL ES context";
                return false;
            }
        }
        context_current_ = true;

        std::string log;
        if (!build_program(false, program_2d_, log)) {
            error = "shader build failed: " + log;
            return false;
        }
        const char* gl_extensions = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        if (has_extension(gl_extensions, "GL_OES_EGL_image_external")) {
            std::string ignored;
            build_program(true, program_external_, ignored);
        }

        static const GLfloat quad[] = {-1.f, -1.f, 1.f, -1.f, -1.f, 1.f, 1.f, 1.f};
        glGenBuffers(1, &quad_buffer_);
        glBindBuffer(GL_ARRAY_BUFFER, quad_buffer_);
        glBufferData(GL_ARRAY_BUFFER, sizeof(quad), quad, GL_STATIC_DRAW);
        glEnableVertexAttribArray(0);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 0, nullptr);

        if (!create_target(GL_R8, out_w_, out_h_, y_texture_, y_fbo_) ||
            !create_target(GL_RG8, out_w_ / 2, out_h_ / 2, uv_texture_, uv_fbo_)) {
            error = "cannot create the NV12 render targets";
            return false;
        }

        // Can the driver hand back one/two-channel pixels directly? (Otherwise read RGBA.)
        y_direct_ = read_format_is(y_fbo_, GL_RED);
        uv_direct_ = read_format_is(uv_fbo_, GL_RG);
        if (!y_direct_ || !uv_direct_) {
            scratch_.resize(static_cast<size_t>(out_w_) * out_h_ * 4);
            KC_INFO("kms: driver reads back RGBA only (slower path)");
        }

        glDisable(GL_DEPTH_TEST);
        glDisable(GL_CULL_FACE);
        glPixelStorei(GL_PACK_ALIGNMENT, 1);
        return true;
    }

    bool create_target(GLenum internal_format, int width, int height, GLuint& texture, GLuint& fbo) {
        glGenTextures(1, &texture);
        glBindTexture(GL_TEXTURE_2D, texture);
        glTexStorage2D(GL_TEXTURE_2D, 1, internal_format, width, height);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        glGenFramebuffers(1, &fbo);
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, texture, 0);
        const bool complete = glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE;
        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        glBindTexture(GL_TEXTURE_2D, 0);
        return complete;
    }

    static bool read_format_is(GLuint fbo, GLint wanted) {
        GLint format = 0;
        GLint type = 0;
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glGetIntegerv(GL_IMPLEMENTATION_COLOR_READ_FORMAT, &format);
        glGetIntegerv(GL_IMPLEMENTATION_COLOR_READ_TYPE, &type);
        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        return format == wanted && type == GL_UNSIGNED_BYTE;
    }

    void destroy_gl() {
        if (context_current_) {
            if (y_fbo_) glDeleteFramebuffers(1, &y_fbo_);
            if (uv_fbo_) glDeleteFramebuffers(1, &uv_fbo_);
            if (y_texture_) glDeleteTextures(1, &y_texture_);
            if (uv_texture_) glDeleteTextures(1, &uv_texture_);
            if (quad_buffer_) glDeleteBuffers(1, &quad_buffer_);
            if (program_2d_.id) glDeleteProgram(program_2d_.id);
            if (program_external_.id) glDeleteProgram(program_external_.id);
            eglMakeCurrent(display_, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
            context_current_ = false;
        }
        if (display_ != EGL_NO_DISPLAY) {
            if (surface_ != EGL_NO_SURFACE) {
                eglDestroySurface(display_, surface_);
                surface_ = EGL_NO_SURFACE;
            }
            if (context_ != EGL_NO_CONTEXT) {
                eglDestroyContext(display_, context_);
                context_ = EGL_NO_CONTEXT;
            }
            if (egl_initialized_) {
                eglTerminate(display_);
                egl_initialized_ = false;
            }
            display_ = EGL_NO_DISPLAY;
        }
        if (x_display_) {
            XCloseDisplay(x_display_);
            x_display_ = nullptr;
        }
    }

    // Imports one KMS plane as an EGL image. `fds` holds plane.num_fds descriptors.
    void* import_plane(const kms_plane_info& plane, const int* fds) const {
        static const EGLint fd_keys[4] = {EGL_DMA_BUF_PLANE0_FD_EXT, EGL_DMA_BUF_PLANE1_FD_EXT,
                                          EGL_DMA_BUF_PLANE2_FD_EXT, EGL_DMA_BUF_PLANE3_FD_EXT};
        static const EGLint offset_keys[4] = {EGL_DMA_BUF_PLANE0_OFFSET_EXT, EGL_DMA_BUF_PLANE1_OFFSET_EXT,
                                              EGL_DMA_BUF_PLANE2_OFFSET_EXT, EGL_DMA_BUF_PLANE3_OFFSET_EXT};
        static const EGLint pitch_keys[4] = {EGL_DMA_BUF_PLANE0_PITCH_EXT, EGL_DMA_BUF_PLANE1_PITCH_EXT,
                                             EGL_DMA_BUF_PLANE2_PITCH_EXT, EGL_DMA_BUF_PLANE3_PITCH_EXT};
        static const EGLint mod_lo_keys[4] = {
            EGL_DMA_BUF_PLANE0_MODIFIER_LO_EXT, EGL_DMA_BUF_PLANE1_MODIFIER_LO_EXT,
            EGL_DMA_BUF_PLANE2_MODIFIER_LO_EXT, EGL_DMA_BUF_PLANE3_MODIFIER_LO_EXT};
        static const EGLint mod_hi_keys[4] = {
            EGL_DMA_BUF_PLANE0_MODIFIER_HI_EXT, EGL_DMA_BUF_PLANE1_MODIFIER_HI_EXT,
            EGL_DMA_BUF_PLANE2_MODIFIER_HI_EXT, EGL_DMA_BUF_PLANE3_MODIFIER_HI_EXT};

        const bool use_modifier = have_modifiers_ && plane.modifier != kModifierInvalid;
        std::vector<EGLint> attribs = {EGL_WIDTH,                static_cast<EGLint>(plane.fb_width),
                                       EGL_HEIGHT,               static_cast<EGLint>(plane.fb_height),
                                       EGL_LINUX_DRM_FOURCC_EXT, static_cast<EGLint>(plane.pixel_format)};
        for (uint32_t i = 0; i < plane.num_fds && i < 4; ++i) {
            attribs.push_back(fd_keys[i]);
            attribs.push_back(fds[i]);
            attribs.push_back(offset_keys[i]);
            attribs.push_back(static_cast<EGLint>(plane.offsets[i]));
            attribs.push_back(pitch_keys[i]);
            attribs.push_back(static_cast<EGLint>(plane.pitches[i]));
            if (use_modifier) {
                attribs.push_back(mod_lo_keys[i]);
                attribs.push_back(static_cast<EGLint>(plane.modifier & 0xffffffffULL));
                attribs.push_back(mod_hi_keys[i]);
                attribs.push_back(static_cast<EGLint>(plane.modifier >> 32));
            }
        }
        attribs.push_back(EGL_NONE);
        return create_image_(display_, EGL_NO_CONTEXT, EGL_LINUX_DMA_BUF_EXT, nullptr, attribs.data());
    }

    // Binds `image` to a fresh texture. Returns the texture and the target that worked.
    GLuint bind_image(void* image, GLenum& target) {
        while (glGetError() != GL_NO_ERROR) {
        }
        const GLenum order[2] = {prefer_external_ ? static_cast<GLenum>(GL_TEXTURE_EXTERNAL_OES)
                                                  : static_cast<GLenum>(GL_TEXTURE_2D),
                                 prefer_external_ ? static_cast<GLenum>(GL_TEXTURE_2D)
                                                  : static_cast<GLenum>(GL_TEXTURE_EXTERNAL_OES)};
        for (GLenum candidate : order) {
            if (candidate == GL_TEXTURE_EXTERNAL_OES && program_external_.id == 0) {
                continue;
            }
            GLuint texture = 0;
            glGenTextures(1, &texture);
            glBindTexture(candidate, texture);
            glTexParameteri(candidate, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
            glTexParameteri(candidate, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
            glTexParameteri(candidate, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
            glTexParameteri(candidate, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
            image_target_(candidate, image);
            if (glGetError() == GL_NO_ERROR) {
                target = candidate;
                return texture;
            }
            glBindTexture(candidate, 0);
            glDeleteTextures(1, &texture);
            while (glGetError() != GL_NO_ERROR) {
            }
        }
        return 0;
    }

    void draw(GLuint texture, GLenum target, const float src[4], const float dst[4], bool overlay,
              bool chroma) {
        const Program& program = target == GL_TEXTURE_EXTERNAL_OES ? program_external_ : program_2d_;
        glUseProgram(program.id);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(target, texture);
        glUniform1i(program.tex, 0);
        glUniform4fv(program.src, 1, src);
        glUniform4fv(program.dst, 1, dst);
        glUniform1f(program.overlay, overlay ? 1.0f : 0.0f);
        glUniform1f(program.chroma, chroma ? 1.0f : 0.0f);
        if (overlay) {
            glEnable(GL_BLEND);
            glBlendFunc(GL_ONE, GL_ONE_MINUS_SRC_ALPHA);  // cursor images are premultiplied
        } else {
            glDisable(GL_BLEND);
        }
        glBindBuffer(GL_ARRAY_BUFFER, quad_buffer_);
        glEnableVertexAttribArray(0);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 0, nullptr);
        glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
    }

    bool render(const kms_plane_info& plane, const int* plane_fds, const kms_plane_info* cursor,
                const int* cursor_fds, uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) {
        void* image = import_plane(plane, plane_fds);
        if (!image) {
            if (failed_frames_ == 0) {
                KC_WARN("kms: cannot import the screen buffer (EGL error 0x%04x, format 0x%08x)",
                        static_cast<unsigned>(eglGetError()), plane.pixel_format);
            }
            return false;
        }
        GLenum target = GL_TEXTURE_2D;
        const GLuint texture = bind_image(image, target);
        if (!texture) {
            destroy_image_(display_, image);
            if (failed_frames_ == 0) {
                KC_WARN("kms: the driver refused the screen buffer as a texture");
            }
            return false;
        }
        prefer_external_ = target == GL_TEXTURE_EXTERNAL_OES;

        void* cursor_image = nullptr;
        GLuint cursor_texture = 0;
        GLenum cursor_target = GL_TEXTURE_2D;
        if (draw_cursor_ && cursor && cursor_fds && cursor->crtc_w > 0 && cursor->crtc_h > 0) {
            cursor_image = import_plane(*cursor, cursor_fds);
            if (cursor_image) {
                const bool saved = prefer_external_;
                prefer_external_ = false;
                cursor_texture = bind_image(cursor_image, cursor_target);
                prefer_external_ = saved;
            }
        }

        // Texture row 0 is the top of the screen; drawing it at framebuffer row 0 makes
        // glReadPixels return the rows top-down, which is what the encoder wants.
        const float fb_w = static_cast<float>(plane.fb_width ? plane.fb_width : 1);
        const float fb_h = static_cast<float>(plane.fb_height ? plane.fb_height : 1);
        const float src[4] = {plane.src_x / fb_w, plane.src_y / fb_h,
                              (plane.src_w ? plane.src_w : plane.fb_width) / fb_w,
                              (plane.src_h ? plane.src_h : plane.fb_height) / fb_h};
        const float full[4] = {-1.f, -1.f, 2.f, 2.f};

        float cursor_src[4] = {0.f, 0.f, 1.f, 1.f};
        float cursor_dst[4] = {0.f, 0.f, 0.f, 0.f};
        if (cursor_texture) {
            const float cw = static_cast<float>(cursor->fb_width ? cursor->fb_width : 1);
            const float ch = static_cast<float>(cursor->fb_height ? cursor->fb_height : 1);
            cursor_src[0] = cursor->src_x / cw;
            cursor_src[1] = cursor->src_y / ch;
            cursor_src[2] = (cursor->src_w ? cursor->src_w : cursor->fb_width) / cw;
            cursor_src[3] = (cursor->src_h ? cursor->src_h : cursor->fb_height) / ch;
            cursor_dst[0] = -1.f + 2.f * static_cast<float>(cursor->crtc_x) / crtc_w_;
            cursor_dst[1] = -1.f + 2.f * static_cast<float>(cursor->crtc_y) / crtc_h_;
            cursor_dst[2] = 2.f * static_cast<float>(cursor->crtc_w) / crtc_w_;
            cursor_dst[3] = 2.f * static_cast<float>(cursor->crtc_h) / crtc_h_;
        }

        // Pass 1: luma, full size.
        glBindFramebuffer(GL_FRAMEBUFFER, y_fbo_);
        glViewport(0, 0, out_w_, out_h_);
        draw(texture, target, src, full, false, false);
        if (cursor_texture) {
            draw(cursor_texture, cursor_target, cursor_src, cursor_dst, true, false);
        }
        read_plane(GL_RED, y_direct_, 1, out_w_, out_h_, y, y_stride);

        // Pass 2: chroma, half size (the linear filter averages each 2x2 block).
        glBindFramebuffer(GL_FRAMEBUFFER, uv_fbo_);
        glViewport(0, 0, out_w_ / 2, out_h_ / 2);
        draw(texture, target, src, full, false, true);
        if (cursor_texture) {
            draw(cursor_texture, cursor_target, cursor_src, cursor_dst, true, true);
        }
        read_plane(GL_RG, uv_direct_, 2, out_w_ / 2, out_h_ / 2, uv, uv_stride);

        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        glBindTexture(target, 0);
        glDeleteTextures(1, &texture);
        destroy_image_(display_, image);
        if (cursor_texture) {
            glBindTexture(cursor_target, 0);
            glDeleteTextures(1, &cursor_texture);
        }
        if (cursor_image) {
            destroy_image_(display_, cursor_image);
        }
        return glGetError() == GL_NO_ERROR;
    }

    // Reads the bound framebuffer into `dst` (`components` bytes per pixel).
    void read_plane(GLenum format, bool direct, int components, int width, int height, uint8_t* dst,
                    int dst_stride) {
        if (direct) {
            glPixelStorei(GL_PACK_ROW_LENGTH, dst_stride / components);
            glReadPixels(0, 0, width, height, format, GL_UNSIGNED_BYTE, dst);
            glPixelStorei(GL_PACK_ROW_LENGTH, 0);
            return;
        }
        glPixelStorei(GL_PACK_ROW_LENGTH, 0);
        glReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, scratch_.data());
        for (int row = 0; row < height; ++row) {
            const uint8_t* src = scratch_.data() + static_cast<size_t>(row) * width * 4;
            uint8_t* out = dst + static_cast<size_t>(row) * dst_stride;
            if (components == 1) {
                for (int col = 0; col < width; ++col) {
                    out[col] = src[col * 4];
                }
            } else {
                for (int col = 0; col < width; ++col) {
                    out[col * 2] = src[col * 4];
                    out[col * 2 + 1] = src[col * 4 + 1];
                }
            }
        }
    }

    const std::string helper_path_;
    std::string wanted_monitor_;
    std::string connector_name_;
    bool draw_cursor_ = true;

    int socket_ = -1;
    pid_t helper_pid_ = -1;
    uint32_t target_crtc_ = 0;
    int crtc_w_ = 0;
    int crtc_h_ = 0;
    int out_w_ = 0;
    int out_h_ = 0;
    int empty_frames_ = 0;
    int failed_frames_ = 0;

    Display* x_display_ = nullptr;
    EGLDisplay display_ = EGL_NO_DISPLAY;
    EGLContext context_ = EGL_NO_CONTEXT;
    EGLSurface surface_ = EGL_NO_SURFACE;
    bool egl_initialized_ = false;
    bool context_current_ = false;
    bool have_modifiers_ = false;
    bool prefer_external_ = false;
    CreateImageFn create_image_ = nullptr;
    DestroyImageFn destroy_image_ = nullptr;
    ImageTargetFn image_target_ = nullptr;

    Program program_2d_;
    Program program_external_;
    GLuint quad_buffer_ = 0;
    GLuint y_texture_ = 0;
    GLuint y_fbo_ = 0;
    GLuint uv_texture_ = 0;
    GLuint uv_fbo_ = 0;
    bool y_direct_ = false;
    bool uv_direct_ = false;
    std::vector<uint8_t> scratch_;
};

}  // namespace

std::unique_ptr<VideoCapture> create_kms_capture(const std::string& helper_path) {
    return std::make_unique<KmsCapture>(helper_path);
}

}  // namespace kc::lnx
