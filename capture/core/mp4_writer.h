// MP4 output: one-shot clip writer for replays and a streaming writer for manual recordings.
// Packets are never re-encoded, so two clips cut from the same buffer contain bit-identical
// video packets (the clip merger relies on that to detect overlaps).
#pragma once

#include <memory>
#include <mutex>
#include <string>

extern "C" {
#include <libavcodec/avcodec.h>
#include <libavformat/avformat.h>
}

#include "core/packet_ring.h"

namespace kc {

// Immutable description of one encoded stream (codec parameters incl. extradata).
struct StreamParams {
    AVCodecParameters* par = nullptr;
    AVRational time_base{1, 1};

    StreamParams() = default;
    ~StreamParams();
    StreamParams(const StreamParams&) = delete;
    StreamParams& operator=(const StreamParams&) = delete;

    static std::shared_ptr<StreamParams> from_context(const AVCodecContext* ctx);
};

// Writes `snapshot` to `final_path` (through "<final_path>.part" and an atomic rename, so
// a watcher never sees a half-written file). Returns the clip duration through
// `duration_seconds`.
bool write_clip(const std::string& final_path, const RingSnapshot& snapshot,
                const std::shared_ptr<StreamParams>& video,
                const std::shared_ptr<StreamParams>& audio, double& duration_seconds,
                std::string& error);

// Long-form recording fed with live packets. Starts at the first video keyframe it sees.
class Recorder {
public:
    Recorder() = default;
    ~Recorder();

    bool open(const std::string& final_path, const std::shared_ptr<StreamParams>& video,
              const std::shared_ptr<StreamParams>& audio, std::string& error);
    void write(int stream, const AVPacket* pkt, int64_t pts_us, int64_t dts_us, bool key);
    // Finalises the file. Returns the recorded duration in seconds.
    double close();

    bool is_open();
    std::string path();
    double seconds();

private:
    std::mutex mutex_;
    AVFormatContext* oc_ = nullptr;
    std::shared_ptr<StreamParams> video_;
    std::shared_ptr<StreamParams> audio_;
    int audio_index_ = -1;
    bool started_ = false;
    int64_t base_us_ = 0;
    int64_t last_us_ = 0;
    std::string final_path_;
    std::string part_path_;
};

// UTF-8 aware rename that replaces an existing destination.
bool rename_utf8(const std::string& from, const std::string& to, std::string& error);
bool path_exists_utf8(const std::string& path);
bool create_directories_utf8(const std::string& path);
std::string join_path_utf8(const std::string& dir, const std::string& name);

}  // namespace kc
