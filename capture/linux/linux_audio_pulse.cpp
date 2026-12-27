// Linux audio through the PulseAudio client API, which is served by PulseAudio and by
// PipeWire (pipewire-pulse) alike. System sound is the "monitor" of an output; the
// microphone is a normal source. With EasyEffects the defaults are its virtual devices,
// so the recorder follows whatever the desktop is set up to use.
#include <pulse/error.h>
#include <pulse/simple.h>

#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include "core/audio_mixer.h"
#include "core/common.h"
#include "linux/linux_common.h"

namespace kc {

namespace {

// pa_simple_read() cannot be interrupted. The capture thread therefore runs detached and
// shares this state; stop() just cuts the link to the mixer and returns.
struct PulseState {
    std::mutex mutex;
    AudioSource* sink = nullptr;  // null once the owner is gone
    std::atomic<bool> running{true};
    std::atomic<bool> reconnect{false};
    std::atomic<bool> finished{false};
};

void pulse_thread(std::shared_ptr<PulseState> state, AudioKind kind, std::string device) {
    const char* label = kind == AudioKind::System ? "system" : "mic";
    std::string source;
    if (kind == AudioKind::System) {
        source = device.empty() ? "@DEFAULT_MONITOR@" : device + ".monitor";
    } else {
        source = device;  // empty = default source
    }

    pa_sample_spec spec{};
    spec.format = PA_SAMPLE_FLOAT32LE;
    spec.rate = 48000;
    spec.channels = 2;
    const int frame_bytes = 2 * static_cast<int>(sizeof(float));
    const int chunk_frames = 480;  // 10 ms

    pa_buffer_attr attr{};
    attr.maxlength = static_cast<uint32_t>(-1);
    attr.tlength = static_cast<uint32_t>(-1);
    attr.prebuf = static_cast<uint32_t>(-1);
    attr.minreq = static_cast<uint32_t>(-1);
    attr.fragsize = static_cast<uint32_t>(chunk_frames * frame_bytes);

    std::vector<float> buffer(static_cast<size_t>(chunk_frames) * 2);
    bool reported = false;

    while (state->running) {
        state->reconnect = false;
        int error = 0;
        pa_simple* stream = pa_simple_new(nullptr, "Klippelo Program", PA_STREAM_RECORD,
                                          source.empty() ? nullptr : source.c_str(),
                                          kind == AudioKind::System ? "System audio" : "Microphone", &spec,
                                          nullptr, &attr, &error);
        if (!stream) {
            if (!reported) {
                KC_WARN("audio[%s]: cannot open %s: %s", label, source.empty() ? "the default source" : source.c_str(),
                        pa_strerror(error));
                reported = true;
            }
            for (int i = 0; i < 20 && state->running && !state->reconnect; ++i) {
                std::this_thread::sleep_for(std::chrono::milliseconds(100));
            }
            continue;
        }
        reported = false;

        {
            std::lock_guard<std::mutex> lock(state->mutex);
            if (state->sink) {
                state->sink->set_input_format(48000, 2, AV_SAMPLE_FMT_FLT);
                state->sink->set_connected(true);
            }
        }
        KC_INFO("audio[%s]: connected to %s", label, source.empty() ? "the default source" : source.c_str());

        while (state->running && !state->reconnect) {
            if (pa_simple_read(stream, buffer.data(), buffer.size() * sizeof(float), &error) < 0) {
                KC_WARN("audio[%s]: read failed: %s", label, pa_strerror(error));
                break;
            }
            std::lock_guard<std::mutex> lock(state->mutex);
            if (!state->sink) {
                break;
            }
            state->sink->push(buffer.data(), chunk_frames);
        }

        pa_simple_free(stream);
        {
            std::lock_guard<std::mutex> lock(state->mutex);
            if (state->sink) {
                state->sink->set_connected(false);
            }
        }
        for (int i = 0; i < 5 && state->running && !state->reconnect; ++i) {
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
        }
    }
    state->finished = true;
}

class PulseCapture final : public AudioCapture {
public:
    PulseCapture(AudioKind kind, std::string device, AudioSource* sink)
        : kind_(kind), device_(std::move(device)), sink_(sink) {}

    ~PulseCapture() override { stop(); }

    void start() override {
        if (state_) {
            return;
        }
        state_ = std::make_shared<PulseState>();
        state_->sink = sink_;
        std::thread(pulse_thread, state_, kind_, device_).detach();
    }

    void stop() override {
        if (!state_) {
            return;
        }
        state_->running = false;
        {
            std::lock_guard<std::mutex> lock(state_->mutex);
            state_->sink = nullptr;  // the thread can no longer touch the mixer
        }
        for (int i = 0; i < 30 && !state_->finished; ++i) {
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
        state_.reset();
    }

    void reconnect() override {
        if (state_) {
            state_->reconnect = true;
        }
    }

private:
    const AudioKind kind_;
    const std::string device_;
    AudioSource* const sink_;
    std::shared_ptr<PulseState> state_;
};

std::string trim(const std::string& value) {
    const size_t begin = value.find_first_not_of(" \t\r\n");
    if (begin == std::string::npos) {
        return {};
    }
    const size_t end = value.find_last_not_of(" \t\r\n");
    return value.substr(begin, end - begin + 1);
}

std::string value_after(const std::string& line, const char* key) {
    const size_t length = std::strlen(key);
    return line.compare(0, length, key) == 0 ? trim(line.substr(length)) : std::string();
}

// Parses "pactl list sinks|sources" (run with LC_ALL=C so the labels are in English).
void parse_pactl_list(const std::string& text, const std::string& default_name, bool skip_monitors,
                      nlohmann::json& out) {
    std::istringstream stream(text);
    std::string line;
    std::string name;
    auto flush = [&](const std::string& description) {
        if (name.empty()) {
            return;
        }
        const bool is_monitor = name.size() > 8 && name.compare(name.size() - 8, 8, ".monitor") == 0;
        if (!(skip_monitors && is_monitor)) {
            out.push_back({{"id", name},
                           {"name", description.empty() ? name : description},
                           {"isDefault", name == default_name}});
        }
        name.clear();
    };
    while (std::getline(stream, line)) {
        const std::string trimmed = trim(line);
        const std::string found_name = value_after(trimmed, "Name:");
        if (!found_name.empty()) {
            flush("");  // previous entry had no description line
            name = found_name;
            continue;
        }
        const std::string description = value_after(trimmed, "Description:");
        if (!description.empty()) {
            flush(description);
        }
    }
    flush("");
}

}  // namespace

std::unique_ptr<AudioCapture> create_audio_capture(AudioKind kind, const std::string& device,
                                                   AudioSource* sink) {
    return std::make_unique<PulseCapture>(kind, device, sink);
}

void platform_play_pcm(const std::vector<int16_t>& stereo48k, const std::string& device) {
    std::thread([pcm = stereo48k, device] {
        pa_sample_spec spec{};
        spec.format = PA_SAMPLE_S16LE;
        spec.rate = 48000;
        spec.channels = 2;
        int error = 0;
        pa_simple* stream = pa_simple_new(nullptr, "Klippelo Program", PA_STREAM_PLAYBACK,
                                          device.empty() ? nullptr : device.c_str(), "Clip saved", &spec,
                                          nullptr, nullptr, &error);
        if (!stream) {
            KC_WARN("chime: cannot open %s: %s", device.empty() ? "the default output" : device.c_str(),
                    pa_strerror(error));
            return;
        }
        pa_simple_write(stream, pcm.data(), pcm.size() * sizeof(int16_t), &error);
        pa_simple_drain(stream, &error);
        pa_simple_free(stream);
    }).detach();
}

namespace lnx {

std::string run_command(const std::string& command) {
    std::string output;
    FILE* pipe = popen(command.c_str(), "r");
    if (!pipe) {
        return output;
    }
    char buffer[4096];
    size_t n;
    while ((n = fread(buffer, 1, sizeof(buffer), pipe)) > 0) {
        output.append(buffer, n);
        if (output.size() > (1u << 20)) {
            break;
        }
    }
    pclose(pipe);
    return output;
}

void list_pulse_devices(nlohmann::json& outputs, nlohmann::json& inputs) {
    std::string default_sink;
    std::string default_source;
    {
        std::istringstream info(run_command("LC_ALL=C pactl info 2>/dev/null"));
        std::string line;
        while (std::getline(info, line)) {
            const std::string sink = value_after(line, "Default Sink:");
            if (!sink.empty()) {
                default_sink = sink;
            }
            const std::string source = value_after(line, "Default Source:");
            if (!source.empty()) {
                default_source = source;
            }
        }
    }
    parse_pactl_list(run_command("LC_ALL=C pactl list sinks 2>/dev/null"), default_sink, false, outputs);
    parse_pactl_list(run_command("LC_ALL=C pactl list sources 2>/dev/null"), default_source, true, inputs);
}

}  // namespace lnx

}  // namespace kc
