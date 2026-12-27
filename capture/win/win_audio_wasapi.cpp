// Windows audio capture: WASAPI shared mode. System sound is captured as loopback of a
// render endpoint, the microphone from a capture endpoint. Each capture runs its own thread
// and reconnects by itself when the device disappears or the default device changes.
#include <windows.h>

#include <audioclient.h>
#include <mmdeviceapi.h>
#include <mmreg.h>
#include <objbase.h>
#include <propidl.h>
#include <wrl/client.h>

#include <initguid.h>

#include <functiondiscoverykeys_devpkey.h>

#include <atomic>
#include <string>
#include <thread>

#include "core/audio_mixer.h"
#include "core/common.h"
#include "core/platform.h"
#include "win/win_common.h"

using Microsoft::WRL::ComPtr;

namespace kc {

namespace {

// KSDATAFORMAT_SUBTYPE_PCM / _IEEE_FLOAT, spelled out so no extra import library is needed.
const GUID kSubtypePcm = {0x00000001, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71}};
const GUID kSubtypeFloat = {0x00000003, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71}};

struct ComScope {
    ComScope() : ok(SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {}
    ~ComScope() {
        if (ok) {
            CoUninitialize();
        }
    }
    bool ok;
};

AVSampleFormat sample_format_of(const WAVEFORMATEX* format) {
    bool is_float = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
    bool is_pcm = format->wFormatTag == WAVE_FORMAT_PCM;
    if (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE && format->cbSize >= 22) {
        const WAVEFORMATEXTENSIBLE* ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(format);
        is_float = IsEqualGUID(ext->SubFormat, kSubtypeFloat) != 0;
        is_pcm = IsEqualGUID(ext->SubFormat, kSubtypePcm) != 0;
    }
    if (is_float && format->wBitsPerSample == 32) {
        return AV_SAMPLE_FMT_FLT;
    }
    if (is_pcm && format->wBitsPerSample == 16) {
        return AV_SAMPLE_FMT_S16;
    }
    if (is_pcm && format->wBitsPerSample == 32) {
        return AV_SAMPLE_FMT_S32;
    }
    return AV_SAMPLE_FMT_NONE;
}

std::wstring endpoint_id(IMMDevice* device) {
    LPWSTR id = nullptr;
    std::wstring out;
    if (device && SUCCEEDED(device->GetId(&id)) && id) {
        out = id;
        CoTaskMemFree(id);
    }
    return out;
}

std::wstring default_endpoint_id(IMMDeviceEnumerator* enumerator, EDataFlow flow) {
    ComPtr<IMMDevice> device;
    if (FAILED(enumerator->GetDefaultAudioEndpoint(flow, eConsole, &device))) {
        return {};
    }
    return endpoint_id(device.Get());
}

class WasapiCapture final : public AudioCapture {
public:
    WasapiCapture(AudioKind kind, const std::string& device, AudioSource* sink)
        : kind_(kind), device_id_(win::to_wide(device)), sink_(sink) {}

    ~WasapiCapture() override { stop(); }

    void start() override {
        if (running_.exchange(true)) {
            return;
        }
        thread_ = std::thread([this] { run(); });
    }

    void stop() override {
        running_ = false;
        if (thread_.joinable()) {
            thread_.join();
        }
    }

    void reconnect() override { reconnect_ = true; }

private:
    const char* label() const { return kind_ == AudioKind::System ? "system" : "mic"; }

    void run() {
        ComScope com;
        bool reported = false;
        while (running_) {
            std::string error;
            reconnect_ = false;
            const bool had_audio = session(error);
            sink_->set_connected(false);
            if (!running_) {
                break;
            }
            if (!error.empty() && (!reported || had_audio)) {
                KC_WARN("audio[%s]: %s", label(), error.c_str());
                reported = true;
            }
            if (had_audio) {
                reported = false;
            }
            for (int i = 0; i < 20 && running_ && !reconnect_; ++i) {
                Sleep(50);
            }
        }
    }

    // One device connection. Returns true if audio was flowing at some point.
    bool session(std::string& error) {
        ComPtr<IMMDeviceEnumerator> enumerator;
        HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                      IID_PPV_ARGS(&enumerator));
        if (FAILED(hr)) {
            error = "cannot create the device enumerator";
            return false;
        }

        const EDataFlow flow = kind_ == AudioKind::System ? eRender : eCapture;
        ComPtr<IMMDevice> device;
        bool following_default = device_id_.empty();
        if (!following_default) {
            hr = enumerator->GetDevice(device_id_.c_str(), &device);
            DWORD state = 0;
            if (FAILED(hr) || !device || FAILED(device->GetState(&state)) || state != DEVICE_STATE_ACTIVE) {
                // The chosen device is gone: use the default one until it comes back.
                device.Reset();
                following_default = true;
            }
        }
        if (!device) {
            hr = enumerator->GetDefaultAudioEndpoint(flow, eConsole, &device);
            if (FAILED(hr) || !device) {
                error = kind_ == AudioKind::System ? "no output device" : "no microphone";
                return false;
            }
        }
        const std::wstring current_id = endpoint_id(device.Get());

        ComPtr<IAudioClient> client;
        hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
                              reinterpret_cast<void**>(client.GetAddressOf()));
        if (FAILED(hr)) {
            error = "cannot open the device";
            return false;
        }

        WAVEFORMATEX* mix = nullptr;
        hr = client->GetMixFormat(&mix);
        if (FAILED(hr) || !mix) {
            error = "cannot read the device format";
            return false;
        }
        const AVSampleFormat sample_format = sample_format_of(mix);
        const int sample_rate = static_cast<int>(mix->nSamplesPerSec);
        const int channels = static_cast<int>(mix->nChannels);
        if (sample_format == AV_SAMPLE_FMT_NONE || channels < 1 || channels > 8) {
            CoTaskMemFree(mix);
            error = "unsupported device format";
            return false;
        }

        const REFERENCE_TIME buffer_duration = 2000000;  // 200 ms
        hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                kind_ == AudioKind::System ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0,
                                buffer_duration, 0, mix, nullptr);
        CoTaskMemFree(mix);
        if (FAILED(hr)) {
            error = "cannot initialise the device (it may be in exclusive use)";
            return false;
        }

        ComPtr<IAudioCaptureClient> capture;
        hr = client->GetService(IID_PPV_ARGS(&capture));
        if (FAILED(hr)) {
            error = "cannot get the capture service";
            return false;
        }

        sink_->set_input_format(sample_rate, channels, sample_format);
        hr = client->Start();
        if (FAILED(hr)) {
            error = "cannot start the device";
            return false;
        }
        sink_->set_connected(true);
        KC_INFO("audio[%s]: connected (%d Hz, %d ch)", label(), sample_rate, channels);

        int ticks = 0;
        bool lost = false;
        while (running_ && !reconnect_ && !lost) {
            Sleep(5);

            for (;;) {
                UINT32 packet_frames = 0;
                hr = capture->GetNextPacketSize(&packet_frames);
                if (FAILED(hr)) {
                    lost = true;
                    break;
                }
                if (packet_frames == 0) {
                    break;
                }
                BYTE* data = nullptr;
                UINT32 frames = 0;
                DWORD flags = 0;
                hr = capture->GetBuffer(&data, &frames, &flags, nullptr, nullptr);
                if (FAILED(hr)) {
                    lost = true;
                    break;
                }
                if (flags & AUDCLNT_BUFFERFLAGS_SILENT) {
                    sink_->push_silence(static_cast<int>(frames));
                } else {
                    sink_->push(data, static_cast<int>(frames));
                }
                capture->ReleaseBuffer(frames);
            }

            // Follow the Windows default device (headset plugged in, output switched).
            if (following_default && ++ticks >= 200) {
                ticks = 0;
                const std::wstring now_default = default_endpoint_id(enumerator.Get(), flow);
                const bool wanted_back =
                    !device_id_.empty() && is_active(enumerator.Get(), device_id_);
                if ((device_id_.empty() && !now_default.empty() && now_default != current_id) ||
                    wanted_back) {
                    KC_INFO("audio[%s]: device changed, reconnecting", label());
                    reconnect_ = true;  // a deliberate switch: skip the retry back-off
                    break;
                }
            }
        }

        client->Stop();
        if (lost) {
            error = "device lost";
        }
        return true;
    }

    static bool is_active(IMMDeviceEnumerator* enumerator, const std::wstring& id) {
        ComPtr<IMMDevice> device;
        DWORD state = 0;
        return SUCCEEDED(enumerator->GetDevice(id.c_str(), &device)) && device &&
               SUCCEEDED(device->GetState(&state)) && state == DEVICE_STATE_ACTIVE;
    }

    const AudioKind kind_;
    const std::wstring device_id_;
    AudioSource* const sink_;
    std::thread thread_;
    std::atomic<bool> running_{false};
    std::atomic<bool> reconnect_{false};
};

void list_flow(IMMDeviceEnumerator* enumerator, EDataFlow flow, nlohmann::json& out) {
    const std::wstring default_id = default_endpoint_id(enumerator, flow);
    ComPtr<IMMDeviceCollection> collection;
    if (FAILED(enumerator->EnumAudioEndpoints(flow, DEVICE_STATE_ACTIVE, &collection))) {
        return;
    }
    UINT count = 0;
    collection->GetCount(&count);
    for (UINT i = 0; i < count; ++i) {
        ComPtr<IMMDevice> device;
        if (FAILED(collection->Item(i, &device))) {
            continue;
        }
        const std::wstring id = endpoint_id(device.Get());
        std::wstring name = id;
        ComPtr<IPropertyStore> store;
        if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &store))) {
            PROPVARIANT value;
            PropVariantInit(&value);
            if (SUCCEEDED(store->GetValue(PKEY_Device_FriendlyName, &value)) && value.vt == VT_LPWSTR &&
                value.pwszVal) {
                name = value.pwszVal;
            }
            PropVariantClear(&value);
        }
        out.push_back({{"id", win::to_utf8(id)}, {"name", win::to_utf8(name)}, {"isDefault", id == default_id}});
    }
}

}  // namespace

std::unique_ptr<AudioCapture> create_audio_capture(AudioKind kind, const std::string& device,
                                                   AudioSource* sink) {
    return std::make_unique<WasapiCapture>(kind, device, sink);
}

namespace win {

void list_audio_endpoints(nlohmann::json& outputs, nlohmann::json& inputs) {
    ComScope com;
    ComPtr<IMMDeviceEnumerator> enumerator;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
                                IID_PPV_ARGS(&enumerator)))) {
        return;
    }
    list_flow(enumerator.Get(), eRender, outputs);
    list_flow(enumerator.Get(), eCapture, inputs);
}

}  // namespace win

}  // namespace kc
