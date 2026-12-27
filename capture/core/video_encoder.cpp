#include "core/video_encoder.h"

#include <algorithm>
#include <climits>
#include <cstring>

extern "C" {
#include <libavutil/hwcontext.h>
#include <libavutil/opt.h>
}

#include "core/common.h"

namespace kc {

namespace {

bool is_software_yuv420p_only(const std::string& name) {
    return name == "libopenh264" || name == "libx265" || name == "libsvtav1" || name == "libaom-av1";
}

bool ends_with(const std::string& value, const char* suffix) {
    const size_t n = std::strlen(suffix);
    return value.size() >= n && value.compare(value.size() - n, n, suffix) == 0;
}

void set_opt(AVDictionary** dict, const char* key, const char* value) {
    av_dict_set(dict, key, value, 0);
}

}  // namespace

std::vector<std::string> encoder_candidates(const std::string& codec) {
    std::vector<std::string> list;
    const std::string prefix = codec == "hevc" ? "hevc" : codec == "av1" ? "av1" : "h264";

    list.push_back(prefix + "_nvenc");
#if defined(_WIN32)
    list.push_back(prefix + "_amf");
    list.push_back(prefix + "_qsv");
    if (prefix != "av1") {
        list.push_back(prefix + "_mf");
    }
#else
    list.push_back(prefix + "_vaapi");
    list.push_back(prefix + "_qsv");
#endif

    if (prefix == "h264") {
        list.push_back("libx264");
        list.push_back("libopenh264");
    } else if (prefix == "hevc") {
        list.push_back("libx265");
    } else {
        list.push_back("libsvtav1");
    }
    return list;
}

VideoEncoder::~VideoEncoder() { close(); }

void VideoEncoder::close() {
    if (ctx_) {
        avcodec_free_context(&ctx_);
    }
    av_packet_free(&packet_);
    av_frame_free(&scratch_);
    needs_yuv420p_ = false;
    is_vaapi_ = false;
    name_.clear();
}

bool VideoEncoder::open(const VideoConfig& config, int width, int height, std::string& error) {
    close();

    std::vector<std::string> candidates;
    if (!config.encoder.empty()) {
        candidates.push_back(config.encoder);
    }
    for (const std::string& name : encoder_candidates(config.codec)) {
        if (std::find(candidates.begin(), candidates.end(), name) == candidates.end()) {
            candidates.push_back(name);
        }
    }
    // A codec nobody can encode on this machine must not leave the user without clips.
    if (config.codec != "h264") {
        for (const std::string& name : encoder_candidates("h264")) {
            if (std::find(candidates.begin(), candidates.end(), name) == candidates.end()) {
                candidates.push_back(name);
            }
        }
    }

    std::string attempts;
    for (const std::string& name : candidates) {
        std::string reason;
        bool opened = try_open(name, config, width, height, reason);
        if (!opened && ends_with(name, "_mf")) {
            // Hardware Media Foundation encoders often give no stream header up front;
            // the software one is the last resort on a build without libx264.
            std::string software_reason;
            opened = try_open(name, config, width, height, software_reason, false);
            if (!opened) {
                reason += " / software: " + software_reason;
            }
        }
        if (opened) {
            KC_INFO("video encoder: %s (%dx%d @ %d fps, %d kbit/s)", name.c_str(), width, height,
                    config.fps, config.bitrate_kbps);
            return true;
        }
        attempts += (attempts.empty() ? "" : "; ") + name + ": " + reason;
    }

    error = "No usable video encoder. Tried " + attempts;
    return false;
}

bool VideoEncoder::try_open(const std::string& encoder_name, const VideoConfig& config, int width,
                            int height, std::string& error, bool mf_hardware) {
    const AVCodec* codec = avcodec_find_encoder_by_name(encoder_name.c_str());
    if (!codec) {
        error = "not in this FFmpeg build";
        return false;
    }

    AVCodecContext* c = avcodec_alloc_context3(codec);
    if (!c) {
        error = "out of memory";
        return false;
    }

    const bool vaapi = ends_with(encoder_name, "_vaapi");
    const bool yuv420p = is_software_yuv420p_only(encoder_name);
    const int64_t bitrate = static_cast<int64_t>(config.bitrate_kbps) * 1000;

    c->width = width;
    c->height = height;
    c->time_base = AVRational{1, config.fps};
    c->framerate = AVRational{config.fps, 1};
    c->gop_size = config.fps;  // one keyframe per second: replay cuts land within 1 s
    c->max_b_frames = 0;       // pts == dts, simpler and cheaper for live capture
    c->bit_rate = bitrate;
    c->rc_max_rate = bitrate * 3 / 2;
    c->rc_buffer_size = static_cast<int>(std::min<int64_t>(bitrate * 2, INT_MAX));
    c->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;  // MP4 needs the parameter sets out of band
    c->color_range = AVCOL_RANGE_MPEG;
    c->colorspace = AVCOL_SPC_BT709;
    c->color_primaries = AVCOL_PRI_BT709;
    c->color_trc = AVCOL_TRC_BT709;
    c->pix_fmt = vaapi ? AV_PIX_FMT_VAAPI : (yuv420p ? AV_PIX_FMT_YUV420P : AV_PIX_FMT_NV12);

    if (vaapi) {
        AVBufferRef* device = nullptr;
        int ret = av_hwdevice_ctx_create(&device, AV_HWDEVICE_TYPE_VAAPI, nullptr, nullptr, 0);
        if (ret < 0) {
            error = "no VAAPI device (" + ff_error(ret) + ")";
            avcodec_free_context(&c);
            return false;
        }
        AVBufferRef* frames_ref = av_hwframe_ctx_alloc(device);
        av_buffer_unref(&device);
        if (!frames_ref) {
            error = "out of memory";
            avcodec_free_context(&c);
            return false;
        }
        AVHWFramesContext* frames = reinterpret_cast<AVHWFramesContext*>(frames_ref->data);
        frames->format = AV_PIX_FMT_VAAPI;
        frames->sw_format = AV_PIX_FMT_NV12;
        frames->width = width;
        frames->height = height;
        frames->initial_pool_size = 16;
        ret = av_hwframe_ctx_init(frames_ref);
        if (ret < 0) {
            error = "VAAPI frame pool failed (" + ff_error(ret) + ")";
            av_buffer_unref(&frames_ref);
            avcodec_free_context(&c);
            return false;
        }
        c->hw_frames_ctx = frames_ref;  // the context takes ownership of this reference
    }

    AVDictionary* opts = nullptr;
    if (ends_with(encoder_name, "_nvenc")) {
        set_opt(&opts, "preset", "p4");
        set_opt(&opts, "tune", "hq");
        set_opt(&opts, "rc", "vbr");
        if (encoder_name == "h264_nvenc") {
            set_opt(&opts, "profile", "high");
        }
    } else if (encoder_name == "libx264") {
        set_opt(&opts, "preset", "veryfast");
        set_opt(&opts, "tune", "zerolatency");
    } else if (encoder_name == "libx265") {
        set_opt(&opts, "preset", "ultrafast");
        set_opt(&opts, "tune", "zerolatency");
    } else if (encoder_name == "libsvtav1") {
        set_opt(&opts, "preset", "10");
    } else if (ends_with(encoder_name, "_mf") && mf_hardware) {
        set_opt(&opts, "hw_encoding", "1");
    }

    const int ret = avcodec_open2(c, codec, &opts);
    av_dict_free(&opts);
    if (ret < 0) {
        error = ff_error(ret);
        avcodec_free_context(&c);
        return false;
    }

    if (c->extradata_size <= 0) {
        // Without global headers the MP4 muxer cannot describe the stream.
        error = "encoder gives no global header";
        avcodec_free_context(&c);
        return false;
    }

    AVFrame* scratch = nullptr;
    if (yuv420p) {
        scratch = av_frame_alloc();
        if (scratch) {
            scratch->format = AV_PIX_FMT_YUV420P;
            scratch->width = width;
            scratch->height = height;
            if (av_frame_get_buffer(scratch, 32) < 0) {
                av_frame_free(&scratch);
            }
        }
        if (!scratch) {
            error = "out of memory";
            avcodec_free_context(&c);
            return false;
        }
    }

    AVPacket* packet = av_packet_alloc();
    if (!packet) {
        error = "out of memory";
        av_frame_free(&scratch);
        avcodec_free_context(&c);
        return false;
    }

    ctx_ = c;
    packet_ = packet;
    scratch_ = scratch;
    needs_yuv420p_ = yuv420p;
    is_vaapi_ = vaapi;
    name_ = encoder_name;
    return true;
}

bool VideoEncoder::drain(const std::function<void(AVPacket*)>& sink) {
    for (;;) {
        const int ret = avcodec_receive_packet(ctx_, packet_);
        if (ret == AVERROR(EAGAIN) || ret == AVERROR_EOF) {
            return true;
        }
        if (ret < 0) {
            KC_WARN("video encoder: receive failed: %s", ff_error(ret).c_str());
            return false;
        }
        if (packet_->duration <= 0) {
            packet_->duration = 1;
        }
        sink(packet_);
        av_packet_unref(packet_);
    }
}

bool VideoEncoder::encode(AVFrame* nv12, const std::function<void(AVPacket*)>& sink) {
    if (!ctx_) {
        return false;
    }

    AVFrame* input = nv12;
    if (needs_yuv420p_) {
        if (av_frame_make_writable(scratch_) < 0) {
            return false;
        }
        const int w = ctx_->width;
        const int h = ctx_->height;
        for (int row = 0; row < h; ++row) {
            std::memcpy(scratch_->data[0] + row * scratch_->linesize[0],
                        nv12->data[0] + row * nv12->linesize[0], static_cast<size_t>(w));
        }
        for (int row = 0; row < h / 2; ++row) {
            const uint8_t* src = nv12->data[1] + row * nv12->linesize[1];
            uint8_t* du = scratch_->data[1] + row * scratch_->linesize[1];
            uint8_t* dv = scratch_->data[2] + row * scratch_->linesize[2];
            for (int col = 0; col < w / 2; ++col) {
                du[col] = src[col * 2];
                dv[col] = src[col * 2 + 1];
            }
        }
        scratch_->pts = nv12->pts;
        input = scratch_;
    }

    AVFrame* hw = nullptr;
    if (is_vaapi_) {
        hw = av_frame_alloc();
        if (!hw || av_hwframe_get_buffer(ctx_->hw_frames_ctx, hw, 0) < 0 ||
            av_hwframe_transfer_data(hw, input, 0) < 0) {
            av_frame_free(&hw);
            KC_WARN("video encoder: VAAPI upload failed");
            return false;
        }
        hw->pts = input->pts;
        input = hw;
    }

    int ret = avcodec_send_frame(ctx_, input);
    if (ret == AVERROR(EAGAIN)) {
        drain(sink);
        ret = avcodec_send_frame(ctx_, input);
    }
    av_frame_free(&hw);
    if (ret < 0) {
        KC_WARN("video encoder: send failed: %s", ff_error(ret).c_str());
        return false;
    }
    return drain(sink);
}

}  // namespace kc
