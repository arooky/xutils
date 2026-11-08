#include "cli/help.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <string_view>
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

CmdResult run_ownx(const std::vector<std::string>& args) {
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

    PROCESS_INFORMATION pi{};
    std::wstring mutable_cmd = wcmd;
    const std::wstring workdir = utf8_to_wide(OWNX_REPO_ROOT);
    const BOOL ok = CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr,
                                   workdir.empty() ? nullptr : workdir.c_str(), &si, &pi);
    CloseHandle(out_w);
    CloseHandle(err_w);
    CloseHandle(in_r);
    if (!ok) {
        CloseHandle(out_r);
        CloseHandle(err_r);
        CloseHandle(in_w);
        r.err = "CreateProcessW failed";
        return r;
    }
    CloseHandle(in_w);
    r.out = read_pipe(out_r);
    r.err = read_pipe(err_r);
    CloseHandle(out_r);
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
    if (snap == INVALID_HANDLE_VALUE) {
        return false;
    }
    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        CloseHandle(snap);
        return false;
    }
    do {
        if (pe.th32ProcessID == pid) {
            CloseHandle(snap);
            return true;
        }
    } while (Process32NextW(snap, &pe));
    CloseHandle(snap);
    return false;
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

TEST_CASE("--help 含十六条示例与退出码表") {
    const auto r = run_ownx({"--help"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK(out.find(std::string(ownx::cli::kExampleIdle)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExamplePort)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleFile)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleDll)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleDllJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExamplePid)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExamplePidJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleService)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleServiceJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleUdp)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleUdpJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleSocket)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleSocketJson)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleFiles)) != std::string::npos);
    CHECK(out.find(std::string(ownx::cli::kExampleFilesJson)) != std::string::npos);
    CHECK(out.find("退出码：") != std::string::npos);
    CHECK(out.find("portcheck") != std::string::npos);
}

TEST_CASE("示例 1：ownx 1") {
    const auto r = run_ownx({"1"});
    if (r.exit_code == 1) {
        CHECK(strip_cr(r.out).empty());
        CHECK(strip_cr(r.err).find("没有进程监听 TCP 端口 1") != std::string::npos);
    } else {
        CHECK(r.exit_code == 0);
        CHECK_FALSE(strip_cr(r.out).empty());
    }
}

TEST_CASE("示例 2：ownx --json 1 envelope") {
    const auto r = run_ownx({"--json", "1"});
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == "0.9.0");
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
    CHECK(strip_cr(r.out).find("ownx 0.9.0") != std::string::npos);
}

TEST_CASE("未知 flag 退出 2") {
    const auto r = run_ownx({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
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
        if (item["pid"].get<std::uint32_t>() == self) {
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
        const auto pid = item["pid"].get<std::uint32_t>();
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
    CHECK(j["version"] == "0.9.0");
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
        CHECK(strip_cr(r.err).find("没有进程监听 TCP 端口 1") != std::string::npos);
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
        CHECK(j["version"] == "0.9.0");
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
        CHECK(j["version"] == "0.9.0");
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
    CHECK(missing_body["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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

TEST_CASE("Windows 挂起进程无端点，退出后为 not_found") {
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

    REQUIRE(TerminateProcess(pi.hProcess, 1) != 0);
    REQUIRE(WaitForSingleObject(pi.hProcess, 2000) == WAIT_OBJECT_0);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    pi.hProcess = nullptr;
    pi.hThread = nullptr;
    REQUIRE_FALSE(pid_in_snapshot(static_cast<std::uint32_t>(std::stoul(pid))));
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
    CHECK(j["version"] == "0.9.0");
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
    CHECK(j["version"] == "0.9.0");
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
