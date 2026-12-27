/* klipper-kms-helper
 *
 * Hands the framebuffers that are currently on screen to klipper-capture as DMA-BUF file
 * descriptors. Reading another client's framebuffer handles needs CAP_SYS_ADMIN, so this
 * tiny program carries that capability instead of the whole recorder:
 *
 *     sudo setcap cap_sys_admin+ep klipper-kms-helper
 *
 * It only ever talks over the socket it was started with (argv[1] = fd number), never
 * writes to the DRM device and links against libdrm only.
 */
#define _GNU_SOURCE

#include <errno.h>
#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <time.h>
#include <unistd.h>

#include <xf86drm.h>
#include <xf86drmMode.h>

#include "kms_protocol.h"

#ifndef DRM_PLANE_TYPE_OVERLAY
#define DRM_PLANE_TYPE_OVERLAY 0
#define DRM_PLANE_TYPE_PRIMARY 1
#define DRM_PLANE_TYPE_CURSOR 2
#endif

#define MAX_CACHED_PLANES 48
#define MAX_CRTC_NAMES 16
#define MAX_FDS (KMS_MAX_PLANES * KMS_MAX_FB_PLANES)

struct plane_cache {
    uint32_t plane_id;
    int type; /* -1 = unknown */
    uint32_t prop_crtc_x, prop_crtc_y, prop_crtc_w, prop_crtc_h;
    uint32_t prop_src_x, prop_src_y, prop_src_w, prop_src_h;
};

struct crtc_name {
    uint32_t crtc_id;
    char name[32];
};

static int g_drm = -1;
static struct plane_cache g_planes[MAX_CACHED_PLANES];
static int g_plane_count = 0;
static struct crtc_name g_crtc_names[MAX_CRTC_NAMES];
static int g_crtc_name_count = 0;
static time_t g_crtc_names_at = 0;

static const char *connector_type_name(uint32_t type) {
    switch (type) {
    case DRM_MODE_CONNECTOR_VGA: return "VGA";
    case DRM_MODE_CONNECTOR_DVII: return "DVI-I";
    case DRM_MODE_CONNECTOR_DVID: return "DVI-D";
    case DRM_MODE_CONNECTOR_DVIA: return "DVI-A";
    case DRM_MODE_CONNECTOR_Composite: return "Composite";
    case DRM_MODE_CONNECTOR_SVIDEO: return "SVIDEO";
    case DRM_MODE_CONNECTOR_LVDS: return "LVDS";
    case DRM_MODE_CONNECTOR_Component: return "Component";
    case DRM_MODE_CONNECTOR_9PinDIN: return "DIN";
    case DRM_MODE_CONNECTOR_DisplayPort: return "DP";
    case DRM_MODE_CONNECTOR_HDMIA: return "HDMI-A";
    case DRM_MODE_CONNECTOR_HDMIB: return "HDMI-B";
    case DRM_MODE_CONNECTOR_TV: return "TV";
    case DRM_MODE_CONNECTOR_eDP: return "eDP";
    case DRM_MODE_CONNECTOR_VIRTUAL: return "Virtual";
    case DRM_MODE_CONNECTOR_DSI: return "DSI";
    default: return "Unknown";
    }
}

/* Opens the first card that drives a connected monitor. The device is never chosen by
 * the caller: this program runs with a file capability, so it only ever opens
 * /dev/dri/cardN itself. */
static int open_card(void) {
    for (int i = 0; i < 10; ++i) {
        char name[32];
        snprintf(name, sizeof(name), "/dev/dri/card%d", i);
        int fd = open(name, O_RDWR | O_CLOEXEC);
        if (fd < 0) {
            continue;
        }
        int usable = 0;
        drmModeRes *res = drmModeGetResources(fd);
        if (res) {
            for (int c = 0; c < res->count_connectors && !usable; ++c) {
                drmModeConnector *conn = drmModeGetConnectorCurrent(fd, res->connectors[c]);
                if (conn) {
                    usable = conn->connection == DRM_MODE_CONNECTED && conn->encoder_id != 0;
                    drmModeFreeConnector(conn);
                }
            }
            drmModeFreeResources(res);
        }
        if (usable) {
            return fd;
        }
        close(fd);
    }
    errno = ENODEV;
    return -1;
}

static void cache_planes(void) {
    g_plane_count = 0;
    drmModePlaneRes *res = drmModeGetPlaneResources(g_drm);
    if (!res) {
        return;
    }
    for (uint32_t i = 0; i < res->count_planes && g_plane_count < MAX_CACHED_PLANES; ++i) {
        struct plane_cache *entry = &g_planes[g_plane_count++];
        memset(entry, 0, sizeof(*entry));
        entry->plane_id = res->planes[i];
        entry->type = -1;

        drmModeObjectProperties *props =
            drmModeObjectGetProperties(g_drm, entry->plane_id, DRM_MODE_OBJECT_PLANE);
        if (!props) {
            continue;
        }
        for (uint32_t p = 0; p < props->count_props; ++p) {
            drmModePropertyRes *prop = drmModeGetProperty(g_drm, props->props[p]);
            if (!prop) {
                continue;
            }
            if (strcmp(prop->name, "type") == 0) {
                entry->type = (int)props->prop_values[p];
            } else if (strcmp(prop->name, "CRTC_X") == 0) {
                entry->prop_crtc_x = prop->prop_id;
            } else if (strcmp(prop->name, "CRTC_Y") == 0) {
                entry->prop_crtc_y = prop->prop_id;
            } else if (strcmp(prop->name, "CRTC_W") == 0) {
                entry->prop_crtc_w = prop->prop_id;
            } else if (strcmp(prop->name, "CRTC_H") == 0) {
                entry->prop_crtc_h = prop->prop_id;
            } else if (strcmp(prop->name, "SRC_X") == 0) {
                entry->prop_src_x = prop->prop_id;
            } else if (strcmp(prop->name, "SRC_Y") == 0) {
                entry->prop_src_y = prop->prop_id;
            } else if (strcmp(prop->name, "SRC_W") == 0) {
                entry->prop_src_w = prop->prop_id;
            } else if (strcmp(prop->name, "SRC_H") == 0) {
                entry->prop_src_h = prop->prop_id;
            }
            drmModeFreeProperty(prop);
        }
        drmModeFreeObjectProperties(props);
    }
    drmModeFreePlaneResources(res);
}

/* Which connector does each CRTC drive? Refreshed every few seconds; never probes. */
static void refresh_crtc_names(void) {
    time_t now = time(NULL);
    if (g_crtc_name_count > 0 && now - g_crtc_names_at < 3) {
        return;
    }
    g_crtc_names_at = now;
    g_crtc_name_count = 0;

    drmModeRes *res = drmModeGetResources(g_drm);
    if (!res) {
        return;
    }
    for (int c = 0; c < res->count_connectors && g_crtc_name_count < MAX_CRTC_NAMES; ++c) {
        drmModeConnector *conn = drmModeGetConnectorCurrent(g_drm, res->connectors[c]);
        if (!conn) {
            continue;
        }
        if (conn->connection == DRM_MODE_CONNECTED && conn->encoder_id != 0) {
            drmModeEncoder *enc = drmModeGetEncoder(g_drm, conn->encoder_id);
            if (enc) {
                if (enc->crtc_id != 0) {
                    struct crtc_name *entry = &g_crtc_names[g_crtc_name_count++];
                    entry->crtc_id = enc->crtc_id;
                    snprintf(entry->name, sizeof(entry->name), "%s-%u",
                             connector_type_name(conn->connector_type), conn->connector_type_id);
                }
                drmModeFreeEncoder(enc);
            }
        }
        drmModeFreeConnector(conn);
    }
    drmModeFreeResources(res);
}

static const char *crtc_connector(uint32_t crtc_id) {
    for (int i = 0; i < g_crtc_name_count; ++i) {
        if (g_crtc_names[i].crtc_id == crtc_id) {
            return g_crtc_names[i].name;
        }
    }
    return "";
}

static void close_handles(const uint32_t *handles) {
    for (int i = 0; i < KMS_MAX_FB_PLANES; ++i) {
        if (handles[i] == 0) {
            continue;
        }
        int seen = 0;
        for (int j = 0; j < i; ++j) {
            seen |= handles[j] == handles[i];
        }
        if (!seen) {
            struct drm_gem_close arg;
            memset(&arg, 0, sizeof(arg));
            arg.handle = handles[i];
            drmIoctl(g_drm, DRM_IOCTL_GEM_CLOSE, &arg);
        }
    }
}

/* Fills one plane entry and exports its buffers. Returns 1 if the plane was added. */
static int describe_plane(const struct plane_cache *cache, struct kms_response *resp, int *fds,
                          int *fd_count) {
    drmModePlane *plane = drmModeGetPlane(g_drm, cache->plane_id);
    if (!plane) {
        return 0;
    }
    const uint32_t fb_id = plane->fb_id;
    const uint32_t crtc_id = plane->crtc_id;
    drmModeFreePlane(plane);
    if (fb_id == 0 || crtc_id == 0) {
        return 0;
    }

    drmModeFB2 *fb = drmModeGetFB2(g_drm, fb_id);
    if (!fb) {
        resp->status = -errno;
        snprintf(resp->message, sizeof(resp->message), "drmModeGetFB2 failed: %s", strerror(errno));
        return 0;
    }
    if (fb->handles[0] == 0) {
        drmModeFreeFB2(fb);
        resp->status = -EPERM;
        snprintf(resp->message, sizeof(resp->message),
                 "no permission to read the screen (klipper-kms-helper needs cap_sys_admin)");
        return 0;
    }

    struct kms_plane_info *info = &resp->planes[resp->num_planes];
    memset(info, 0, sizeof(*info));
    info->plane_id = cache->plane_id;
    info->crtc_id = crtc_id;
    info->fb_id = fb_id;
    info->flags = cache->type == DRM_PLANE_TYPE_CURSOR ? KMS_PLANE_FLAG_CURSOR : 0;
    if (cache->type == DRM_PLANE_TYPE_PRIMARY || cache->type < 0) {
        info->flags |= KMS_PLANE_FLAG_PRIMARY;
    }
    info->fb_width = fb->width;
    info->fb_height = fb->height;
    info->pixel_format = fb->pixel_format;
    info->modifier = (fb->flags & DRM_MODE_FB_MODIFIERS) ? fb->modifier : 0x00ffffffffffffffULL;

    int ok = 1;
    const int first_fd = *fd_count;
    for (int i = 0; i < KMS_MAX_FB_PLANES && fb->handles[i] != 0; ++i) {
        int fd = -1;
        if (*fd_count >= MAX_FDS || drmPrimeHandleToFD(g_drm, fb->handles[i], O_CLOEXEC, &fd) != 0) {
            resp->status = -errno;
            snprintf(resp->message, sizeof(resp->message), "DMA-BUF export failed: %s", strerror(errno));
            ok = 0;
            break;
        }
        fds[(*fd_count)++] = fd;
        info->pitches[i] = fb->pitches[i];
        info->offsets[i] = fb->offsets[i];
        info->num_fds++;
    }
    close_handles(fb->handles);
    drmModeFreeFB2(fb);
    if (!ok) {
        while (*fd_count > first_fd) {
            close(fds[--(*fd_count)]);
        }
        return 0;
    }

    drmModeCrtc *crtc = drmModeGetCrtc(g_drm, crtc_id);
    if (crtc) {
        info->mode_width = crtc->mode_valid ? crtc->mode.hdisplay : crtc->width;
        info->mode_height = crtc->mode_valid ? crtc->mode.vdisplay : crtc->height;
        /* Legacy fallback: the CRTC shows the framebuffer from (x, y). */
        info->src_x = crtc->x;
        info->src_y = crtc->y;
        info->src_w = info->mode_width;
        info->src_h = info->mode_height;
        info->crtc_w = info->mode_width;
        info->crtc_h = info->mode_height;
        drmModeFreeCrtc(crtc);
    }

    /* Exact geometry from the atomic properties, when the driver exposes them. */
    int have_geometry = 0;
    if (cache->prop_crtc_w && cache->prop_src_w) {
        drmModeObjectProperties *props =
            drmModeObjectGetProperties(g_drm, cache->plane_id, DRM_MODE_OBJECT_PLANE);
        if (props) {
            uint64_t crtc_w = 0, crtc_h = 0, src_w = 0, src_h = 0, src_x = 0, src_y = 0;
            int64_t crtc_x = 0, crtc_y = 0;
            for (uint32_t p = 0; p < props->count_props; ++p) {
                const uint32_t id = props->props[p];
                const uint64_t value = props->prop_values[p];
                if (id == cache->prop_crtc_x) crtc_x = (int64_t)value;
                else if (id == cache->prop_crtc_y) crtc_y = (int64_t)value;
                else if (id == cache->prop_crtc_w) crtc_w = value;
                else if (id == cache->prop_crtc_h) crtc_h = value;
                else if (id == cache->prop_src_x) src_x = value >> 16;
                else if (id == cache->prop_src_y) src_y = value >> 16;
                else if (id == cache->prop_src_w) src_w = value >> 16;
                else if (id == cache->prop_src_h) src_h = value >> 16;
            }
            drmModeFreeObjectProperties(props);
            if (crtc_w > 0 && crtc_h > 0 && src_w > 0 && src_h > 0) {
                info->crtc_x = (int32_t)crtc_x;
                info->crtc_y = (int32_t)crtc_y;
                info->crtc_w = (uint32_t)crtc_w;
                info->crtc_h = (uint32_t)crtc_h;
                info->src_x = (uint32_t)src_x;
                info->src_y = (uint32_t)src_y;
                info->src_w = (uint32_t)src_w;
                info->src_h = (uint32_t)src_h;
                have_geometry = 1;
            }
        }
    }

    if ((info->flags & KMS_PLANE_FLAG_CURSOR) && !have_geometry) {
        /* Without a position the cursor cannot be drawn in the right place: leave it out. */
        while (*fd_count > first_fd) {
            close(fds[--(*fd_count)]);
        }
        return 0;
    }

    snprintf(info->connector, sizeof(info->connector), "%s", crtc_connector(crtc_id));
    resp->num_planes++;
    return 1;
}

static void build_response(struct kms_response *resp, int *fds, int *fd_count) {
    memset(resp, 0, sizeof(*resp));
    resp->version = KMS_PROTOCOL_VERSION;
    *fd_count = 0;

    if (g_drm < 0) {
        resp->status = -ENODEV;
        snprintf(resp->message, sizeof(resp->message), "no usable DRM device (/dev/dri/card*)");
        return;
    }

    refresh_crtc_names();
    for (int i = 0; i < g_plane_count && resp->num_planes < KMS_MAX_PLANES; ++i) {
        /* Overlay planes are skipped: desktops and games scan out on the primary plane. */
        if (g_planes[i].type == DRM_PLANE_TYPE_OVERLAY) {
            continue;
        }
        describe_plane(&g_planes[i], resp, fds, fd_count);
        if (resp->status == -EPERM) {
            break;
        }
    }

    if (resp->num_planes > 0) {
        resp->status = 0;
        resp->message[0] = '\0';
    } else if (resp->status == 0) {
        resp->status = -ENOENT;
        snprintf(resp->message, sizeof(resp->message), "no active display plane found");
    }
}

static int send_response(int sock, const struct kms_response *resp, const int *fds, int fd_count) {
    struct iovec iov;
    iov.iov_base = (void *)resp;
    iov.iov_len = sizeof(*resp);

    struct msghdr msg;
    memset(&msg, 0, sizeof(msg));
    msg.msg_iov = &iov;
    msg.msg_iovlen = 1;

    union {
        char buf[CMSG_SPACE(sizeof(int) * MAX_FDS)];
        struct cmsghdr align;
    } control;
    if (fd_count > 0) {
        memset(&control, 0, sizeof(control));
        msg.msg_control = control.buf;
        msg.msg_controllen = CMSG_SPACE(sizeof(int) * (size_t)fd_count);
        struct cmsghdr *cmsg = CMSG_FIRSTHDR(&msg);
        cmsg->cmsg_level = SOL_SOCKET;
        cmsg->cmsg_type = SCM_RIGHTS;
        cmsg->cmsg_len = CMSG_LEN(sizeof(int) * (size_t)fd_count);
        memcpy(CMSG_DATA(cmsg), fds, sizeof(int) * (size_t)fd_count);
    }
    return sendmsg(sock, &msg, MSG_NOSIGNAL) < 0 ? -1 : 0;
}

int main(int argc, char **argv) {
    if (argc < 2) {
        fprintf(stderr, "klipper-kms-helper is started by klipper-capture; it is not meant to be run by hand.\n");
        return 2;
    }

    char *end = NULL;
    const long sock_arg = strtol(argv[1], &end, 10);
    struct stat st;
    if (!end || *end != '\0' || sock_arg < 3 || sock_arg > 65535 || fstat((int)sock_arg, &st) != 0 ||
        !S_ISSOCK(st.st_mode)) {
        fprintf(stderr, "klipper-kms-helper: argument 1 must be a socket file descriptor.\n");
        return 2;
    }
    const int sock = (int)sock_arg;

    g_drm = open_card();
    if (g_drm >= 0) {
        drmSetClientCap(g_drm, DRM_CLIENT_CAP_UNIVERSAL_PLANES, 1);
        drmSetClientCap(g_drm, DRM_CLIENT_CAP_ATOMIC, 1); /* exposes plane geometry; optional */
        cache_planes();
    }

    for (;;) {
        struct kms_request req;
        const ssize_t n = recv(sock, &req, sizeof(req), 0);
        if (n == 0) {
            break; /* the recorder went away */
        }
        if (n < 0) {
            if (errno == EINTR) {
                continue;
            }
            break;
        }

        struct kms_response resp;
        int fds[MAX_FDS];
        int fd_count = 0;
        if (n != (ssize_t)sizeof(req) || req.version != KMS_PROTOCOL_VERSION ||
            req.type != KMS_REQUEST_GET_FRAME) {
            memset(&resp, 0, sizeof(resp));
            resp.version = KMS_PROTOCOL_VERSION;
            resp.status = -EPROTO;
            snprintf(resp.message, sizeof(resp.message), "protocol mismatch between recorder and helper");
        } else {
            build_response(&resp, fds, &fd_count);
        }

        const int sent = send_response(sock, &resp, fds, fd_count);
        for (int i = 0; i < fd_count; ++i) {
            close(fds[i]);
        }
        if (sent != 0) {
            break;
        }
    }

    if (g_drm >= 0) {
        close(g_drm);
    }
    return 0;
}
