#include <windows.h>

#include <fcntl.h>
#include <io.h>
#include <mmsystem.h>

#include <cstdio>
#include <cstring>
#include <iterator>
#include <mutex>
#include <string>
#include <vector>

#include "core/platform.h"
#include "win/win_common.h"

namespace kc {

namespace win {

std::string to_utf8(const std::wstring& text) {
    if (text.empty()) {
        return {};
    }
    const int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()),
                                         nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), &out[0], size,
                        nullptr, nullptr);
    return out;
}

std::wstring to_wide(const std::string& text) {
    if (text.empty()) {
        return {};
    }
    const int size =
        MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring out(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), &out[0], size);
    return out;
}

}  // namespace win

void platform_init() {
    // 1 ms timer resolution for frame pacing; binary stdout so lines end in "\n" only.
    timeBeginPeriod(1);
    _setmode(_fileno(stdout), _O_BINARY);
    // A game using every core must not starve the recorder.
    SetPriorityClass(GetCurrentProcess(), ABOVE_NORMAL_PRIORITY_CLASS);
    // The backend owns our lifetime; do not die on Ctrl+C sent to its console.
    SetConsoleCtrlHandler(nullptr, TRUE);
}

std::string platform_executable_dir() {
    wchar_t buffer[MAX_PATH * 4];
    const DWORD length = GetModuleFileNameW(nullptr, buffer, static_cast<DWORD>(std::size(buffer)));
    std::wstring path(buffer, length);
    const size_t slash = path.find_last_of(L"\\/");
    return win::to_utf8(slash == std::wstring::npos ? L"." : path.substr(0, slash));
}

nlohmann::json platform_list_devices() {
    nlohmann::json outputs = nlohmann::json::array();
    nlohmann::json inputs = nlohmann::json::array();
    win::list_audio_endpoints(outputs, inputs);
    return {{"monitors", win::list_monitors()}, {"audioOutputs", outputs}, {"audioInputs", inputs}};
}

void platform_play_pcm(const std::vector<int16_t>& stereo48k, const std::string& /*device*/) {
    // PlaySound(SND_MEMORY | SND_ASYNC) reads the buffer while it plays, so the WAV image
    // has to outlive this call.
    static std::mutex mutex;
    static std::vector<uint8_t> wav;

    std::lock_guard<std::mutex> lock(mutex);
    PlaySoundW(nullptr, nullptr, 0);  // stop a chime that is still playing before replacing it

    const uint32_t data_bytes = static_cast<uint32_t>(stereo48k.size() * sizeof(int16_t));
    wav.resize(44 + data_bytes);
    uint8_t* p = wav.data();
    auto put32 = [&p](uint32_t v) { std::memcpy(p, &v, 4); p += 4; };
    auto put16 = [&p](uint16_t v) { std::memcpy(p, &v, 2); p += 2; };
    std::memcpy(p, "RIFF", 4); p += 4;
    put32(36 + data_bytes);
    std::memcpy(p, "WAVEfmt ", 8); p += 8;
    put32(16);
    put16(1);        // PCM
    put16(2);        // channels
    put32(48000);    // sample rate
    put32(48000 * 4);
    put16(4);        // block align
    put16(16);       // bits per sample
    std::memcpy(p, "data", 4); p += 4;
    put32(data_bytes);
    std::memcpy(p, stereo48k.data(), data_bytes);

    PlaySoundW(reinterpret_cast<LPCWSTR>(wav.data()), nullptr, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
}

}  // namespace kc
