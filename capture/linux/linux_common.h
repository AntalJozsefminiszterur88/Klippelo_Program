// Linux-only declarations shared by the linux/ sources.
#pragma once

#include <memory>
#include <string>
#include <vector>

#include <nlohmann/json.hpp>

#include "core/platform.h"

namespace kc::lnx {

struct MonitorInfo {
    std::string id;    // DRM connector name, e.g. "DP-1"
    std::string mode;  // preferred mode as "2560x1440", may be empty
};

// Connected and enabled monitors from /sys/class/drm (needs no privileges).
std::vector<MonitorInfo> list_drm_monitors();

std::unique_ptr<VideoCapture> create_kms_capture(const std::string& helper_path);
std::unique_ptr<VideoCapture> create_x11_capture();

// Runs a shell command and returns its stdout (empty on failure).
std::string run_command(const std::string& command);

// {audioOutputs, audioInputs} from pactl (PulseAudio or pipewire-pulse).
void list_pulse_devices(nlohmann::json& outputs, nlohmann::json& inputs);

}  // namespace kc::lnx
