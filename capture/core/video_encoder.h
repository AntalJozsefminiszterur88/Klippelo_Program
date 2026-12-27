// Video encoder wrapper. Picks the first hardware encoder that actually opens on this
// machine (NVENC, AMF, QSV, VAAPI, Media Foundation), then software encoders.
#pragma once

#include <functional>
#include <string>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavutil/frame.h>
}

#include "core/config.h"

namespace kc {

class VideoEncoder {
public:
    VideoEncoder() = default;
    ~VideoEncoder();

    VideoEncoder(const VideoEncoder&) = delete;
    VideoEncoder& operator=(const VideoEncoder&) = delete;

    bool open(const VideoConfig& config, int width, int height, std::string& error);
    void close();

    // `nv12` is a software NV12 frame; pts is in units of 1/fps.
    // Every produced packet is handed to `sink` (timestamps in time_base()).
    bool encode(AVFrame* nv12, const std::function<void(AVPacket*)>& sink);

    AVCodecContext* context() const { return ctx_; }
    AVRational time_base() const { return ctx_ ? ctx_->time_base : AVRational{1, 60}; }
    const std::string& name() const { return name_; }

private:
    // mf_hardware only matters for the Media Foundation ("*_mf") encoders.
    bool try_open(const std::string& encoder_name, const VideoConfig& config, int width, int height,
                  std::string& error, bool mf_hardware = true);
    bool drain(const std::function<void(AVPacket*)>& sink);

    AVCodecContext* ctx_ = nullptr;
    AVPacket* packet_ = nullptr;
    AVFrame* scratch_ = nullptr;  // YUV420P copy for encoders that cannot take NV12
    bool needs_yuv420p_ = false;
    bool is_vaapi_ = false;
    std::string name_;
};

// Encoder names to try for a codec on this platform, best first.
std::vector<std::string> encoder_candidates(const std::string& codec);

}  // namespace kc
