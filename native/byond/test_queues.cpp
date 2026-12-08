// NET-026: queue byte budgets and watermarks for the Win32 BYOND bridge.
//
// This x86 executable loads netdm_byond.dll and hosts its own named-pipe peer, so
// it controls frame sizes without a .NET Host or DreamDaemon. It checks:
//   * a legal 1 MiB frame passes under the configured byte budget;
//   * a flood above the inbound byte budget disconnects observably (no oversized
//     answer, loss counted, status exposes the active limit);
//   * a peer that stops reading makes netdm_send refuse outbound frames, the queue
//     drains after the peer resumes, and sending recovers;
//   * high-watermarks are recorded and the process peak working set is reported.
//
// Markers: NETDM_QUEUES_PASS plus one line per checked budget.
#define WIN32_LEAN_AND_MEAN
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <psapi.h>
#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <chrono>
#include <cstring>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>
#include <utility>
#include <vector>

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

} // namespace
long long numberField(const std::string& json, const std::string& name) {
    const std::string key = "\"" + name + "\":";
    auto position = json.find(key);
    if (position == std::string::npos)
        throw std::runtime_error("Status does not expose field " + name);
    position += key.size();
    size_t end = position;
    while (end < json.size() && (json[end] == '-' || (json[end] >= '0' && json[end] <= '9'))) ++end;
    if (end == position) throw std::runtime_error("Status field is not numeric: " + name);
    return std::stoll(json.substr(position, end - position));
}
// A failing check must not destroy a joinable std::thread (that terminates the
// process without diagnostics). The guard optionally signals a stop flag first.
struct ThreadJoiner {
    std::thread& thread;
    std::atomic<bool>* stop = nullptr;
    ~ThreadJoiner() {
        if (stop) stop->store(true, std::memory_order_release);
        if (thread.joinable()) thread.join();
    }
};
size_t peakWorkingSetBytes() {
    PROCESS_MEMORY_COUNTERS counters{};
    if (!GetProcessMemoryInfo(GetCurrentProcess(), &counters, sizeof(counters))) return 0;
    return static_cast<size_t>(counters.PeakWorkingSetSize);
}

// NET-026: byte budgets on both native queues. One legal 1 MiB frame must pass
// under the limit; a flood above it is refused observably; a drained queue admits
// work again; high-watermarks and the process peak working set are reported.
void byteBudgets() {
    constexpr size_t kTestLimit = 4 * 1024 * 1024;
    const std::string limitText = std::to_string(kTestLimit);
    SetEnvironmentVariableA("NETDM_QUEUE_BYTES", limitText.c_str());
    _putenv_s("NETDM_QUEUE_BYTES", limitText.c_str());
    try {
        // ---- Inbound: legal maximum frame, then an overflow observed in status
        // before the first poll, with the peer thread joined before destruction.
        {
            const std::string pipe = "netdm-queues-in-" + std::to_string(GetCurrentProcessId());
            setMode("v1", pipe);
            PipeServer server(pipe);
            Api api("netdm_byond.dll");
            check(api.invoke(api.init) == "1", "netdm_init failed for inbound byte budget");
            server.accept();
            api.waitConnected("inbound byte budget");
            drainConnectedEvent(api);

            const auto one = patterned(kMaxFrameBody, R"({"blob":")", R"("})", 'i');
            std::thread single([&server, one] {
                try { server.writeFramed(one); } catch (...) {}
            });
            ThreadJoiner singleJoiner{single};
            bool received = false;
            const auto deadline = Clock::now() + std::chrono::seconds(30);
            while (Clock::now() < deadline && !received) {
                auto payload = api.raw(api.poll);
                if (payload == nullptr || payload[0] == '\0') {
                    std::this_thread::sleep_for(std::chrono::milliseconds(5));
                    continue;
                }
                if (std::memcmp(payload, one.data(), 64) == 0) {
                    check(payload[kMaxFrameBody] == '\0', "1 MiB frame lost its NUL under a byte budget");
                    check(std::memcmp(payload, one.data(), one.size()) == 0, "1 MiB frame changed under a byte budget");
                    received = true;
                } else {
                    throw std::runtime_error(std::string("Unexpected inbound frame: ") + payload);
                }
            }
            check(received, "A legal 1 MiB frame must pass under the queue byte budget");
            single.join();
            std::cout << "NETDM_QUEUES_BYTES_SINGLE_MAX_PASS limit=" << kTestLimit << "\n";

            const auto framesBeforeFlood = numberField(api.invoke(api.status), "framesIn");
            const auto floodFrame = patterned(kMaxFrameBody, R"({"blob":")", R"("})", 'j');
            std::atomic<bool> floodDone{false};
            std::thread flood([&server, floodFrame, &floodDone] {
                try {
                    for (int i = 0; i < 5; ++i) server.writeFramed(floodFrame);
                } catch (...) {
                }
                floodDone.store(true, std::memory_order_release);
            });
            ThreadJoiner floodJoiner{flood};

            // The overflow must be visible in status before any reply is read.
            std::string overflowStatus;
            long long lost = 0;
            const auto overflowDeadline = Clock::now() + std::chrono::seconds(15);
            while (Clock::now() < overflowDeadline) {
                overflowStatus = api.invoke(api.status);
                lost = numberField(overflowStatus, "lostResponses");
                if (lost > 0) break;
                std::this_thread::sleep_for(std::chrono::milliseconds(10));
            }
            check(lost >= 1, "Inbound overflow was not visible in status before poll");
            const auto peakInbound = numberField(overflowStatus, "peakInboundBytes");
            const auto framesIn = numberField(overflowStatus, "framesIn");
            check(numberField(overflowStatus, "queueByteLimit") == static_cast<long long>(kTestLimit),
                "Inbound status does not expose the active byte limit");
            check(peakInbound <= static_cast<long long>(kTestLimit),
                "Inbound peak exceeded the byte budget: " + std::to_string(peakInbound));
            check(peakInbound == static_cast<long long>(kTestLimit),
                "Inbound peak did not reach exactly the configured budget");
            // Diagnostic counters are process-wide, so compare against the baseline.
            check(framesIn - framesBeforeFlood >= 1 && framesIn - framesBeforeFlood <= 4,
                "Inbound accounting admitted frames above the budget: " +
                std::to_string(framesIn - framesBeforeFlood));

            // The peer is joined (or forcibly failed) before server destruction.
            if (!floodDone.load(std::memory_order_acquire)) {
                const auto joinDeadline = Clock::now() + std::chrono::seconds(5);
                while (!floodDone.load(std::memory_order_acquire) && Clock::now() < joinDeadline)
                    std::this_thread::sleep_for(std::chrono::milliseconds(10));
            }
            server.close();
            flood.join();

            bool disconnected = false;
            bool oversizedPayload = false;
            const auto cutoff = Clock::now() + std::chrono::seconds(15);
            while (Clock::now() < cutoff) {
                auto payload = api.invoke(api.poll);
                if (payload.empty()) {
                    std::this_thread::sleep_for(std::chrono::milliseconds(10));
                    continue;
                }
                if (payload.size() > kMaxFrameBody) oversizedPayload = true;
                if (payload.find("\"bridge\":\"disconnected\"") != std::string::npos) {
                    disconnected = true;
                    break;
                }
                check(payload.find(floodFrame.substr(0, 64)) == std::string::npos,
                    "Overflowed inbound frame became a normal answer");
            }
            check(disconnected, "Inbound overflow above the byte budget must disconnect observably");
            check(!oversizedPayload, "Inbound byte budget leaked an oversized answer");
            check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after inbound bytes");
            std::cout << "NETDM_QUEUES_BYTES_INBOUND_REFUSED limit=" << kTestLimit
                      << " peakInbound=" << peakInbound << " lost=" << lost
                      << " framesIn=" << framesIn << "\n";
        }

        // ---- Outbound: refusal with the peer stopped, numeric bound, drain, and
        // exactly-once delivery of accepted frames plus one new frame.
        {
            const std::string pipe = "netdm-queues-out-" + std::to_string(GetCurrentProcessId());
            setMode("v1", pipe);
            PipeServer server(pipe);
            Api api("netdm_byond.dll");
            check(api.invoke(api.init) == "1", "netdm_init failed for outbound byte budget");
            server.accept();
            api.waitConnected("outbound byte budget");
            drainConnectedEvent(api);

            const auto frame = patterned(kMaxFrameBody, R"({"pad":")", R"("})", 'k');
            int accepted = 0;
            bool refused = false;
            size_t queuedBytes = 0;
            for (int i = 0; i < 16 && !refused; ++i) {
                if (api.invoke(api.send, frame) == "0") refused = true;
                else { ++accepted; queuedBytes += frame.size(); }
            }
            check(refused, "Outbound byte budget never refused a flood");
            check(accepted >= 1 && accepted < 16, "Outbound refusal count is implausible");
            auto status = api.invoke(api.status);
            check(numberField(status, "queueByteLimit") == static_cast<long long>(kTestLimit),
                "Status does not expose the outbound queue byte limit");
            check(numberField(status, "outboundBytes") <= static_cast<long long>(kTestLimit),
                "Outbound queued bytes exceeded the budget");
            const auto peakOut = numberField(status, "peakOutboundBytes");
            check(peakOut <= static_cast<long long>(kTestLimit),
                "Outbound peak exceeded the byte budget");
            // At most one accepted frame may already be popped and still in flight.
            check(queuedBytes <= kTestLimit + frame.size(),
                "Outbound admission exceeded the budget by more than one in-flight frame");
            check(status.find("\"connected\":true") != std::string::npos,
                "Outbound refusal happened after the peer already disconnected");

            std::atomic<bool> stopReading{false};
            std::atomic<int> framesRead{0};
            std::thread reader([&server, &stopReading, &framesRead] {
                while (!stopReading.load(std::memory_order_acquire)) {
                    try { (void)server.readFramed(500); ++framesRead; } catch (...) { }
                }
            });
            ThreadJoiner readerJoiner{reader, &stopReading};
            bool drained = false;
            const auto drainDeadline = Clock::now() + std::chrono::seconds(15);
            while (Clock::now() < drainDeadline) {
                auto state = api.invoke(api.status);
                if (numberField(state, "outboundBytes") == 0) { drained = true; break; }
                std::this_thread::sleep_for(std::chrono::milliseconds(20));
            }
            check(drained, "Outbound queue did not drain after the peer resumed reading");
            const std::string small = R"({"id":"after","op":"game_stats"})";
            check(api.invoke(api.send, small) == "1", "netdm_send did not recover after a drained byte budget");
            const auto deliverDeadline = Clock::now() + std::chrono::seconds(10);
            while (framesRead.load() < accepted + 1 && Clock::now() < deliverDeadline)
                std::this_thread::sleep_for(std::chrono::milliseconds(10));
            stopReading.store(true, std::memory_order_release);
            reader.join();
            check(framesRead.load() == accepted + 1,
                "Accepted outbound frames were lost or duplicated: read " + std::to_string(framesRead.load()) +
                " of " + std::to_string(accepted + 1));
            status = api.invoke(api.status);
            check(numberField(status, "outboundBytes") == 0, "Outbound bytes did not return to zero after drain");
            check(numberField(status, "peakOutboundBytes") >= static_cast<long long>(kTestLimit) - static_cast<long long>(frame.size()),
                "Outbound peak was never recorded near the budget");
            check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after outbound bytes");
            std::cout << "NETDM_QUEUES_BYTES_OUTBOUND_REFUSED limit=" << kTestLimit
                      << " accepted=" << accepted << " peakOutbound=" << peakOut
                      << " delivered=" << framesRead.load() << "\n";
        }

        // ---- No replay after a reconnect: frames accepted for the old pipe must not
        // be resent on the new one, while a new submission must arrive exactly once.
        {
            const std::string pipe = "netdm-queues-replay-" + std::to_string(GetCurrentProcessId());
            setMode("v1", pipe);
            {
                PipeServer server(pipe);
                Api api("netdm_byond.dll");
                check(api.invoke(api.init) == "1", "netdm_init failed for replay test");
                server.accept();
                api.waitConnected("replay test");
                drainConnectedEvent(api);
                const auto frame = patterned(kMaxFrameBody, R"({"pad":")", R"("})", 'r');
                int accepted = 0;
                for (int i = 0; i < 8; ++i) {
                    if (api.invoke(api.send, frame) == "0") break;
                    ++accepted;
                }
                check(accepted > 0, "Replay test could not enqueue an outbound frame");
                auto state = api.invoke(api.status);
                check(numberField(state, "outboundBytes") > 0, "Replay test has no queued outbound bytes");
                // Drop the peer; the bridge must clear the outbound queue, not replay it.
            }
            {
                PipeServer server(pipe);
                Api api("netdm_byond.dll");
                check(api.invoke(api.init) == "1", "netdm_init failed after peer reconnect");
                server.accept();
                api.waitConnected("replay test reconnect");
                std::string first;
                try { first = server.readFramed(1000); } catch (...) { }
                check(first.empty(), "Previously accepted outbound frame was replayed on the new pipe");
                const std::string fresh = R"({"id":"fresh","op":"game_stats"})";
                check(api.invoke(api.send, fresh) == "1", "netdm_send failed after reconnect");
                bool freshArrived = false;
                try { freshArrived = server.readFramed(5000) == fresh; } catch (...) { freshArrived = false; }
                check(freshArrived, "A new submission was not delivered exactly once after reconnect");
                check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after replay test");
                std::cout << "NETDM_QUEUES_RECONNECT_NO_REPLAY_PASS\n";
            }
        }

        // ---- Legacy overflow evicts the oldest lines and preserves the newest in order.
        {
            const size_t legacyLimit = kMaxFrameBody + 1;
            SetEnvironmentVariableA("NETDM_QUEUE_BYTES", std::to_string(legacyLimit).c_str());
            _putenv_s("NETDM_QUEUE_BYTES", std::to_string(legacyLimit).c_str());
            const std::string pipe = "netdm-queues-legacy-" + std::to_string(GetCurrentProcessId());
            setMode("legacy", pipe);
            PipeServer server(pipe);
            Api api("netdm_byond.dll");
            check(api.invoke(api.init) == "1", "netdm_init failed for legacy eviction");
            server.accept();
            api.waitConnected("legacy eviction");
            drainConnectedEvent(api);
            std::vector<std::string> written;
            for (int i = 0; i < 20; ++i)
                written.push_back(patterned(kMaxLegacyBody, R"({"id":)" + std::to_string(i) + R"(,"pad":")",
                    R"("})", static_cast<char>('a' + (i % 26))));
            std::atomic<bool> sentDone{false};
            std::thread writer([&server, &written, &sentDone] {
                try {
                    for (const auto& line : written) server.writeLegacy(line);
                } catch (...) {
                }
                sentDone.store(true, std::memory_order_release);
            });
            ThreadJoiner writerJoiner{writer};
            std::vector<std::string> delivered;
            const auto deadline = Clock::now() + std::chrono::seconds(20);
            const size_t expectedKept = legacyLimit / kMaxLegacyBody;
            while (delivered.size() < expectedKept && Clock::now() < deadline) {
                auto line = api.invoke(api.poll);
                if (line.empty()) {
                    std::this_thread::sleep_for(std::chrono::milliseconds(10));
                    continue;
                }
                delivered.push_back(line);
            }
            if (!sentDone.load(std::memory_order_acquire)) {
                const auto joinDeadline = Clock::now() + std::chrono::seconds(5);
                while (!sentDone.load(std::memory_order_acquire) && Clock::now() < joinDeadline)
                    std::this_thread::sleep_for(std::chrono::milliseconds(10));
            }
            server.close();
            writer.join();
            check(delivered.size() == expectedKept,
                "Legacy overflow kept " + std::to_string(delivered.size()) + " of " +
                std::to_string(written.size()) + " lines");
            check(delivered.front() == written[written.size() - expectedKept],
                "Legacy overflow did not evict the oldest lines");
            check(delivered.back() == written.back(), "Legacy overflow lost the newest line");
            auto status = api.invoke(api.status);
            check(numberField(status, "lostResponses") >= 1, "Legacy eviction was not counted as loss");
            check(numberField(status, "inboundBytes") <= static_cast<long long>(legacyLimit),
                "Legacy inbound bytes exceeded the budget");
            check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after legacy eviction");
            std::cout << "NETDM_QUEUES_LEGACY_EVICTION_PASS kept=" << expectedKept
                      << " of " << written.size() << "\n";
        }

        // ---- Default limit and byte reset after a fresh start.
        SetEnvironmentVariableA("NETDM_QUEUE_BYTES", nullptr);
        _putenv_s("NETDM_QUEUE_BYTES", "");
        {
            const std::string pipe = "netdm-queues-default-" + std::to_string(GetCurrentProcessId());
            setMode("v1", pipe);
            PipeServer server(pipe);
            Api api("netdm_byond.dll");
            check(api.invoke(api.init) == "1", "netdm_init failed for default byte budget");
            server.accept();
            api.waitConnected("default byte budget");
            drainConnectedEvent(api);
            auto status = api.invoke(api.status);
            check(numberField(status, "queueByteLimit") == 8LL * 1024 * 1024,
                "Default queue byte limit is not 8 MiB per direction");
            check(numberField(status, "inboundBytes") == 0 && numberField(status, "outboundBytes") == 0,
                "A fresh start did not reset queue byte accounting");
            // The connected event itself is the only inbound traffic of this cycle.
            check(numberField(status, "peakInboundBytes") > 0 && numberField(status, "peakInboundBytes") < 1024 &&
                numberField(status, "peakOutboundBytes") == 0,
                "A fresh start did not reset queue high-watermarks");
            check(api.invoke(api.shutdown) == "1", "netdm_shutdown failed after default budget");
        }
        const auto peak = peakWorkingSetBytes();
        std::cout << "NETDM_QUEUES_BYTES_PASS peakWorkingSetBytes=" << peak << "\n";
    } catch (...) {
        SetEnvironmentVariableA("NETDM_QUEUE_BYTES", nullptr);
        _putenv_s("NETDM_QUEUE_BYTES", "");
        throw;
    }
}
int main() {
    try {
        byteBudgets();
        std::cout << "NETDM_QUEUES_PASS\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "NETDM_QUEUES_FAILED: " << error.what() << "\n";
        return 1;
    }
}
