/* Wire format between klipper-capture and klipper-kms-helper (a SOCK_SEQPACKET pair).
 * Plain C so both the helper (C) and the engine (C++) can include it. */
#ifndef KLIPPER_KMS_PROTOCOL_H
#define KLIPPER_KMS_PROTOCOL_H

#include <stdint.h>

#define KMS_PROTOCOL_VERSION 1u
#define KMS_MAX_PLANES 8
#define KMS_MAX_FB_PLANES 4

#define KMS_REQUEST_GET_FRAME 1u

#define KMS_PLANE_FLAG_CURSOR 1u
#define KMS_PLANE_FLAG_PRIMARY 2u

struct kms_request {
    uint32_t version;
    uint32_t type;
};

struct kms_plane_info {
    uint32_t plane_id;
    uint32_t crtc_id;
    uint32_t fb_id;
    uint32_t flags;
    uint32_t fb_width;
    uint32_t fb_height;
    uint32_t pixel_format; /* DRM fourcc */
    uint32_t num_fds;      /* DMA-BUF fds that belong to this plane, in ancillary data order */
    uint64_t modifier;
    uint32_t pitches[KMS_MAX_FB_PLANES];
    uint32_t offsets[KMS_MAX_FB_PLANES];
    int32_t crtc_x; /* where the plane sits on its CRTC */
    int32_t crtc_y;
    uint32_t crtc_w;
    uint32_t crtc_h;
    uint32_t src_x; /* which part of the framebuffer it shows, in pixels */
    uint32_t src_y;
    uint32_t src_w;
    uint32_t src_h;
    uint32_t mode_width; /* active mode of the CRTC */
    uint32_t mode_height;
    char connector[32]; /* "DP-1", "HDMI-A-1", "eDP-1" ... as in /sys/class/drm */
};

struct kms_response {
    uint32_t version;
    int32_t status; /* 0 = ok, otherwise a negative errno-style code */
    uint32_t num_planes;
    uint32_t reserved;
    struct kms_plane_info planes[KMS_MAX_PLANES];
    char message[160];
};

#endif
