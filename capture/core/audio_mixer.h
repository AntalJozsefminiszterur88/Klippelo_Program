// Audio: per-device elastic FIFOs feeding a wall-clock driven mixer and one AAC encoder.
//
// The mixer produces exactly one 1024-sample frame per 21.33 ms of the engine clock, so
// audio timestamps can never drift away from video. Each source absorbs the difference
// between its device clock and the engine clock: gently by resampling (drift), bluntly by
// padding/dropping when a device stalls or floods.
#pragma once

#include <atomic>
#include <cstdint>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavutil/samplefmt.h>
#include <libswresample/swresample.h>
}

#include "core/config.h"

namespace kc {

constexpr int kAudioRate = 48000;
constexpr int kAudioChannels = 2;
constexpr int kAudioFrameSamples = 1024;

struct AudioSourceStatus {
    bool connected = false;
    float peak_db = -120.0f;       // peak since the previous status call
    double silent_seconds = 0.0;   // time since the last audible sample
};

class AudioSource {
public:
    explicit AudioSource(std::string name);
    ~AudioSource();

    AudioSource(const AudioSource&) = delete;
    AudioSource& operator=(const AudioSource&) = delete;

    // ---- capture thread side -------------------------------------------------
    // Describes the interleaved data that push() will receive. May be called again
    // when the device changes.
    void set_input_format(int sample_rate, int channels, AVSampleFormat format);
    void push(const void* interleaved, int frames);
    // The device produced nothing for `frames` frames but its clock kept running
    // (WASAPI "silent" buffers).
    void push_silence(int frames);
    void set_connected(bool connected);

    // ---- mixer side ----------------------------------------------------------
    void set_volume(float volume);
    // Adds this source into `out` (interleaved stereo float, `frames` frames).
    void mix_into(float* out, int frames);
    AudioSourceStatus take_status();

    const std::string& name() const { return name_; }

private:
    void append_locked(const float* stereo, int frames);

    const std::string name_;
    std::mutex mutex_;
    SwrContext* swr_ = nullptr;
    int in_rate_ = 0;
    int in_channels_ = 0;
    AVSampleFormat in_format_ = AV_SAMPLE_FMT_NONE;
    std::vector<float> convert_buffer_;
    std::vector<float> silence_buffer_;

    std::vector<float> fifo_;  // interleaved stereo
    size_t read_pos_ = 0;      // in samples (not frames)
    bool active_ = false;      // false while priming after start/underrun
    double fill_ema_ = 0.0;
    int ticks_since_adjust_ = 0;
    int pending_compensation_ = 0;
    bool compensation_supported_ = true;

    float volume_ = 1.0f;
    float peak_ = 0.0f;
    int64_t last_signal_us_ = 0;
    bool connected_ = false;
};

class AudioMixer {
public:
    AudioMixer();
    ~AudioMixer();

    bool open(const AudioConfig& config, std::string& error);

    // Packets carry timestamps in time_base() (1/48000) on the engine timeline whose
    // zero is `t0_us` of the monotonic clock.
    void start(int64_t t0_us, std::function<void(AVPacket*)> sink);
    void stop();

    AudioSource* system_source() { return system_.get(); }
    AudioSource* mic_source() { return mic_.get(); }
    AVCodecContext* context() const { return ctx_; }
    AVRational time_base() const { return AVRational{1, kAudioRate}; }

private:
    void run();

    AudioConfig config_;
    std::unique_ptr<AudioSource> system_;
    std::unique_ptr<AudioSource> mic_;
    AVCodecContext* ctx_ = nullptr;
    AVFrame* frame_ = nullptr;
    AVPacket* packet_ = nullptr;
    std::thread thread_;
    std::atomic<bool> running_{false};
    int64_t t0_us_ = 0;
    std::function<void(AVPacket*)> sink_;
};

}  // namespace kc
