#include "cli/help.hpp"
#include "core/snapshot.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <tlhelp32.h>
#include <winsvc.h>
#else
#include <arpa/inet.h>
#include <csignal>
#include <fcntl.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <unistd.h>
#include <sys/stat.h>
#include <poll.h>
#if defined(__linux__)
#include <sys/prctl.h>
#endif
#endif

namespace {

struct CmdResult {
    int exit_code = -1;
    std::string out;
    std::string err;
};

#ifdef _WIN32

std::wstring utf8_to_wide(std::string_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    std::wstring out(static_cast<std::size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed);
    return out;
}

std::string quote_win(std::string_view arg) {
    if (arg.empty()) {
        return "\"\"";
    }
    if (arg.find_first_of(" \t\"") == std::string_view::npos) {
        return std::string(arg);
    }
    std::string q = "\"";
    q.append(arg);
    q.push_back('"');
    return q;
}

std::string read_pipe(HANDLE pipe) {
    std::string acc;
    std::array<char, 4096> buf{};
    for (;;) {
        DWORD n = 0;
        if (!ReadFile(pipe, buf.data(), static_cast<DWORD>(buf.size()), &n, nullptr) || n == 0) {
            break;
        }
        acc.append(buf.data(), buf.data() + n);
    }
    return acc;
}

CmdResult run_ownx(const std::vector<std::string>& args, bool broken_stdout = false) {
    CmdResult r;
    const std::filesystem::path exe{OWNX_EXECUTABLE};
    std::string cmdline = quote_win(exe.string());
    for (const auto& a : args) {
        cmdline.push_back(' ');
        cmdline += quote_win(a);
    }
    const std::wstring wcmd = utf8_to_wide(cmdline);

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;

    HANDLE out_r = nullptr;
    HANDLE out_w = nullptr;
    HANDLE err_r = nullptr;
    HANDLE err_w = nullptr;
    HANDLE in_r = nullptr;
    HANDLE in_w = nullptr;
    if (!CreatePipe(&out_r, &out_w, &sa, 0) || !CreatePipe(&err_r, &err_w, &sa, 0) ||
        !CreatePipe(&in_r, &in_w, &sa, 0)) {
        r.err = "CreatePipe failed";
        return r;
    }
    SetHandleInformation(out_r, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(err_r, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(in_w, HANDLE_FLAG_INHERIT, 0);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = out_w;
    si.hStdError = err_w;
    si.hStdInput = in_r;

    // 在创建子进程前关闭唯一读端，确保不是竞态式“读一点再关”。
    if (broken_stdout) {
        CloseHandle(out_r);
        out_r = nullptr;
    }
    PROCESS_INFORMATION pi{};
    std::wstring mutable_cmd = wcmd;
    const std::wstring workdir = utf8_to_wide(OWNX_REPO_ROOT);
    const BOOL ok = CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr,
                                   workdir.empty() ? nullptr : workdir.c_str(), &si, &pi);
    CloseHandle(out_w);
    CloseHandle(err_w);
    CloseHandle(in_r);
    if (!ok) {
        if (out_r != nullptr) CloseHandle(out_r);
        CloseHandle(err_r);
        CloseHandle(in_w);
        r.err = "CreateProcessW failed";
        return r;
    }
    CloseHandle(in_w);
    if (broken_stdout && WaitForSingleObject(pi.hProcess, 5000) != WAIT_OBJECT_0) {
        TerminateProcess(pi.hProcess, 124);
        WaitForSingleObject(pi.hProcess, 2000);
    }
    if (!broken_stdout) r.out = read_pipe(out_r);
    r.err = read_pipe(err_r);
    if (out_r != nullptr) CloseHandle(out_r);
    CloseHandle(err_r);
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    r.exit_code = static_cast<int>(code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return r;
}

void drain_available(HANDLE pipe, std::string& acc) {
    for (;;) {
        DWORD avail = 0;
        if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &avail, nullptr) || avail == 0) {
            return;
        }
        std::array<char, 4096> buf{};
        const DWORD chunk = avail > buf.size() ? static_cast<DWORD>(buf.size()) : avail;
        DWORD n = 0;
        if (!ReadFile(pipe, buf.data(), chunk, &n, nullptr) || n == 0) {
            return;
        }
        acc.append(buf.data(), buf.data() + n);
    }
}

// 查询最多 5 秒。超时则结束本用例创建的 ownx 进程。
CmdResult run_ownx_bounded(const std::vector<std::string>& args) {
    CmdResult r;
    const std::filesystem::path exe{OWNX_EXECUTABLE};
    std::string cmdline = quote_win(exe.string());
    for (const auto& a : args) {
        cmdline.push_back(' ');
        cmdline += quote_win(a);
    }
    const std::wstring wcmd = utf8_to_wide(cmdline);

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    HANDLE out_r = nullptr;
    HANDLE out_w = nullptr;
    HANDLE err_r = nullptr;
    HANDLE err_w = nullptr;
    HANDLE in_r = nullptr;
    HANDLE in_w = nullptr;
    if (!CreatePipe(&out_r, &out_w, &sa, 0) || !CreatePipe(&err_r, &err_w, &sa, 0) ||
        !CreatePipe(&in_r, &in_w, &sa, 0)) {
        r.err = "CreatePipe failed";
        r.exit_code = -1;
        return r;
    }
    SetHandleInformation(out_r, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(err_r, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(in_w, HANDLE_FLAG_INHERIT, 0);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = out_w;
    si.hStdError = err_w;
    si.hStdInput = in_r;
    PROCESS_INFORMATION pi{};
    std::wstring mutable_cmd = wcmd;
    const std::wstring workdir = utf8_to_wide(OWNX_REPO_ROOT);
    const BOOL ok = CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr,
                                   workdir.empty() ? nullptr : workdir.c_str(), &si, &pi);
    CloseHandle(out_w);
    CloseHandle(err_w);
    CloseHandle(in_r);
    CloseHandle(in_w);
    if (!ok) {
        CloseHandle(out_r);
        CloseHandle(err_r);
        r.err = "CreateProcessW failed";
        r.exit_code = -1;
        return r;
    }

    const ULONGLONG deadline = GetTickCount64() + 5000;
    bool timed_out = false;
    for (;;) {
        drain_available(out_r, r.out);
        drain_available(err_r, r.err);
        const DWORD wait = WaitForSingleObject(pi.hProcess, 50);
        if (wait == WAIT_OBJECT_0) {
            break;
        }
        if (GetTickCount64() >= deadline) {
            timed_out = true;
            TerminateProcess(pi.hProcess, 1);
            WaitForSingleObject(pi.hProcess, 2000);
            break;
        }
    }
    drain_available(out_r, r.out);
    drain_available(err_r, r.err);
    CloseHandle(out_r);
    CloseHandle(err_r);
    if (timed_out) {
        r.exit_code = -1;
        r.err += "查询超过 5000ms 确定期限";
    } else {
        DWORD code = 1;
        GetExitCodeProcess(pi.hProcess, &code);
        r.exit_code = static_cast<int>(code);
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return r;
}

struct LoopbackListen {
    SOCKET sock = INVALID_SOCKET;
    std::uint16_t port = 0;
    bool ok = false;
};

LoopbackListen bind_loopback() {
    LoopbackListen l;
    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        return l;
    }
    l.sock = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (l.sock == INVALID_SOCKET) {
        WSACleanup();
        return l;
    }
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(l.sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
        return l;
    }
    if (listen(l.sock, 1) != 0) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
        return l;
    }
    int len = sizeof(addr);
    if (getsockname(l.sock, reinterpret_cast<sockaddr*>(&addr), &len) != 0) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
        return l;
    }
    l.port = ntohs(addr.sin_port);
    l.ok = l.port != 0;
    return l;
}

LoopbackListen bind_loopback_udp() {
    LoopbackListen l;
    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        return l;
    }
    l.sock = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (l.sock == INVALID_SOCKET) {
        WSACleanup();
        return l;
    }
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(l.sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
        return l;
    }
    int len = sizeof(addr);
    if (getsockname(l.sock, reinterpret_cast<sockaddr*>(&addr), &len) != 0) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
        return l;
    }
    l.port = ntohs(addr.sin_port);
    l.ok = l.port != 0;
    return l;
}

void close_loopback(LoopbackListen& l) {
    if (l.sock != INVALID_SOCKET) {
        closesocket(l.sock);
        l.sock = INVALID_SOCKET;
        WSACleanup();
    }
}

std::uint32_t current_pid() {
    return GetCurrentProcessId();
}

bool pid_in_snapshot(std::uint32_t pid) {
    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    REQUIRE_MESSAGE(snap != INVALID_HANDLE_VALUE, "创建进程快照失败：", GetLastError());
    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        const DWORD error = GetLastError();
        CloseHandle(snap);
        FAIL("读取首条进程快照失败：", error);
        return false;
    }
    do {
        if (pe.th32ProcessID == pid) {
            CloseHandle(snap);
            return true;
        }
    } while (Process32NextW(snap, &pe));
    const DWORD error = GetLastError();
    CloseHandle(snap);
    REQUIRE_MESSAGE(error == ERROR_NO_MORE_FILES, "遍历进程快照失败：", error);
    return false;
}

// 只同步测试夹具的快照前置条件；不重试 ownx，也不把查询错误当作消失。
template <typename Observe, typename Clock, typename Pause>
bool wait_for_snapshot_absence(DWORD timeout_ms, Observe observe, Clock clock, Pause pause) {
    const auto start = clock();
    for (;;) {
        const bool present = observe();
        const auto elapsed = clock() - start;
        if (!present) {
            return elapsed <= timeout_ms;
        }
        if (elapsed >= timeout_ms) {
            return false;
        }
        pause(static_cast<DWORD>(std::min<ULONGLONG>(10, timeout_ms - elapsed)));
    }
}

bool wait_for_pid_absence(std::uint32_t pid, DWORD timeout_ms) {
    return wait_for_snapshot_absence(timeout_ms, [pid] { return pid_in_snapshot(pid); },
                                     [] { return GetTickCount64(); }, [](DWORD ms) { Sleep(ms); });
}

#else

#include <cstdio>
#include <sys/wait.h>

CmdResult run_ownx(const std::vector<std::string>& args) {
    CmdResult r;
    const std::string exe = OWNX_EXECUTABLE;
    int out_pipe[2];
    int err_pipe[2];
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0) {
        r.err = "pipe failed";
        return r;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        r.err = "fork failed";
        return r;
    }
    if (pid == 0) {
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        if (chdir(OWNX_REPO_ROOT) != 0) {
            _exit(127);
        }
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>(exe.c_str()));
        std::vector<std::string> copy = args;
        for (auto& a : copy) {
            argv.push_back(a.data());
        }
        argv.push_back(nullptr);
        execv(exe.c_str(), argv.data());
        _exit(127);
    }
    close(out_pipe[1]);
    close(err_pipe[1]);
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        r.out.append(buf.data(), static_cast<std::size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        r.err.append(buf.data(), static_cast<std::size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    return r;
}

struct LoopbackListen {
    int sock = -1;
    std::uint16_t port = 0;
    bool ok = false;
};

LoopbackListen bind_loopback() {
    LoopbackListen l;
    l.sock = socket(AF_INET, SOCK_STREAM, 0);
    if (l.sock < 0) {
        return l;
    }
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(l.sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
        close(l.sock);
        l.sock = -1;
        return l;
    }
    if (listen(l.sock, 1) != 0) {
        close(l.sock);
        l.sock = -1;
        return l;
    }
    socklen_t len = sizeof(addr);
    if (getsockname(l.sock, reinterpret_cast<sockaddr*>(&addr), &len) != 0) {
        close(l.sock);
        l.sock = -1;
        return l;
    }
    l.port = ntohs(addr.sin_port);
    l.ok = l.port != 0;
    return l;
}

LoopbackListen bind_loopback_udp() {
    LoopbackListen l;
    l.sock = socket(AF_INET, SOCK_DGRAM, 0);
    if (l.sock < 0) {
        return l;
    }
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    addr.sin_port = 0;
    if (bind(l.sock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0) {
        close(l.sock);
        l.sock = -1;
        return l;
    }
    socklen_t len = sizeof(addr);
    if (getsockname(l.sock, reinterpret_cast<sockaddr*>(&addr), &len) != 0) {
        close(l.sock);
        l.sock = -1;
        return l;
    }
    l.port = ntohs(addr.sin_port);
    l.ok = l.port != 0;
    return l;
}

void close_loopback(LoopbackListen& l) {
    if (l.sock >= 0) {
        close(l.sock);
        l.sock = -1;
    }
}

std::uint32_t current_pid() {
    return static_cast<std::uint32_t>(getpid());
}

bool pid_in_snapshot(std::uint32_t pid) {
    struct stat st {};
    return stat(("/proc/" + std::to_string(pid)).c_str(), &st) == 0;
}

#endif

std::string strip_cr(std::string s) {
    s.erase(std::remove(s.begin(), s.end(), '\r'), s.end());
    return s;
}

bool same_open_path(const std::string& got, const std::filesystem::path& expect) {
    std::string text = got;
#ifdef _WIN32
    if (text.rfind("\\\\?\\UNC\\", 0) == 0) {
        text = "\\\\" + text.substr(8);
    } else if (text.rfind("\\\\?\\", 0) == 0) {
        text = text.substr(4);
    }
#endif
    std::error_code ec;
    const std::filesystem::path parsed(text);
    if (std::filesystem::equivalent(parsed, expect, ec)) {
        return true;
    }
    ec.clear();
    const auto left = std::filesystem::weakly_canonical(parsed, ec);
    ec.clear();
    const auto right = std::filesystem::weakly_canonical(expect, ec);
    return !left.empty() && left == right;
}

std::string unused_port_text() {
    auto l = bind_loopback();
    if (!l.ok) {
        return "1";
    }
    const auto p = std::to_string(l.port);
    close_loopback(l);
    return p;
}

std::string unused_udp_port_text() {
    auto l = bind_loopback_udp();
    if (!l.ok) {
        return "1";
    }
    const auto p = std::to_string(l.port);
    close_loopback(l);
    return p;
}

std::uint32_t unused_pid() {
    for (std::uint32_t p = 1; p < 1000000; ++p) {
        if (!pid_in_snapshot(p)) {
            return p;
        }
    }
    return 4294967294u;
}

#ifdef _WIN32
std::string wide_to_utf8(std::wstring_view w) {
    if (w.empty()) {
        return {};
    }
    const int needed =
        WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) {
        return {};
    }
    std::string out(static_cast<std::size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), out.data(), needed, nullptr, nullptr);
    return out;
}

std::string find_stopped_service() {
    const SC_HANDLE scm =
        OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE);
    if (scm == nullptr) {
        return {};
    }
    DWORD bytes = 0;
    DWORD count = 0;
    DWORD resume = 0;
    EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_INACTIVE, nullptr, 0, &bytes,
                          &count, &resume, nullptr);
    if (bytes == 0) {
        CloseServiceHandle(scm);
        return {};
    }
    std::vector<unsigned char> buf(bytes);
    resume = 0;
    if (!EnumServicesStatusExW(scm, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_INACTIVE, buf.data(),
                               static_cast<DWORD>(buf.size()), &bytes, &count, &resume, nullptr)) {
        CloseServiceHandle(scm);
        return {};
    }
    const auto* infos = reinterpret_cast<const ENUM_SERVICE_STATUS_PROCESSW*>(buf.data());
    for (DWORD i = 0; i < count; ++i) {
        if (infos[i].ServiceStatusProcess.dwProcessId != 0) {
            continue;
        }
        if (infos[i].lpServiceName == nullptr || infos[i].lpServiceName[0] == L'\0') {
            continue;
        }
        std::string name = wide_to_utf8(infos[i].lpServiceName);
        CloseServiceHandle(scm);
        return name;
    }
    CloseServiceHandle(scm);
    return {};
}
#endif

}  // namespace

TEST_CASE("静态补全示例只能独立使用，终止符之后保留字面参数") {
    for (const auto* shell : {"bash", "zsh", "pwsh"}) {
        const auto r = run_ownx({"--completion", shell});
        REQUIRE(r.exit_code == 0);
        CHECK(r.err.empty());
        for (const auto* word : {"--explain", "--diagnostics", "--completion", "maps", "service", "socket"}) {
            CHECK(r.out.find(word) != std::string::npos);
        }
        const auto equal = run_ownx({std::string("--completion=") + shell});
        REQUIRE(equal.exit_code == 0);
        CHECK(equal.out == r.out);
    }
    for (const auto& args : {std::vector<std::string>{"--completion"}, {"--completion=fish"},
                             {"--completion", "bash", "--json"}, {"--json", "--completion=zsh"},
                             {"--completion=pwsh", "--help"}, {"--completion=zsh", "--completion=bash"},
                             {"file", "--completion=bash"}, {"--diagnostics", "--completion=zsh"}}) {
        const auto r = run_ownx(args);
        CHECK(r.exit_code == 2);
        CHECK(r.out.empty());
        CHECK(r.err.find("--completion") != std::string::npos);
    }
    for (const auto* file : {"--completion=bash", "--diagnostics", "--explain"}) {
        const auto r = run_ownx({"--json", "file", "--", file});
        REQUIRE(r.exit_code == 4);
        const auto j = nlohmann::json::parse(r.out);
        CHECK(j["error"]["code"] == "not_found");
        CHECK_FALSE(j.contains("diagnostics"));
    }
}

TEST_CASE("可见性诊断覆盖根帮助的临时监听示例和未见、非法输入") {
    auto listener = bind_loopback();
    REQUIRE(listener.ok);
    const auto port = std::to_string(listener.port);
    // 不把测试监听套接字传给每次查询的子进程，确保两次快照持有者相同。
#ifdef _WIN32
    REQUIRE(SetHandleInformation(reinterpret_cast<HANDLE>(listener.sock), HANDLE_FLAG_INHERIT, 0) != 0);
#else
    REQUIRE(fcntl(listener.sock, F_SETFD, FD_CLOEXEC) == 0);
#endif
    const auto explained = run_ownx({"--explain", "--json", "port", port});
    const auto detailed = run_ownx({"port", port, "--explain"});
    const auto silent = run_ownx({"-q", "--explain", "port", port});
    const auto observed = run_ownx({"--diagnostics", "--json", "port", port});
    const auto original = run_ownx({"--json", "port", port});
    const auto plain = run_ownx({"port", port});
    const auto human = run_ownx({"port", port, "--diagnostics"});
    const auto quiet = run_ownx({"-q", "--diagnostics", "port", port});
    close_loopback(listener);
    REQUIRE(observed.exit_code == 0);
    CHECK(observed.err.empty());
    auto body = nlohmann::json::parse(observed.out);
    CHECK(body["diagnostics"]["observation"] == "observed");
    CHECK(body["diagnostics"]["scope"] == "tcp_listeners");
    CHECK(body["diagnostics"]["limited"].is_boolean());
    CHECK_FALSE(body.at("diagnostics").contains("evidence"));
    REQUIRE(explained.exit_code == 0);
    CHECK(explained.err.empty());
    auto enhanced = nlohmann::json::parse(explained.out);
    const auto proof = enhanced.at("diagnostics").at("evidence");
    CHECK(proof["matches"] == body["result"]["listener_count"]);
    CHECK(proof["confirmed_pids"] == nlohmann::json::array({current_pid()}));
    CHECK(proof["unresolved"] == 0);
    CHECK(proof["source"] == (body["result"]["platform"] == "windows" ? "ip_helper" : "proc_net_fd"));
    const auto& bindings = proof.at("bindings");
    REQUIRE(bindings.size() == 1);
    CHECK(bindings[0].at("family") == "ipv4");
    CHECK(bindings[0].at("address") == "127.0.0.1");
    CHECK(bindings[0].at("port") == listener.port);
    CHECK(bindings[0].at("confirmed_pids") == nlohmann::json::array({current_pid()}));
    CHECK(bindings[0].at("unresolved") == 0);
    enhanced["diagnostics"].erase("evidence");
    CHECK(enhanced == body);
    REQUIRE(detailed.exit_code == 0);
    CHECK(detailed.out == plain.out);
    CHECK(detailed.err.find("TCP 127.0.0.1:" + port + "  已确认 PID " + std::to_string(current_pid())) != std::string::npos);
    CHECK(detailed.err.find(proof.at("explanation").get<std::string>()) != std::string::npos);
    CHECK(detailed.err.find(proof.at("limitation").get<std::string>()) != std::string::npos);
    CHECK(silent.exit_code == 0);
    CHECK(silent.out == quiet.out);
    CHECK(silent.err.empty());
    body.erase("diagnostics");
    CHECK(body == nlohmann::json::parse(original.out));
    REQUIRE(human.exit_code == 0);
    CHECK(human.out == plain.out);
    CHECK(human.err.find("已见匹配项") != std::string::npos);
    REQUIRE(quiet.exit_code == 0);
    CHECK(quiet.err.empty());
    CHECK(quiet.out.find(std::to_string(current_pid())) != std::string::npos);

    const auto idle = run_ownx({"--json", "--diagnostics", port});
    REQUIRE(idle.exit_code == 1);
    body = nlohmann::json::parse(idle.out);
    CHECK(body["result"].is_null());
    CHECK(body["error"]["code"] == "no_listener");
    const auto& d = body["diagnostics"];
    CHECK(d["observation"] == (d["limited"].get<bool>() ? "unknown" : "not_observed"));

    const auto empty = run_ownx({"--json", "--explain", "--diagnostics", port});
    REQUIRE(empty.exit_code == 1);
    const auto none = nlohmann::json::parse(empty.out).at("diagnostics").at("evidence");
    CHECK(none.at("matches") == 0);
    CHECK(none.at("confirmed_pids") == nlohmann::json::array());
    CHECK(none.at("unresolved") == 0);
    CHECK(none.at("bindings") == nlohmann::json::array());
    const auto invalid = run_ownx({"--json", "--diagnostics", "0"});
    REQUIRE(invalid.exit_code == 3);
    body = nlohmann::json::parse(invalid.out);
    CHECK(body["diagnostics"]["observation"] == "unknown");
    CHECK(body["diagnostics"]["limited"] == false);
    CHECK(body["diagnostics"]["reason"] == "invalid_input");
    const auto failed = run_ownx({"--json", "-q", "--explain", "0"});
    REQUIRE(failed.exit_code == 3);
    const auto unknown = nlohmann::json::parse(failed.out).at("diagnostics").at("evidence");
    for (const auto* key : {"matches", "confirmed_pids", "unresolved", "source"}) {
        CHECK(unknown.at(key).is_null());
    }
    CHECK(unknown.at("explanation").get<std::string>().find("输入无效") != std::string::npos);
    CHECK_FALSE(unknown.contains("bindings"));
}

TEST_CASE("可见性诊断按观测证据解释权限、超时和未归属记录") {
    using ownx::core::Gap;
    using namespace ownx::output;
    QueryResult r;
    r.kind = QueryKind::Dll;
    r.command = "dll";
    r.exit_code = 1;
    r.error = ErrorInfo{"no_holder", "没有进程加载该模块"};
    auto render = [&](bool diagnostics) {
        std::ostringstream out, err;
        RenderOptions o;
        o.json = true;
        o.diagnostics = diagnostics;
        write_query(out, err, r, o);
        CHECK(err.str().empty());
        return nlohmann::json::parse(out.str());
    };
    CHECK(render(true)["diagnostics"]["observation"] == "not_observed");
    r.gap = Gap::Timeout;
    const auto original = render(false);
    CHECK_FALSE(original.contains("diagnostics"));
    CHECK(original["error"]["message"] == "没有进程加载该模块");
    const auto timeout = render(true);
    CHECK(timeout["diagnostics"]["observation"] == "unknown");
    CHECK(timeout["diagnostics"]["scope"] == "module_holders");
    CHECK(timeout["diagnostics"]["reason"] == "module_timeout");
    CHECK(timeout["diagnostics"]["limited"] == true);
    CHECK(timeout["error"]["code"] == "no_holder");
    CHECK(timeout["error"]["message"].get<std::string>().find("无法排除") != std::string::npos);
    r.gap = Gap::Permission;
    r.exit_code = 5;
    r.error = ErrorInfo{"permission_denied", "无法访问"};
    CHECK(render(true)["diagnostics"]["reason"] == "permission_denied");
    CHECK(render(true)["diagnostics"]["observation"] == "unknown");
    r.gap = Gap::Owner;
    CHECK(render(true)["diagnostics"]["reason"] == "owner_unknown");
    r.exit_code = 0;
    r.error.reset();
    r.holders.push_back({123, "已确认"});
    r.holder_count = 1;
    r.gap = Gap::PartialRead;
    const auto partial = render(true);
    CHECK(partial["result"]["holders"][0]["pid"] == 123);
    CHECK(partial["diagnostics"]["observation"] == "observed");
    CHECK(partial["diagnostics"]["limited"] == true);
    CHECK(partial["diagnostics"]["reason"] == "partial_read");
}

TEST_CASE("解释可见记录的重复 PID、部分及全部未知归属，空模型不泄漏记录") {
    using namespace ownx::output;
    QueryResult r;
    r.platform = "linux";
    r.gap = ownx::core::Gap::Owner;
    r.port = 18765;
    r.listeners = {{7, "甲", "::", "ipv6"}, {7, "甲", "0.0.0.0", "ipv4"},
                   {3, "乙", "::", "ipv6"}, {0, "", "::1", "ipv6"}};
    r.listener_count = 4;
    auto render = [&]() {
        std::ostringstream out, err;
        RenderOptions options;
        options.json = options.explain = true;
        write_query(out, err, r, options);
        CHECK(err.str().empty());
        return nlohmann::json::parse(out.str());
    };
    const auto partial = render();
    const auto& proof = partial.at("diagnostics").at("evidence");
    CHECK(partial["result"]["listener_count"] == 4);
    REQUIRE(partial["result"]["listeners"].size() == 4);
    CHECK(partial["result"]["listeners"][3].at("pid").is_null());
    auto text = [&](bool quiet) {
        std::ostringstream out, err;
        RenderOptions options;
        options.no_color = true;
        options.quiet = quiet;
        write_query(out, err, r, options);
        return std::make_pair(out.str(), err.str());
    };
    const auto normal = text(false);
    CHECK(normal.first == "7\t甲\n7\t甲\n3\t乙\n未确认\t\n");
    CHECK(normal.second.find("1 条监听记录无法归属") != std::string::npos);
    const auto quiet = text(true);
    CHECK(quiet.first == "7\n3\n");
    CHECK(quiet.second.empty());
    CHECK(proof.at("matches") == 4);
    CHECK(proof.at("unresolved") == 1);
    const auto pids = nlohmann::json::array({3, 7});
    CHECK(proof.at("confirmed_pids") == pids);
    const auto& endpoints = proof.at("bindings");
    REQUIRE(endpoints.size() == 3);
    CHECK(endpoints[0].at("address") == "0.0.0.0");
    CHECK(endpoints[0].at("confirmed_pids") == nlohmann::json::array({7}));
    CHECK(endpoints[1].at("address") == "::");
    CHECK(endpoints[1].at("confirmed_pids") == pids);
    CHECK(endpoints[2].at("address") == "::1");
    CHECK(endpoints[2].at("confirmed_pids") == nlohmann::json::array());
    CHECK(endpoints[2].at("unresolved") == 1);
    std::ostringstream addresses, notes;
    RenderOptions explain;
    explain.explain = true;
    write_query(addresses, notes, r, explain);
    CHECK(notes.str().find("TCP [::]:18765  已确认 PID 3 7，未归属 0 条") != std::string::npos);
    CHECK(notes.str().find("TCP [::1]:18765  已确认 PID 无，未归属 1 条") != std::string::npos);
    CHECK(partial["diagnostics"]["observation"] == "observed");
    CHECK(partial["diagnostics"]["limited"] == true);
    r.listeners = {{0, "", "::", "ipv6"}, {0, "", "::1", "ipv6"}};
    r.listener_count = 2;
    r.exit_code = 5;
    r.error = ErrorInfo{"permission_denied", "无法解析监听该端口的进程"};
    CHECK(text(true).first.empty());
    const auto unknown = render();
    CHECK(unknown.at("result").is_null());
    CHECK(unknown["diagnostics"]["observation"] == "unknown");
    CHECK(unknown["diagnostics"]["reason"] == "owner_unknown");
    CHECK(unknown["diagnostics"]["evidence"]["matches"] == 2);
    CHECK(unknown["diagnostics"]["evidence"]["unresolved"] == 2);
    CHECK(unknown["diagnostics"]["evidence"]["confirmed_pids"] == nlohmann::json::array());
    REQUIRE(unknown["diagnostics"]["evidence"]["bindings"].size() == 2);
    CHECK(unknown["diagnostics"]["evidence"]["bindings"][0]["unresolved"] == 1);
    CHECK(unknown["diagnostics"]["evidence"]["bindings"][1]["address"] == "::1");
    r.listeners.clear();
    r.listener_count = 0;
    r.gap = ownx::core::Gap::Permission;
    const auto unreadable = render().at("diagnostics").at("evidence");
    CHECK_FALSE(unreadable.contains("bindings"));
    CHECK(unreadable.at("matches").is_null());
}

TEST_CASE("文件打开、映射和持锁的依据不同，受限的系统查询不能排除占用") {
    using namespace ownx::output;
    QueryResult r;
    r.kind = QueryKind::File;
    r.command = "file";
    r.path = "shared.csv";
    r.holders = {{12, "甲"}, {23, "乙"}};
    r.holder_count = 2;
    RenderOptions options;
    options.json = options.explain = true;
    auto render = [&]() {
        std::ostringstream out, err;
        write_query(out, err, r, options);
        CHECK(err.str().empty());
        return nlohmann::json::parse(out.str());
    };
    for (const auto* platform : {"windows", "linux"}) {
        r.platform = platform;
        r.gap = ownx::core::Gap::Permission;
        const auto limited = render();
        CHECK(limited.at("diagnostics").at("observation") == "observed");
        CHECK(limited.at("diagnostics").at("limited") == true);
        const auto& proof = limited.at("diagnostics").at("evidence");
        CHECK(proof.at("source") == (r.platform == "linux" ? "proc_fd" : "restart_manager"));
        CHECK(proof.at("confirmed_pids") == nlohmann::json::array({12, 23}));
        CHECK(proof.at("limitation").get<std::string>().find("持锁") != std::string::npos);
        CHECK(proof.at("limitation").get<std::string>().find("系统错误") != std::string::npos);
    }
    r.visibility_limited = true;
    std::ostringstream out, err;
    RenderOptions human;
    human.explain = true;
    write_query(out, err, r, human);
    CHECK(err.str().find("读取权限不足") != std::string::npos);
    CHECK(err.str().find("仅列出已确认的持有者") == std::string::npos);
    r.holders.clear();
    r.holder_count = 0;
    r.exit_code = 1;
    r.error = ErrorInfo{"no_holder", "未见"};
    const auto missing = render();
    CHECK(missing.at("diagnostics").at("observation") == "unknown");
    CHECK(missing.at("diagnostics").at("evidence").at("matches") == 0);
    r.exit_code = 5;
    r.error = ErrorInfo{"permission_denied", "无权读取"};
    const auto denied = render();
    CHECK(denied.at("diagnostics").at("observation") == "unknown");
    CHECK(denied.at("diagnostics").at("evidence").at("matches").is_null());
}

TEST_CASE("TCP 的静默去重不改变 UDP 按地址逐条输出") {
    using namespace ownx::output;
    QueryResult r;
    r.kind = QueryKind::Udp;
    r.command = "udp";
    r.udp_holders = {{7, "甲", "udp", "::", "ipv6"}, {7, "甲", "udp", "0.0.0.0", "ipv4"}};
    r.holder_count = 2;
    RenderOptions options;
    options.quiet = true;
    std::ostringstream out, err;
    write_query(out, err, r, options);
    CHECK(out.str() == "7\n7\n");
    CHECK(err.str().empty());
}

TEST_CASE("解释资源依据沿用各类记录的统计口径") {
    using namespace ownx::output;
    QueryResult r;
    r.platform = "windows";
    r.pid = 45;
    r.pid_listeners.resize(2);
    r.sockets.resize(2);
    r.files.resize(2);
    r.maps.resize(2);
    r.holders = {{45, "甲"}};
    r.udp_holders = {{45, "甲", "udp", "::1", "ipv6"}};
    for (const auto kind : {QueryKind::Udp, QueryKind::File, QueryKind::Dll, QueryKind::Service,
                            QueryKind::Pid, QueryKind::Socket, QueryKind::Files, QueryKind::Maps}) {
        r.kind = kind;
        std::ostringstream out, err;
        RenderOptions options;
        options.json = options.explain = true;
        write_query(out, err, r, options);
        const auto proof = nlohmann::json::parse(out.str()).at("diagnostics").at("evidence");
        const bool multiple = kind == QueryKind::Pid || kind == QueryKind::Socket ||
                              kind == QueryKind::Files || kind == QueryKind::Maps;
        CHECK(proof.at("matches") == (multiple ? 2 : 1));
        CHECK(proof.at("confirmed_pids") == nlohmann::json::array({45}));
        CHECK(proof.at("unresolved") == 0);
        CHECK(proof.at("source").is_string());
        CHECK_FALSE(proof.contains("bindings"));
        CHECK_FALSE(proof.at("limitation").get<std::string>().empty());
    }
}

TEST_CASE("根帮助按资源和进程分层，详细契约只在对应子命令") {
    const auto r = run_ownx({"--help"});
    REQUIRE(r.exit_code == 0);
    REQUIRE(r.err.empty());
    const auto out = strip_cr(r.out);
    CHECK(out.find("按资源查持有者") != std::string::npos);
    CHECK(out.find("按进程查资源") != std::string::npos);
    CHECK(out.find("  $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)\n") != std::string::npos);
    CHECK(out.find("    ownx $listener.LocalEndpoint.Port\n") != std::string::npos);
    CHECK(out.find("ownx --explain --json port $listener.LocalEndpoint.Port") != std::string::npos);
    CHECK(out.find("ownx --diagnostics --json port $listener.LocalEndpoint.Port") != std::string::npos);
    for (const auto* shell : {"bash", "zsh", "pwsh"}) {
        CHECK(out.find(std::string("ownx --completion ") + shell) != std::string::npos);
    }
    CHECK(out.find("ownx --json pid $PID") != std::string::npos);
    CHECK(out.find("ownx maps $$") != std::string::npos);
    CHECK(out.find("ownx --json maps $$") != std::string::npos);
    CHECK(out.find("PowerShell") != std::string::npos);
    CHECK(out.find("POSIX shell") != std::string::npos);
    CHECK(out.find("退出码：") != std::string::npos);
    CHECK(out.find("__ownx_no_such") == std::string::npos);
    CHECK(out.find("ownx pid 0") == std::string::npos);
    CHECK(out.find("RSS") == std::string::npos);
    CHECK(out.find("no_mapping") == std::string::npos);
    CHECK(out.find("mapped_bytes") == std::string::npos);
    CHECK(std::count(out.begin(), out.end(), '\n') < 65);
    for (const auto* command : {"port", "udp", "file", "dll", "pid", "socket", "files", "maps", "service"}) {
        const auto child = run_ownx({command, "--help"});
        REQUIRE(child.exit_code == 0);
        CHECK(child.err.empty());
        CHECK(child.out.find("示例") != std::string::npos);
        // 根的临时监听设置不再复制到每个子命令。
        CHECK(child.out.find("$listener =") == std::string::npos);
    }
    CHECK(run_ownx({"port", "--help"}).out.find("diagnostics.evidence.bindings") != std::string::npos);
    CHECK(run_ownx({"file", "--help"}).out.find("打开或映射不等于持锁") != std::string::npos);
    const auto files = run_ownx({"files", "--help"});
    CHECK(files.out.find("files <pid>") != std::string::npos);
    CHECK(files.out.find("file <path>") != std::string::npos);
    CHECK(files.out.find("exec 9<>") != std::string::npos);
    CHECK(run_ownx({"udp", "--help"}).out.find("portcheck --udp") != std::string::npos);
}

TEST_CASE("根帮助临时监听示例展开后两条查询成功并命中自建资源") {
    auto listener = bind_loopback();
    REQUIRE(listener.ok);
    const auto port = std::to_string(listener.port);
    const auto self = std::to_string(current_pid());
    // 对应 PowerShell 的 $listener.LocalEndpoint.Port 与 $PID。
    const auto human = run_ownx({port});
    const auto json = run_ownx({"--json", "pid", self});
    close_loopback(listener);
    REQUIRE(human.exit_code == 0);
    CHECK(human.err.empty());
    CHECK(human.out.find(self + "\t") != std::string::npos);
    REQUIRE(json.exit_code == 0);
    CHECK(json.err.empty());
    const auto body = nlohmann::json::parse(json.out);
    CHECK(body["command"] == "pid");
    CHECK(body["result"]["pid"] == current_pid());
    bool found = false;
    for (const auto& item : body["result"]["listeners"]) {
        if (item["port"] == listener.port) found = true;
    }
    CHECK(found);
}

TEST_CASE("示例 1：ownx 1") {
    const auto r = run_ownx({"1"});
    if (r.exit_code == 1) {
        CHECK(strip_cr(r.out).empty());
        CHECK(strip_cr(r.err).find("可见范围内未见 TCP 端口 1 的监听记录") != std::string::npos);
    } else {
        CHECK(r.exit_code == 0);
        CHECK_FALSE(strip_cr(r.out).empty());
    }
}

TEST_CASE("示例 2：ownx --json 1 envelope") {
    const auto r = run_ownx({"--json", "1"});
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "ownx");
    if (r.exit_code == 1) {
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "no_listener");
        CHECK(j["result"].is_null());
    } else {
        CHECK(r.exit_code == 0);
        CHECK(j["ok"] == true);
        CHECK(j["result"]["port"] == 1);
    }
}

TEST_CASE("-V 输出版本") {
    const auto r = run_ownx({"-V"});
    REQUIRE(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("ownx " OWNX_VERSION) != std::string::npos);
}

TEST_CASE("未知 flag 退出 2") {
    const auto r = run_ownx({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("未知选项给中文用法指引，JSON 保留解析器原始原因") {
    const auto human = run_ownx({"--xutils-unknown-option"});
    REQUIRE(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK(human.err.find("参数错误") != std::string::npos);
    CHECK(human.err.find("ownx --help") != std::string::npos);
    const auto machine = run_ownx({"--json", "--xutils-unknown-option"});
    REQUIRE(machine.exit_code == 2);
    CHECK(machine.err.empty());
    const auto body = nlohmann::json::parse(machine.out);
    CHECK(body["error"]["code"] == "usage_error");
    const auto cause = body["error"]["message"].get<std::string>();
    CHECK(cause.find("--xutils-unknown-option") != std::string::npos);
    CHECK(cause.find("ownx --help") == std::string::npos);
    CHECK(cause == "The following argument was not expected: --xutils-unknown-option");
    CHECK(human.err.find("无法识别参数：--xutils-unknown-option") != std::string::npos);
    CHECK(human.err.find(cause) == std::string::npos);
}

TEST_CASE("无端口退出 2") {
    const auto r = run_ownx({});
    CHECK(r.exit_code == 2);
}

TEST_CASE("多余参数退出 2") {
    const auto r = run_ownx({"1", "2"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("非法端口退出 3") {
    CHECK(run_ownx({"0"}).exit_code == 3);
    CHECK(run_ownx({"65536"}).exit_code == 3);
    CHECK(run_ownx({"80-90"}).exit_code == 3);
    const auto js = run_ownx({"--json", "abc"});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("无人听退出 1") {
    const auto port = unused_port_text();
    const auto r = run_ownx({"--json", port});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_listener");
    CHECK(j["result"].is_null());
}

TEST_CASE("本机 bind 后找到监听者退出 0") {
    auto l = bind_loopback();
    REQUIRE(l.ok);
    const auto r = run_ownx({"--json", std::to_string(l.port)});
    close_loopback(l);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "ownx");
    CHECK(j["command"] == "ownx");
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
    CHECK(j["result"]["port"].get<int>() == static_cast<int>(l.port));
    CHECK(j["result"]["listener_count"].get<int>() >= 1);
    bool found = false;
    const auto self = current_pid();
    for (const auto& item : j["result"]["listeners"]) {
        if (item.at("pid") == self) {
            found = true;
            CHECK(item["name"].is_string());
            CHECK(item["address"].is_string());
            CHECK(item["family"] == "ipv4");
        }
    }
    CHECK(found);
}

#if defined(__linux__)
#include <cerrno>
#include <chrono>
#include <dirent.h>
#include <poll.h>
#include <sys/prctl.h>

namespace {

constexpr int kSharedListenQueryDeadlineMs = 5000;

// 只回收本用例记下的 PID。不杀进程组，也不 waitpid(-1)。
void reap_created_pid(pid_t& pid) {
    if (pid <= 0) {
        return;
    }
    const pid_t target = pid;
    if (::kill(target, SIGKILL) != 0 && errno != ESRCH) {
        // 进程可能已退出；下面仍 waitpid，避免留下僵尸。
    }
    for (;;) {
        int status = 0;
        const pid_t got = waitpid(target, &status, 0);
        if (got == target || (got < 0 && errno != EINTR)) {
            break;
        }
    }
    pid = -1;
}

// fork 前记下的父 PID。父进程若死在 fork 与 prctl 之间，孤儿可能被 subreaper 收养，
// getppid() 不一定是 1；只要不再是原来的父进程就退出，避免 pause 永久挂住。
void arm_parent_death_signal(pid_t parent_pid) {
    ::prctl(PR_SET_PDEATHSIG, SIGKILL);
    if (::getppid() != parent_pid) {
        _exit(127);
    }
}

int count_socket_fds(const std::string& fd_dir, const std::string& socket_target) {
    DIR* dir = ::opendir(fd_dir.c_str());
    if (dir == nullptr) {
        return 0;
    }
    int count = 0;
    while (struct dirent* ent = ::readdir(dir)) {
        if (ent->d_name[0] == '.') {
            continue;
        }
        const std::string link = fd_dir + "/" + ent->d_name;
        char buf[256]{};
        const ssize_t n = ::readlink(link.c_str(), buf, sizeof(buf) - 1);
        if (n <= 0) {
            continue;
        }
        buf[n] = '\0';
        if (socket_target == buf) {
            ++count;
        }
    }
    ::closedir(dir);
    return count;
}

void drain_nonblock(int fd, std::string& acc) {
    std::array<char, 4096> buf{};
    for (;;) {
        const ssize_t n = ::read(fd, buf.data(), buf.size());
        if (n > 0) {
            acc.append(buf.data(), static_cast<std::size_t>(n));
            continue;
        }
        if (n < 0 && errno == EINTR) {
            continue;
        }
        break;
    }
}

struct PipeEnds {
    int rd = -1;
    int wr = -1;
    ~PipeEnds() {
        if (rd >= 0) {
            ::close(rd);
        }
        if (wr >= 0) {
            ::close(wr);
        }
    }
};

// 查询在固定期限内结束。超时、读管道或中途失败时，只回收 query_pid。
CmdResult run_ownx_deadline(const std::vector<std::string>& args, pid_t& query_pid) {
    CmdResult r;
    query_pid = -1;
    const std::string exe = OWNX_EXECUTABLE;
    int out_raw[2]{-1, -1};
    int err_raw[2]{-1, -1};
    if (::pipe(out_raw) != 0) {
        r.err = "pipe failed";
        r.exit_code = -1;
        return r;
    }
    if (::pipe(err_raw) != 0) {
        ::close(out_raw[0]);
        ::close(out_raw[1]);
        r.err = "pipe failed";
        r.exit_code = -1;
        return r;
    }
    PipeEnds out{out_raw[0], out_raw[1]};
    PipeEnds err{err_raw[0], err_raw[1]};

    const pid_t parent_pid = ::getpid();
    const pid_t pid = ::fork();
    if (pid < 0) {
        r.err = "fork failed";
        r.exit_code = -1;
        return r;
    }
    if (pid == 0) {
        arm_parent_death_signal(parent_pid);
        ::dup2(out.wr, STDOUT_FILENO);
        ::dup2(err.wr, STDERR_FILENO);
        ::close(out.rd);
        ::close(out.wr);
        ::close(err.rd);
        ::close(err.wr);
        if (::chdir(OWNX_REPO_ROOT) != 0) {
            _exit(127);
        }
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>(exe.c_str()));
        std::vector<std::string> copy = args;
        for (auto& a : copy) {
            argv.push_back(a.data());
        }
        argv.push_back(nullptr);
        ::execv(exe.c_str(), argv.data());
        _exit(127);
    }

    query_pid = pid;
    ::close(out.wr);
    out.wr = -1;
    ::close(err.wr);
    err.wr = -1;

    auto set_nonblock = [](int fd) {
        const int flags = ::fcntl(fd, F_GETFL);
        return flags >= 0 && ::fcntl(fd, F_SETFL, flags | O_NONBLOCK) == 0;
    };
    if (!set_nonblock(out.rd) || !set_nonblock(err.rd)) {
        reap_created_pid(query_pid);
        r.err = "fcntl failed";
        r.exit_code = -1;
        return r;
    }

    const auto deadline = std::chrono::steady_clock::now() +
                          std::chrono::milliseconds(kSharedListenQueryDeadlineMs);
    bool exited = false;
    int status = 0;
    while (std::chrono::steady_clock::now() < deadline) {
        drain_nonblock(out.rd, r.out);
        drain_nonblock(err.rd, r.err);
        const pid_t got = waitpid(pid, &status, WNOHANG);
        if (got == pid) {
            exited = true;
            query_pid = -1;
            break;
        }
        if (got < 0 && errno == EINTR) {
            continue;
        }
        if (got < 0) {
            exited = true;
            query_pid = -1;
            r.exit_code = 1;
            break;
        }
        const auto remain = std::chrono::duration_cast<std::chrono::milliseconds>(
                                deadline - std::chrono::steady_clock::now())
                                .count();
        if (remain <= 0) {
            break;
        }
        pollfd fds[2]{};
        fds[0].fd = out.rd;
        fds[0].events = POLLIN;
        fds[1].fd = err.rd;
        fds[1].events = POLLIN;
        const int slice = remain > 50 ? 50 : static_cast<int>(remain);
        if (::poll(fds, 2, slice) < 0 && errno == EINTR) {
            continue;
        }
    }
    drain_nonblock(out.rd, r.out);
    drain_nonblock(err.rd, r.err);
    if (!exited) {
        reap_created_pid(query_pid);
        drain_nonblock(out.rd, r.out);
        drain_nonblock(err.rd, r.err);
        r.exit_code = -1;
        if (!r.err.empty() && r.err.back() != '\n') {
            r.err.push_back('\n');
        }
        r.err += "查询超过 5000ms 确定期限";
        return r;
    }
    if (r.exit_code == -1) {
        r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    }
    return r;
}

}  // namespace

TEST_CASE("Linux fork 后共享监听 socket 的父子 PID 都出现且同 PID 不重复") {
    auto listener = bind_loopback();
    REQUIRE(listener.ok);

    pid_t child = -1;
    int dup_fd = -1;
    pid_t query = -1;
    struct Cleanup {
        LoopbackListen* listener = nullptr;
        pid_t* child = nullptr;
        int* dup_fd = nullptr;
        pid_t* query = nullptr;
        ~Cleanup() {
            if (query != nullptr) {
                reap_created_pid(*query);
            }
            if (child != nullptr) {
                reap_created_pid(*child);
            }
            if (dup_fd != nullptr && *dup_fd >= 0) {
                ::close(*dup_fd);
                *dup_fd = -1;
            }
            if (listener != nullptr) {
                close_loopback(*listener);
            }
        }
    } cleanup{&listener, &child, &dup_fd, &query};

    dup_fd = ::dup(listener.sock);
    REQUIRE(dup_fd >= 0);
    const pid_t saved_parent = ::getpid();
    child = ::fork();
    if (child == 0) {
        arm_parent_death_signal(saved_parent);
        for (;;) {
            ::pause();
        }
    }
    REQUIRE(child > 0);

    auto read_fd_target = [](const std::string& path) {
        char buf[256]{};
        const ssize_t n = ::readlink(path.c_str(), buf, sizeof(buf) - 1);
        if (n <= 0) {
            return std::string{};
        }
        buf[n] = '\0';
        return std::string(buf);
    };
    const auto fd_name = std::to_string(listener.sock);
    const auto parent_target = read_fd_target("/proc/self/fd/" + fd_name);
    const auto dup_target = read_fd_target("/proc/self/fd/" + std::to_string(dup_fd));
    const auto child_target =
        read_fd_target("/proc/" + std::to_string(child) + "/fd/" + fd_name);
    REQUIRE(parent_target == child_target);
    REQUIRE(parent_target == dup_target);
    REQUIRE(parent_target.rfind("socket:[", 0) == 0);
    REQUIRE(count_socket_fds("/proc/self/fd", parent_target) >= 2);
    REQUIRE(count_socket_fds("/proc/" + std::to_string(child) + "/fd", parent_target) >= 2);
    // 查询进程不再继承这两条监听 fd，结果里的持有者只来自本用例创建的父子进程。
    REQUIRE(::fcntl(listener.sock, F_SETFD, FD_CLOEXEC) == 0);
    REQUIRE(::fcntl(dup_fd, F_SETFD, FD_CLOEXEC) == 0);

    const auto parent_pid = current_pid();
    const auto child_pid = static_cast<std::uint32_t>(child);
    const auto r = run_ownx_deadline({"--json", std::to_string(listener.port)}, query);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "ownx");
    int parent_rows = 0;
    int child_rows = 0;
    for (const auto& item : j["result"]["listeners"]) {
        const auto& pid = item.at("pid");
        if (pid == parent_pid) {
            ++parent_rows;
        }
        if (pid == child_pid) {
            ++child_rows;
        }
    }
    CHECK(parent_rows == 1);
    CHECK(child_rows == 1);
}

TEST_CASE("Linux fork 后共享 UDP socket 的父子 PID 都出现且同 PID 不重复") {
    auto holder = bind_loopback_udp();
    REQUIRE(holder.ok);
    pid_t child = -1;
    int dup_fd = -1;
    pid_t query = -1;
    struct Cleanup {
        LoopbackListen* holder = nullptr;
        pid_t* child = nullptr;
        int* dup_fd = nullptr;
        pid_t* query = nullptr;
        ~Cleanup() {
            if (query != nullptr) {
                reap_created_pid(*query);
            }
            if (child != nullptr) {
                reap_created_pid(*child);
            }
            if (dup_fd != nullptr && *dup_fd >= 0) {
                ::close(*dup_fd);
            }
            if (holder != nullptr) {
                close_loopback(*holder);
            }
        }
    } cleanup{&holder, &child, &dup_fd, &query};

    dup_fd = ::dup(holder.sock);
    REQUIRE(dup_fd >= 0);
    const pid_t saved_parent = ::getpid();
    child = ::fork();
    if (child == 0) {
        arm_parent_death_signal(saved_parent);
        for (;;) {
            ::pause();
        }
    }
    REQUIRE(child > 0);
    auto read_fd_target = [](const std::string& path) {
        char buf[256]{};
        const ssize_t n = ::readlink(path.c_str(), buf, sizeof(buf) - 1);
        if (n <= 0) {
            return std::string{};
        }
        buf[n] = '\0';
        return std::string(buf);
    };
    const auto parent_target = read_fd_target("/proc/self/fd/" + std::to_string(holder.sock));
    const auto child_target = read_fd_target("/proc/" + std::to_string(child) + "/fd/" + std::to_string(holder.sock));
    REQUIRE(parent_target == child_target);
    REQUIRE(parent_target.rfind("socket:[", 0) == 0);
    REQUIRE(::fcntl(holder.sock, F_SETFD, FD_CLOEXEC) == 0);
    REQUIRE(::fcntl(dup_fd, F_SETFD, FD_CLOEXEC) == 0);

    const auto r = run_ownx_deadline({"--json", "udp", std::to_string(holder.port)}, query);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "udp");
    int parent_rows = 0;
    int child_rows = 0;
    for (const auto& item : j["result"]["holders"]) {
        const auto pid = item["pid"].get<std::uint32_t>();
        if (pid == current_pid()) {
            ++parent_rows;
        }
        if (pid == static_cast<std::uint32_t>(child)) {
            ++child_rows;
        }
    }
    CHECK(parent_rows == 1);
    CHECK(child_rows == 1);
}

TEST_CASE("Linux socket 列出 loopback LISTEN、ESTABLISHED 与 UDP") {
    LoopbackListen tcp = bind_loopback();
    LoopbackListen udp = bind_loopback_udp();
    int v6 = -1;
    int client = -1;
    int accepted = -1;
    int duped = -1;
    pid_t query = -1;
    std::uint16_t v6_port = 0;
    struct Cleanup {
        LoopbackListen* tcp = nullptr;
        LoopbackListen* udp = nullptr;
        int* v6 = nullptr;
        int* client = nullptr;
        int* accepted = nullptr;
        int* duped = nullptr;
        pid_t* query = nullptr;
        ~Cleanup() {
            if (query != nullptr) {
                reap_created_pid(*query);
            }
            if (duped != nullptr && *duped >= 0) {
                ::close(*duped);
            }
            if (accepted != nullptr && *accepted >= 0) {
                ::close(*accepted);
            }
            if (client != nullptr && *client >= 0) {
                ::close(*client);
            }
            if (v6 != nullptr && *v6 >= 0) {
                ::close(*v6);
            }
            if (tcp != nullptr) {
                close_loopback(*tcp);
            }
            if (udp != nullptr) {
                close_loopback(*udp);
            }
        }
    } cleanup{&tcp, &udp, &v6, &client, &accepted, &duped, &query};
    REQUIRE(tcp.ok);
    REQUIRE(udp.ok);

    v6 = ::socket(AF_INET6, SOCK_STREAM, 0);
    REQUIRE(v6 >= 0);
    const int v6only = 1;
    REQUIRE(::setsockopt(v6, IPPROTO_IPV6, IPV6_V6ONLY, &v6only, sizeof(v6only)) == 0);
    sockaddr_in6 addr6{};
    addr6.sin6_family = AF_INET6;
    addr6.sin6_addr = in6addr_loopback;
    addr6.sin6_port = 0;
    REQUIRE(::bind(v6, reinterpret_cast<sockaddr*>(&addr6), sizeof(addr6)) == 0);
    REQUIRE(::listen(v6, 1) == 0);
    socklen_t len6 = sizeof(addr6);
    REQUIRE(::getsockname(v6, reinterpret_cast<sockaddr*>(&addr6), &len6) == 0);
    v6_port = ntohs(addr6.sin6_port);
    REQUIRE(v6_port != 0);

    client = ::socket(AF_INET, SOCK_STREAM, 0);
    REQUIRE(client >= 0);
    const int flags = ::fcntl(client, F_GETFL);
    REQUIRE(flags >= 0);
    REQUIRE(::fcntl(client, F_SETFL, flags | O_NONBLOCK) == 0);
    sockaddr_in dst{};
    dst.sin_family = AF_INET;
    dst.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    dst.sin_port = htons(tcp.port);
    const int connected = ::connect(client, reinterpret_cast<sockaddr*>(&dst), sizeof(dst));
    const int connect_errno = errno;
    const bool connect_ok = connected == 0 || connect_errno == EINPROGRESS;
    REQUIRE(connect_ok);
    pollfd listen_wait{};
    listen_wait.fd = tcp.sock;
    listen_wait.events = POLLIN;
    REQUIRE(::poll(&listen_wait, 1, 2000) > 0);
    accepted = ::accept(tcp.sock, nullptr, nullptr);
    REQUIRE(accepted >= 0);
    pollfd client_wait{};
    client_wait.fd = client;
    client_wait.events = POLLOUT;
    REQUIRE(::poll(&client_wait, 1, 2000) > 0);
    duped = ::dup(tcp.sock);
    REQUIRE(duped >= 0);

    const auto pid = std::to_string(current_pid());
    const auto r = run_ownx_deadline({"--json", "socket", pid}, query);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["pid"].get<std::uint32_t>() == current_pid());
    CHECK(j["result"]["socket_count"].get<int>() == static_cast<int>(j["result"]["sockets"].size()));
    int listen_rows = 0;
    int established_rows = 0;
    int udp_rows = 0;
    int v6_rows = 0;
    for (const auto& item : j["result"]["sockets"]) {
        CHECK(item.contains("proto"));
        CHECK(item.contains("family"));
        CHECK(item.contains("local"));
        CHECK(item.contains("remote"));
        CHECK(item.contains("state"));
        if (item["proto"] == "tcp" && item["family"] == "ipv4" && item["state"] == "LISTEN" &&
            item["local"]["port"].get<int>() == tcp.port) {
            ++listen_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["local"]["scope_id"].is_null());
            CHECK(item["local"]["address"] == "127.0.0.1");
        }
        if (item["proto"] == "tcp" && item["family"] == "ipv4" && item["state"] == "ESTABLISHED" &&
            item["remote"].is_object()) {
            const int local_port = item["local"]["port"].get<int>();
            const int remote_port = item["remote"]["port"].get<int>();
            if (local_port == tcp.port || remote_port == tcp.port) {
                ++established_rows;
                CHECK(item["remote"]["address"] == "127.0.0.1");
                CHECK(item["local"]["scope_id"].is_null());
                CHECK(item["remote"]["scope_id"].is_null());
            }
        }
        if (item["proto"] == "udp" && item["local"]["port"].get<int>() == udp.port) {
            ++udp_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["state"].is_null());
            CHECK(item["family"] == "ipv4");
            CHECK(item["local"]["scope_id"].is_null());
        }
        if (item["proto"] == "tcp" && item["family"] == "ipv6" && item["state"] == "LISTEN" &&
            item["local"]["port"].get<int>() == v6_port) {
            ++v6_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["local"]["scope_id"].is_null());
        }
    }
    CHECK(listen_rows == 1);
    CHECK(established_rows >= 1);
    CHECK(udp_rows == 1);
    CHECK(v6_rows == 1);

    query = -1;
    const auto quiet = run_ownx_deadline({"-q", "--no-color", "socket", pid}, query);
    REQUIRE(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out).find("tcp\t127.0.0.1:" + std::to_string(tcp.port) + "\n") != std::string::npos);
    CHECK(strip_cr(quiet.out).find("\t-\t") == std::string::npos);

    query = -1;
    const auto verbose = run_ownx_deadline({"-v", "--no-color", "socket", pid}, query);
    REQUIRE(verbose.exit_code == 0);
    const auto verbose_out = strip_cr(verbose.out);
    CHECK(verbose_out.find("tcp\t127.0.0.1:" + std::to_string(tcp.port) + "\t-\tLISTEN\tipv4\n") != std::string::npos);
    CHECK(verbose_out.find("udp\t127.0.0.1:" + std::to_string(udp.port) + "\t-\t-\tipv4\n") != std::string::npos);

    query = -1;
    const auto very = run_ownx_deadline({"-vv", "--no-color", "socket", pid}, query);
    REQUIRE(very.exit_code == 0);
    CHECK(strip_cr(very.err).find("pid=" + pid) != std::string::npos);
    CHECK(strip_cr(very.err).find("platform=linux") != std::string::npos);
    CHECK(strip_cr(very.err).find("socket_count=") != std::string::npos);

    query = -1;
    const auto json_verbose = run_ownx_deadline({"--json", "-vv", "socket", pid}, query);
    REQUIRE(json_verbose.exit_code == 0);
    CHECK(strip_cr(json_verbose.err).find("socket_count=") == std::string::npos);
}

TEST_CASE("Linux 关闭继承 socket 的子进程查询为空") {
    int ready[2]{-1, -1};
    REQUIRE(::pipe(ready) == 0);
    const pid_t saved_parent = ::getpid();
    pid_t child = ::fork();
    if (child == 0) {
        arm_parent_death_signal(saved_parent);
        ::close(ready[0]);
        for (int fd = 0; fd < 256; ++fd) {
            if (fd == ready[1]) {
                continue;
            }
            char buf[80]{};
            const std::string path = "/proc/self/fd/" + std::to_string(fd);
            const ssize_t n = ::readlink(path.c_str(), buf, sizeof(buf) - 1);
            if (n <= 0) {
                continue;
            }
            buf[n] = '\0';
            if (std::string(buf).rfind("socket:[", 0) == 0) {
                ::close(fd);
            }
        }
        const char mark = '1';
        if (::write(ready[1], &mark, 1) != 1) {
            _exit(127);
        }
        ::close(ready[1]);
        for (;;) {
            ::pause();
        }
    }
    REQUIRE(child > 0);
    ::close(ready[1]);
    ready[1] = -1;
    pid_t query = -1;
    struct Cleanup {
        pid_t* child = nullptr;
        pid_t* query = nullptr;
        int* ready_rd = nullptr;
        ~Cleanup() {
            if (query != nullptr) {
                reap_created_pid(*query);
            }
            if (child != nullptr) {
                reap_created_pid(*child);
            }
            if (ready_rd != nullptr && *ready_rd >= 0) {
                ::close(*ready_rd);
            }
        }
    } cleanup{&child, &query, &ready[0]};
    pollfd wait_ready{};
    wait_ready.fd = ready[0];
    wait_ready.events = POLLIN;
    REQUIRE(::poll(&wait_ready, 1, 2000) > 0);
    char mark = 0;
    REQUIRE(::read(ready[0], &mark, 1) == 1);

    const auto r = run_ownx_deadline({"--json", "socket", std::to_string(child)}, query);
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_socket");
    CHECK(j["result"].is_object());
    CHECK(j["result"]["socket_count"] == 0);
    CHECK(j["result"]["sockets"].empty());
    CHECK(j["result"]["pid"].get<std::uint32_t>() == static_cast<std::uint32_t>(child));
}

TEST_CASE("Linux 已退出进程 socket 查询为 not_found") {
    const pid_t child = ::fork();
    if (child == 0) {
        _exit(0);
    }
    REQUIRE(child > 0);
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(2);
    bool reaped = false;
    while (std::chrono::steady_clock::now() < deadline) {
        int status = 0;
        const pid_t got = ::waitpid(child, &status, WNOHANG);
        if (got == child) {
            reaped = true;
            break;
        }
        ::poll(nullptr, 0, 20);
    }
    REQUIRE(reaped);
    REQUIRE_FALSE(pid_in_snapshot(static_cast<std::uint32_t>(child)));
    const auto r = run_ownx({"--json", "socket", std::to_string(child)});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}
#endif

TEST_CASE("示例 3：ownx port 1") {
    const auto r = run_ownx({"port", "1"});
    if (r.exit_code == 1) {
        CHECK(strip_cr(r.out).empty());
        CHECK(strip_cr(r.err).find("可见范围内未见 TCP 端口 1 的监听记录") != std::string::npos);
    } else {
        CHECK(r.exit_code == 0);
        CHECK_FALSE(strip_cr(r.out).empty());
    }
}

TEST_CASE("示例 4：ownx file 不存在") {
    const auto r = run_ownx({"file", "__ownx_no_such_file__"});
    REQUIRE(r.exit_code == 4);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("找不到文件 __ownx_no_such_file__") != std::string::npos);
}

TEST_CASE("ownx --json file 不存在 envelope") {
    const auto r = run_ownx({"--json", "file", "__ownx_no_such_file__"});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "file");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx port 别名 JSON 与平坦式同 schema") {
    const auto port = unused_port_text();
    const auto r = run_ownx({"--json", "port", port});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "ownx");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_listener");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx port 本机 bind 后找到监听者") {
    auto l = bind_loopback();
    REQUIRE(l.ok);
    const auto r = run_ownx({"--json", "port", std::to_string(l.port)});
    close_loopback(l);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "ownx");
    CHECK(j["result"].contains("listeners"));
    CHECK_FALSE(j["result"].contains("holders"));
    CHECK(j["result"]["port"].get<int>() == static_cast<int>(l.port));
}

TEST_CASE("ownx port 缺参与多余参数退出 2") {
    CHECK(run_ownx({"port"}).exit_code == 2);
    CHECK(run_ownx({"port", "1", "2"}).exit_code == 2);
    CHECK(run_ownx({"file"}).exit_code == 2);
    CHECK(run_ownx({"file", "a", "b"}).exit_code == 2);
}

TEST_CASE("ownx port 非法端口退出 3") {
    CHECK(run_ownx({"port", "0"}).exit_code == 3);
}

#if defined(__linux__)
TEST_CASE("Linux 监听进程的 comm 保留末尾换行，文本行转义控制字符") {
    std::array<char, 16> saved{};
    REQUIRE(::prctl(PR_GET_NAME, saved.data(), 0L, 0L, 0L) == 0);
    auto listener = bind_loopback();
    REQUIRE(listener.ok);
    const auto port = std::to_string(listener.port);
    const std::string name = "job\t\\\r\n";
    REQUIRE(::prctl(PR_SET_NAME, name.c_str(), 0L, 0L, 0L) == 0);
    const auto machine = run_ownx({"--json", "port", port});
    const auto text = run_ownx({"--no-color", "port", port});
    const auto quiet = run_ownx({"-q", "port", port});
    const auto restored = ::prctl(PR_SET_NAME, saved.data(), 0L, 0L, 0L);
    close_loopback(listener);
    REQUIRE(restored == 0);
    REQUIRE(machine.exit_code == 0);
    const auto json = nlohmann::json::parse(machine.out);
    const auto& rows = json.at("result").at("listeners");
    const auto self = std::find_if(rows.begin(), rows.end(), [](const auto& r) {
        return r.at("pid") == current_pid();
    });
    REQUIRE(self != rows.end());
    CHECK(self->at("name") == name);
    REQUIRE(text.exit_code == 0);
    CHECK(text.out.find(std::to_string(current_pid()) + "\tjob\\x09\\\\\\x0d\\x0a\n") != std::string::npos);
    REQUIRE(quiet.exit_code == 0);
    CHECK(quiet.out.find(std::to_string(current_pid()) + "\n") != std::string::npos);
    CHECK(quiet.out.find("job") == std::string::npos);
}

TEST_CASE("file 只对可见范围下结论，拒绝权限不能抹掉可信持有者") {
    namespace fs = std::filesystem;
    const auto root = fs::temp_directory_path() / ("ownx-fd-" + std::to_string(getpid()));
    REQUIRE(fs::create_directory(root));
    const auto file = root / "被查询文件";
    const auto fd = root / "123/fd";
    const auto denied = root / "456/fd";
    { std::ofstream out(file); out << "data"; }
    fs::create_directories(fd);
    fs::create_symlink(root / "gone", fd / "9");  // 已关闭，不算读取受限。
    auto query = [&] { return ownx::core::take_file_snapshot_at(file.string(), root.string()); };
    auto s = query();
    REQUIRE(s.ok);
    CHECK_FALSE(s.visibility_limited);
    CHECK(s.holders.empty());

    fs::create_directories(denied);
    REQUIRE(::chmod(denied.c_str(), 0000) == 0);
    s = query();
    CHECK(s.ok);
    CHECK(s.visibility_limited);
    CHECK(s.gap == ownx::core::Gap::Permission);
    CHECK(s.holders.empty());

    { std::ofstream out(root / "123/comm"); out << "已确认\n"; }
    fs::create_symlink(file, fd / "3");
    fs::create_symlink(file, fd / "4");
    s = query();
    CHECK(s.ok);
    CHECK(s.visibility_limited);
    REQUIRE(s.holders.size() == 1);
    CHECK(s.holders.front().pid == 123);
    CHECK(s.holders.front().name == "已确认");

    REQUIRE(::chmod(fd.c_str(), 0000) == 0);
    s = query();
    CHECK_FALSE(s.ok);
    CHECK(s.exit_code == 5);
    CHECK(s.error_code == "permission_denied");
    REQUIRE(::chmod(fd.c_str(), 0700) == 0);
    REQUIRE(::chmod(denied.c_str(), 0700) == 0);
    { std::ofstream out(denied / "1"); out << "不是链接"; }
    s = query();
    CHECK(s.ok);
    CHECK(s.visibility_limited);
    CHECK(s.gap == ownx::core::Gap::PartialRead);
    CHECK(s.holders.size() == 1);
    fs::remove(denied / "1");
    fs::create_symlink("1", denied / "1");  // stat 遇到链接循环，保留另一 PID。
    s = query();
    CHECK(s.ok);
    CHECK(s.visibility_limited);
    CHECK(s.gap == ownx::core::Gap::PartialRead);
    CHECK(s.holders.size() == 1);
    fs::remove_all(root);
}
#endif

TEST_CASE("临时文件无人占用退出 1 no_holder") {
    const auto path = std::filesystem::temp_directory_path() /
                      ("ownx-free-" + std::to_string(current_pid()) + ".tmp");
    {
        std::ofstream out(path, std::ios::binary);
        REQUIRE(out.good());
        out << "ownx";
    }
    const auto r = run_ownx({"--json", "file", path.string()});
    std::error_code ec;
    std::filesystem::remove(path, ec);
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "file");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_holder");
    CHECK(j["error"]["code"] != "no_listener");
    CHECK(j["result"].is_null());
#if defined(__linux__)
    if (j.contains("visibility")) {
        CHECK(j["visibility"] == "limited");
        CHECK(j["error"]["message"] == "可见范围内未发现持有者，部分进程读取受限，无法排除其他占用");
    } else {
        CHECK(j["error"]["message"] == "可见范围内未发现持有者");
    }
#else
    CHECK_FALSE(j.contains("visibility"));
    CHECK(j["error"]["message"].get<std::string>().find("Restart Manager 未列出关联进程") != std::string::npos);
#endif
}

TEST_CASE("打开临时文件后找到占用者退出 0") {
    const auto path = std::filesystem::temp_directory_path() /
                      ("ownx-hold-" + std::to_string(current_pid()) + ".tmp");
#ifdef _WIN32
    HANDLE h = CreateFileW(path.wstring().c_str(), GENERIC_READ | GENERIC_WRITE,
                           FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(h != INVALID_HANDLE_VALUE);
    const auto r = run_ownx({"--json", "file", path.string()});
    CloseHandle(h);
#else
    const int fd = ::open(path.string().c_str(), O_RDWR | O_CREAT, 0600);
    REQUIRE(fd >= 0);
    const auto r = run_ownx({"--json", "file", path.string()});
    ::close(fd);
#endif
    std::error_code ec;
    std::filesystem::remove(path, ec);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "file");
    CHECK(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("listeners"));
    CHECK(j["result"]["holder_count"].get<int>() >= 1);
    bool found = false;
    const auto self = current_pid();
    for (const auto& item : j["result"]["holders"]) {
        if (item["pid"].get<std::uint32_t>() == self) {
            found = true;
            CHECK(item["name"].is_string());
        }
    }
    CHECK(found);
}

TEST_CASE("file与files帮助的自建文件示例两轨均命中本进程") {
    const auto path = std::filesystem::temp_directory_path() /
        ("ownx-help-" + std::to_string(current_pid()) + ".tmp");
#ifdef _WIN32
    HANDLE handle = CreateFileW(path.wstring().c_str(), GENERIC_READ | GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(handle != INVALID_HANDLE_VALUE);
#else
    const int handle = ::open(path.string().c_str(), O_RDWR | O_CREAT | O_TRUNC, 0600);
    REQUIRE(handle >= 0);
#endif
    // 展开 PowerShell $path/$PID 与 POSIX "$path"/$$，打开的文件属于本测试进程。
    const auto file_human = run_ownx({"file", path.string()});
    const auto file_json = run_ownx({"--json", "file", path.string()});
    const auto files_human = run_ownx({"files", std::to_string(current_pid())});
    const auto files_json = run_ownx({"--json", "files", std::to_string(current_pid())});
#ifdef _WIN32
    CloseHandle(handle);
#else
    ::close(handle);
#endif
    std::error_code ec;
    std::filesystem::remove(path, ec);
    for (const auto* result : {&file_human, &file_json, &files_human, &files_json}) {
        REQUIRE(result->exit_code == 0);
        CHECK_FALSE(result->out.empty());
        if (result != &file_human) CHECK(result->err.empty());
    }
    const auto file_envelope = nlohmann::json::parse(file_json.out);
#if defined(__linux__)
    if (file_envelope.contains("visibility")) {
        CHECK(file_envelope["visibility"] == "limited");
        CHECK(file_human.err == "ownx: 部分进程读取受限，仅列出已确认的持有者\n");
    } else {
        CHECK(file_human.err.empty());
    }
#else
    CHECK_FALSE(file_envelope.contains("visibility"));
    CHECK(file_human.err.empty());
#endif
    CHECK(file_human.out.find(std::to_string(current_pid()) + "\t") != std::string::npos);
    const auto& holder = file_envelope;
    bool has_holder = false;
    for (const auto& row : holder["result"]["holders"]) {
        if (row["pid"] == current_pid()) has_holder = true;
    }
    CHECK(has_holder);
    CHECK(files_human.out.find(path.filename().string()) != std::string::npos);
    const auto files = nlohmann::json::parse(files_json.out);
    CHECK(files["result"]["pid"] == current_pid());
    bool has_file = false;
    for (const auto& row : files["result"]["files"]) {
        if (std::string(row["path"]).find(path.filename().string()) != std::string::npos) has_file = true;
    }
    CHECK(has_file);
}

TEST_CASE("示例 5：ownx dll 无人加载") {
    const auto r = run_ownx({"dll", "__ownx_no_such_dll__.dll"});
    REQUIRE(r.exit_code == 1);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("没有进程加载该模块") != std::string::npos);
}

TEST_CASE("示例 6：ownx --json dll 无人加载 envelope") {
    const auto r = run_ownx({"--json", "dll", "__ownx_no_such_dll__.dll"});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "dll");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_holder");
    CHECK(j["error"]["code"] != "no_listener");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx dll 空模块名退出 3") {
    const auto r = run_ownx({"--json", "dll", ""});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "dll");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx dll 缺参与多余参数退出 2") {
    CHECK(run_ownx({"dll"}).exit_code == 2);
    CHECK(run_ownx({"dll", "a", "b"}).exit_code == 2);
}

TEST_CASE("ownx dll 自身可执行文件名命中退出 0") {
    const auto exe_name = std::filesystem::path(OWNX_EXECUTABLE).filename().string();
    const auto r = run_ownx({"--json", "dll", exe_name});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "dll");
    CHECK(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("listeners"));
    CHECK_FALSE(j["result"].contains("path"));
    CHECK(j["result"]["module"] == exe_name);
    CHECK(j["result"]["holder_count"].get<int>() >= 1);
    bool found = false;
    for (const auto& item : j["result"]["holders"]) {
        const auto name = item["name"].get<std::string>();
        if (name.find("ownx") != std::string::npos) {
            found = true;
            CHECK(item["pid"].get<std::uint32_t>() != 0);
        }
    }
    CHECK(found);
}

#ifdef _WIN32
TEST_CASE("ownx dll ntdll.dll 大小写不敏感命中") {
    const auto r = run_ownx({"--json", "dll", "NTDLL.DLL"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "dll");
    CHECK(j["result"]["holder_count"].get<int>() >= 1);
    CHECK(j["result"]["module"] == "NTDLL.DLL");
}
#endif

TEST_CASE("示例 7：ownx pid 0 非法") {
    const auto r = run_ownx({"pid", "0"});
    REQUIRE(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("PID 必须是 1–4294967295 的十进制整数") != std::string::npos);
}

TEST_CASE("示例 8：ownx --json pid 0 envelope") {
    const auto r = run_ownx({"--json", "pid", "0"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "pid");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx pid 缺参与多余参数退出 2") {
    CHECK(run_ownx({"pid"}).exit_code == 2);
    CHECK(run_ownx({"pid", "1", "2"}).exit_code == 2);
}

TEST_CASE("ownx pid 非数字退出 3") {
    const auto r = run_ownx({"--json", "pid", "abc"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "pid");
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("ownx pid 不在快照退出 4") {
    const auto pid = unused_pid();
    REQUIRE_FALSE(pid_in_snapshot(pid));
    const auto r = run_ownx({"--json", "pid", std::to_string(pid)});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "pid");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
    CHECK(strip_cr(r.err).empty());
}

TEST_CASE("本机 bind 后 ownx pid 自身退出 0") {
    auto l = bind_loopback();
    REQUIRE(l.ok);
    const auto self = current_pid();
    const auto r = run_ownx({"--json", "pid", std::to_string(self)});
    close_loopback(l);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "ownx");
    CHECK(j["command"] == "pid");
    CHECK(j["version"] == OWNX_VERSION);
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
    CHECK(j["result"]["pid"].get<std::uint32_t>() == self);
    CHECK(j["result"]["name"].is_string());
    CHECK(j["result"]["listener_count"].get<int>() >= 1);
    CHECK_FALSE(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("path"));
    CHECK_FALSE(j["result"].contains("module"));
    bool found = false;
    for (const auto& item : j["result"]["listeners"]) {
        CHECK(item["proto"] == "tcp");
        CHECK(item["port"].is_number_integer());
        CHECK(item["address"].is_string());
        CHECK(item.contains("family"));
        if (item["port"].get<int>() == static_cast<int>(l.port)) {
            found = true;
            CHECK(item["family"] == "ipv4");
        }
    }
    CHECK(found);
}

TEST_CASE("ownx pid 当前进程零监听退出 1 或有监听成功") {
    const auto self = current_pid();
    const auto r = run_ownx({"--json", "pid", std::to_string(self)});
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "pid");
    if (r.exit_code == 1) {
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "no_listener");
        CHECK(j["error"]["code"] != "no_holder");
        CHECK(j["result"].is_null());
    } else {
        REQUIRE(r.exit_code == 0);
        CHECK(j["ok"] == true);
        CHECK(j["result"]["listener_count"].get<int>() >= 1);
        for (const auto& item : j["result"]["listeners"]) {
            CHECK(item["proto"] == "tcp");
        }
    }
}

TEST_CASE("ownx service 空名退出 3") {
    const auto r = run_ownx({"--json", "service", ""});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx service 缺参与多余参数退出 2") {
    CHECK(run_ownx({"service"}).exit_code == 2);
    CHECK(run_ownx({"service", "a", "b"}).exit_code == 2);
}

#ifdef _WIN32
TEST_CASE("示例 9：ownx service 不存在") {
    const auto r = run_ownx({"service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 4);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("找不到服务 __ownx_no_such_service__") != std::string::npos);
}

TEST_CASE("示例 10：ownx --json service 不存在 envelope") {
    const auto r = run_ownx({"--json", "service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["error"]["code"] != "not_running");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx service 本机常见服务退出 0") {
    bool hit = false;
    for (const char* name : {"EventLog", "RpcSs"}) {
        const auto r = run_ownx({"--json", "service", name});
        if (r.exit_code != 0) {
            continue;
        }
        hit = true;
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["ok"] == true);
        CHECK(j["command"] == "service");
        CHECK(j["version"] == OWNX_VERSION);
        CHECK(j["result"]["platform"] == "windows");
        CHECK(j["result"]["service"] == name);
        CHECK(j["result"]["pid"].get<std::uint32_t>() != 0);
        CHECK(j["result"]["name"].is_string());
        CHECK_FALSE(j["result"].contains("holders"));
        CHECK_FALSE(j["result"].contains("listeners"));
        CHECK_FALSE(j["result"].contains("path"));
        CHECK_FALSE(j["result"].contains("module"));
        CHECK_FALSE(j["result"].contains("port"));
        break;
    }
    REQUIRE(hit);
}

TEST_CASE("ownx service 已停止退出 1 或 skip") {
    const auto name = find_stopped_service();
    if (name.empty()) {
        // 本机没有已停止且 dwProcessId==0 的 Win32 服务，无法覆盖 not_running。
        MESSAGE("skip not_running：本机没有已停止且无 PID 的 Win32 服务");
        return;
    }
    const auto r = run_ownx({"--json", "service", name});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_running");
    CHECK(j["error"]["code"] != "no_listener");
    CHECK(j["error"]["code"] != "no_holder");
    CHECK(j["result"].is_null());
}
#else
#if defined(__linux__)

extern char** environ;

namespace {

CmdResult run_program(const std::string& file, const std::vector<std::string>& args) {
    CmdResult r;
    int out_pipe[2];
    int err_pipe[2];
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0) {
        r.exit_code = -1;
        r.err = "pipe failed";
        return r;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        r.exit_code = -1;
        return r;
    }
    if (pid == 0) {
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>(file.c_str()));
        std::vector<std::string> copy = args;
        for (auto& arg : copy) {
            argv.push_back(arg.data());
        }
        argv.push_back(nullptr);
        execvp(file.c_str(), argv.data());
        _exit(127);
    }
    close(out_pipe[1]);
    close(err_pipe[1]);
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        r.out.append(buf.data(), static_cast<std::size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        r.err.append(buf.data(), static_cast<std::size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    return r;
}

CmdResult run_ownx_with_path(const std::vector<std::string>& args, const std::string& path_value) {
    CmdResult r;
    int out_pipe[2];
    int err_pipe[2];
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0) {
        r.exit_code = -1;
        return r;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        r.exit_code = -1;
        return r;
    }
    if (pid == 0) {
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        if (chdir(OWNX_REPO_ROOT) != 0) {
            _exit(127);
        }
        std::vector<std::string> env_storage;
        if (environ != nullptr) {
            for (char** item = environ; *item != nullptr; ++item) {
                const std::string_view text(*item);
                if (text.starts_with("PATH=") || text.starts_with("LC_ALL=") || text.starts_with("LANGUAGE=")) {
                    continue;
                }
                env_storage.emplace_back(*item);
            }
        }
        env_storage.push_back("PATH=" + path_value);
        env_storage.emplace_back("LC_ALL=C");
        env_storage.emplace_back("LANGUAGE=C");
        std::vector<char*> envp;
        for (auto& item : env_storage) {
            envp.push_back(item.data());
        }
        envp.push_back(nullptr);
        const std::string exe = OWNX_EXECUTABLE;
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>(exe.c_str()));
        std::vector<std::string> copy = args;
        for (auto& arg : copy) {
            argv.push_back(arg.data());
        }
        argv.push_back(nullptr);
        execve(exe.c_str(), argv.data(), envp.data());
        _exit(127);
    }
    close(out_pipe[1]);
    close(err_pipe[1]);
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        r.out.append(buf.data(), static_cast<std::size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        r.err.append(buf.data(), static_cast<std::size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    return r;
}

bool systemd_booted() { return ::access("/run/systemd/system", F_OK) == 0; }

std::string first_token(const std::string& line) {
    std::size_t i = 0;
    while (i < line.size() && (line[i] == ' ' || line[i] == '\t')) {
        ++i;
    }
    std::size_t j = i;
    while (j < line.size() && line[j] != ' ' && line[j] != '\t' && line[j] != '\r') {
        ++j;
    }
    return line.substr(i, j - i);
}

std::string proc_comm(std::uint32_t pid) {
    std::ifstream in("/proc/" + std::to_string(pid) + "/comm");
    std::string text;
    std::getline(in, text);
    while (!text.empty() && (text.back() == '\n' || text.back() == '\r')) {
        text.pop_back();
    }
    return text;
}

std::uint32_t show_main_pid(const std::string& unit) {
    const auto shown = run_program("systemctl", {"show", "--no-pager", "--property=MainPID", "--", unit});
    const auto pos = shown.out.find("MainPID=");
    if (shown.exit_code != 0 || pos == std::string::npos) {
        return 0;
    }
    const auto value = shown.out.substr(pos + 8);
    return static_cast<std::uint32_t>(std::strtoul(value.c_str(), nullptr, 10));
}

}  // namespace

TEST_CASE("Linux 非法 systemd 单元名退出 3") {
    for (const char* name : {"foo.socket", "foo/bar"}) {
        const auto r = run_ownx({"--json", "service", name});
        REQUIRE(r.exit_code == 3);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["command"] == "service");
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "invalid_input");
        CHECK(j["result"].is_null());
    }
    std::string ctrl = "foo";
    ctrl.push_back('\n');
    const auto r = run_ownx({"--json", "service", ctrl});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("示例 9/10：Linux ownx service") {
    if (!systemd_booted()) {
        MESSAGE("skip：未检测到 systemd（/run/systemd/system 不存在），不把退出码 3 当成 service 成功路径");
        const auto human = run_ownx({"service", "__ownx_no_such_service__"});
        REQUIRE(human.exit_code == 3);
        CHECK(strip_cr(human.out).empty());
        CHECK(strip_cr(human.err).find("未检测到 systemd") != std::string::npos);
        const auto r = run_ownx({"--json", "service", "__ownx_no_such_service__"});
        REQUIRE(r.exit_code == 3);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["tool"] == "ownx");
        CHECK(j["version"] == OWNX_VERSION);
        CHECK(j["command"] == "service");
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "unsupported_platform");
        CHECK(j["result"].is_null());
        return;
    }

    const auto missing = run_ownx({"service", "__ownx_no_such_service__"});
    REQUIRE(missing.exit_code == 4);
    CHECK(strip_cr(missing.out).empty());
    CHECK(strip_cr(missing.err).find("找不到服务 __ownx_no_such_service__") != std::string::npos);

    const auto missing_json = run_ownx({"--json", "service", "__ownx_no_such_service__"});
    REQUIRE(missing_json.exit_code == 4);
    const auto missing_body = nlohmann::json::parse(strip_cr(missing_json.out));
    CHECK(missing_body["tool"] == "ownx");
    CHECK(missing_body["version"] == OWNX_VERSION);
    CHECK(missing_body["command"] == "service");
    CHECK(missing_body["ok"] == false);
    CHECK(missing_body["error"]["code"] == "not_found");
    CHECK(missing_body["error"]["code"] != "not_running");
    CHECK(missing_body["result"].is_null());

    const auto listed = run_program(
        "systemctl", {"list-units", "--type=service", "--state=running", "--no-legend", "--plain"});
    REQUIRE(listed.exit_code == 0);
    std::string unit;
    std::uint32_t expected_pid = 0;
    std::string comm;
    std::istringstream lines(listed.out);
    std::string line;
    while (std::getline(lines, line)) {
        const auto candidate = first_token(line);
        if (candidate.empty()) {
            continue;
        }
        const auto pid = show_main_pid(candidate);
        if (pid == 0) {
            continue;
        }
        const auto name = proc_comm(pid);
        if (name.empty()) {
            continue;
        }
        unit = candidate;
        expected_pid = pid;
        comm = name;
        break;
    }
    REQUIRE_MESSAGE(!unit.empty(), "systemd 已启动，但没有 MainPID 非 0 且能读到 comm 的 running service");

    const auto hit = run_ownx({"--json", "service", unit});
    REQUIRE(hit.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(hit.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == true);
    CHECK(j["result"]["platform"] == "linux");
    CHECK(j["result"]["service"] == unit);
    CHECK(j["result"]["pid"].get<std::uint32_t>() == expected_pid);
    CHECK(j["result"]["name"] == comm);
    CHECK_FALSE(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("listeners"));
    CHECK(j["error"].is_null());

    const auto quiet = run_ownx({"-q", "service", unit});
    REQUIRE(quiet.exit_code == 0);
    auto quiet_text = strip_cr(quiet.out);
    while (!quiet_text.empty() && (quiet_text.back() == '\n' || quiet_text.back() == '\r')) {
        quiet_text.pop_back();
    }
    CHECK(quiet_text == std::to_string(expected_pid));
    CHECK(quiet_text.find('\t') == std::string::npos);

    const std::string suffix = ".service";
    if (unit.size() > suffix.size() && unit.compare(unit.size() - suffix.size(), suffix.size(), suffix) == 0) {
        const auto short_name = unit.substr(0, unit.size() - suffix.size());
        const auto again = run_ownx({"--json", "service", short_name});
        REQUIRE(again.exit_code == 0);
        const auto again_body = nlohmann::json::parse(strip_cr(again.out));
        CHECK(again_body["command"] == "service");
        CHECK(again_body["result"]["service"] == short_name);
        CHECK(again_body["result"]["pid"].get<std::uint32_t>() == expected_pid);
        CHECK(again_body["result"]["name"] == comm);
    }

    const auto empty_dir =
        std::filesystem::temp_directory_path() / ("ownx-empty-path-" + std::to_string(::getpid()));
    std::filesystem::create_directory(empty_dir);
    const auto no_ctl = run_ownx_with_path({"--json", "service", unit}, empty_dir.string());
    std::filesystem::remove(empty_dir);
    REQUIRE(no_ctl.exit_code == 3);
    const auto no_ctl_body = nlohmann::json::parse(strip_cr(no_ctl.out));
    CHECK(no_ctl_body["error"]["code"] == "unsupported_platform");
    CHECK(no_ctl_body["error"]["message"] == "找不到可执行的 systemctl");
}

#else
TEST_CASE("示例 9：macOS ownx service 退出 3") {
    const auto r = run_ownx({"service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("在此平台不受支持") != std::string::npos);
}

TEST_CASE("示例 10：macOS ownx --json service envelope") {
    const auto r = run_ownx({"--json", "service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "unsupported_platform");
    CHECK(j["result"].is_null());
}
#endif
#endif

TEST_CASE("示例 11：ownx udp 1") {
    const auto r = run_ownx({"udp", "1"});
    if (r.exit_code == 1) {
        CHECK(strip_cr(r.out).empty());
        CHECK(strip_cr(r.err).find("没有进程占用 UDP 端口 1") != std::string::npos);
    } else {
        CHECK(r.exit_code == 0);
        CHECK_FALSE(strip_cr(r.out).empty());
    }
}

TEST_CASE("示例 12：ownx --json udp 1 envelope") {
    const auto r = run_ownx({"--json", "udp", "1"});
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "udp");
    if (r.exit_code == 1) {
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "no_holder");
        CHECK(j["error"]["code"] != "no_listener");
        CHECK(j["result"].is_null());
    } else {
        CHECK(r.exit_code == 0);
        CHECK(j["ok"] == true);
        CHECK(j["result"]["port"] == 1);
        CHECK(j["result"].contains("holders"));
        CHECK_FALSE(j["result"].contains("listeners"));
    }
}

TEST_CASE("ownx udp 缺参与多余参数退出 2") {
    CHECK(run_ownx({"udp"}).exit_code == 2);
    CHECK(run_ownx({"udp", "1", "2"}).exit_code == 2);
}

TEST_CASE("ownx udp 非法端口退出 3") {
    CHECK(run_ownx({"udp", "0"}).exit_code == 3);
    CHECK(run_ownx({"udp", "65536"}).exit_code == 3);
    const auto js = run_ownx({"--json", "udp", "abc"});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["command"] == "udp");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx udp 空闲端口退出 1 no_holder") {
    const auto port = unused_udp_port_text();
    const auto r = run_ownx({"--json", "udp", port});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["command"] == "udp");
    CHECK(j["error"]["code"] == "no_holder");
    CHECK(j["error"]["code"] != "no_listener");
    CHECK(j["result"].is_null());
}

TEST_CASE("本机 UDP bind 后找到占用者退出 0") {
    auto l = bind_loopback_udp();
    REQUIRE(l.ok);
    const auto r = run_ownx({"--json", "udp", std::to_string(l.port)});
    close_loopback(l);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "ownx");
    CHECK(j["command"] == "udp");
    CHECK(j["version"] == OWNX_VERSION);
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
    CHECK(j["result"]["port"].get<int>() == static_cast<int>(l.port));
    CHECK(j["result"]["holder_count"].get<int>() >= 1);
    CHECK(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("listeners"));
    CHECK_FALSE(j["result"].contains("path"));
    CHECK_FALSE(j["result"].contains("module"));
    CHECK_FALSE(j["result"].contains("service"));
    bool found = false;
    const auto self = current_pid();
    for (const auto& item : j["result"]["holders"]) {
        CHECK(item["proto"] == "udp");
        CHECK(item["address"].is_string());
        CHECK(item.contains("family"));
        if (item["pid"].get<std::uint32_t>() == self) {
            found = true;
            CHECK(item["name"].is_string());
            CHECK(item["family"] == "ipv4");
        }
    }
    CHECK(found);
}

TEST_CASE("权限不足退出 5 无法构造则 skip" * doctest::skip(true)) {
    // Windows 下个别 PID OpenProcess 失败会跳过；进程快照、GetExtendedTcpTable /
    // GetExtendedUdpTable 与 SCM 对本机管理员会话通常成功，无法稳定把查询打成退出码 5。
    CHECK(false);
}

TEST_CASE("示例 13：ownx socket 0") {
    const auto r = run_ownx({"socket", "0"});
    REQUIRE(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("PID 必须是 1–4294967295 的十进制整数") != std::string::npos);
}

TEST_CASE("示例 14：ownx --json socket 0") {
    const auto r = run_ownx({"--json", "socket", "0"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx socket --json 0 后置 json 仍是 socket") {
    const auto r = run_ownx({"socket", "--json", "0"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("已识别 socket 后缺参与未知选项 command=socket") {
    const auto missing_front = run_ownx({"--json", "socket"});
    REQUIRE(missing_front.exit_code == 2);
    const auto front = nlohmann::json::parse(strip_cr(missing_front.out));
    CHECK(front["command"] == "socket");
    CHECK(front["error"]["code"] == "usage_error");
    CHECK(front["result"].is_null());

    const auto missing_back = run_ownx({"socket", "--json"});
    REQUIRE(missing_back.exit_code == 2);
    const auto back = nlohmann::json::parse(strip_cr(missing_back.out));
    CHECK(back["command"] == "socket");
    CHECK(back["error"]["code"] == "usage_error");

    const auto extra = run_ownx({"--json", "socket", "1", "2"});
    REQUIRE(extra.exit_code == 2);
    CHECK(nlohmann::json::parse(strip_cr(extra.out))["command"] == "socket");

    const auto unknown = run_ownx({"socket", "--json", "--nope"});
    REQUIRE(unknown.exit_code == 2);
    CHECK(nlohmann::json::parse(strip_cr(unknown.out))["command"] == "socket");
}

TEST_CASE("ownx socket 非数字退出 3") {
    const auto r = run_ownx({"socket", "abc"});
    REQUIRE(r.exit_code == 3);
    CHECK(nlohmann::json::parse(strip_cr(run_ownx({"--json", "socket", "abc"}).out))["error"]["code"] ==
          "invalid_input");
}

TEST_CASE("ownx socket 不在快照退出 4") {
    const auto pid = std::to_string(unused_pid());
    const auto r = run_ownx({"--json", "socket", pid});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

#ifdef _WIN32
void hide_socket_handle(SOCKET sock) {
    if (sock != INVALID_SOCKET) {
        SetHandleInformation(reinterpret_cast<HANDLE>(sock), HANDLE_FLAG_INHERIT, 0);
    }
}

TEST_CASE("Windows socket 列出 loopback LISTEN、ESTABLISHED 与 UDP") {
    LoopbackListen tcp = bind_loopback();
    LoopbackListen udp = bind_loopback_udp();
    SOCKET v6 = INVALID_SOCKET;
    SOCKET client = INVALID_SOCKET;
    SOCKET accepted = INVALID_SOCKET;
    std::uint16_t v6_port = 0;
    struct Cleanup {
        LoopbackListen* tcp = nullptr;
        LoopbackListen* udp = nullptr;
        SOCKET* v6 = nullptr;
        SOCKET* client = nullptr;
        SOCKET* accepted = nullptr;
        ~Cleanup() {
            if (accepted != nullptr && *accepted != INVALID_SOCKET) {
                closesocket(*accepted);
            }
            if (client != nullptr && *client != INVALID_SOCKET) {
                closesocket(*client);
            }
            if (v6 != nullptr && *v6 != INVALID_SOCKET) {
                closesocket(*v6);
            }
            if (tcp != nullptr) {
                close_loopback(*tcp);
            }
            if (udp != nullptr) {
                close_loopback(*udp);
            }
        }
    } cleanup{&tcp, &udp, &v6, &client, &accepted};
    REQUIRE(tcp.ok);
    REQUIRE(udp.ok);
    hide_socket_handle(tcp.sock);
    hide_socket_handle(udp.sock);

    v6 = socket(AF_INET6, SOCK_STREAM, IPPROTO_TCP);
    REQUIRE(v6 != INVALID_SOCKET);
    const int v6only = 1;
    REQUIRE(setsockopt(v6, IPPROTO_IPV6, IPV6_V6ONLY, reinterpret_cast<const char*>(&v6only), sizeof(v6only)) == 0);
    sockaddr_in6 addr6{};
    addr6.sin6_family = AF_INET6;
    addr6.sin6_addr = in6addr_loopback;
    addr6.sin6_port = 0;
    REQUIRE(bind(v6, reinterpret_cast<sockaddr*>(&addr6), sizeof(addr6)) == 0);
    REQUIRE(listen(v6, 1) == 0);
    int len6 = sizeof(addr6);
    REQUIRE(getsockname(v6, reinterpret_cast<sockaddr*>(&addr6), &len6) == 0);
    v6_port = ntohs(addr6.sin6_port);
    REQUIRE(v6_port != 0);
    hide_socket_handle(v6);

    client = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    REQUIRE(client != INVALID_SOCKET);
    u_long nb = 1;
    REQUIRE(ioctlsocket(client, FIONBIO, &nb) == 0);
    sockaddr_in dst{};
    dst.sin_family = AF_INET;
    dst.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    dst.sin_port = htons(tcp.port);
    const int connected = connect(client, reinterpret_cast<sockaddr*>(&dst), sizeof(dst));
    const int connect_error = WSAGetLastError();
    const bool connect_ok = connected == 0 || connect_error == WSAEWOULDBLOCK;
    REQUIRE(connect_ok);
    fd_set listen_set;
    FD_ZERO(&listen_set);
    FD_SET(tcp.sock, &listen_set);
    timeval wait{2, 0};
    REQUIRE(select(0, &listen_set, nullptr, nullptr, &wait) > 0);
    accepted = accept(tcp.sock, nullptr, nullptr);
    REQUIRE(accepted != INVALID_SOCKET);
    fd_set client_set;
    FD_ZERO(&client_set);
    FD_SET(client, &client_set);
    timeval client_wait{2, 0};
    REQUIRE(select(0, nullptr, &client_set, nullptr, &client_wait) > 0);
    hide_socket_handle(client);
    hide_socket_handle(accepted);

    const auto pid = std::to_string(current_pid());
    const auto r = run_ownx_bounded({"--json", "socket", pid});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "socket");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["result"]["platform"] == "windows");
    CHECK(j["result"]["socket_count"].get<int>() == static_cast<int>(j["result"]["sockets"].size()));
    int listen_rows = 0;
    int established_rows = 0;
    int udp_rows = 0;
    int v6_rows = 0;
    for (const auto& item : j["result"]["sockets"]) {
        if (item["proto"] == "tcp" && item["family"] == "ipv4" && item["state"] == "LISTEN" &&
            item["local"]["port"].get<int>() == tcp.port) {
            ++listen_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["local"]["scope_id"].is_null());
        }
        if (item["proto"] == "tcp" && item["family"] == "ipv4" && item["state"] == "ESTABLISHED" &&
            item["remote"].is_object()) {
            const int local_port = item["local"]["port"].get<int>();
            const int remote_port = item["remote"]["port"].get<int>();
            if (local_port == tcp.port || remote_port == tcp.port) {
                ++established_rows;
            }
        }
        if (item["proto"] == "udp" && item["local"]["port"].get<int>() == udp.port) {
            ++udp_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["state"].is_null());
            CHECK(item["local"]["scope_id"].is_null());
        }
        if (item["proto"] == "tcp" && item["family"] == "ipv6" && item["state"] == "LISTEN" &&
            item["local"]["port"].get<int>() == v6_port) {
            ++v6_rows;
            CHECK(item["remote"].is_null());
            CHECK(item["local"]["scope_id"].is_number());
        }
    }
    CHECK(listen_rows == 1);
    CHECK(established_rows >= 1);
    CHECK(udp_rows == 1);
    CHECK(v6_rows == 1);

    const auto quiet = run_ownx_bounded({"-q", "--no-color", "socket", pid});
    REQUIRE(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out).find("tcp\t127.0.0.1:" + std::to_string(tcp.port) + "\n") != std::string::npos);

    const auto verbose = run_ownx_bounded({"-v", "--no-color", "socket", pid});
    REQUIRE(verbose.exit_code == 0);
    CHECK(strip_cr(verbose.out).find("tcp\t127.0.0.1:" + std::to_string(tcp.port) + "\t-\tLISTEN\tipv4\n") !=
          std::string::npos);

    const auto very = run_ownx_bounded({"-vv", "--no-color", "socket", pid});
    REQUIRE(very.exit_code == 0);
    CHECK(strip_cr(very.err).find("pid=" + pid) != std::string::npos);
    CHECK(strip_cr(very.err).find("platform=windows") != std::string::npos);
    CHECK(strip_cr(very.err).find("socket_count=") != std::string::npos);

    const auto json_verbose = run_ownx_bounded({"--json", "-vv", "socket", pid});
    REQUIRE(json_verbose.exit_code == 0);
    CHECK(strip_cr(json_verbose.err).find("socket_count=") == std::string::npos);
}

TEST_CASE("Windows 快照同步保留延迟移除、超时和错误边界" * doctest::test_suite("snapshot_lifecycle")) {
    ULONGLONG now = 0;
    int observations = 0;
    std::vector<DWORD> pauses;
    const auto clock = [&] { return now; };
    const auto pause = [&](DWORD ms) { pauses.push_back(ms); now += ms; };

    CHECK(wait_for_snapshot_absence(25, [&] { return ++observations < 3; }, clock, pause));
    CHECK(observations == 3);
    CHECK(now == 20);

    now = 0;
    observations = 0;
    pauses.clear();
    CHECK_FALSE(wait_for_snapshot_absence(25, [&] { ++observations; return true; }, clock, pause));
    CHECK(observations == 4);
    CHECK(now == 25);
    const std::vector<DWORD> expected{10, 10, 5};
    CHECK(pauses == expected);

    pauses.clear();
    CHECK(wait_for_snapshot_absence(0, [] { return false; }, clock, pause));
    CHECK_FALSE(wait_for_snapshot_absence(0, [] { return true; }, clock, pause));
    CHECK(pauses.empty());
    now = 0;
    CHECK_FALSE(wait_for_snapshot_absence(25, [&] { now = 26; return false; }, clock, pause));
    now = 0;
    CHECK(wait_for_snapshot_absence(25, [&] { now = 25; return false; }, clock, pause));
    CHECK_THROWS_AS(wait_for_snapshot_absence(25, []() -> bool {
        throw std::runtime_error("快照查询失败");
    }, clock, pause), std::runtime_error);
}

TEST_CASE("Windows 挂起进程无端点，退出后为 not_found" * doctest::test_suite("snapshot_lifecycle")) {
    wchar_t sys[MAX_PATH]{};
    REQUIRE(GetSystemDirectoryW(sys, MAX_PATH) > 0);
    std::wstring image = std::wstring(sys) + L"\\cmd.exe";
    std::wstring cmdline = L"\"" + image + L"\"";
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    REQUIRE(CreateProcessW(image.c_str(), cmdline.data(), nullptr, nullptr, FALSE, CREATE_SUSPENDED, nullptr, nullptr,
                           &si, &pi) != 0);
    struct Cleanup {
        PROCESS_INFORMATION* pi = nullptr;
        ~Cleanup() {
            if (pi == nullptr || pi->hProcess == nullptr) {
                return;
            }
            TerminateProcess(pi->hProcess, 1);
            WaitForSingleObject(pi->hProcess, 2000);
            CloseHandle(pi->hThread);
            CloseHandle(pi->hProcess);
            pi->hProcess = nullptr;
        }
    } cleanup{&pi};

    const auto pid = std::to_string(pi.dwProcessId);
    const auto alive = run_ownx_bounded({"--json", "socket", pid});
    REQUIRE(alive.exit_code == 1);
    const auto alive_json = nlohmann::json::parse(strip_cr(alive.out));
    CHECK(alive_json["command"] == "socket");
    CHECK(alive_json["error"]["code"] == "no_socket");
    CHECK(alive_json["result"]["socket_count"] == 0);
    CHECK(alive_json["result"]["sockets"].empty());
    REQUIRE_FALSE(wait_for_pid_absence(pi.dwProcessId, 0));

    REQUIRE(TerminateProcess(pi.hProcess, 1) != 0);
    REQUIRE(WaitForSingleObject(pi.hProcess, 2000) == WAIT_OBJECT_0);
    REQUIRE(CloseHandle(pi.hThread) != 0);
    pi.hThread = nullptr;
    REQUIRE(CloseHandle(pi.hProcess) != 0);
    pi.hProcess = nullptr;
    INFO("退出进程 PID=", pid, "，快照移除预算=2000ms");
    REQUIRE(wait_for_pid_absence(static_cast<std::uint32_t>(std::stoul(pid)), 2000));
    const auto gone = run_ownx_bounded({"--json", "socket", pid});
    REQUIRE(gone.exit_code == 4);
    const auto gone_json = nlohmann::json::parse(strip_cr(gone.out));
    CHECK(gone_json["error"]["code"] == "not_found");
    CHECK(gone_json["result"].is_null());
}
#endif

TEST_CASE("示例 15：ownx files 0") {
    const auto r = run_ownx({"files", "0"});
    REQUIRE(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("PID 必须是 1–4294967295 的十进制整数") != std::string::npos);
}

TEST_CASE("示例 16：ownx --json files 0") {
    const auto r = run_ownx({"--json", "files", "0"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["command"] == "files");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["error"]["code"] != "no_holder");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx files --json 0 后置 json 仍是 files") {
    const auto r = run_ownx({"files", "--json", "0"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "files");
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("已识别 files 后缺参与未知选项 command=files") {
    const auto missing = run_ownx({"--json", "files"});
    REQUIRE(missing.exit_code == 2);
    const auto missing_json = nlohmann::json::parse(strip_cr(missing.out));
    CHECK(missing_json["command"] == "files");
    CHECK(missing_json["error"]["code"] == "usage_error");

    const auto extra = run_ownx({"--json", "files", "1", "2"});
    REQUIRE(extra.exit_code == 2);
    const auto extra_json = nlohmann::json::parse(strip_cr(extra.out));
    CHECK(extra_json["command"] == "files");
}

TEST_CASE("ownx files 不存在的 PID 退出 4") {
    const auto pid = std::to_string(unused_pid());
    const auto r = run_ownx({"--json", "files", pid});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "files");
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("自身打开的临时文件和目录出现在 files") {
    const auto root = std::filesystem::temp_directory_path() /
                      ("ownx-files-" + std::to_string(current_pid()));
    const auto dir = root / "dir";
    const auto file = root / "held.txt";
    std::filesystem::create_directories(dir);
    {
        std::ofstream out(file, std::ios::binary);
        REQUIRE(out.good());
        out << "ownx";
    }

#ifdef _WIN32
    const HANDLE file_handle =
        CreateFileW(file.wstring().c_str(), GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                    FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(file_handle != INVALID_HANDLE_VALUE);
    const HANDLE dir_handle =
        CreateFileW(dir.wstring().c_str(), FILE_LIST_DIRECTORY,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    REQUIRE(dir_handle != INVALID_HANDLE_VALUE);
    HANDLE pipe_read = nullptr;
    HANDLE pipe_write = nullptr;
    REQUIRE(CreatePipe(&pipe_read, &pipe_write, nullptr, 0) != 0);
    const auto r = run_ownx_bounded({"--json", "files", std::to_string(current_pid())});
    const auto quiet = run_ownx_bounded({"-q", "files", std::to_string(current_pid())});
    CloseHandle(pipe_read);
    CloseHandle(pipe_write);
    CloseHandle(dir_handle);
    CloseHandle(file_handle);
#else
    const int file_fd = ::open(file.string().c_str(), O_RDWR);
    REQUIRE(file_fd >= 0);
    const int dir_fd = ::open(dir.string().c_str(), O_RDONLY | O_DIRECTORY);
    REQUIRE(dir_fd >= 0);
    const auto r = run_ownx({"--json", "files", std::to_string(current_pid())});
    const auto quiet = run_ownx({"-q", "files", std::to_string(current_pid())});
    ::close(dir_fd);
    ::close(file_fd);
#endif

    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "files");
    CHECK(j["ok"] == true);
    CHECK(j["version"] == OWNX_VERSION);
    CHECK(j["result"]["pid"].get<std::uint32_t>() == current_pid());
    CHECK_FALSE(j["result"].contains("holders"));
    CHECK_FALSE(j["result"].contains("file_count"));
    bool saw_file = false;
    bool saw_dir = false;
    std::string previous;
    bool first = true;
    for (const auto& item : j["result"]["files"]) {
        const auto path = item["path"].get<std::string>();
        if (!first) {
            CHECK(previous <= path);
        }
        previous = path;
        first = false;
        CHECK((item["kind"] == "file" || item["kind"] == "directory"));
#ifdef _WIN32
        CHECK(item.contains("handle"));
        CHECK_FALSE(item.contains("fd"));
        CHECK(item["handle"].get<std::string>().rfind("0x", 0) == 0);
        const auto lowered = path;
        CHECK(lowered.find("\\\\.\\pipe") == std::string::npos);
#else
        CHECK(item.contains("fd"));
        CHECK_FALSE(item.contains("handle"));
#endif
        if (same_open_path(path, file)) {
            saw_file = true;
            CHECK(item["kind"] == "file");
            CHECK_FALSE(item.contains("deleted"));
        }
        if (same_open_path(path, dir)) {
            saw_dir = true;
            CHECK(item["kind"] == "directory");
        }
    }
    CHECK(saw_file);
    CHECK(saw_dir);

    REQUIRE(quiet.exit_code == 0);
    bool quiet_saw_file = false;
    std::stringstream lines(strip_cr(quiet.out));
    std::string line;
    while (std::getline(lines, line)) {
        CHECK(line.find('\t') == std::string::npos);
        if (same_open_path(line, file)) {
            quiet_saw_file = true;
        }
    }
    CHECK(quiet_saw_file);
    std::error_code ec;
    std::filesystem::remove_all(root, ec);
}


namespace {
#ifdef _WIN32
// elevated runner可能继承已启用的SeDebugPrivilege，OpenProcess会因此绕过夹具DACL。
// 只在本测试进程的权限负例窄作用域禁用该特权，保存并恢复原状态；普通无此特权用户也正常验证。
struct ScopedMapsDaclPrivilege {
    HANDLE token = nullptr;
    TOKEN_PRIVILEGES previous{};
    PRIVILEGE_SET required{};
    BOOL originally_enabled = FALSE;
    bool ready = false;
    ScopedMapsDaclPrivilege() {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES, &token)) return;
        required.PrivilegeCount = 1;
        required.Control = PRIVILEGE_SET_ALL_NECESSARY;
        if (!LookupPrivilegeValueW(nullptr, L"SeDebugPrivilege", &required.Privilege[0].Luid)) return;
        required.Privilege[0].Attributes = SE_PRIVILEGE_ENABLED;
        if (!PrivilegeCheck(token, &required, &originally_enabled)) return;
        TOKEN_PRIVILEGES disabled{};
        disabled.PrivilegeCount = 1;
        disabled.Privileges[0].Luid = required.Privilege[0].Luid;
        disabled.Privileges[0].Attributes = 0;
        DWORD length = 0;
        SetLastError(ERROR_SUCCESS);
        if (!AdjustTokenPrivileges(token, FALSE, &disabled, sizeof(previous), &previous, &length)) return;
        const auto error = GetLastError();
        if (error != ERROR_SUCCESS && error != ERROR_NOT_ALL_ASSIGNED) return;
        BOOL enabled = FALSE;
        ready = PrivilegeCheck(token, &required, &enabled) && !enabled;
    }
    ScopedMapsDaclPrivilege(const ScopedMapsDaclPrivilege&) = delete;
    ScopedMapsDaclPrivilege& operator=(const ScopedMapsDaclPrivilege&) = delete;
    bool restore() {
        if (!token) return false;
        if (previous.PrivilegeCount != 0) {
            SetLastError(ERROR_SUCCESS);
            if (!AdjustTokenPrivileges(token, FALSE, &previous, 0, nullptr, nullptr) || GetLastError() != ERROR_SUCCESS) return false;
            previous.PrivilegeCount = 0;
        }
        BOOL enabled = FALSE;
        if (!PrivilegeCheck(token, &required, &enabled) || enabled != originally_enabled) return false;
        CloseHandle(token); token = nullptr;
        return true;
    }
    ~ScopedMapsDaclPrivilege() {
        if (!token) return;
        if (previous.PrivilegeCount != 0) AdjustTokenPrivileges(token, FALSE, &previous, 0, nullptr, nullptr);
        CloseHandle(token);
    }
};
#endif
CmdResult maps_run(const std::vector<std::string>& args) {
#ifdef _WIN32
    return run_ownx_bounded(args);
#else
    return run_ownx(args);
#endif
}

// 只控制本测试启动的辅助进程；不访问或终止其它进程。
struct MapsFixture {
#ifdef _WIN32
    HANDLE process = nullptr, input = nullptr, output = nullptr;
#else
    pid_t process = -1;
    int input = -1, output = -1;
#endif
    bool started = false;
    std::uint32_t pid = 0;
    MapsFixture() {
#ifdef _WIN32
        SECURITY_ATTRIBUTES security{sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE};
        HANDLE in_read = nullptr, out_write = nullptr;
        if (!CreatePipe(&in_read, &input, &security, 0)) return;
        if (!CreatePipe(&output, &out_write, &security, 0)) { CloseHandle(in_read); return; }
        SetHandleInformation(input, HANDLE_FLAG_INHERIT, 0);
        SetHandleInformation(output, HANDLE_FLAG_INHERIT, 0);
        STARTUPINFOW startup{}; startup.cb = sizeof(startup); startup.dwFlags = STARTF_USESTDHANDLES;
        startup.hStdInput = in_read; startup.hStdOutput = out_write; startup.hStdError = out_write;
        PROCESS_INFORMATION child{};
        auto command = utf8_to_wide(quote_win(OWNX_MAPS_FIXTURE));
        const auto created = CreateProcessW(nullptr, command.data(), nullptr, nullptr, TRUE,
                                            CREATE_NO_WINDOW, nullptr, nullptr, &startup, &child);
        CloseHandle(in_read); CloseHandle(out_write);
        if (!created) return;
        CloseHandle(child.hThread); process = child.hProcess; pid = child.dwProcessId;
#else
        int in_pipe[2], out_pipe[2];
        if (pipe(in_pipe) != 0) return;
        if (pipe(out_pipe) != 0) {close(in_pipe[0]); close(in_pipe[1]); return;}
        process = fork();
        if (process == 0) {
            dup2(in_pipe[0], STDIN_FILENO); dup2(out_pipe[1], STDOUT_FILENO);
            close(in_pipe[0]); close(in_pipe[1]); close(out_pipe[0]); close(out_pipe[1]);
            execl(OWNX_MAPS_FIXTURE, OWNX_MAPS_FIXTURE, nullptr); _exit(127);
        }
        close(in_pipe[0]); close(out_pipe[1]); input = in_pipe[1]; output = out_pipe[0];
        if (process < 0) return;
        pid = static_cast<std::uint32_t>(process);
#endif
        started = true;
    }
    std::string line() {
        std::string value;
        // 辅助进程的每次响应均为短单行；总等待上限 5 秒。
        for (int step = 0; step < 500; ++step) {
#ifdef _WIN32
            DWORD available = 0;
            if (!PeekNamedPipe(output, nullptr, 0, nullptr, &available, nullptr)) return value;
            if (!available) { Sleep(10); continue; }
            char c = 0; DWORD count = 0;
            if (!ReadFile(output, &c, 1, &count, nullptr) || count != 1) return value;
#else
            pollfd fd{output, POLLIN, 0};
            if (poll(&fd, 1, 10) <= 0) continue;
            char c = 0;
            if (read(output, &c, 1) != 1) return value;
#endif
            if (c == '\n') return value;
            if (c != '\r') value += c;
            --step; // 响应字节不消耗等待预算。
        }
        return value;
    }
    void send(const char* text) {
#ifdef _WIN32
        DWORD count = 0;
        WriteFile(input, text, static_cast<DWORD>(std::strlen(text)), &count, nullptr);
#else
        (void)write(input, text, std::strlen(text));
#endif
    }
    void stop() {
        if (!started) return;
        send("quit\n");
#ifdef _WIN32
        if (WaitForSingleObject(process, 5000) == WAIT_TIMEOUT) {
            TerminateProcess(process, 1); WaitForSingleObject(process, 2000);
        }
        CloseHandle(process); process = nullptr;
#else
        int status = 0;
        bool done = false;
        for (int i = 0; i < 500; ++i) {
            if (waitpid(process, &status, WNOHANG) == process) {done = true; break;}
            usleep(10000);
        }
        if (!done) { kill(process, SIGKILL); waitpid(process, &status, 0); }
        process = -1;
#endif
        started = false;
    }
    ~MapsFixture() {
        stop();
#ifdef _WIN32
        if (input) CloseHandle(input);
        if (output) CloseHandle(output);
#else
        if (input >= 0) close(input);
        if (output >= 0) close(output);
#endif
    }
};
}

TEST_CASE("maps 参数错误在访问进程前发现且 command 保持 maps") {
    for (const auto& args : std::vector<std::vector<std::string>>{
            {"--json", "maps"}, {"maps", "--json"}, {"maps", "1", "2", "--json"},
            {"maps", "--json", "--nope"}, {"--json", "maps", "0", "--nope"},
            {"--json", "1", "maps", "0"}, {"--json", "1", "maps", "--nope"},
            {"1", "maps", std::to_string(current_pid()), "--json"},
            {"", "maps", std::to_string(current_pid()), "--json"}, {"--json", "", "maps", "0"}}) {
        const auto result = maps_run(args);
        REQUIRE(result.exit_code == 2);
        const auto json = nlohmann::json::parse(result.out);
        CHECK(json["command"] == "maps"); CHECK(json["error"]["code"] == "usage_error");
        CHECK(json["result"].is_null()); CHECK(result.err.empty());
    }
    for (const auto* pid : {"0", "-1", "abc", "4294967296", "18446744073709551616"}) {
        for (bool front : {true, false}) {
            const auto result = maps_run(front ? std::vector<std::string>{"--json", "maps", pid} :
                                                  std::vector<std::string>{"maps", pid, "--json"});
            REQUIRE(result.exit_code == 3);
            const auto json = nlohmann::json::parse(result.out);
            CHECK(json["command"] == "maps"); CHECK(json["error"]["code"] == "invalid_input");
        }
    }
    // 非法输入先验证；帮助中的动态 PID 示例在下方用自建进程展开。
    CHECK(maps_run({"maps", "0"}).exit_code == 3);
    CHECK(maps_run({"--json", "maps", "0"}).exit_code == 3);
    for (const auto& args : {std::vector<std::string>{"maps", "--help"}}) {
        const auto help = maps_run(args);
        REQUIRE(help.exit_code == 0);
        CHECK(help.out.find("ownx maps $PID") != std::string::npos);
        CHECK(help.out.find("ownx --json maps $$") != std::string::npos);
        CHECK(help.out.find("RSS") != std::string::npos);
        CHECK(help.out.find("no_mapping") != std::string::npos);
    }
}

#if defined(_WIN32) || defined(__linux__)
TEST_CASE("maps 真辅助进程：关闭句柄、多映射、映像、匿名、释放、权限与退出") {
    // 帮助示例展开为本测试进程；两个平台都运行人类轨和 JSON 轨。
    REQUIRE(maps_run({"maps", std::to_string(current_pid())}).exit_code == 0);
    REQUIRE(maps_run({"--json", "maps", std::to_string(current_pid())}).exit_code == 0);
    MapsFixture fixture;
    REQUIRE(fixture.started);
    const auto ready_text = fixture.line();
    INFO(ready_text);
    REQUIRE_FALSE(ready_text.empty());
    const auto ready = nlohmann::json::parse(ready_text);
    const auto pid = std::to_string(fixture.pid);
    const auto first = ready["first"].get<std::uint64_t>();
    const auto second = ready["second"].get<std::uint64_t>();
    const auto anonymous = ready["anonymous"].get<std::uint64_t>();
    REQUIRE(first != 0); REQUIRE(second != 0); REQUIRE(anonymous != 0);
    REQUIRE(ready["handles_closed"] == true);
    const auto result = maps_run({"--json", "maps", pid});
    INFO(result.err);
    REQUIRE(result.exit_code == 0);
    CHECK(result.err.empty());
    const auto json = nlohmann::json::parse(result.out);
    CHECK(json["command"] == "maps"); CHECK(json["version"] == OWNX_VERSION);
    REQUIRE(json["result"]["maps"].size() > 2);
    std::uint64_t last = 0;
    bool found_first = false, found_second = false, image = false, deleted = false;
    for (const auto& item : json["result"]["maps"]) {
        const auto start = std::stoull(item["start_address"].get<std::string>(), nullptr, 16);
        const auto end = std::stoull(item["end_address"].get<std::string>(), nullptr, 16);
        CHECK(start >= last); CHECK(end > start); CHECK(item["mapped_bytes"].get<std::uint64_t>() == end - start);
        CHECK_FALSE((start <= anonymous && anonymous < end));
        const auto unnamed = ready["unnamed"].get<std::uint64_t>();
        CHECK_FALSE((unnamed != 0 && start <= unnamed && unnamed < end));
        last = start;
        const auto path = item["path"].get<std::string>();
        if (start == first) {found_first = true; CHECK(path.find("中文 maps #.tmp") != std::string::npos);}
        if (start == second) {found_second = true; CHECK(path.find("中文 maps #.tmp") != std::string::npos);}
        if (path.find("ownx_maps_fixture") != std::string::npos) image = true;
        if (item.value("deleted", false)) {
            if (path.find("已删除") != std::string::npos) {deleted = true; CHECK(path.ends_with("尾空格  ")); CHECK(path.find("\\012") != std::string::npos);}
        }
    }
    CHECK(found_first); CHECK(found_second); CHECK(image);
#ifdef __linux__
    CHECK(deleted);
#endif
    const auto human = maps_run({"--no-color", "maps", pid});
    const auto verbose = maps_run({"-v", "--no-color", "maps", pid});
    const auto very = maps_run({"-vv", "--no-color", "maps", pid});
    REQUIRE(human.exit_code == 0); CHECK(human.out == verbose.out); CHECK(human.out == very.out);
    CHECK(human.err.empty()); CHECK(verbose.err.find("map_count=") != std::string::npos);
    CHECK(human.out.find('\x1b') == std::string::npos);
    const char* prior_color = std::getenv("NO_COLOR");
    const bool had_color = prior_color != nullptr;
    const std::string saved_color = had_color ? prior_color : "";
#ifdef _WIN32
    _putenv_s("NO_COLOR", "1");
#else
    setenv("NO_COLOR", "1", 1);
#endif
    const auto no_color = maps_run({"maps", pid});
#ifdef _WIN32
    _putenv_s("NO_COLOR", had_color ? saved_color.c_str() : "");
#else
    if (had_color) setenv("NO_COLOR", saved_color.c_str(), 1); else unsetenv("NO_COLOR");
#endif
    CHECK(no_color.out == human.out); CHECK(no_color.out.find('\x1b') == std::string::npos);
    const auto quiet_json = maps_run({"--json", "-q", "-vv", "maps", pid});
    CHECK(quiet_json.err.empty()); CHECK(nlohmann::json::parse(quiet_json.out)["ok"] == true);
    const auto quiet = maps_run({"-q", "-vv", "maps", pid});
    CHECK(quiet.err.empty()); CHECK(quiet.out.find('\t') == std::string::npos);
    const auto json_verbose = maps_run({"--json", "-vv", "maps", pid});
    CHECK(json_verbose.err.find("map_count=") != std::string::npos);
    CHECK(nlohmann::json::parse(json_verbose.out)["command"] == "maps");
    fixture.send("unmap\n"); REQUIRE(fixture.line() == "ok");
    const auto released = maps_run({"maps", pid, "--json"});
    REQUIRE(released.exit_code == 0);
    const auto released_json = nlohmann::json::parse(released.out);
    for (const auto& item : released_json["result"]["maps"]) {
        CHECK(std::stoull(item["start_address"].get<std::string>(), nullptr, 16) != first);
    }
    fixture.send("deny\n"); REQUIRE(fixture.line() == "ok");
    CmdResult denied;
#ifdef _WIN32
    {
        ScopedMapsDaclPrivilege privilege;
        REQUIRE(privilege.ready);
        const auto probe = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | SYNCHRONIZE, FALSE, fixture.pid);
        const auto error = GetLastError();
        if (probe) CloseHandle(probe);
        REQUIRE(probe == nullptr);
        REQUIRE(error == ERROR_ACCESS_DENIED);
        denied = maps_run({"--json", "maps", pid});
        REQUIRE(privilege.restore());
    }
#else
    denied = maps_run({"--json", "maps", pid});
#endif
    REQUIRE(denied.exit_code == 5);
    const auto denied_json = nlohmann::json::parse(denied.out);
    CHECK(denied_json["error"]["code"] == "permission_denied"); CHECK(denied_json["result"].is_null());
    fixture.send("allow\n"); REQUIRE(fixture.line() == "ok");
    fixture.stop();
    const auto gone = maps_run({"--json", "maps", pid});
    REQUIRE(gone.exit_code == 4);
    CHECK(nlohmann::json::parse(gone.out)["error"]["code"] == "not_found");
}
#endif

#ifdef _WIN32
TEST_CASE("Windows真实无读端stdout使成功路径退出1") {
    auto listener = bind_loopback();
    REQUIRE(listener.ok);
    const auto query = std::to_string(listener.port);
    for (const auto& args : {std::vector<std::string>{query}, {"--json", query},
                             {"-q", query}, {"-vv", query}, {"--help"}, {"--version"}}) {
        const auto result = run_ownx(args, true);
        CHECK(result.exit_code == 1);
        CHECK(result.out.empty());
        CHECK(result.err.find("无法写入标准输出") != std::string::npos);
        CHECK(result.err.find("\"tool\"") == std::string::npos);
    }
    close_loopback(listener);
}
#endif

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_ownx({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("ownx 8080");
    REQUIRE(first != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto subcommand = run_ownx({"port", "--help"});
    REQUIRE(subcommand.exit_code == 0);
    CHECK(subcommand.out.find("位置参数:") != std::string::npos);
    CHECK(subcommand.out.find("选项:") != std::string::npos);
    CHECK(subcommand.out.find("OPTIONS:") == std::string::npos);
    CHECK(subcommand.out.find("POSITIONALS:") == std::string::npos);
    const auto bad = run_ownx({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}
