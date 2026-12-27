// Engine configuration, sent by the backend with the "start" command.
#pragma once

#include <string>
#include <vector>

#include <nlohmann/json.hpp>

namespace kc {

struct VideoConfig {
    std::string monitor;        // platform monitor id; empty = primary
    int fps = 60;
    std::string codec = "h264"; // h264 | hevc | av1
    std::string encoder;        // force an FFmpeg encoder name; empty = auto
    int bitrate_kbps = 12000;
    int max_height = 0;         // 0 = native; otherwise downscale so height <= max_height
    bool draw_cursor = true;
    std::string backend = "auto"; // linux: auto | kms | x11
};

struct AudioConfig {
    bool system_enabled = true;
    std::string system_device;  // empty = default output (loopback / monitor)
    float system_volume = 1.0f;
    bool mic_enabled = true;
    std::string mic_device;     // empty = default input
    float mic_volume = 1.0f;
    int bitrate_kbps = 192;
    int offset_ms = 0;          // shifts audio against video; positive = audio later
};

struct HotkeyConfig {
    std::string keys;           // e.g. "PageDown", "Ctrl+Shift+F9"
    double seconds = 30;
    std::string suffix;         // appended to the file name, e.g. "_15s"
};

struct ChimeConfig {
    bool enabled = true;
    std::string device;         // linux: PulseAudio sink name; empty = default
    float volume = 0.5f;
};

struct EngineConfig {
    std::string output_dir;
    std::string file_prefix = "Replay";
    double buffer_seconds = 35;
    VideoConfig video;
    AudioConfig audio;
    std::vector<HotkeyConfig> hotkeys;
    ChimeConfig chime;
    std::string kms_helper_path; // linux; empty = next to the executable
};

// Throws std::runtime_error with a readable message on invalid input.
EngineConfig parse_engine_config(const nlohmann::json& j);

}  // namespace kc
