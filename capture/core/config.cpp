#include "core/config.h"

#include <algorithm>
#include <stdexcept>

namespace kc {

namespace {

using nlohmann::json;

const json& child(const json& j, const char* key) {
    static const json empty = json::object();
    if (!j.is_object()) {
        return empty;
    }
    auto it = j.find(key);
    return (it != j.end() && it->is_object()) ? *it : empty;
}

std::string str(const json& j, const char* key, const std::string& fallback = "") {
    auto it = j.find(key);
    return (it != j.end() && it->is_string()) ? it->get<std::string>() : fallback;
}

double num(const json& j, const char* key, double fallback) {
    auto it = j.find(key);
    return (it != j.end() && it->is_number()) ? it->get<double>() : fallback;
}

bool flag(const json& j, const char* key, bool fallback) {
    auto it = j.find(key);
    return (it != j.end() && it->is_boolean()) ? it->get<bool>() : fallback;
}

template <typename T>
T clamp(T value, T lo, T hi) {
    return std::min(hi, std::max(lo, value));
}

}  // namespace

EngineConfig parse_engine_config(const json& j) {
    if (!j.is_object()) {
        throw std::runtime_error("config must be a JSON object");
    }

    EngineConfig cfg;
    cfg.output_dir = str(j, "outputDir");
    if (cfg.output_dir.empty()) {
        throw std::runtime_error("config.outputDir is required");
    }
    cfg.file_prefix = str(j, "filePrefix", "Replay");
    cfg.kms_helper_path = str(child(j, "linux"), "kmsHelperPath");

    const json& video = child(j, "video");
    cfg.video.monitor = str(video, "monitor");
    // Clamp as double first: casting an out-of-range double to int is undefined.
    cfg.video.fps = static_cast<int>(clamp(num(video, "fps", 60), 10.0, 240.0));
    cfg.video.codec = str(video, "codec", "h264");
    if (cfg.video.codec != "h264" && cfg.video.codec != "hevc" && cfg.video.codec != "av1") {
        cfg.video.codec = "h264";
    }
    cfg.video.encoder = str(video, "encoder");
    cfg.video.bitrate_kbps = static_cast<int>(clamp(num(video, "bitrateKbps", 12000), 500.0, 200000.0));
    cfg.video.max_height = static_cast<int>(clamp(num(video, "maxHeight", 0), 0.0, 8640.0));
    cfg.video.draw_cursor = flag(video, "drawCursor", true);
    cfg.video.backend = str(video, "backend", "auto");

    const json& audio = child(j, "audio");
    cfg.audio.system_enabled = flag(audio, "systemEnabled", true);
    cfg.audio.system_device = str(audio, "systemDevice");
    cfg.audio.system_volume = static_cast<float>(clamp(num(audio, "systemVolume", 1.0), 0.0, 4.0));
    cfg.audio.mic_enabled = flag(audio, "micEnabled", true);
    cfg.audio.mic_device = str(audio, "micDevice");
    cfg.audio.mic_volume = static_cast<float>(clamp(num(audio, "micVolume", 1.0), 0.0, 4.0));
    cfg.audio.bitrate_kbps = static_cast<int>(clamp(num(audio, "bitrateKbps", 192), 64.0, 512.0));
    cfg.audio.offset_ms = static_cast<int>(clamp(num(audio, "offsetMs", 0), -1000.0, 1000.0));

    double longest = 0;
    auto hk = j.find("hotkeys");
    if (hk != j.end() && hk->is_array()) {
        for (const json& item : *hk) {
            if (!item.is_object()) {
                continue;
            }
            HotkeyConfig h;
            h.keys = str(item, "keys");
            h.seconds = clamp(num(item, "seconds", 30), 1.0, 600.0);
            h.suffix = str(item, "suffix");
            longest = std::max(longest, h.seconds);
            if (!h.keys.empty()) {
                cfg.hotkeys.push_back(h);
            }
        }
    }

    // The buffer must cover the longest replay plus one keyframe interval of slack.
    cfg.buffer_seconds = clamp(num(child(j, "replay"), "bufferSeconds", 35), 5.0, 900.0);
    cfg.buffer_seconds = std::max(cfg.buffer_seconds, longest + 3.0);

    const json& chime = child(j, "chime");
    cfg.chime.enabled = flag(chime, "enabled", true);
    cfg.chime.device = str(chime, "device");
    cfg.chime.volume = static_cast<float>(clamp(num(chime, "volume", 0.5), 0.0, 1.0));

    return cfg;
}

}  // namespace kc
