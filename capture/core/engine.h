// The capture engine: owns the timeline, the threads and the replay buffer.
#pragma once

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "core/audio_mixer.h"
#include "core/config.h"
#include "core/mp4_writer.h"
#include "core/packet_ring.h"
#include "core/platform.h"

namespace kc {

class Engine {
public:
    Engine();
    ~Engine();

    bool start(const EngineConfig& config, std::string& error);
    void stop();
    bool is_running() const { return running_; }

    // Cuts the last `seconds` out of the buffer. The cut happens now; the file is written
    // in the background and announced with a "replay_saved" (or "save_failed") event.
    bool request_save(double seconds, const std::string& suffix, const std::string& trigger,
                      std::string& error);

    bool start_recording(std::string& path, std::string& error);
    bool stop_recording(std::string& path, double& seconds, std::string& error);

    void reconnect_audio();

private:
    struct SaveJob {
        RingSnapshot snapshot;
        std::shared_ptr<StreamParams> video;
        std::shared_ptr<StreamParams> audio;
        std::string timestamp;
        std::string suffix;
        std::string trigger;
        double requested_seconds = 0;
    };

    void video_loop();
    void status_loop();
    void saver_loop();
    void emit_status();
    void on_video_packet(AVPacket* pkt, AVRational time_base);
    void on_audio_packet(AVPacket* pkt);
    void on_hotkey(int id);
    void set_video_state(const std::string& state, const std::string& error);
    bool wait_ms(int milliseconds);  // false when the engine is stopping
    std::string unique_output_path(const std::string& base_name);
    void play_chime();

    EngineConfig config_;
    std::atomic<bool> running_{false};
    int64_t t0_us_ = 0;

    std::unique_ptr<PacketRing> ring_;
    std::unique_ptr<AudioMixer> mixer_;
    std::unique_ptr<AudioCapture> system_capture_;
    std::unique_ptr<AudioCapture> mic_capture_;
    std::unique_ptr<HotkeyListener> hotkeys_;
    Recorder recorder_;

    std::thread video_thread_;
    std::thread status_thread_;
    std::thread saver_thread_;

    std::mutex stop_mutex_;
    std::condition_variable stop_cv_;

    std::mutex params_mutex_;
    std::shared_ptr<StreamParams> video_params_;
    std::shared_ptr<StreamParams> audio_params_;

    std::mutex save_mutex_;
    std::condition_variable save_cv_;
    std::deque<SaveJob> save_queue_;
    std::vector<int64_t> hotkey_last_us_;

    std::mutex state_mutex_;
    std::string video_state_ = "starting";
    std::string video_error_;
    std::string video_backend_;
    std::string encoder_name_;
    int width_ = 0;
    int height_ = 0;

    std::atomic<int64_t> frames_total_{0};
    std::atomic<int64_t> frames_dropped_{0};
    int64_t status_last_frames_ = 0;
    int64_t status_last_us_ = 0;

    std::mutex chime_mutex_;
    std::vector<int16_t> chime_pcm_;
};

}  // namespace kc
