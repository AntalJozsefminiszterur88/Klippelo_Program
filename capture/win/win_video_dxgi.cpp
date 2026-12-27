// Windows screen capture: DXGI Desktop Duplication.
//
// The desktop image stays on the GPU: it is copied, converted from BGRA to NV12 (and scaled
// if requested) by the D3D11 video processor, and only the small NV12 result is read back
// for the encoder. If the video processor is unavailable, the BGRA image is read back and
// converted on the CPU instead.
#include <windows.h>

#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

extern "C" {
#include <libswscale/swscale.h>
}

#include "core/common.h"
#include "core/platform.h"
#include "win/win_common.h"

using Microsoft::WRL::ComPtr;

namespace kc {

namespace {

struct OutputChoice {
    ComPtr<IDXGIAdapter1> adapter;
    ComPtr<IDXGIOutput> output;
    DXGI_OUTPUT_DESC desc{};
    bool found = false;
};

bool is_primary(const DXGI_OUTPUT_DESC& desc) {
    return desc.DesktopCoordinates.left == 0 && desc.DesktopCoordinates.top == 0;
}

OutputChoice choose_output(const std::string& wanted) {
    OutputChoice exact;
    OutputChoice primary;
    OutputChoice first;

    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) {
        return exact;
    }
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; ++a) {
        ComPtr<IDXGIOutput> output;
        for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; ++o) {
            DXGI_OUTPUT_DESC desc{};
            if (SUCCEEDED(output->GetDesc(&desc)) && desc.AttachedToDesktop) {
                OutputChoice choice;
                choice.adapter = adapter;
                choice.output = output;
                choice.desc = desc;
                choice.found = true;
                if (!first.found) {
                    first = choice;
                }
                if (!primary.found && is_primary(desc)) {
                    primary = choice;
                }
                if (!wanted.empty() && !exact.found && win::to_utf8(desc.DeviceName) == wanted) {
                    exact = choice;
                }
            }
            output.Reset();
        }
        adapter.Reset();
    }

    if (exact.found) {
        return exact;
    }
    if (!wanted.empty()) {
        KC_WARN("monitor %s not found, using the primary monitor", wanted.c_str());
    }
    return primary.found ? primary : first;
}

std::string hr_text(const char* what, HRESULT hr) {
    char buffer[160];
    std::snprintf(buffer, sizeof(buffer), "%s failed (0x%08lX)", what, static_cast<unsigned long>(hr));
    return buffer;
}

class DxgiCapture final : public VideoCapture {
public:
    ~DxgiCapture() override {
        if (sws_) {
            sws_freeContext(sws_);
        }
    }

    bool open(const VideoConfig& config, std::string& error) override {
        draw_cursor_ = config.draw_cursor;

        OutputChoice choice = choose_output(config.monitor);
        if (!choice.found) {
            error = "No monitor is attached to the desktop.";
            return false;
        }

        const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0,
                                            D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0};
        D3D_FEATURE_LEVEL level{};
        HRESULT hr = D3D11CreateDevice(
            choice.adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, levels,
            static_cast<UINT>(std::size(levels)), D3D11_SDK_VERSION, &device_, &level, &context_);
        if (FAILED(hr)) {
            hr = D3D11CreateDevice(choice.adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                                   D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels + 1,
                                   static_cast<UINT>(std::size(levels)) - 1, D3D11_SDK_VERSION,
                                   &device_, &level, &context_);
        }
        if (FAILED(hr)) {
            error = hr_text("D3D11CreateDevice", hr);
            return false;
        }

        ComPtr<IDXGIOutput1> output1;
        hr = choice.output.As(&output1);
        if (FAILED(hr)) {
            error = hr_text("IDXGIOutput1", hr);
            return false;
        }
        hr = output1->DuplicateOutput(device_.Get(), &duplication_);
        if (FAILED(hr)) {
            // E_ACCESSDENIED: secure desktop (UAC, lock screen). DXGI_ERROR_UNSUPPORTED: the
            // output belongs to another GPU than the one that renders the desktop.
            error = hr_text("DuplicateOutput", hr);
            return false;
        }

        DXGI_OUTDUPL_DESC dd{};
        duplication_->GetDesc(&dd);
        // The duplicated surface is always in the panel's native orientation, and so is this
        // size. Rotation is not applied in this version: a portrait monitor is recorded
        // sideways (undistorted) until the video processor rotation is wired up.
        const int src_w = static_cast<int>(dd.ModeDesc.Width);
        const int src_h = static_cast<int>(dd.ModeDesc.Height);
        if (dd.Rotation != DXGI_MODE_ROTATION_IDENTITY && dd.Rotation != DXGI_MODE_ROTATION_UNSPECIFIED) {
            KC_WARN("the monitor is rotated; rotated displays are recorded unrotated in this version");
        }
        if (src_w <= 0 || src_h <= 0) {
            error = "The monitor reports an empty display mode.";
            return false;
        }

        out_w_ = src_w;
        out_h_ = src_h;
        if (config.max_height > 0 && src_h > config.max_height) {
            out_h_ = config.max_height;
            out_w_ = static_cast<int>(std::lround(static_cast<double>(src_w) * out_h_ / src_h));
        }
        out_w_ = std::max(2, out_w_ & ~1);
        out_h_ = std::max(2, out_h_ & ~1);
        name_ = "dxgi";
        return true;
    }

    int width() const override { return out_w_; }
    int height() const override { return out_h_; }
    std::string backend_name() const override { return name_.empty() ? "dxgi" : name_; }

    GrabResult grab(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) override {
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> resource;
        HRESULT hr = duplication_->AcquireNextFrame(0, &info, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) {
            return GrabResult::NoSignal;  // nothing changed on screen
        }
        if (FAILED(hr)) {
            return GrabResult::Lost;  // mode change, GPU switch, secure desktop, ...
        }

        bool changed = false;
        bool failed = false;

        // LastPresentTime == 0 means "only the pointer changed". The very first frame is
        // taken regardless, or a static desktop would stay black until something repaints.
        if (resource && (info.LastPresentTime.QuadPart != 0 || !have_image_)) {
            ComPtr<ID3D11Texture2D> texture;
            if (SUCCEEDED(resource.As(&texture))) {
                D3D11_TEXTURE2D_DESC desc{};
                texture->GetDesc(&desc);
                if (!ensure_resources(desc)) {
                    failed = true;
                } else {
                    context_->CopyResource(desktop_copy_.Get(), texture.Get());
                    have_image_ = true;
                    changed = true;
                }
            }
        }

        if (info.LastMouseUpdateTime.QuadPart != 0) {
            cursor_visible_ = info.PointerPosition.Visible != FALSE;
            cursor_x_ = info.PointerPosition.Position.x;
            cursor_y_ = info.PointerPosition.Position.y;
            changed = true;
        }
        if (info.PointerShapeBufferSize > 0 && draw_cursor_) {
            update_cursor_shape(info.PointerShapeBufferSize);
            changed = true;
        }

        duplication_->ReleaseFrame();

        if (failed) {
            return GrabResult::Lost;
        }
        if (!have_image_ || !changed) {
            return GrabResult::NoSignal;
        }

        if (!convert(y, y_stride, uv, uv_stride)) {
            return GrabResult::Lost;
        }
        if (draw_cursor_) {
            draw_cursor(y, y_stride, uv, uv_stride);
        }
        return GrabResult::Ok;
    }

private:
    // (Re)creates everything that depends on the size/format of the desktop texture.
    bool ensure_resources(const D3D11_TEXTURE2D_DESC& src) {
        if (desktop_copy_ && static_cast<int>(src.Width) == src_w_ &&
            static_cast<int>(src.Height) == src_h_ && src.Format == src_format_) {
            return true;
        }

        desktop_copy_.Reset();
        bgra_staging_.Reset();
        nv12_texture_.Reset();
        nv12_staging_.Reset();
        input_view_.Reset();
        output_view_.Reset();
        processor_.Reset();
        enumerator_.Reset();
        if (sws_) {
            sws_freeContext(sws_);
            sws_ = nullptr;
        }

        src_w_ = static_cast<int>(src.Width);
        src_h_ = static_cast<int>(src.Height);
        src_format_ = src.Format;

        D3D11_TEXTURE2D_DESC copy{};
        copy.Width = src.Width;
        copy.Height = src.Height;
        copy.MipLevels = 1;
        copy.ArraySize = 1;
        copy.Format = src.Format;
        copy.SampleDesc.Count = 1;
        copy.Usage = D3D11_USAGE_DEFAULT;
        copy.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        HRESULT hr = device_->CreateTexture2D(&copy, nullptr, &desktop_copy_);
        if (FAILED(hr)) {
            KC_ERROR("%s", hr_text("CreateTexture2D(desktop copy)", hr).c_str());
            return false;
        }

        use_processor_ = setup_video_processor();
        if (!use_processor_) {
            if (src.Format != DXGI_FORMAT_B8G8R8A8_UNORM) {
                KC_ERROR("unsupported desktop format %d without a video processor",
                         static_cast<int>(src.Format));
                return false;
            }
            D3D11_TEXTURE2D_DESC staging = copy;
            staging.Usage = D3D11_USAGE_STAGING;
            staging.BindFlags = 0;
            staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            hr = device_->CreateTexture2D(&staging, nullptr, &bgra_staging_);
            if (FAILED(hr)) {
                KC_ERROR("%s", hr_text("CreateTexture2D(BGRA staging)", hr).c_str());
                return false;
            }
            sws_ = sws_getContext(src_w_, src_h_, AV_PIX_FMT_BGRA, out_w_, out_h_, AV_PIX_FMT_NV12,
                                  SWS_FAST_BILINEAR, nullptr, nullptr, nullptr);
            if (!sws_) {
                KC_ERROR("cannot create the software colour converter");
                return false;
            }
            const int* bt709 = sws_getCoefficients(SWS_CS_ITU709);
            sws_setColorspaceDetails(sws_, bt709, 1, bt709, 0, 0, 1 << 16, 1 << 16);
            name_ = "dxgi (cpu convert)";
            KC_WARN("D3D11 video processor unavailable; converting colours on the CPU");
        } else {
            name_ = "dxgi";
        }
        return true;
    }

    bool setup_video_processor() {
        if (FAILED(device_.As(&video_device_)) || FAILED(context_.As(&video_context_))) {
            return false;
        }

        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
        content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputFrameRate = {60, 1};
        content.InputWidth = static_cast<UINT>(src_w_);
        content.InputHeight = static_cast<UINT>(src_h_);
        content.OutputFrameRate = {60, 1};
        content.OutputWidth = static_cast<UINT>(out_w_);
        content.OutputHeight = static_cast<UINT>(out_h_);
        content.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        if (FAILED(video_device_->CreateVideoProcessorEnumerator(&content, &enumerator_))) {
            return false;
        }

        UINT flags = 0;
        if (FAILED(enumerator_->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &flags)) ||
            (flags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) == 0) {
            return false;
        }
        flags = 0;
        if (FAILED(enumerator_->CheckVideoProcessorFormat(src_format_, &flags)) ||
            (flags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) == 0) {
            return false;
        }
        if (FAILED(video_device_->CreateVideoProcessor(enumerator_.Get(), 0, &processor_))) {
            return false;
        }

        D3D11_TEXTURE2D_DESC nv12{};
        nv12.Width = static_cast<UINT>(out_w_);
        nv12.Height = static_cast<UINT>(out_h_);
        nv12.MipLevels = 1;
        nv12.ArraySize = 1;
        nv12.Format = DXGI_FORMAT_NV12;
        nv12.SampleDesc.Count = 1;
        nv12.Usage = D3D11_USAGE_DEFAULT;
        nv12.BindFlags = D3D11_BIND_RENDER_TARGET;
        if (FAILED(device_->CreateTexture2D(&nv12, nullptr, &nv12_texture_))) {
            return false;
        }
        nv12.Usage = D3D11_USAGE_STAGING;
        nv12.BindFlags = 0;
        nv12.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        if (FAILED(device_->CreateTexture2D(&nv12, nullptr, &nv12_staging_))) {
            return false;
        }

        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out_desc{};
        out_desc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        if (FAILED(video_device_->CreateVideoProcessorOutputView(nv12_texture_.Get(), enumerator_.Get(),
                                                                 &out_desc, &output_view_))) {
            return false;
        }
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC in_desc{};
        in_desc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        if (FAILED(video_device_->CreateVideoProcessorInputView(desktop_copy_.Get(), enumerator_.Get(),
                                                                &in_desc, &input_view_))) {
            return false;
        }

        // Full-range RGB in, limited-range BT.709 out; no driver "enhancements".
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE in_space{};
        in_space.RGB_Range = 0;
        in_space.YCbCr_Matrix = 1;
        in_space.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        video_context_->VideoProcessorSetStreamColorSpace(processor_.Get(), 0, &in_space);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE out_space{};
        out_space.YCbCr_Matrix = 1;
        out_space.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        video_context_->VideoProcessorSetOutputColorSpace(processor_.Get(), &out_space);
        video_context_->VideoProcessorSetStreamFrameFormat(processor_.Get(), 0,
                                                           D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        video_context_->VideoProcessorSetStreamAutoProcessingMode(processor_.Get(), 0, FALSE);

        const RECT source = {0, 0, src_w_, src_h_};
        const RECT target = {0, 0, out_w_, out_h_};
        video_context_->VideoProcessorSetStreamSourceRect(processor_.Get(), 0, TRUE, &source);
        video_context_->VideoProcessorSetStreamDestRect(processor_.Get(), 0, TRUE, &target);
        video_context_->VideoProcessorSetOutputTargetRect(processor_.Get(), TRUE, &target);
        return true;
    }

    bool convert(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) {
        if (use_processor_) {
            D3D11_VIDEO_PROCESSOR_STREAM stream{};
            stream.Enable = TRUE;
            stream.pInputSurface = input_view_.Get();
            HRESULT hr = video_context_->VideoProcessorBlt(processor_.Get(), output_view_.Get(), 0, 1, &stream);
            if (FAILED(hr)) {
                KC_WARN("%s", hr_text("VideoProcessorBlt", hr).c_str());
                return false;
            }
            context_->CopyResource(nv12_staging_.Get(), nv12_texture_.Get());

            D3D11_MAPPED_SUBRESOURCE mapped{};
            hr = context_->Map(nv12_staging_.Get(), 0, D3D11_MAP_READ, 0, &mapped);
            if (FAILED(hr)) {
                KC_WARN("%s", hr_text("Map(NV12)", hr).c_str());
                return false;
            }
            const uint8_t* src_y = static_cast<const uint8_t*>(mapped.pData);
            const uint8_t* src_uv = src_y + static_cast<size_t>(mapped.RowPitch) * out_h_;
            for (int row = 0; row < out_h_; ++row) {
                std::memcpy(y + static_cast<size_t>(row) * y_stride,
                            src_y + static_cast<size_t>(row) * mapped.RowPitch, static_cast<size_t>(out_w_));
            }
            for (int row = 0; row < out_h_ / 2; ++row) {
                std::memcpy(uv + static_cast<size_t>(row) * uv_stride,
                            src_uv + static_cast<size_t>(row) * mapped.RowPitch, static_cast<size_t>(out_w_));
            }
            context_->Unmap(nv12_staging_.Get(), 0);
            return true;
        }

        context_->CopyResource(bgra_staging_.Get(), desktop_copy_.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        const HRESULT hr = context_->Map(bgra_staging_.Get(), 0, D3D11_MAP_READ, 0, &mapped);
        if (FAILED(hr)) {
            KC_WARN("%s", hr_text("Map(BGRA)", hr).c_str());
            return false;
        }
        const uint8_t* src_planes[4] = {static_cast<const uint8_t*>(mapped.pData), nullptr, nullptr, nullptr};
        const int src_strides[4] = {static_cast<int>(mapped.RowPitch), 0, 0, 0};
        uint8_t* dst_planes[4] = {y, uv, nullptr, nullptr};
        const int dst_strides[4] = {y_stride, uv_stride, 0, 0};
        sws_scale(sws_, src_planes, src_strides, 0, src_h_, dst_planes, dst_strides);
        context_->Unmap(bgra_staging_.Get(), 0);
        return true;
    }

    // Converts whatever cursor format Windows hands out into straight-alpha BGRA.
    void update_cursor_shape(UINT buffer_size) {
        std::vector<uint8_t> raw(buffer_size);
        UINT required = 0;
        DXGI_OUTDUPL_POINTER_SHAPE_INFO shape{};
        if (FAILED(duplication_->GetFramePointerShape(buffer_size, raw.data(), &required, &shape))) {
            return;
        }

        const int w = static_cast<int>(shape.Width);
        int h = static_cast<int>(shape.Height);
        const int pitch = static_cast<int>(shape.Pitch);

        if (shape.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME) {
            h /= 2;  // AND mask on top of the XOR mask
            if (static_cast<size_t>(pitch) * static_cast<size_t>(h) * 2 > raw.size()) {
                return;
            }
            cursor_.assign(static_cast<size_t>(w) * h * 4, 0);
            for (int row = 0; row < h; ++row) {
                for (int col = 0; col < w; ++col) {
                    const uint8_t bit = static_cast<uint8_t>(0x80 >> (col % 8));
                    const bool and_bit = (raw[static_cast<size_t>(row) * pitch + col / 8] & bit) != 0;
                    const bool xor_bit = (raw[static_cast<size_t>(row + h) * pitch + col / 8] & bit) != 0;
                    uint8_t* px = &cursor_[(static_cast<size_t>(row) * w + col) * 4];
                    if (!and_bit) {
                        px[0] = px[1] = px[2] = xor_bit ? 255 : 0;
                        px[3] = 255;
                    } else if (xor_bit) {
                        // "Invert the screen" cannot be expressed with alpha; draw it dark.
                        px[0] = px[1] = px[2] = 0;
                        px[3] = 255;
                    }
                }
            }
        } else {
            if (static_cast<size_t>(pitch) * static_cast<size_t>(h) > raw.size() || pitch < w * 4) {
                return;
            }
            cursor_.assign(static_cast<size_t>(w) * h * 4, 0);
            const bool masked = shape.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR;
            for (int row = 0; row < h; ++row) {
                const uint8_t* src = &raw[static_cast<size_t>(row) * pitch];
                uint8_t* dst = &cursor_[static_cast<size_t>(row) * w * 4];
                for (int col = 0; col < w; ++col) {
                    const uint8_t b = src[col * 4];
                    const uint8_t g = src[col * 4 + 1];
                    const uint8_t r = src[col * 4 + 2];
                    uint8_t a = src[col * 4 + 3];
                    if (masked) {
                        // Mask 0: replace the screen pixel. Mask 0xFF: XOR with the screen,
                        // where black means "leave the screen alone".
                        a = (a == 0 || (r | g | b) != 0) ? 255 : 0;
                    }
                    dst[col * 4] = b;
                    dst[col * 4 + 1] = g;
                    dst[col * 4 + 2] = r;
                    dst[col * 4 + 3] = a;
                }
            }
        }
        cursor_w_ = w;
        cursor_h_ = h;
    }

    void draw_cursor(uint8_t* y, int y_stride, uint8_t* uv, int uv_stride) {
        if (!cursor_visible_ || cursor_.empty() || cursor_w_ <= 0 || cursor_h_ <= 0 || src_w_ <= 0 ||
            src_h_ <= 0) {
            return;
        }
        const double sx = static_cast<double>(out_w_) / src_w_;
        const double sy = static_cast<double>(out_h_) / src_h_;
        const int x0 = static_cast<int>(std::floor(cursor_x_ * sx));
        const int y0 = static_cast<int>(std::floor(cursor_y_ * sy));
        const int cw = std::max(1, static_cast<int>(std::lround(cursor_w_ * sx)));
        const int ch = std::max(1, static_cast<int>(std::lround(cursor_h_ * sy)));

        for (int oy = std::max(0, y0); oy < std::min(out_h_, y0 + ch); ++oy) {
            const int cy = std::min(cursor_h_ - 1, static_cast<int>((oy - y0) / sy));
            for (int ox = std::max(0, x0); ox < std::min(out_w_, x0 + cw); ++ox) {
                const int cx = std::min(cursor_w_ - 1, static_cast<int>((ox - x0) / sx));
                const uint8_t* px = &cursor_[(static_cast<size_t>(cy) * cursor_w_ + cx) * 4];
                const int a = px[3];
                if (a == 0) {
                    continue;
                }
                const double b = px[0];
                const double g = px[1];
                const double r = px[2];
                // BT.709, limited range.
                const int luma = static_cast<int>(16.0 + 0.1826 * r + 0.6142 * g + 0.0620 * b + 0.5);
                uint8_t* dst_y = y + static_cast<size_t>(oy) * y_stride + ox;
                *dst_y = static_cast<uint8_t>((luma * a + *dst_y * (255 - a)) / 255);
                if ((ox & 1) == 0 && (oy & 1) == 0) {
                    const int cb = static_cast<int>(128.0 - 0.1006 * r - 0.3386 * g + 0.4392 * b + 0.5);
                    const int cr = static_cast<int>(128.0 + 0.4392 * r - 0.3989 * g - 0.0403 * b + 0.5);
                    uint8_t* dst_uv = uv + static_cast<size_t>(oy / 2) * uv_stride + ox;
                    dst_uv[0] = static_cast<uint8_t>((cb * a + dst_uv[0] * (255 - a)) / 255);
                    dst_uv[1] = static_cast<uint8_t>((cr * a + dst_uv[1] * (255 - a)) / 255);
                }
            }
        }
    }

    ComPtr<ID3D11Device> device_;
    ComPtr<ID3D11DeviceContext> context_;
    ComPtr<IDXGIOutputDuplication> duplication_;
    ComPtr<ID3D11Texture2D> desktop_copy_;
    ComPtr<ID3D11Texture2D> bgra_staging_;
    ComPtr<ID3D11Texture2D> nv12_texture_;
    ComPtr<ID3D11Texture2D> nv12_staging_;
    ComPtr<ID3D11VideoDevice> video_device_;
    ComPtr<ID3D11VideoContext> video_context_;
    ComPtr<ID3D11VideoProcessorEnumerator> enumerator_;
    ComPtr<ID3D11VideoProcessor> processor_;
    ComPtr<ID3D11VideoProcessorInputView> input_view_;
    ComPtr<ID3D11VideoProcessorOutputView> output_view_;
    SwsContext* sws_ = nullptr;

    std::string name_;
    bool use_processor_ = false;
    bool have_image_ = false;
    bool draw_cursor_ = true;
    int src_w_ = 0;
    int src_h_ = 0;
    DXGI_FORMAT src_format_ = DXGI_FORMAT_UNKNOWN;
    int out_w_ = 0;
    int out_h_ = 0;

    std::vector<uint8_t> cursor_;  // straight-alpha BGRA
    int cursor_w_ = 0;
    int cursor_h_ = 0;
    int cursor_x_ = 0;
    int cursor_y_ = 0;
    bool cursor_visible_ = false;
};

}  // namespace

std::vector<std::unique_ptr<VideoCapture>> create_video_captures(const EngineConfig& /*config*/) {
    std::vector<std::unique_ptr<VideoCapture>> list;
    list.push_back(std::make_unique<DxgiCapture>());
    return list;
}

namespace win {

nlohmann::json list_monitors() {
    nlohmann::json monitors = nlohmann::json::array();
    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) {
        return monitors;
    }
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; ++a) {
        DXGI_ADAPTER_DESC1 adapter_desc{};
        adapter->GetDesc1(&adapter_desc);
        ComPtr<IDXGIOutput> output;
        for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; ++o) {
            DXGI_OUTPUT_DESC desc{};
            if (SUCCEEDED(output->GetDesc(&desc)) && desc.AttachedToDesktop) {
                DEVMODEW mode{};
                mode.dmSize = sizeof(mode);
                int refresh = 0;
                // DesktopCoordinates are DPI-virtualised (a 1080p monitor at 125 % reads as
                // 1536x864); the display mode has the real pixel size.
                int width = desc.DesktopCoordinates.right - desc.DesktopCoordinates.left;
                int height = desc.DesktopCoordinates.bottom - desc.DesktopCoordinates.top;
                if (EnumDisplaySettingsW(desc.DeviceName, ENUM_CURRENT_SETTINGS, &mode)) {
                    refresh = static_cast<int>(mode.dmDisplayFrequency);
                    if (mode.dmPelsWidth > 0 && mode.dmPelsHeight > 0) {
                        width = static_cast<int>(mode.dmPelsWidth);
                        height = static_cast<int>(mode.dmPelsHeight);
                    }
                }
                std::string name = to_utf8(desc.DeviceName);
                const size_t cut = name.find_last_of('\\');
                if (cut != std::string::npos) {
                    name = name.substr(cut + 1);
                }
                monitors.push_back({{"id", to_utf8(desc.DeviceName)},
                                    {"name", name + " - " + to_utf8(adapter_desc.Description)},
                                    {"width", width},
                                    {"height", height},
                                    {"refresh", refresh},
                                    {"primary", is_primary(desc)}});
            }
            output.Reset();
        }
        adapter.Reset();
    }
    return monitors;
}

}  // namespace win

}  // namespace kc
