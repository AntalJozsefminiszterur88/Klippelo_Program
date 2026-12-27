#include "core/engine.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>

extern "C" {
#include <libavutil/frame.h>
#include <libavutil/mathematics.h>
}

#include "core/common.h"
#include "core/ipc.h"
#include "core/video_encoder.h"

namespace kc {

namespace {

const AVRational kMicro = {1, 1000000};

AVFrame* alloc_nv12_frame(int width, int height) {
    AVFrame* frame = av_frame_alloc();
    if (!frame) {
        return nullptr;
    }
    frame->format = AV_PIX_FMT_NV12;
    frame->width = width;
    frame->height = height;
    frame->color_range = AVCOL_RANGE_MPEG;
    frame->colorspace = AVCOL_SPC_BT709;
    if (av_frame_get_buffer(frame, 32) < 0) {
        av_frame_free(&frame);
        return nullptr;
    }
    // Black in limited-range YUV.
    for (int row = 0; row < height; ++row) {
        std::memset(frame->data[0] + row * frame->linesize[0], 16, static_cast<size_t>(width));
    }
    for (int row = 0; row < height / 2; ++row) {
        std::memset(frame->data[1] + row * frame->linesize[1], 128, static_cast<size_t>(width));
    }
    return frame;
}

std::vector<int16_t> synthesize_chime(float volume) {
    // Two short rising tones, 48 kHz stereo.
    const int rate = 48000;
    const double tones[2] = {880.0, 1318.5};
    const int tone_samples = rate * 11 / 100;
    std::vector<int16_t> pcm;
    pcm.reserve(static_cast<size_t>(tone_samples) * 4);
    for (double freq : tones) {
        for (int i = 0; i < tone_samples; ++i) {
            const double t = static_cast<double>(i) / rate;
            const double attack = std::min(1.0, i / (rate * 0.004));
            const double envelope = attack * std::exp(-t * 22.0);
            const double value = std::sin(2.0 * 3.14159265358979323846 * freq * t) * envelope * volume;
            const int16_t sample = static_cast<int16_t>(std::lround(value * 30000.0));
            pcm.push_back(sample);
            pcm.push_back(sample);
        }
    }
    return pcm;
}

nlohmann::json source_status_json(AudioSource* source) {
    if (!source) {
        return {{"enabled", false}};
    }
    const AudioSourceStatus status = source->take_status();
    return {{"enabled", true},
            {"connected", status.connected},
            {"levelDb", std::round(status.peak_db * 10.0f) / 10.0f},
            {"silentSeconds", std::round(status.silent_seconds * 10.0) / 10.0}};
}

}  // namespace

Engine::Engine() = default;

Engine::~Engine() { stop(); }

bool Engine::wait_ms(int milliseconds) {
    std::unique_lock<std::mutex> lock(stop_mutex_);
    stop_cv_.wait_for(lock, std::chrono::milliseconds(milliseconds), [this] { return !running_; });
    return running_;
}

void Engine::set_video_state(const std::string& state, const std::string& error) {
    std::lock_guard<std::mutex> lock(state_mutex_);
    video_state_ = state;
    video_error_ = error;
}

bool Engine::start(const EngineConfig& config, std::string& error) {
    if (running_) {
        error = "The engine is already running.";
        return false;
    }
    if (!create_directories_utf8(config.output_dir)) {
        error = "Cannot create the output folder: " + config.output_dir;
        return false;
    }

    config_ = config;
    {
        // The chime is synthesised at the configured volume; a new config needs a new one.
        std::lock_guard<std::mutex> lock(chime_mutex_);
        chime_pcm_.clear();
    }
    t0_us_ = now_us();
    ring_ = std::make_unique<PacketRing>(config.buffer_seconds + 2.0);
    frames_total_ = 0;
    frames_dropped_ = 0;
    status_last_frames_ = 0;
    status_last_us_ = t0_us_;
    hotkey_last_us_.assign(config.hotkeys.size(), 0);
    {
        std::lock_guard<std::mutex> lock(state_mutex_);
        video_state_ = "starting";
        video_error_.clear();
        video_backend_.clear();
        encoder_name_.clear();
        width_ = height_ = 0;
    }

    mixer_ = std::make_unique<AudioMixer>();
    if (!mixer_->open(config.audio, error)) {
        mixer_.reset();
        ring_.reset();
        return false;
    }
    {
        std::lock_guard<std::mutex> lock(params_mutex_);
        audio_params_ = StreamParams::from_context(mixer_->context());
        video_params_.reset();
    }

    running_ = true;

    mixer_->start(t0_us_, [this](AVPacket* pkt) { on_audio_packet(pkt); });

    if (mixer_->system_source()) {
        system_capture_ = create_audio_capture(AudioKind::System, config.audio.system_device,
                                               mixer_->system_source());
        if (system_capture_) {
            system_capture_->start();
        }
    }
    if (mixer_->mic_source()) {
        mic_capture_ = create_audio_capture(AudioKind::Microphone, config.audio.mic_device,
                                            mixer_->mic_source());
        if (mic_capture_) {
            mic_capture_->start();
        }
    }

    if (!config.hotkeys.empty()) {
        std::vector<HotkeyBinding> bindings;
        for (size_t i = 0; i < config.hotkeys.size(); ++i) {
            bindings.push_back({static_cast<int>(i), config.hotkeys[i].keys});
        }
        hotkeys_ = create_hotkey_listener();
        std::string hotkey_error;
        if (!hotkeys_ || !hotkeys_->start(bindings, [this](int id) { on_hotkey(id); }, hotkey_error)) {
            KC_WARN("hotkeys unavailable: %s", hotkey_error.c_str());
            ipc::emit({{"event", "warning"}, {"code", "hotkeys_unavailable"}, {"message", hotkey_error}});
            hotkeys_.reset();
        }
    }

    video_thread_ = std::thread([this] { video_loop(); });
    saver_thread_ = std::thread([this] { saver_loop(); });
    status_thread_ = std::thread([this] { status_loop(); });
    return true;
}

void Engine::stop() {
    if (!running_.exchange(false)) {
        return;
    }
    {
        std::lock_guard<std::mutex> lock(stop_mutex_);
    }
    stop_cv_.notify_all();
    {
        std::lock_guard<std::mutex> lock(save_mutex_);
    }
    save_cv_.notify_all();

    if (hotkeys_) {
        hotkeys_->stop();
        hotkeys_.reset();
    }
    if (video_thread_.joinable()) {
        video_thread_.join();
    }
    if (system_capture_) {
        system_capture_->stop();
        system_capture_.reset();
    }
    if (mic_capture_) {
        mic_capture_->stop();
        mic_capture_.reset();
    }
    if (mixer_) {
        mixer_->stop();
    }
    if (status_thread_.joinable()) {
        status_thread_.join();
    }
    if (saver_thread_.joinable()) {
        saver_thread_.join();  // finishes the clips that are already queued
    }
    {
        // A hotkey that passed the running_ check may have queued a job after the saver
        // had already left; drop it instead of writing a stale clip on the next start.
        std::lock_guard<std::mutex> lock(save_mutex_);
        for (SaveJob& job : save_queue_) {
            free_snapshot(job.snapshot);
        }
        save_queue_.clear();
    }

    if (recorder_.is_open()) {
        const std::string path = recorder_.path();
        const double seconds = recorder_.close();
        ipc::emit({{"event", "recording_stopped"}, {"path", path}, {"seconds", seconds}, {"reason", "stop"}});
    }

    mixer_.reset();
    ring_.reset();
    {
        std::lock_guard<std::mutex> lock(params_mutex_);
        video_params_.reset();
        audio_params_.reset();
    }
    set_video_state("stopped", "");
}

// ------------------------------------------------------------------- packets

void Engine::on_video_packet(AVPacket* pkt, AVRational time_base) {
    ring_->push(kStreamVideo, pkt, time_base);
    if (recorder_.is_open()) {
        const int64_t pts_us = av_rescale_q(pkt->pts, time_base, kMicro);
        const int64_t dts_us =
            pkt->dts == AV_NOPTS_VALUE ? pts_us : av_rescale_q(pkt->dts, time_base, kMicro);
        recorder_.write(kStreamVideo, pkt, pts_us, dts_us, (pkt->flags & AV_PKT_FLAG_KEY) != 0);
    }
}

void Engine::on_audio_packet(AVPacket* pkt) {
    const AVRational time_base = mixer_->time_base();
    ring_->push(kStreamAudio, pkt, time_base);
    if (recorder_.is_open()) {
        const int64_t pts_us = av_rescale_q(pkt->pts, time_base, kMicro);
        recorder_.write(kStreamAudio, pkt, pts_us, pts_us, true);
    }
}

// --------------------------------------------------------------------- video

void Engine::video_loop() {
    VideoEncoder encoder;
    AVFrame* frame = nullptr;
    int64_t last_pts = -1;
    const double period_us = 1000000.0 / config_.video.fps;
    int open_failures = 0;

    while (running_) {
        std::unique_ptr<VideoCapture> capture;
        std::string attempts;
        for (auto& candidate : create_video_captures(config_)) {
            std::string reason;
            if (candidate->open(config_.video, reason)) {
                capture = std::move(candidate);
                break;
            }
            attempts += (attempts.empty() ? "" : " | ") + candidate->backend_name() + ": " + reason;
        }
        if (!capture) {
            if (open_failures++ == 0) {
                KC_ERROR("screen capture failed: %s", attempts.c_str());
            }
            set_video_state("error", "Screen capture failed. " + attempts);
            if (!wait_ms(open_failures < 5 ? 2000 : 5000)) {
                break;
            }
            continue;
        }
        open_failures = 0;

        const int width = capture->width();
        const int height = capture->height();
        if (!encoder.context() || encoder.context()->width != width ||
            encoder.context()->height != height) {
            // A different picture size means a different stream: old packets cannot be
            // muxed together with new ones.
            {
                // Under params_mutex_, so start_recording() cannot open a file with the old
                // stream header between these two steps.
                std::lock_guard<std::mutex> lock(params_mutex_);
                if (recorder_.is_open()) {
                    const std::string path = recorder_.path();
                    const double seconds = recorder_.close();
                    ipc::emit({{"event", "recording_stopped"}, {"path", path}, {"seconds", seconds},
                               {"reason", "resolution_changed"}});
                }
                video_params_.reset();
            }
            ring_->clear();

            std::string encoder_error;
            if (!encoder.open(config_.video, width, height, encoder_error)) {
                KC_ERROR("%s", encoder_error.c_str());
                set_video_state("error", encoder_error);
                capture.reset();
                if (!wait_ms(5000)) {
                    break;
                }
                continue;
            }
            auto params = StreamParams::from_context(encoder.context());
            {
                std::lock_guard<std::mutex> lock(params_mutex_);
                video_params_ = params;
            }
            av_frame_free(&frame);
            frame = alloc_nv12_frame(width, height);
            if (!frame) {
                set_video_state("error", "Out of memory.");
                break;
            }
        }

        {
            std::lock_guard<std::mutex> lock(state_mutex_);
            video_state_ = "capturing";
            video_error_.clear();
            video_backend_ = capture->backend_name();
            encoder_name_ = encoder.name();
            width_ = width;
            height_ = height;
        }
        KC_INFO("capturing %dx%d with %s", width, height, capture->backend_name().c_str());

        const AVRational time_base = encoder.time_base();
        const auto sink = [this, time_base](AVPacket* pkt) { on_video_packet(pkt, time_base); };
        int encode_failures = 0;

        while (running_) {
            int64_t n = static_cast<int64_t>((now_us() - t0_us_) / period_us) + 1;
            if (n <= last_pts) {
                n = last_pts + 1;
            }
            sleep_until_us(t0_us_ + static_cast<int64_t>(n * period_us));
            if (!running_) {
                break;
            }

            if (av_frame_make_writable(frame) < 0) {
                set_video_state("error", "Out of memory.");
                break;
            }
            const GrabResult result =
                capture->grab(frame->data[0], frame->linesize[0], frame->data[1], frame->linesize[1]);
            if (result == GrabResult::Lost) {
                KC_WARN("screen capture lost, reopening");
                break;
            }
            // GrabResult::NoSignal: the frame still holds the previous picture; encode it
            // again so the stream keeps a constant frame rate.

            if (last_pts >= 0 && n > last_pts + 1) {
                frames_dropped_ += n - last_pts - 1;
            }
            frame->pts = n;
            last_pts = n;

            if (encoder.encode(frame, sink)) {
                encode_failures = 0;
                ++frames_total_;
            } else if (++encode_failures >= 30) {
                KC_ERROR("video encoder keeps failing, restarting it");
                encoder.close();
                break;
            }
        }

        capture.reset();
        if (running_) {
            set_video_state("starting", "");
            wait_ms(300);
        }
    }

    av_frame_free(&frame);
}

// -------------------------------------------------------------------- replay

void Engine::on_hotkey(int id) {
    if (id < 0 || static_cast<size_t>(id) >= config_.hotkeys.size()) {
        return;
    }
    const int64_t now = now_us();
    {
        std::lock_guard<std::mutex> lock(save_mutex_);
        if (now - hotkey_last_us_[static_cast<size_t>(id)] < 700000) {
            return;  // key bounce / auto-repeat
        }
        hotkey_last_us_[static_cast<size_t>(id)] = now;
    }
    const HotkeyConfig& hotkey = config_.hotkeys[static_cast<size_t>(id)];
    std::string error;
    if (!request_save(hotkey.seconds, hotkey.suffix, "hotkey", error)) {
        ipc::emit({{"event", "save_failed"}, {"message", error}, {"trigger", "hotkey"}});
    }
}

bool Engine::request_save(double seconds, const std::string& suffix, const std::string& trigger,
                          std::string& error) {
    if (!running_ || !ring_) {
        error = "The recorder is not running.";
        return false;
    }
    seconds = std::max(1.0, std::min(seconds, config_.buffer_seconds));

    SaveJob job;
    {
        std::lock_guard<std::mutex> lock(params_mutex_);
        job.video = video_params_;
        job.audio = audio_params_;
    }
    if (!job.video) {
        error = "Video capture has not started yet.";
        return false;
    }
    job.snapshot = ring_->snapshot(seconds);
    if (!job.snapshot.ok) {
        error = "The replay buffer is still empty.";
        return false;
    }
    job.timestamp = local_timestamp_for_filename();
    job.suffix = suffix;
    job.trigger = trigger;
    job.requested_seconds = seconds;

    {
        std::lock_guard<std::mutex> lock(save_mutex_);
        if (save_queue_.size() >= 8) {
            free_snapshot(job.snapshot);
            error = "Too many saves are already in progress.";
            return false;
        }
        save_queue_.push_back(std::move(job));
    }
    save_cv_.notify_one();
    return true;
}

std::string Engine::unique_output_path(const std::string& base_name) {
    std::string path = join_path_utf8(config_.output_dir, base_name + ".mp4");
    for (int i = 2; i < 100 && (path_exists_utf8(path) || path_exists_utf8(path + ".part")); ++i) {
        path = join_path_utf8(config_.output_dir, base_name + "_" + std::to_string(i) + ".mp4");
    }
    return path;
}

void Engine::saver_loop() {
    for (;;) {
        SaveJob job;
        {
            std::unique_lock<std::mutex> lock(save_mutex_);
            save_cv_.wait(lock, [this] { return !save_queue_.empty() || !running_; });
            if (save_queue_.empty()) {
                return;  // stopping and nothing left to write
            }
            job = std::move(save_queue_.front());
            save_queue_.pop_front();
        }

        // The file name carries the moment the clip ENDS (the merger depends on that).
        const std::string path =
            unique_output_path(config_.file_prefix + " " + job.timestamp + job.suffix);
        double duration = 0;
        std::string error;
        const bool ok = write_clip(path, job.snapshot, job.video, job.audio, duration, error);
        free_snapshot(job.snapshot);

        if (ok) {
            KC_INFO("replay saved: %s (%.1f s)", path.c_str(), duration);
            ipc::emit({{"event", "replay_saved"},
                       {"path", path},
                       {"seconds", std::round(duration * 100.0) / 100.0},
                       {"requestedSeconds", job.requested_seconds},
                       {"trigger", job.trigger},
                       {"savedAtUtc", utc_iso8601_now()}});
            play_chime();
        } else {
            KC_ERROR("replay save failed: %s", error.c_str());
            ipc::emit({{"event", "save_failed"}, {"message", error}, {"trigger", job.trigger}});
        }
    }
}

void Engine::play_chime() {
    if (!config_.chime.enabled || config_.chime.volume <= 0.0f) {
        return;
    }
    std::vector<int16_t> pcm;
    {
        std::lock_guard<std::mutex> lock(chime_mutex_);
        if (chime_pcm_.empty()) {
            chime_pcm_ = synthesize_chime(config_.chime.volume);
        }
        pcm = chime_pcm_;
    }
    platform_play_pcm(pcm, config_.chime.device);
}

// ----------------------------------------------------------------- recording

bool Engine::start_recording(std::string& path, std::string& error) {
    if (!running_) {
        error = "The recorder is not running.";
        return false;
    }
    // Held across open(): the video thread swaps the stream parameters under the same
    // mutex when the picture size changes, and the file header must match its packets.
    std::lock_guard<std::mutex> lock(params_mutex_);
    if (!video_params_) {
        error = "Video capture has not started yet.";
        return false;
    }
    path = unique_output_path(config_.file_prefix + " " + local_timestamp_for_filename() + "_rec");
    return recorder_.open(path, video_params_, audio_params_, error);
}

bool Engine::stop_recording(std::string& path, double& seconds, std::string& error) {
    if (!recorder_.is_open()) {
        error = "No recording is running.";
        return false;
    }
    path = recorder_.path();
    seconds = recorder_.close();
    return true;
}

void Engine::reconnect_audio() {
    if (system_capture_) {
        system_capture_->reconnect();
    }
    if (mic_capture_) {
        mic_capture_->reconnect();
    }
}

// -------------------------------------------------------------------- status

void Engine::emit_status() {
    const int64_t now = now_us();
    const int64_t frames = frames_total_;
    const double elapsed = std::max(0.001, (now - status_last_us_) / 1000000.0);
    const double fps = (frames - status_last_frames_) / elapsed;
    status_last_frames_ = frames;
    status_last_us_ = now;

    nlohmann::json j = {{"event", "status"},
                        {"running", running_.load()},
                        {"fps", std::round(fps * 10.0) / 10.0},
                        {"targetFps", config_.video.fps},
                        {"framesTotal", frames},
                        {"framesDropped", frames_dropped_.load()},
                        {"uptimeSeconds", (now - t0_us_) / 1000000},
                        {"bufferSeconds", ring_ ? std::round(ring_->buffered_seconds() * 10.0) / 10.0 : 0.0},
                        {"bufferBytes", ring_ ? ring_->buffered_bytes() : static_cast<size_t>(0)},
                        {"bufferTargetSeconds", config_.buffer_seconds}};
    {
        std::lock_guard<std::mutex> lock(state_mutex_);
        j["state"] = video_state_;
        j["error"] = video_error_;
        j["videoBackend"] = video_backend_;
        j["encoder"] = encoder_name_;
        j["width"] = width_;
        j["height"] = height_;
    }
    j["system"] = source_status_json(mixer_ ? mixer_->system_source() : nullptr);
    j["mic"] = source_status_json(mixer_ ? mixer_->mic_source() : nullptr);
    j["recording"] = {{"active", recorder_.is_open()},
                      {"path", recorder_.is_open() ? recorder_.path() : std::string()},
                      {"seconds", std::round(recorder_.seconds() * 10.0) / 10.0}};
    ipc::emit(j);
}

void Engine::status_loop() {
    while (wait_ms(500)) {
        emit_status();
    }
}

}  // namespace kc
