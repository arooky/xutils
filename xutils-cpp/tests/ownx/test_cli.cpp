#include "cli/help.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cstdint>
#include <filesystem>
#include <fstream>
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

TEST_CASE("--help 含十二条示例与退出码表") {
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(strip_cr(r.out).find("ownx 0.6.2") != std::string::npos);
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(j["version"] == "0.6.2");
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
        CHECK(j["version"] == "0.6.2");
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
TEST_CASE("示例 9：Linux ownx service 退出 3") {
    const auto r = run_ownx({"service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("ownx service 仅支持 Windows") != std::string::npos);
}

TEST_CASE("示例 10：Linux ownx --json service envelope") {
    const auto r = run_ownx({"--json", "service", "__ownx_no_such_service__"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "ownx");
    CHECK(j["version"] == "0.6.2");
    CHECK(j["command"] == "service");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "unsupported_platform");
    CHECK(j["result"].is_null());
}

TEST_CASE("ownx service EventLog Linux 退出 3 不假装读 /proc") {
    const auto r = run_ownx({"--json", "service", "EventLog"});
    REQUIRE(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["command"] == "service");
    CHECK(j["error"]["code"] == "unsupported_platform");
    CHECK(j["result"].is_null());
}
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
    CHECK(j["version"] == "0.6.2");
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
    CHECK(j["version"] == "0.6.2");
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
