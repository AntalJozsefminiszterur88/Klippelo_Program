#include <signal.h>
#include <unistd.h>

#include <algorithm>
#include <climits>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>

#include "core/common.h"
#include "core/platform.h"
#include "linux/linux_common.h"

// X11 headers last (macro pollution).
#include <X11/Xlib.h>

namespace kc {

namespace {

int quiet_x_error_handler(Display* display, XErrorEvent* event) {
    // The default handler terminates the process. A failed XShmGetImage (monitor layout
    // changed under us) must only make the capture reopen.
    char text[128] = {0};
    XGetErrorText(display, event->error_code, text, sizeof(text));
    KC_WARN("X11 error: %s (request %d)", text, static_cast<int>(event->request_code));
    return 0;
}

std::string read_first_line(const std::filesystem::path& path) {
    std::ifstream file(path);
    std::string line;
    std::getline(file, line);
    while (!line.empty() && (line.back() == '\n' || line.back() == '\r' || line.back() == ' ')) {
        line.pop_back();
    }
    return line;
}

}  // namespace

namespace lnx {

std::vector<MonitorInfo> list_drm_monitors() {
    std::vector<MonitorInfo> monitors;
    std::error_code ec;
    for (const auto& entry : std::filesystem::directory_iterator("/sys/class/drm", ec)) {
        const std::string name = entry.path().filename().string();
        // "card0-DP-1": a connector of card0.
        const size_t dash = name.find('-');
        if (name.compare(0, 4, "card") != 0 || dash == std::string::npos) {
            continue;
        }
        if (read_first_line(entry.path() / "status") != "connected") {
            continue;
        }
        const std::string enabled = read_first_line(entry.path() / "enabled");
        if (!enabled.empty() && enabled != "enabled") {
            continue;
        }
        MonitorInfo info;
        info.id = name.substr(dash + 1);
        info.mode = read_first_line(entry.path() / "modes");
        monitors.push_back(info);
    }
    std::sort(monitors.begin(), monitors.end(),
              [](const MonitorInfo& a, const MonitorInfo& b) { return a.id < b.id; });
    return monitors;
}

}  // namespace lnx

void platform_init() {
    signal(SIGPIPE, SIG_IGN);
    XInitThreads();
    XSetErrorHandler(quiet_x_error_handler);
}

std::string platform_executable_dir() {
    char buffer[PATH_MAX];
    const ssize_t length = readlink("/proc/self/exe", buffer, sizeof(buffer) - 1);
    if (length <= 0) {
        return ".";
    }
    std::string path(buffer, static_cast<size_t>(length));
    const size_t slash = path.find_last_of('/');
    return slash == std::string::npos ? "." : path.substr(0, slash);
}

std::vector<std::unique_ptr<VideoCapture>> create_video_captures(const EngineConfig& config) {
    std::vector<std::unique_ptr<VideoCapture>> list;
    const std::string& backend = config.video.backend;
    if (backend != "x11") {
        const std::string helper = !config.kms_helper_path.empty()
                                       ? config.kms_helper_path
                                       : platform_executable_dir() + "/klipper-kms-helper";
        list.push_back(lnx::create_kms_capture(helper));
    }
    if (backend != "kms") {
        list.push_back(lnx::create_x11_capture());
    }
    return list;
}

nlohmann::json platform_list_devices() {
    nlohmann::json monitors = nlohmann::json::array();
    bool first = true;
    for (const lnx::MonitorInfo& info : lnx::list_drm_monitors()) {
        int width = 0;
        int height = 0;
        const size_t x = info.mode.find('x');
        if (x != std::string::npos) {
            width = std::atoi(info.mode.substr(0, x).c_str());
            height = std::atoi(info.mode.substr(x + 1).c_str());
        }
        monitors.push_back({{"id", info.id},
                            {"name", info.mode.empty() ? info.id : info.id + " (" + info.mode + ")"},
                            {"width", width},
                            {"height", height},
                            {"refresh", 0},
                            {"primary", first}});
        first = false;
    }

    nlohmann::json outputs = nlohmann::json::array();
    nlohmann::json inputs = nlohmann::json::array();
    lnx::list_pulse_devices(outputs, inputs);
    return {{"monitors", monitors}, {"audioOutputs", outputs}, {"audioInputs", inputs}};
}

}  // namespace kc
