#include "core/packet_ring.h"

#include <algorithm>

extern "C" {
#include <libavutil/mathematics.h>
}

namespace kc {

namespace {
const AVRational kMicro = {1, 1000000};

int64_t to_us(int64_t ts, AVRational tb) {
    return ts == AV_NOPTS_VALUE ? 0 : av_rescale_q(ts, tb, kMicro);
}
}  // namespace

void free_snapshot(RingSnapshot& snapshot) {
    for (RingPacket& p : snapshot.packets) {
        av_packet_free(&p.pkt);
    }
    snapshot.packets.clear();
    snapshot.ok = false;
}

PacketRing::PacketRing(double retention_seconds)
    : retention_us_(static_cast<int64_t>(retention_seconds * 1000000.0)) {}

PacketRing::~PacketRing() { clear(); }

void PacketRing::set_retention(double seconds) {
    std::lock_guard<std::mutex> lock(mutex_);
    retention_us_ = static_cast<int64_t>(seconds * 1000000.0);
}

void PacketRing::clear() {
    std::lock_guard<std::mutex> lock(mutex_);
    for (RingPacket& p : packets_) {
        av_packet_free(&p.pkt);
    }
    packets_.clear();
    keyframes_.clear();
    bytes_ = 0;
    newest_video_end_us_ = 0;
    newest_any_us_ = 0;
}

void PacketRing::pop_front_locked() {
    RingPacket& front = packets_.front();
    if (!keyframes_.empty() && keyframes_.front().seq == front.seq) {
        keyframes_.pop_front();
    }
    bytes_ -= static_cast<size_t>(front.pkt->size);
    av_packet_free(&front.pkt);
    packets_.pop_front();
}

void PacketRing::evict_locked() {
    // Drop whole GOPs: everything before the second-oldest keyframe may go as soon as
    // that keyframe is older than the retention window. The buffer therefore always
    // starts on a keyframe and always holds at least `retention` seconds.
    while (keyframes_.size() >= 2 &&
           keyframes_[1].pts_us <= newest_video_end_us_ - retention_us_) {
        const uint64_t keep_from = keyframes_[1].seq;
        while (!packets_.empty() && packets_.front().seq < keep_from) {
            pop_front_locked();
        }
    }

    // Safety net for the audio-only case (video not running yet) and for encoders that
    // stop producing keyframes: never keep more than twice the window.
    const int64_t hard_limit = newest_any_us_ - 2 * retention_us_;
    while (!packets_.empty() && packets_.front().pts_us < hard_limit) {
        pop_front_locked();
    }
}

void PacketRing::push(int stream, const AVPacket* pkt, AVRational time_base) {
    AVPacket* clone = av_packet_clone(pkt);
    if (!clone) {
        return;
    }

    RingPacket entry;
    entry.pkt = clone;
    entry.stream = stream;
    entry.pts_us = to_us(pkt->pts, time_base);
    entry.dts_us = pkt->dts == AV_NOPTS_VALUE ? entry.pts_us : to_us(pkt->dts, time_base);
    entry.key = stream == kStreamVideo && (pkt->flags & AV_PKT_FLAG_KEY) != 0;

    std::lock_guard<std::mutex> lock(mutex_);
    entry.seq = next_seq_++;
    if (entry.key) {
        keyframes_.push_back({entry.seq, entry.pts_us});
    }
    if (stream == kStreamVideo) {
        const int64_t duration_us = pkt->duration > 0 ? to_us(pkt->duration, time_base) : 0;
        newest_video_end_us_ = std::max(newest_video_end_us_, entry.pts_us + duration_us);
    }
    newest_any_us_ = std::max(newest_any_us_, entry.pts_us);
    bytes_ += static_cast<size_t>(clone->size);
    packets_.push_back(entry);
    evict_locked();
}

RingSnapshot PacketRing::snapshot(double seconds) {
    RingSnapshot result;
    std::lock_guard<std::mutex> lock(mutex_);
    if (keyframes_.empty() || packets_.empty()) {
        return result;
    }

    const int64_t target_us = newest_video_end_us_ - static_cast<int64_t>(seconds * 1000000.0);

    // Latest keyframe at or before the requested start; if the buffer is shorter than
    // the request, the oldest keyframe.
    KeyRef start = keyframes_.front();
    for (const KeyRef& k : keyframes_) {
        if (k.pts_us <= target_us) {
            start = k;
        } else {
            break;
        }
    }

    const uint64_t front_seq = packets_.front().seq;
    const size_t start_index = static_cast<size_t>(start.seq - front_seq);
    if (start_index >= packets_.size()) {
        return result;
    }

    result.base_us = packets_[start_index].dts_us;
    result.end_us = newest_video_end_us_;
    result.packets.reserve(packets_.size() - start_index);
    for (size_t i = start_index; i < packets_.size(); ++i) {
        const RingPacket& src = packets_[i];
        if (src.stream == kStreamAudio && src.pts_us < result.base_us) {
            continue;
        }
        RingPacket copy = src;
        copy.pkt = av_packet_clone(src.pkt);
        if (copy.pkt) {
            result.packets.push_back(copy);
        }
    }
    result.ok = !result.packets.empty();
    return result;
}

double PacketRing::buffered_seconds() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (keyframes_.empty()) {
        return 0.0;
    }
    return std::max<int64_t>(0, newest_video_end_us_ - keyframes_.front().pts_us) / 1000000.0;
}

size_t PacketRing::buffered_bytes() {
    std::lock_guard<std::mutex> lock(mutex_);
    return bytes_;
}

}  // namespace kc
