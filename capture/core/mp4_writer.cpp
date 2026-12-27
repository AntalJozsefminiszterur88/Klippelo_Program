#include "core/mp4_writer.h"

#include <filesystem>
#include <system_error>

extern "C" {
#include <libavutil/dict.h>
#include <libavutil/mathematics.h>
}

#include "core/common.h"

namespace kc {

namespace {

const AVRational kMicro = {1, 1000000};

std::filesystem::path fs_path(const std::string& utf8) {
    return std::filesystem::u8path(utf8);
}

void remove_quietly(const std::string& path) {
    std::error_code ec;
    std::filesystem::remove(fs_path(path), ec);
}

AVStream* add_stream(AVFormatContext* oc, const StreamParams& params) {
    AVStream* stream = avformat_new_stream(oc, nullptr);
    if (!stream) {
        return nullptr;
    }
    if (avcodec_parameters_copy(stream->codecpar, params.par) < 0) {
        return nullptr;
    }
    stream->codecpar->codec_tag = 0;
    stream->time_base = params.time_base;
    return stream;
}

// Opens "<path>" for writing as MP4 with the given streams and writes the header.
bool open_mp4(const std::string& path, const std::shared_ptr<StreamParams>& video,
              const std::shared_ptr<StreamParams>& audio, bool faststart, AVFormatContext** out,
              int* audio_index, std::string& error) {
    AVFormatContext* oc = nullptr;
    int ret = avformat_alloc_output_context2(&oc, nullptr, "mp4", path.c_str());
    if (ret < 0 || !oc) {
        error = "cannot create MP4 muxer: " + ff_error(ret);
        return false;
    }

    *audio_index = -1;
    if (!add_stream(oc, *video)) {
        error = "cannot add the video stream";
        avformat_free_context(oc);
        return false;
    }
    if (audio) {
        AVStream* stream = add_stream(oc, *audio);
        if (!stream) {
            error = "cannot add the audio stream";
            avformat_free_context(oc);
            return false;
        }
        *audio_index = stream->index;
    }

    ret = avio_open(&oc->pb, path.c_str(), AVIO_FLAG_WRITE);
    if (ret < 0) {
        error = "cannot open " + path + ": " + ff_error(ret);
        avformat_free_context(oc);
        return false;
    }

    av_dict_set(&oc->metadata, "creation_time", utc_iso8601_now().c_str(), 0);
    av_dict_set(&oc->metadata, "encoder", "Klippelo Program built-in recorder", 0);

    AVDictionary* opts = nullptr;
    if (faststart) {
        av_dict_set(&opts, "movflags", "+faststart", 0);
    }
    ret = avformat_write_header(oc, &opts);
    av_dict_free(&opts);
    if (ret < 0) {
        error = "cannot write the MP4 header: " + ff_error(ret);
        avio_closep(&oc->pb);
        avformat_free_context(oc);
        return false;
    }

    *out = oc;
    return true;
}

}  // namespace

// ------------------------------------------------------------------- StreamParams

StreamParams::~StreamParams() {
    if (par) {
        avcodec_parameters_free(&par);
    }
}

std::shared_ptr<StreamParams> StreamParams::from_context(const AVCodecContext* ctx) {
    auto params = std::make_shared<StreamParams>();
    params->par = avcodec_parameters_alloc();
    if (!params->par || avcodec_parameters_from_context(params->par, ctx) < 0) {
        return nullptr;
    }
    params->time_base = ctx->time_base;
    return params;
}

// ---------------------------------------------------------------------- helpers

bool rename_utf8(const std::string& from, const std::string& to, std::string& error) {
    std::error_code ec;
    std::filesystem::rename(fs_path(from), fs_path(to), ec);
    if (ec) {
        error = "rename failed: " + ec.message();
        return false;
    }
    return true;
}

bool path_exists_utf8(const std::string& path) {
    std::error_code ec;
    return std::filesystem::exists(fs_path(path), ec);
}

bool create_directories_utf8(const std::string& path) {
    std::error_code ec;
    std::filesystem::create_directories(fs_path(path), ec);
    return !ec;
}

std::string join_path_utf8(const std::string& dir, const std::string& name) {
    return (fs_path(dir) / fs_path(name)).u8string();
}

// ------------------------------------------------------------------- write_clip

bool write_clip(const std::string& final_path, const RingSnapshot& snapshot,
                const std::shared_ptr<StreamParams>& video,
                const std::shared_ptr<StreamParams>& audio, double& duration_seconds,
                std::string& error) {
    if (!snapshot.ok || !video) {
        error = "The replay buffer is empty.";
        return false;
    }

    const std::string part_path = final_path + ".part";
    AVFormatContext* oc = nullptr;
    int audio_index = -1;
    if (!open_mp4(part_path, video, audio, /*faststart=*/true, &oc, &audio_index, error)) {
        remove_quietly(part_path);
        return false;
    }

    // Rebase every stream so the clip starts at zero. Video uses the native timestamp of
    // its first packet (exact); audio uses the same instant converted to its time base.
    int64_t video_base = 0;
    for (const RingPacket& p : snapshot.packets) {
        if (p.stream == kStreamVideo) {
            video_base = p.pkt->dts != AV_NOPTS_VALUE ? p.pkt->dts : p.pkt->pts;
            break;
        }
    }
    const int64_t audio_base =
        audio ? av_rescale_q(snapshot.base_us, kMicro, audio->time_base) : 0;

    AVPacket* out = av_packet_alloc();
    bool ok = out != nullptr;
    for (const RingPacket& p : snapshot.packets) {
        if (!ok) {
            break;
        }
        const bool is_video = p.stream == kStreamVideo;
        if (!is_video && audio_index < 0) {
            continue;
        }
        if (av_packet_ref(out, p.pkt) < 0) {
            ok = false;
            error = "out of memory";
            break;
        }

        const int64_t base = is_video ? video_base : audio_base;
        const AVRational src_tb = is_video ? video->time_base : audio->time_base;
        if (out->pts == AV_NOPTS_VALUE) {
            out->pts = out->dts;
        }
        if (out->dts == AV_NOPTS_VALUE) {
            out->dts = out->pts;
        }
        out->pts -= base;
        out->dts -= base;
        if (!is_video && out->pts < 0) {
            av_packet_unref(out);
            continue;
        }

        out->stream_index = is_video ? 0 : audio_index;
        av_packet_rescale_ts(out, src_tb, oc->streams[out->stream_index]->time_base);
        out->pos = -1;

        const int ret = av_interleaved_write_frame(oc, out);  // takes over the reference
        if (ret < 0) {
            ok = false;
            error = "write failed: " + ff_error(ret);
        }
    }
    av_packet_free(&out);

    const int trailer = av_write_trailer(oc);
    if (ok && trailer < 0) {
        ok = false;
        error = "cannot finalise the MP4: " + ff_error(trailer);
    }
    avio_closep(&oc->pb);
    avformat_free_context(oc);

    if (!ok) {
        remove_quietly(part_path);
        return false;
    }
    if (!rename_utf8(part_path, final_path, error)) {
        remove_quietly(part_path);
        return false;
    }

    duration_seconds = (snapshot.end_us - snapshot.base_us) / 1000000.0;
    return true;
}

// --------------------------------------------------------------------- Recorder

Recorder::~Recorder() { close(); }

bool Recorder::open(const std::string& final_path, const std::shared_ptr<StreamParams>& video,
                    const std::shared_ptr<StreamParams>& audio, std::string& error) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (oc_) {
        error = "A recording is already running.";
        return false;
    }
    if (!video) {
        error = "Video is not running yet.";
        return false;
    }

    const std::string part_path = final_path + ".part";
    AVFormatContext* oc = nullptr;
    int audio_index = -1;
    if (!open_mp4(part_path, video, audio, /*faststart=*/false, &oc, &audio_index, error)) {
        remove_quietly(part_path);
        return false;
    }

    oc_ = oc;
    video_ = video;
    audio_ = audio;
    audio_index_ = audio_index;
    started_ = false;
    base_us_ = 0;
    last_us_ = 0;
    final_path_ = final_path;
    part_path_ = part_path;
    return true;
}

void Recorder::write(int stream, const AVPacket* pkt, int64_t pts_us, int64_t dts_us, bool key) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!oc_) {
        return;
    }
    const bool is_video = stream == kStreamVideo;
    if (!started_) {
        if (!is_video || !key) {
            return;  // wait for a keyframe so the file starts decodable
        }
        started_ = true;
        base_us_ = dts_us;
    }
    if (!is_video && (audio_index_ < 0 || pts_us < base_us_)) {
        return;
    }

    AVPacket* out = av_packet_clone(pkt);
    if (!out) {
        return;
    }
    const AVRational src_tb = is_video ? video_->time_base : audio_->time_base;
    const int64_t base = av_rescale_q(base_us_, kMicro, src_tb);
    if (out->pts == AV_NOPTS_VALUE) {
        out->pts = out->dts;
    }
    if (out->dts == AV_NOPTS_VALUE) {
        out->dts = out->pts;
    }
    out->pts -= base;
    out->dts -= base;
    if (out->dts < 0) {
        out->dts = 0;
    }
    if (out->pts < out->dts) {
        out->pts = out->dts;
    }
    out->stream_index = is_video ? 0 : audio_index_;
    av_packet_rescale_ts(out, src_tb, oc_->streams[out->stream_index]->time_base);
    out->pos = -1;

    const int ret = av_interleaved_write_frame(oc_, out);
    if (ret < 0) {
        KC_WARN("recording: write failed: %s", ff_error(ret).c_str());
    }
    av_packet_free(&out);
    if (is_video) {
        last_us_ = pts_us;
    }
}

double Recorder::close() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (!oc_) {
        return 0.0;
    }
    const int trailer = av_write_trailer(oc_);
    avio_closep(&oc_->pb);
    avformat_free_context(oc_);
    oc_ = nullptr;

    const double duration = started_ ? (last_us_ - base_us_) / 1000000.0 : 0.0;
    std::string error;
    if (!started_ || trailer < 0) {
        KC_WARN("recording: nothing usable was written, discarding %s", part_path_.c_str());
        remove_quietly(part_path_);
    } else if (!rename_utf8(part_path_, final_path_, error)) {
        KC_WARN("recording: %s", error.c_str());
    }
    video_.reset();
    audio_.reset();
    started_ = false;
    return duration;
}

bool Recorder::is_open() {
    std::lock_guard<std::mutex> lock(mutex_);
    return oc_ != nullptr;
}

std::string Recorder::path() {
    std::lock_guard<std::mutex> lock(mutex_);
    return final_path_;
}

double Recorder::seconds() {
    std::lock_guard<std::mutex> lock(mutex_);
    return (oc_ && started_) ? (last_us_ - base_us_) / 1000000.0 : 0.0;
}

}  // namespace kc
