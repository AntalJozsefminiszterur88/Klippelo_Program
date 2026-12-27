// Everything the core needs from the operating system. Implemented in win/ and linux/.
#pragma once

#include <cstdint>
#include <functional>
#include <memory>
#include <string>
#include <vector>

#include <nlohmann/json.hpp>

#include "core/config.h"

namespace kc {

class AudioSource;  // core/audio_mixer.h

// ------------------------------------------------------------------ video
enum class GrabResult {
    Ok,        // the destination now holds the current screen content
    NoSignal,  // nothing could be captured this tick; destination is left untouched
    Lost       // the capture is broken and must be reopened
};

class VideoCapture {
public:
    virtual ~VideoCapture() = default;

    // Opens the source. Must be called on the thread that will call grab().
    // After success width()/height() report the (even) output size, which stays fixed
    // for the lifetime of the object even if the display mode changes.
    virtual bool open(const VideoConfig& config, std::string& error) = 0;

    virtual int width() const = 0;
    virtual int height() const = 0;
    virtual std::string backend_name() const = 0;

    // Writes one NV12 frame (BT.709, limited range).
    virtual GrabResult grab(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) = 0;
};

// Returns the capture implementations to try, best first.
std::vector<std::unique_ptr<VideoCapture>> create_video_captures(const EngineConfig& config);

// ------------------------------------------------------------------ audio
enum class AudioKind { System, Microphone };

class AudioCapture {
public:
    virtual ~AudioCapture() = default;
    virtual void start() = 0;  // spawns its own thread; reconnects on device loss
    virtual void stop() = 0;
    // Drop the current device connection and reopen (default device changed).
    virtual void reconnect() = 0;
};

std::unique_ptr<AudioCapture> create_audio_capture(AudioKind kind, const std::string& device,
                                                   AudioSource* sink);

// ---------------------------------------------------------------- hotkeys
struct HotkeyBinding {
    int id = 0;
    std::string keys;
};

class HotkeyListener {
public:
    virtual ~HotkeyListener() = default;
    // The callback runs on the listener thread and must return quickly.
    virtual bool start(const std::vector<HotkeyBinding>& bindings,
                       std::function<void(int id)> callback, std::string& error) = 0;
    virtual void stop() = 0;
};

std::unique_ptr<HotkeyListener> create_hotkey_listener();

// ------------------------------------------------------------------- misc
// {"monitors":[{id,name,width,height,refresh,primary}],
//  "audioOutputs":[{id,name,isDefault}], "audioInputs":[{id,name,isDefault}]}
nlohmann::json platform_list_devices();

// Plays 48 kHz stereo 16-bit PCM asynchronously on the given output (empty = default).
void platform_play_pcm(const std::vector<int16_t>& stereo48k, const std::string& device);

// One-time process setup (timer resolution, stdio modes, COM, signal handling).
void platform_init();

// Directory of the running executable (UTF-8).
std::string platform_executable_dir();

}  // namespace kc
