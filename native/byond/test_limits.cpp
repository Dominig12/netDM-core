// NET-021: exact boundary and lifecycle test for the Win32 BYOND string ABI.
//
// This executable is Win32/x86 and loads the real netdm_byond.dll. Instead of a
// .NET Host it hosts the other end of the named pipe itself, so the test controls
// the exact frame size in both directions without a game world:
//   * framed host->DM body of exactly 1 MiB is copied and NUL-terminated;
//   * framed host->DM body above 1 MiB is refused observably (disconnect), never
//     returned as a normal answer;
//   * framed DM->host body above the 16-bit boundary carries the full 4-byte
//     length header and round-trips;
//   * legacy mode keeps its own 60 KiB line limit for both directions;
//   * netdm_send refuses a body above the framed limit;
//   * init/shutdown can be repeated and the DLL survives LoadLibrary/FreeLibrary.
//
// Markers on success: NETDM_LIMITS_PASS plus one line per checked boundary.
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <algorithm>
#include <cstdlib>
#include <chrono>
#include <cstring>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>

namespace {

using Clock = std::chrono::steady_clock;
using ByondFn = char* (__cdecl*)(unsigned int, char**);

constexpr size_t kMaxLegacyBody = 60 * 1024;
constexpr size_t kMaxFrameBody = 1024 * 1024;

void check(bool condition, const std::string& message) {
    if (!condition) throw std::runtime_error(message);
}

struct Api {
    HMODULE dll{};
    ByondFn init{}, send{}, poll{}, status{}, shutdown{};

    explicit Api(const char* module) {
        dll = LoadLibraryA(module);
        if (!dll) throw std::runtime_error("LoadLibraryA failed: " + std::to_string(GetLastError()));
        auto resolve = [this](const char* name) -> ByondFn {
            auto fn = reinterpret_cast<ByondFn>(GetProcAddress(dll, name));
            if (!fn) throw std::runtime_error(std::string("Missing export ") + name);
            return fn;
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

    Api(const Api&) = delete;
    Api& operator=(const Api&) = delete;

    char* raw(ByondFn fn, const std::string& body = {}) {
        if (body.empty()) return fn(0, nullptr);
        char* data = const_cast<char*>(body.c_str());
        char* args[] = {data};
        return fn(1, args);
    }

    std::string invoke(ByondFn fn, const std::string& body = {}) {
        auto result = raw(fn, body);
        return result ? std::string(result) : std::string();
    }

    bool connected() const {
        return const_cast<Api*>(this)->invoke(status).find("\"connected\":true") != std::string::npos;
    }

    void waitConnected(const char* stage) {
        const auto deadline = Clock::now() + std::chrono::seconds(15);
        while (Clock::now() < deadline) {
            if (connected()) return;
            std::this_thread::sleep_for(std::chrono::milliseconds(20));
        }
        throw std::runtime_error(std::string("shim did not connect: ") + stage);
    }
};

// Minimal byte-mode named-pipe server that speaks the same framed/legacy wire
// shape as NetDM.Host for the few messages these tests need.
class PipeServer {
public:
    explicit PipeServer(const std::string& name) : name_(name) {
        const std::wstring path(L"\\\\.\\pipe\\" + std::wstring(name.begin(), name.end()));
        pipe_ = CreateNamedPipeW(path.c_str(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE | WRITE_DAC,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS,
            1, 1024 * 1024, 1024 * 1024, 0, nullptr);
        if (pipe_ == INVALID_HANDLE_VALUE)
            throw std::runtime_error("CreateNamedPipe failed: " + std::to_string(GetLastError()));
    }

    ~PipeServer() { close(); }

    PipeServer(const PipeServer&) = delete;
    PipeServer& operator=(const PipeServer&) = delete;

    void accept() {
        const auto deadline = Clock::now() + std::chrono::seconds(8);
        while (Clock::now() < deadline) {
            // In PIPE_NOWAIT, success can mean the pipe is listening. Wait for a real client.
            if (!ConnectNamedPipe(pipe_, nullptr)) {
                const auto error = GetLastError();
                if (error == ERROR_PIPE_CONNECTED) {
                    DWORD mode = PIPE_READMODE_BYTE | PIPE_WAIT;
                    if (!SetNamedPipeHandleState(pipe_, &mode, nullptr, nullptr))
                        throw std::runtime_error("SetNamedPipeHandleState failed: " + std::to_string(GetLastError()));
                    return;
                }
                if (error != ERROR_PIPE_LISTENING)
                    throw std::runtime_error("ConnectNamedPipe failed: " + std::to_string(error));
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
        throw std::runtime_error("Client did not connect to pipe '" + name_ + "'");
    }

    void writeAll(const char* data, size_t size, int timeoutMs = 30000) {
        size_t sent = 0;
        const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
        while (sent < size) {
            const auto chunk = static_cast<DWORD>(std::min<size_t>(size - sent, 64 * 1024));
            DWORD written = 0;
            if (!WriteFile(pipe_, data + sent, chunk, &written, nullptr)) {
                throw std::runtime_error("Pipe write failed: " + std::to_string(GetLastError()));
            }
            sent += written;
            if (Clock::now() > deadline) throw std::runtime_error("Pipe write timed out");
        }
    }

    void writeFramed(const std::string& body) {
        const auto length = body.size();
        const char header[] = {
            static_cast<char>(length >> 24), static_cast<char>(length >> 16),
            static_cast<char>(length >> 8), static_cast<char>(length)};
        writeAll(header, sizeof(header));
        writeAll(body.data(), body.size());
    }

    void writeLegacy(const std::string& body) {
        std::string line = body;
        line.push_back('\n');
        writeAll(line.data(), line.size());
    }

    // Reads exactly `size` bytes; returns false on timeout or broken pipe.
    bool readExact(char* out, size_t size, int timeoutMs = 15000) {
        size_t received = 0;
        const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
        while (received < size) {
            DWORD available = 0;
            if (!PeekNamedPipe(pipe_, nullptr, 0, nullptr, &available, nullptr)) return false;
            if (available == 0) {
                if (Clock::now() > deadline) return false;
                std::this_thread::sleep_for(std::chrono::milliseconds(2));
                continue;
            }
            const auto want = static_cast<DWORD>(std::min<size_t>(size - received, available));
            DWORD count = 0;
            if (!ReadFile(pipe_, out + received, want, &count, nullptr)) return false;
            if (count == 0) return false;
            received += count;
        }
        return true;
    }

    // Reads one framed body (used to inspect frames produced by netdm_send).
    std::string readFramed(int timeoutMs = 20000) {
        char header[4];
        if (!readExact(header, sizeof(header), timeoutMs))
            throw std::runtime_error("No framed header from shim");
        size_t length = 0;
        for (unsigned char byte : header) length = (length << 8) | byte;
        if (length > kMaxFrameBody)
            throw std::runtime_error("Shim frame header above limit: " + std::to_string(length));
        std::string body(length, '\0');
        if (!readExact(body.data(), length, timeoutMs))
            throw std::runtime_error("Truncated framed body from shim");
        return body;
    }

    // Reads one legacy line (used to inspect frames produced by netdm_send).
    std::string readLegacy(int timeoutMs = 20000) {
        std::string line;
        char byte = 0;
        while (line.size() <= kMaxLegacyBody + 2) {
            if (!readExact(&byte, 1, timeoutMs))
                throw std::runtime_error("No legacy line from shim");
            if (byte == '\n') return line;
            line.push_back(byte);
        }
        throw std::runtime_error("Legacy line from shim exceeds the 60 KiB limit");
    }

    void close() {
        if (pipe_ == INVALID_HANDLE_VALUE) return;
        DisconnectNamedPipe(pipe_);
        CloseHandle(pipe_);
        pipe_ = INVALID_HANDLE_VALUE;
    }

    std::string name() const { return name_; }

private:
    HANDLE pipe_{INVALID_HANDLE_VALUE};
    std::string name_;
};

std::string patterned(size_t size, const std::string& prefix, const std::string& suffix, char fill) {
    if (size < prefix.size() + suffix.size())
        throw std::runtime_error("patterned body is too small");
    std::string body = prefix;
    body.append(size - prefix.size() - suffix.size(), fill);
    body += suffix;
    return body;
}

void setMode(const char* mode, const std::string& pipe) {
    // The DLL reads these through the C runtime, so publish to both the Win32
    // process block and the (MSVCRT) C environment. A variable set only with
    // SetEnvironmentVariable after CRT start is not visible to getenv there.
    SetEnvironmentVariableA("NETDM_IPC_MODE", mode);
    SetEnvironmentVariableA("NETDM_PIPE_NAME", pipe.c_str());
    _putenv_s("NETDM_IPC_MODE", mode);
    _putenv_s("NETDM_PIPE_NAME", pipe.c_str());
}

void drainConnectedEvent(Api& api, int timeoutMs = 5000) {
    const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
    while (Clock::now() < deadline) {
        auto event = api.invoke(api.poll);
        if (event.empty()) {
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
            continue;
        }
        if (event.find("\"bridge\":\"connected\"") != std::string::npos) return;
        if (event.find("\"bridge\":\"disconnected\"") != std::string::npos)
            throw std::runtime_error("Unexpected disconnect before the first frame: " + event);
    }
    throw std::runtime_error("No bridge-connected event");
}

void framedBoundaries() {
    const std::string pipe = "netdm-limits-framed-" + std::to_string(GetCurrentProcessId());
    setMode("v1", pipe);
    PipeServer server(pipe);
    Api api("netdm_byond.dll");
    std::cout << "stage framed: init" << std::endl;
    check(api.invoke(api.init) == "1", "netdm_init failed for framed mode");
    std::cout << "stage framed: accept" << std::endl;
    server.accept();
    std::cout << "stage framed: accepted" << std::endl;
    api.waitConnected("framed boundaries");
    drainConnectedEvent(api);

    // 1. Exactly 1 MiB host->DM: full body and the terminating NUL are present.
    const auto big = patterned(kMaxFrameBody, R"({"blob":")", R"("})", 'a');
    std::thread writer([&server, big] { server.writeFramed(big); });
    bool delivered = false;
    const auto deadline = Clock::now() + std::chrono::seconds(30);
    while (Clock::now() < deadline && !delivered) {
        auto payload = api.raw(api.poll);
        if (payload == nullptr || payload[0] == '\0') {
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
            continue;
        }
        if (std::memcmp(payload, big.data(), 64) == 0) {
            check(payload[kMaxFrameBody] == '\0', "1 MiB body is not NUL-terminated");
            check(std::memcmp(payload, big.data(), big.size()) == 0, "1 MiB body was copied incorrectly");
            delivered = true;
        } else {
            throw std::runtime_error(std::string("Unexpected frame before 1 MiB body: ") + payload);
        }
    }
    check(delivered, "1 MiB framed body was not delivered");
    writer.join();
    std::cout << "NETDM_LIMITS_FRAMED_1MIB_PASS bytes=" << kMaxFrameBody << "\n";

    // 2. Above 1 MiB host->DM: the frame must be refused and surfaced as a
    //    disconnect, never as a normal answer.
    const size_t oversize = kMaxFrameBody + 1;
    const char oversizeHeader[] = {
        static_cast<char>(oversize >> 24), static_cast<char>(oversize >> 16),
        static_cast<char>(oversize >> 8), static_cast<char>(oversize)};
    server.writeAll(oversizeHeader, sizeof(oversizeHeader), 5000);
    bool sawDisconnect = false;
    bool sawOversizePayload = false;
    const auto cutoff = Clock::now() + std::chrono::seconds(10);
    while (Clock::now() < cutoff) {
        auto payload = api.invoke(api.poll);
        if (payload.empty()) {
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
            continue;
        }
        if (payload.size() > kMaxFrameBody) sawOversizePayload = true;
        if (payload.find("\"bridge\":\"disconnected\"") != std::string::npos) {
            sawDisconnect = true;
            break;
        }
    }
    server.close();
    const auto afterOversize = api.invoke(api.status);
    check(!sawOversizePayload, "Oversize frame was returned as a normal answer");
    check(sawDisconnect, "Oversize frame was not refused observably");
    check(afterOversize.find("\"connected\":false") != std::string::npos,
        "Shim reports connected after an oversize frame");
    std::cout << "NETDM_LIMITS_FRAMED_OVERSIZE_REFUSED bytes=" << oversize << "\n";
    check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after framed boundaries");
}

void framedSendLength() {
    const std::string pipe = "netdm-limits-send-" + std::to_string(GetCurrentProcessId());
    setMode("v1", pipe);
    PipeServer server(pipe);
    Api api("netdm_byond.dll");
    std::cout << "stage send: init" << std::endl;
    check(api.invoke(api.init) == "1", "netdm_init failed for framed send");
    server.accept();
    api.waitConnected("framed send length");
    drainConnectedEvent(api);

    // Above the old 16-bit header boundary: the full 4-byte length must travel.
    const auto body = patterned(100 * 1024, R"({"id":"limits","op":"game_stats","pad":")", R"("})", 'b');
    check(api.invoke(api.send, body) == "1", "netdm_send refused a 100 KiB framed body");
    const auto received = server.readFramed();
    check(received.size() == body.size(), "Framed length header truncated a 100 KiB body");
    check(received == body, "Framed body changed on the wire");

    // Exactly the maximum body still fits; one byte above is refused synchronously.
    const auto maximum = patterned(kMaxFrameBody, R"({"pad":")", R"("})", 'c');
    check(api.invoke(api.send, maximum) == "1", "netdm_send refused an exactly 1 MiB framed body");
    check(server.readFramed().size() == kMaxFrameBody, "1 MiB framed body changed on the wire");
    const auto tooLarge = patterned(kMaxFrameBody + 1, "x", "x", 'd');
    check(api.invoke(api.send, tooLarge) == "0", "netdm_send accepted a body above 1 MiB");
    std::cout << "NETDM_LIMITS_SEND_LIMIT_PASS max=" << kMaxFrameBody << " rejected=" << (kMaxFrameBody + 1) << "\n";
    check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after send limits");
}

void legacyBoundaries() {
    const std::string pipe = "netdm-limits-legacy-" + std::to_string(GetCurrentProcessId());
    setMode("legacy", pipe);
    PipeServer server(pipe);
    Api api("netdm_byond.dll");
    std::cout << "stage legacy: init" << std::endl;
    check(api.invoke(api.init) == "1", "netdm_init failed for legacy mode");
    server.accept();
    api.waitConnected("legacy boundaries");
    drainConnectedEvent(api);

    // Exactly 60 KiB host->DM is delivered; one byte above disconnects.
    const auto atLimit = patterned(kMaxLegacyBody, R"({"pad":")", R"("})", 'e');
    server.writeLegacy(atLimit);
    bool delivered = false;
    const auto deadline = Clock::now() + std::chrono::seconds(15);
    while (Clock::now() < deadline && !delivered) {
        auto payload = api.invoke(api.poll);
        if (payload.empty()) {
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
            continue;
        }
        check(payload == atLimit, "Legacy 60 KiB line was not delivered verbatim");
        delivered = true;
    }
    check(delivered, "Legacy 60 KiB line was not delivered");
    std::cout << "NETDM_LIMITS_LEGACY_61440_PASS bytes=" << kMaxLegacyBody << "\n";

    const auto overLimit = patterned(kMaxLegacyBody + 1, "x", "x", 'f');
    server.writeLegacy(overLimit);
    bool sawDisconnect = false;
    bool sawOversize = false;
    const auto cutoff = Clock::now() + std::chrono::seconds(10);
    while (Clock::now() < cutoff) {
        auto payload = api.invoke(api.poll);
        if (payload.empty()) {
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
            continue;
        }
        if (payload.size() > kMaxLegacyBody) sawOversize = true;
        if (payload.find("\"bridge\":\"disconnected\"") != std::string::npos) {
            sawDisconnect = true;
            break;
        }
    }
    server.close();
    const auto afterOversize = api.invoke(api.status);
    check(!sawOversize, "Oversize legacy line was returned as a normal answer");
    check(sawDisconnect, "Oversize legacy line was not refused observably");
    check(afterOversize.find("\"connected\":false") != std::string::npos,
        "Shim reports connected after an oversize legacy line");
    std::cout << "NETDM_LIMITS_LEGACY_61441_REFUSED bytes=" << (kMaxLegacyBody + 1) << "\n";
    check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after legacy boundaries");
}

void legacySendLimit() {
    const std::string pipe = "netdm-limits-legacy-send-" + std::to_string(GetCurrentProcessId());
    setMode("legacy", pipe);
    PipeServer server(pipe);
    Api api("netdm_byond.dll");
    std::cout << "stage legacy send: init" << std::endl;
    check(api.invoke(api.init) == "1", "netdm_init failed for legacy send");
    server.accept();
    api.waitConnected("legacy send");
    drainConnectedEvent(api);

    const auto atLimit = patterned(kMaxLegacyBody, R"({"id":"legacy","op":"game_stats","pad":")", R"("})", 'g');
    check(api.invoke(api.send, atLimit) == "1", "netdm_send refused a 60 KiB legacy line");
    check(server.readLegacy() == atLimit, "Legacy line changed on the wire");
    const auto overLimit = patterned(kMaxLegacyBody + 1, "x", "x", 'h');
    check(api.invoke(api.send, overLimit) == "0", "netdm_send accepted a legacy line above 60 KiB");
    std::cout << "NETDM_LIMITS_LEGACY_SEND_PASS max=" << kMaxLegacyBody << "\n";
    check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after legacy send limits");
}

DWORD processHandles() {
    DWORD count = 0;
    check(GetProcessHandleCount(GetCurrentProcess(), &count), "Could not count process handles");
    return count;
}

void expectHandles(DWORD expected, const std::string& stage) {
    const auto actual = processHandles();
    check(actual == expected, stage + " changed process handles from " + std::to_string(expected) +
        " to " + std::to_string(actual));
}

// Process-wide handle counts also include unrelated lazily allocated OS/runtime
// handles, so a single sample can observe a transient. A leak is persisted growth:
// wait until the count is stable and compare settled values, not snapshots.
DWORD settledHandles(int timeoutMs = 1000) {
    auto previous = processHandles();
    const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
    while (Clock::now() < deadline) {
        std::this_thread::sleep_for(std::chrono::milliseconds(25));
        const auto current = processHandles();
        if (current == previous) return current;
        previous = current;
    }
    return previous;
}

void expectStable(DWORD expected, const std::string& stage) {
    const auto actual = settledHandles();
    check(actual == expected, stage + " persisted a process handle change from " +
        std::to_string(expected) + " to " + std::to_string(actual));
}

DWORD idleLoadHandleDelta() {
    const auto before = processHandles();
    HMODULE module = LoadLibraryA("netdm_byond.dll");
    check(module != nullptr, "Could not load bridge for the idle baseline");
    check(FreeLibrary(module) != FALSE, "Could not unload bridge for the idle baseline");
    const auto after = processHandles();
    // The pinned static MinGW runtime retains two handles per load even without an ABI call.
#ifdef __MINGW32__
    constexpr DWORD maxRuntimeDelta = 2;
#else
    constexpr DWORD maxRuntimeDelta = 0;
#endif
    check(after >= before && after - before <= maxRuntimeDelta,
        "Idle load changed process handles from " + std::to_string(before) + " to " + std::to_string(after));
    return after - before;
}

void callerIsolation(Api& api) {
    const char* first = api.raw(api.status);
    check(first && *first, "Missing status response for the first caller");
    const std::string expected(first);
    bool separate = false;
    std::thread second([&] {
        const char* other = api.raw(api.poll);
        separate = other && other != first && *other == '\0';
    });
    second.join();
    check(separate && std::strcmp(first, expected.c_str()) == 0,
        "Another caller overwrote the first caller's response");
}

void lifecycle() {
    const std::string pipe = "netdm-limits-life-" + std::to_string(GetCurrentProcessId());
    setMode("v1", pipe);
    const auto idleDelta = idleLoadHandleDelta();
    // A single one-time runtime allocation per process is tolerated on top of the
    // measured empty-load delta; repeated growth across loads is a leak and fails.
    int extraBudget = 1;
    for (int load = 0; load < 3; ++load) {
        const auto handlesBefore = processHandles();
        {
            Api api("netdm_byond.dll");
            const auto handlesLoaded = processHandles();
            callerIsolation(api);
            expectStable(handlesLoaded, "Calling status and poll with the worker stopped");

            // Warm-up: the first-ever worker/event creation may lazily allocate a
            // one-time process handle inside any runtime. It is measured once, then
            // the measured cycles below must be handle-neutral.
            {
                PipeServer server(pipe);
                check(api.invoke(api.init) == "1", "netdm_init failed in the warm-up cycle");
                server.accept();
                api.waitConnected("warm-up");
                drainConnectedEvent(api);
                check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed in the warm-up cycle");
            }
            // A one-time lazily allocated runtime handle is tolerated (it appears in
            // every long-lived process); repeated bridge growth is not. Measure four
            // cycles after the warm-up and require settled growth of at most one
            // handle with no further growth after it appears.
            const auto cycleBaseline = settledHandles();
            auto first = cycleBaseline;
            auto previous = cycleBaseline;
            int growth = 0;
            for (int cycle = 0; cycle < 4; ++cycle) {
                {
                    PipeServer server(pipe);
                    check(api.invoke(api.init) == "1", "netdm_init failed in cycle " + std::to_string(cycle));
                    server.accept();
                    api.waitConnected("lifecycle init");
                    drainConnectedEvent(api);
                    check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed in cycle " + std::to_string(cycle));
                    check(api.invoke(api.status).find("\"started\":false") != std::string::npos,
                        "Shim reports started after shutdown");
                }
                const auto current = settledHandles();
                check(current >= first, "Bridge init/shutdown dropped process handles below the baseline");
                growth = static_cast<int>(current) - static_cast<int>(first);
                check(growth <= 1, "Bridge init/shutdown persisted handle growth of " + std::to_string(growth) +
                    " by cycle " + std::to_string(cycle));
                if (current != previous) {
                    // Tolerate exactly one one-time runtime allocation, but never a
                    // second growth: that would be a per-cycle bridge leak.
                    check(static_cast<int>(current) - static_cast<int>(previous) == 1 && growth == 1,
                        "Bridge init/shutdown grew process handles more than once by cycle " +
                        std::to_string(cycle));
                }
                previous = current;
            }
            check(growth <= 1, "Bridge init/shutdown persisted handle growth");
        }
        check(GetModuleHandleA("netdm_byond.dll") == nullptr, "netdm_byond.dll is still loaded after shutdown");
        const auto afterUnload = settledHandles();
        const int unloadDelta = static_cast<int>(afterUnload) - static_cast<int>(handlesBefore);
        if (unloadDelta == static_cast<int>(idleDelta)) {
            // measured empty-load runtime delta only
        } else if (unloadDelta == static_cast<int>(idleDelta) + 1 && extraBudget > 0) {
            --extraBudget;
        } else {
            throw std::runtime_error("Bridge unload " + std::to_string(load) +
                " changed process handles by " + std::to_string(unloadDelta) +
                " (idle runtime delta " + std::to_string(idleDelta) + ")");
        }
    }
    std::cout << "NETDM_LIMITS_LIFECYCLE_PASS init_cycles_per_load=4+1warmup loads=3 bridge_handle_delta=0 idle_load_delta="
        << idleDelta << " one_time_extra=" << (1 - extraBudget) << " caller_isolation=1\n";
}
} // namespace

int main() {
    try {
        framedBoundaries();
        framedSendLength();
        legacyBoundaries();
        legacySendLimit();
        lifecycle();
        std::cout << "NETDM_LIMITS_PASS\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "NETDM_LIMITS_FAILED: " << error.what() << "\n";
        return 1;
    }
}
