// In-memory replay buffer: a ring of *encoded* packets.
// Roughly bitrate x seconds of RAM (12 Mbit/s x 35 s = ~55 MB).
#pragma once

#include <cstddef>
#include <cstdint>
#include <deque>
#include <mutex>
#include <vector>

extern "C" {
#include <libavcodec/avcodec.h>
}

namespace kc {

constexpr int kStreamVideo = 0;
constexpr int kStreamAudio = 1;

struct RingPacket {
    AVPacket* pkt = nullptr;  // owned; timestamps are in the encoder time base
    int stream = kStreamVideo;
    int64_t pts_us = 0;       // same instants on the shared engine timeline
    int64_t dts_us = 0;
    bool key = false;
    uint64_t seq = 0;
};

struct RingSnapshot {
    bool ok = false;
    std::vector<RingPacket> packets;  // owned clones; free with free_snapshot()
    int64_t base_us = 0;              // dts of the first video keyframe
    int64_t end_us = 0;               // end of the newest video packet
};

void free_snapshot(RingSnapshot& snapshot);

class PacketRing {
public:
    explicit PacketRing(double retention_seconds);
    ~PacketRing();

    PacketRing(const PacketRing&) = delete;
    PacketRing& operator=(const PacketRing&) = delete;

    void set_retention(double seconds);
    void clear();

    // Clones the packet (reference counted, no data copy).
    void push(int stream, const AVPacket* pkt, AVRational time_base);

    // The last `seconds` of the buffer, extended backwards to the nearest video keyframe,
    // so the clip is `seconds` long plus at most one keyframe interval.
    RingSnapshot snapshot(double seconds);

    double buffered_seconds();
    size_t buffered_bytes();

private:
    struct KeyRef {
        uint64_t seq;
        int64_t pts_us;
    };

    void pop_front_locked();
    void evict_locked();

    std::mutex mutex_;
    std::deque<RingPacket> packets_;
    std::deque<KeyRef> keyframes_;
    uint64_t next_seq_ = 0;
    int64_t retention_us_;
    int64_t newest_video_end_us_ = 0;
    int64_t newest_any_us_ = 0;
    size_t bytes_ = 0;
};

}  // namespace kc
