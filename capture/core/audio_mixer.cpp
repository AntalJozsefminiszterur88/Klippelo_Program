#include "core/audio_mixer.h"

#include <algorithm>
#include <cmath>
#include <cstring>

extern "C" {
#include <libavutil/channel_layout.h>
}

#include "core/common.h"

namespace kc {

namespace {
// FIFO fill (in frames) the mixer aims for before it consumes: enough to ride out
// scheduling jitter of the capture threads, small enough to stay in lip sync.
constexpr int kTargetFrames = kAudioRate / 20;  // 50 ms
constexpr int kMaxFrames = kAudioRate / 4;      // 250 ms: beyond this, drop the excess
constexpr float kAudibleThreshold = 0.0005f;    // about -66 dBFS
}  // namespace

// ------------------------------------------------------------------ AudioSource

AudioSource::AudioSource(std::string name) : name_(std::move(name)), last_signal_us_(now_us()) {}

AudioSource::~AudioSource() {
    if (swr_) {
        swr_free(&swr_);
    }
}

void AudioSource::set_input_format(int sample_rate, int channels, AVSampleFormat format) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (swr_ && sample_rate == in_rate_ && channels == in_channels_ && format == in_format_) {
        return;
    }
    if (swr_) {
        swr_free(&swr_);
    }

    AVChannelLayout in_layout;
    AVChannelLayout out_layout;
    av_channel_layout_default(&in_layout, channels);
    av_channel_layout_default(&out_layout, kAudioChannels);

    int ret = swr_alloc_set_opts2(&swr_, &out_layout, AV_SAMPLE_FMT_FLT, kAudioRate, &in_layout,
                                  format, sample_rate, 0, nullptr);
    if (ret >= 0) {
        ret = swr_init(swr_);
    }
    av_channel_layout_uninit(&in_layout);
    av_channel_layout_uninit(&out_layout);

    if (ret < 0) {
        KC_WARN("audio[%s]: cannot convert %d Hz / %d ch input: %s", name_.c_str(), sample_rate,
                channels, ff_error(ret).c_str());
        if (swr_) {
            swr_free(&swr_);
        }
        return;
    }

    in_rate_ = sample_rate;
    in_channels_ = channels;
    in_format_ = format;
    compensation_supported_ = true;
    pending_compensation_ = 0;
    KC_INFO("audio[%s]: input %d Hz, %d ch, %s", name_.c_str(), sample_rate, channels,
            av_get_sample_fmt_name(format));
}

void AudioSource::append_locked(const float* stereo, int frames) {
    if (frames <= 0) {
        return;
    }
    const size_t samples = static_cast<size_t>(frames) * kAudioChannels;
    float peak = peak_;
    bool audible = false;
    for (size_t i = 0; i < samples; ++i) {
        const float value = std::fabs(stereo[i]);
        if (value > kAudibleThreshold) {
            audible = true;
        }
        peak = std::max(peak, value * volume_);
    }
    peak_ = peak;
    if (audible) {
        last_signal_us_ = now_us();
    }
    fifo_.insert(fifo_.end(), stereo, stereo + samples);
}

void AudioSource::push(const void* interleaved, int frames) {
    if (frames <= 0 || interleaved == nullptr) {
        return;
    }
    std::lock_guard<std::mutex> lock(mutex_);
    if (!swr_) {
        return;
    }

    if (pending_compensation_ != 0 && compensation_supported_) {
        // Spread the correction over one second of output: at most 0.1 % speed change,
        // far below anything audible.
        if (swr_set_compensation(swr_, pending_compensation_, kAudioRate) < 0) {
            compensation_supported_ = false;
            KC_WARN("audio[%s]: soft drift compensation unavailable; using pad/drop only",
                    name_.c_str());
        }
        pending_compensation_ = 0;
    }

    const int capacity = std::max(swr_get_out_samples(swr_, frames), 0) + 64;
    convert_buffer_.resize(static_cast<size_t>(capacity) * kAudioChannels);
    uint8_t* out_planes[1] = {reinterpret_cast<uint8_t*>(convert_buffer_.data())};
    const uint8_t* in_planes[1] = {static_cast<const uint8_t*>(interleaved)};
    const int produced = swr_convert(swr_, out_planes, capacity, in_planes, frames);
    if (produced > 0) {
        append_locked(convert_buffer_.data(), produced);
    }
}

void AudioSource::push_silence(int frames) {
    if (frames <= 0) {
        return;
    }
    size_t bytes = 0;
    {
        std::lock_guard<std::mutex> lock(mutex_);
        if (!swr_ || in_format_ == AV_SAMPLE_FMT_NONE) {
            return;
        }
        bytes = static_cast<size_t>(frames) * static_cast<size_t>(in_channels_) *
                static_cast<size_t>(av_get_bytes_per_sample(in_format_));
        if (silence_buffer_.size() * sizeof(float) < bytes) {
            silence_buffer_.assign(bytes / sizeof(float) + 1, 0.0f);
        }
    }
    // All supported input formats (float, s16, s32) encode silence as zero bytes.
    push(silence_buffer_.data(), frames);
}

void AudioSource::set_connected(bool connected) {
    std::lock_guard<std::mutex> lock(mutex_);
    connected_ = connected;
}

void AudioSource::set_volume(float volume) {
    std::lock_guard<std::mutex> lock(mutex_);
    volume_ = volume;
}

void AudioSource::mix_into(float* out, int frames) {
    std::lock_guard<std::mutex> lock(mutex_);

    int available = static_cast<int>((fifo_.size() - read_pos_) / kAudioChannels);

    if (available > kMaxFrames) {
        // The device ran far ahead (stall on our side, clock jump): resync to the target.
        read_pos_ += static_cast<size_t>(available - kTargetFrames) * kAudioChannels;
        available = kTargetFrames;
    }

    if (!active_) {
        if (available < kTargetFrames) {
            return;  // still priming: contribute silence, consume nothing
        }
        active_ = true;
        fill_ema_ = available;
        ticks_since_adjust_ = 0;
    }

    const int take = std::min(available, frames);
    const float* src = fifo_.data() + read_pos_;
    const float volume = volume_;
    for (int i = 0; i < take * kAudioChannels; ++i) {
        out[i] += src[i] * volume;
    }
    read_pos_ += static_cast<size_t>(take) * kAudioChannels;

    if (take < frames) {
        // Underrun: the device stopped delivering (unplugged, or WASAPI loopback with
        // nothing playing). Re-prime so the next samples line up with the clock again.
        active_ = false;
    } else {
        fill_ema_ = fill_ema_ * 0.98 + available * 0.02;
        if (++ticks_since_adjust_ >= kAudioRate / kAudioFrameSamples) {  // about once a second
            ticks_since_adjust_ = 0;
            const double error = fill_ema_ - kTargetFrames;  // > 0: device clock is fast
            const double correction = std::max(-48.0, std::min(48.0, -error * 0.1));
            pending_compensation_ = static_cast<int>(std::lround(correction));
        }
    }

    if (read_pos_ > static_cast<size_t>(kAudioRate) * kAudioChannels) {
        fifo_.erase(fifo_.begin(), fifo_.begin() + static_cast<std::ptrdiff_t>(read_pos_));
        read_pos_ = 0;
    }
}

AudioSourceStatus AudioSource::take_status() {
    std::lock_guard<std::mutex> lock(mutex_);
    AudioSourceStatus status;
    status.connected = connected_;
    status.peak_db = peak_ > 0.000001f ? 20.0f * std::log10(peak_) : -120.0f;
    status.silent_seconds = (now_us() - last_signal_us_) / 1000000.0;
    peak_ = 0.0f;
    return status;
}

// ------------------------------------------------------------------- AudioMixer

AudioMixer::AudioMixer() = default;

AudioMixer::~AudioMixer() {
    stop();
    av_frame_free(&frame_);
    av_packet_free(&packet_);
    if (ctx_) {
        avcodec_free_context(&ctx_);
    }
}

bool AudioMixer::open(const AudioConfig& config, std::string& error) {
    config_ = config;
    if (config.system_enabled) {
        system_ = std::make_unique<AudioSource>("system");
        system_->set_volume(config.system_volume);
    }
    if (config.mic_enabled) {
        mic_ = std::make_unique<AudioSource>("mic");
        mic_->set_volume(config.mic_volume);
    }

    const AVCodec* codec = avcodec_find_encoder(AV_CODEC_ID_AAC);
    if (!codec) {
        error = "This FFmpeg build has no AAC encoder.";
        return false;
    }
    ctx_ = avcodec_alloc_context3(codec);
    if (!ctx_) {
        error = "out of memory";
        return false;
    }
    ctx_->sample_fmt = AV_SAMPLE_FMT_FLTP;
    ctx_->sample_rate = kAudioRate;
    av_channel_layout_default(&ctx_->ch_layout, kAudioChannels);
    ctx_->bit_rate = static_cast<int64_t>(config.bitrate_kbps) * 1000;
    ctx_->time_base = AVRational{1, kAudioRate};
    ctx_->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;

    int ret = avcodec_open2(ctx_, codec, nullptr);
    if (ret < 0) {
        error = "AAC encoder failed to open: " + ff_error(ret);
        return false;
    }
    if (ctx_->frame_size != kAudioFrameSamples) {
        error = "Unexpected AAC frame size " + std::to_string(ctx_->frame_size);
        return false;
    }

    frame_ = av_frame_alloc();
    packet_ = av_packet_alloc();
    if (!frame_ || !packet_) {
        error = "out of memory";
        return false;
    }
    frame_->format = AV_SAMPLE_FMT_FLTP;
    frame_->nb_samples = kAudioFrameSamples;
    frame_->sample_rate = kAudioRate;
    av_channel_layout_copy(&frame_->ch_layout, &ctx_->ch_layout);
    ret = av_frame_get_buffer(frame_, 0);
    if (ret < 0) {
        error = "audio frame allocation failed: " + ff_error(ret);
        return false;
    }
    return true;
}

void AudioMixer::start(int64_t t0_us, std::function<void(AVPacket*)> sink) {
    if (running_.exchange(true)) {
        return;
    }
    t0_us_ = t0_us;
    sink_ = std::move(sink);
    thread_ = std::thread([this] { run(); });
}

void AudioMixer::stop() {
    running_ = false;
    if (thread_.joinable()) {
        thread_.join();
    }
}

void AudioMixer::run() {
    const double frame_us = kAudioFrameSamples * 1000000.0 / kAudioRate;
    // Mix slightly behind the clock so the capture threads have delivered their data.
    const int64_t delay_us = 20000;
    const int64_t offset_samples = static_cast<int64_t>(config_.offset_ms) * kAudioRate / 1000;
    std::vector<float> mix(static_cast<size_t>(kAudioFrameSamples) * kAudioChannels);

    auto index_for = [&](int64_t now) {
        return std::max<int64_t>(0, static_cast<int64_t>((now - t0_us_ - delay_us) / frame_us));
    };
    int64_t index = index_for(now_us());

    while (running_) {
        const int64_t due = t0_us_ + static_cast<int64_t>((index + 1) * frame_us) + delay_us;
        int64_t now = now_us();
        if (now - due > 500000) {
            // Suspended or starved for half a second: skip ahead and leave a gap that
            // matches the gap video will have.
            index = index_for(now);
            continue;
        }
        while (running_ && now < due) {
            sleep_until_us(std::min(due, now + 50000));
            now = now_us();
        }
        if (!running_) {
            break;
        }

        std::fill(mix.begin(), mix.end(), 0.0f);
        if (system_) {
            system_->mix_into(mix.data(), kAudioFrameSamples);
        }
        if (mic_) {
            mic_->mix_into(mix.data(), kAudioFrameSamples);
        }

        if (av_frame_make_writable(frame_) < 0) {
            ++index;
            continue;
        }
        float* left = reinterpret_cast<float*>(frame_->data[0]);
        float* right = reinterpret_cast<float*>(frame_->data[1]);
        for (int i = 0; i < kAudioFrameSamples; ++i) {
            left[i] = std::max(-1.0f, std::min(1.0f, mix[static_cast<size_t>(i) * 2]));
            right[i] = std::max(-1.0f, std::min(1.0f, mix[static_cast<size_t>(i) * 2 + 1]));
        }
        frame_->pts = index * kAudioFrameSamples + offset_samples;

        int ret = avcodec_send_frame(ctx_, frame_);
        if (ret < 0) {
            KC_WARN("audio encoder: send failed: %s", ff_error(ret).c_str());
        }
        while (ret >= 0) {
            ret = avcodec_receive_packet(ctx_, packet_);
            if (ret < 0) {
                break;
            }
            if (sink_) {
                sink_(packet_);
            }
            av_packet_unref(packet_);
        }
        ++index;
    }
}

}  // namespace kc
