// klipper-capture: the built-in recorder of Klippelo Program.
//
// Driven by the backend through line-delimited JSON: commands on stdin, replies and events
// on stdout, human-readable logs on stderr. The process exits when stdin closes, so it can
// never outlive the backend. Protocol reference: capture/README.md.
#include <exception>
#include <iostream>
#include <string>

extern "C" {
#include <libavutil/log.h>
}

#include "core/common.h"
#include "core/config.h"
#include "core/engine.h"
#include "core/ipc.h"
#include "core/platform.h"

#ifndef KC_VERSION
#define KC_VERSION "0.0.0"
#endif

namespace {

using nlohmann::json;

const char* platform_name() {
#if defined(_WIN32)
    return "windows";
#else
    return "linux";
#endif
}

json hello_payload() {
    return {{"protocol", kc::ipc::kProtocolVersion}, {"version", KC_VERSION}, {"platform", platform_name()}};
}

void reply(const json& id, bool ok, json extra = json::object()) {
    extra["event"] = "reply";
    extra["id"] = id;
    extra["ok"] = ok;
    kc::ipc::emit(extra);
}

void reply_error(const json& id, const std::string& message) {
    reply(id, false, {{"error", message}});
}

// Returns false when the process should exit.
bool handle_command(kc::Engine& engine, const json& message) {
    const json id = message.contains("id") ? message["id"] : json(nullptr);
    const std::string cmd = message.value("cmd", std::string());

    if (cmd == "hello") {
        reply(id, true, hello_payload());
    } else if (cmd == "list_devices") {
        json devices = kc::platform_list_devices();
        reply(id, true, {{"devices", devices}});
    } else if (cmd == "start") {
        if (engine.is_running()) {
            engine.stop();
        }
        std::string error;
        try {
            const kc::EngineConfig config =
                kc::parse_engine_config(message.contains("config") ? message["config"] : json::object());
            if (engine.start(config, error)) {
                reply(id, true);
            } else {
                reply_error(id, error);
            }
        } catch (const std::exception& ex) {
            reply_error(id, ex.what());
        }
    } else if (cmd == "stop") {
        engine.stop();
        reply(id, true);
    } else if (cmd == "save_replay") {
        std::string error;
        const double seconds = message.value("seconds", 30.0);
        const std::string suffix = message.value("suffix", std::string());
        if (engine.request_save(seconds, suffix, message.value("trigger", std::string("command")), error)) {
            reply(id, true);
        } else {
            reply_error(id, error);
        }
    } else if (cmd == "start_recording") {
        std::string path;
        std::string error;
        if (engine.start_recording(path, error)) {
            reply(id, true, {{"path", path}});
        } else {
            reply_error(id, error);
        }
    } else if (cmd == "stop_recording") {
        std::string path;
        std::string error;
        double seconds = 0;
        if (engine.stop_recording(path, seconds, error)) {
            reply(id, true, {{"path", path}, {"seconds", seconds}});
            kc::ipc::emit({{"event", "recording_stopped"}, {"path", path}, {"seconds", seconds}, {"reason", "command"}});
        } else {
            reply_error(id, error);
        }
    } else if (cmd == "reconnect_audio") {
        engine.reconnect_audio();
        reply(id, true);
    } else if (cmd == "quit") {
        engine.stop();
        reply(id, true);
        return false;
    } else {
        reply_error(id, "Unknown command: " + cmd);
    }
    return true;
}

}  // namespace

int main() {
    kc::platform_init();
    av_log_set_level(AV_LOG_ERROR);

    kc::set_log_sink([](kc::LogLevel level, const std::string& text) {
        const char* name = level == kc::LogLevel::Error ? "error" : level == kc::LogLevel::Warn ? "warn" : "info";
        kc::ipc::emit({{"event", "log"}, {"level", name}, {"message", text}});
    });

    {
        json ready = hello_payload();
        ready["event"] = "ready";
        kc::ipc::emit(ready);
    }

    kc::Engine engine;
    std::string line;
    while (std::getline(std::cin, line)) {
        if (!line.empty() && line.back() == '\r') {
            line.pop_back();
        }
        if (line.empty()) {
            continue;
        }
        try {
            const json message = json::parse(line);
            if (!message.is_object()) {
                kc::ipc::emit_error("A command must be a JSON object.", "bad_command");
                continue;
            }
            if (!handle_command(engine, message)) {
                break;
            }
        } catch (const std::exception& ex) {
            kc::ipc::emit_error(std::string("Bad command: ") + ex.what(), "bad_command");
        }
    }

    // stdin closed: the backend is gone (or asked us to quit).
    engine.stop();
    kc::set_log_sink(nullptr);
    return 0;
}
