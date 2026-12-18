// Native Win32 x86 integration test. Loads the BYOND string ABI, exercises
// bounded local framing and talks to a real x64 NetDM.Host over IPC v2.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <chrono>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>

using ByondFn = char* (__cdecl *)(unsigned int, char**);

struct Api {
    HMODULE dll{};
    ByondFn init{}, send{}, poll{}, status{}, shutdown{};
    Api() {
        dll = LoadLibraryA("netdm_byond.dll");
        if (!dll) throw std::runtime_error("LoadLibraryA netdm_byond.dll failed");
        auto resolve = [this](const char* name) -> ByondFn {
            auto f = reinterpret_cast<ByondFn>(GetProcAddress(dll, name));
            if (!f) throw std::runtime_error(std::string("Missing export ") + name);
            return f;
        };
        init = resolve("netdm_init");
        send = resolve("netdm_send");
        poll = resolve("netdm_poll");
        status = resolve("netdm_status");
        shutdown = resolve("netdm_shutdown");
    }
    ~Api() {
        if (shutdown) shutdown(0, nullptr);
        if (dll) FreeLibrary(dll);
    }
    std::string invoke(ByondFn fn, std::string body = {}) {
        char* data = body.empty() ? nullptr : body.data();
        char* args[] = {data};
        char* result = fn(data ? 1u : 0u, data ? args : nullptr);
        return result ? result : "";
    }
};

void check(bool cond, const char* message) {
    if (!cond) throw std::runtime_error(message);
}

std::string waitReply(Api& api, const std::string& id, int seconds = 10) {
    const auto until = std::chrono::steady_clock::now() + std::chrono::seconds(seconds);
    const std::string key = "\"id\":\"" + id + "\"";
    while (std::chrono::steady_clock::now() < until) {
        auto result = api.invoke(api.poll);
        if (result.find("\"bridge\":\"disconnected\"") != std::string::npos)
            throw std::runtime_error("Unexpected host pipe disconnect while waiting for " +
                id + ": " + result);
        if (result.find(key) != std::string::npos)
            return result;
        std::this_thread::sleep_for(std::chrono::milliseconds(10));
    }
    throw std::runtime_error("Timeout waiting for " + id);
}

std::string fieldString(const std::string& json, const std::string& name) {
    const std::string key = "\"" + name + "\":\"";
    const auto position = json.find(key);
    if (position == std::string::npos)
        throw std::runtime_error("Missing JSON field " + name + ": " + json);
    const auto start = position + key.size();
    const auto end = json.find('"', start);
    if (end == std::string::npos)
        throw std::runtime_error("Unterminated JSON field " + name);
    return json.substr(start, end - start);
}

bool sendAndAck(Api& api, const std::string& id, const std::string& envelope) {
    check(api.invoke(api.send, envelope) == "1", "Cannot enqueue IPC v2 command");
    const auto reply = waitReply(api, id);
    check(reply.find("\"ok\":true") != std::string::npos,
        ("IPC v2 command rejected: " + reply).c_str());
    return true;
}

int main() {
    try {
        Api api;
        check(api.invoke(api.init) == "1", "Failed to launch shim worker");
        const auto limit = std::chrono::steady_clock::now() + std::chrono::seconds(15);
        while (std::chrono::steady_clock::now() < limit &&
               api.invoke(api.status).find("\"connected\":true") == std::string::npos)
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
        check(api.invoke(api.status).find("\"connected\":true") != std::string::npos,
            "Native x86 shim failed to connect to x64 Host");

        const std::string hello =
            R"({"id":"hello","op":"hello","protocolMajor":2,"protocolMinor":0,)"
            R"("serverId":"native-v2-test","roundEpoch":"7"})";
        check(api.invoke(api.send, hello) == "1", "Cannot enqueue hello");
        const auto welcome = waitReply(api, "hello");
        check(welcome.find("\"ok\":true") != std::string::npos &&
              welcome.find("\"protocolMajor\":2") != std::string::npos &&
              welcome.find("\"protocolMinor\":0") != std::string::npos &&
              welcome.find("\"capabilities\":[\"events\"") != std::string::npos,
            "IPC v2 hello was not negotiated");

        const auto hostEpoch = fieldString(welcome, "hostEpoch");
        const auto roundEpoch = fieldString(welcome, "roundEpoch");
        const auto sessionId = fieldString(welcome, "sessionId");
        const auto streamId = fieldString(welcome, "streamId");

        auto envelope = [&](const std::string& id, const std::string& sequence,
                            const std::string& operation, const std::string& payload) {
            return std::string(R"({"id":")") + id +
                R"(","protocol":"netdm-ipc","version":2,"hostEpoch":")" + hostEpoch +
                R"(","roundEpoch":")" + roundEpoch +
                R"(","sessionId":")" + sessionId +
                R"(","streamId":")" + streamId +
                R"(","sequence":")" + sequence +
                R"(","operation":")" + operation +
                R"(","payload":)" + payload + "}";
        };

        sendAndAck(api, "node1", envelope("node1", "1", "node.register",
            R"({"nodeId":"1","generation":"1"})"));
        sendAndAck(api, "node2", envelope("node2", "2", "node.register",
            R"({"nodeId":"2","generation":"1"})"));
        sendAndAck(api, "link1", envelope("link1", "3", "topology.add_link",
            R"({"linkId":"1","source":"1","destination":"2","cost":1,)"
            R"("baseLatencyTicks":1,"bytesPerTick":64,"queueCapacityBytes":4096,"generation":"1"})"));
        sendAndAck(api, "link2", envelope("link2", "4", "topology.add_link",
            R"({"linkId":"2","source":"2","destination":"1","cost":1,)"
            R"("baseLatencyTicks":1,"bytesPerTick":64,"queueCapacityBytes":4096,"generation":"1"})"));
        sendAndAck(api, "service", envelope("service", "5", "service.register",
            R"({"serviceId":"1","owner":"2","nodeGeneration":"1","name":"native.service",)"
            R"("version":"1.0","endpoints":["get"],"generation":"1"})"));
        sendAndAck(api, "clock", envelope("clock", "6", "clock.advance",
            R"({"tick":"10"})"));
        check(api.invoke(api.send, envelope("unknown", "7", "service.request",
            R"({"source":"1","sourceGeneration":"1","service":"missing.service",)"
            R"("endpoint":"get","payload":{},"ttl":8,"timeoutTicks":30})")) == "1",
            "Cannot enqueue negative service.request");
        const auto unknown = waitReply(api, "unknown");
        check(unknown.find("\"ok\":false") != std::string::npos &&
              unknown.find("\"error\":\"unknown_service\"") != std::string::npos,
            "Unknown service must be rejected explicitly");

        const auto stale = envelope("stale", "1", "ping", "{}");
        check(api.invoke(api.send, stale) == "1", "Cannot enqueue stale sequence");
        const auto staleReply = waitReply(api, "stale");
        check(staleReply.find("\"ok\":false") != std::string::npos &&
              staleReply.find("\"error\":\"sequence_mismatch\"") != std::string::npos,
            "Duplicate command sequence was not fenced");

        std::cout << "x86 BYOND string ABI -> framed IPC v2 -> x64 Host: PASS\n";
        return 0;
    } catch (const std::exception& ex) {
        std::cerr << "BYOND x86 bridge test FAILED: " << ex.what() << "\n";
        return 1;
    }
}
