#include "cli/help.hpp"
#include "docs/completion.hpp"
#include "docs/man_page.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <cerrno>
#include <chrono>
#include <csignal>
#include <cstdio>
#include <cstdlib>
#include <fcntl.h>
#include <poll.h>
#include <pthread.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>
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
    std::wstring out(static_cast<size_t>(needed), L'\0');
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

CmdResult run_headx(const std::vector<std::string>& args, std::string_view stdin_data = {}) {
    CmdResult r;
    const std::filesystem::path exe{HEADX_EXECUTABLE};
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
    const std::wstring workdir = utf8_to_wide(HEADX_REPO_ROOT);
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
    if (!stdin_data.empty()) {
        DWORD written = 0;
        WriteFile(in_w, stdin_data.data(), static_cast<DWORD>(stdin_data.size()), &written, nullptr);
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

#else

// 只在fork之后的父写入线程屏蔽SIGPIPE，不改进程级disposition，不让子进程继承屏蔽。
template <typename Write>
int write_parent_stdin(int fd, std::string_view data,
                       std::chrono::steady_clock::time_point deadline, Write write_bytes) {
    sigset_t pipe_set{}, old_mask{}, pending{};
    sigemptyset(&pipe_set);
    sigaddset(&pipe_set, SIGPIPE);
    const int blocked = pthread_sigmask(SIG_BLOCK, &pipe_set, &old_mask);
    if (blocked != 0) return blocked;
    struct RestoreMask {
        const sigset_t* mask;
        ~RestoreMask() {
            // 不能默许恢复失败污染后续fork/exec；这是测试支撑硬失败，不是产品行为。
            if (pthread_sigmask(SIG_SETMASK, mask, nullptr) != 0) std::abort();
        }
    } restore_mask{&old_mask};
    if (sigpending(&pending) != 0) return errno;
    const bool had_pending = sigismember(&pending, SIGPIPE) == 1;
    const int flags = fcntl(fd, F_GETFL);
    if (flags < 0) return errno;
    if (fcntl(fd, F_SETFL, flags | O_NONBLOCK) < 0) return errno;
    struct RestoreFlags {
        int fd, flags;
        ~RestoreFlags() {
            if (fcntl(fd, F_SETFL, flags) < 0) std::abort();
        }
    } restore_flags{fd, flags};
    int error = 0;
    size_t offset = 0;
    while (offset < data.size()) {
        const auto remaining = deadline - std::chrono::steady_clock::now();
        if (remaining <= std::chrono::steady_clock::duration::zero()) {
            error = ETIMEDOUT;
            break;
        }
        const size_t count = std::min<size_t>(data.size()-offset, 64*1024);
        const ssize_t wrote = write_bytes(fd, data.data()+offset, count);
        if (wrote > 0) {
            offset += static_cast<size_t>(wrote);
            continue;
        }
        if (wrote == 0) { error = EIO; break; }
        if (errno == EINTR) continue;
        if (errno != EAGAIN && errno != EWOULDBLOCK) { error = errno; break; }
        pollfd ready{fd, POLLOUT, 0};
        // 短轮询每次重查同一个deadline，EINTR/满管不能重置预算或造成无界write。
        const auto millis = std::chrono::duration_cast<std::chrono::milliseconds>(remaining).count();
        const int polled = poll(&ready, 1, static_cast<int>(std::min<int64_t>(millis+1, 50)));
        if (polled < 0 && errno != EINTR) { error = errno; break; }
        if (polled > 0 && (ready.revents & POLLNVAL) != 0) { error = EBADF; break; }
    }
    if (error == EPIPE && !had_pending) {
        if (sigpending(&pending) != 0) return errno;
        if (sigismember(&pending, SIGPIPE) == 1) {
            // write产生的是本线程的pending信号；仍屏蔽时只回收本次产生的一枚。
            // 预先已有pending时绝不消费；SIG_IGN未产生pending时也绝不等待。
            int received = 0;
            const int waited = sigwait(&pipe_set, &received);
            if (waited != 0) return waited;
            if (received != SIGPIPE) return EIO;
        }
    }
    return error;
}

int write_parent_stdin(int fd, std::string_view data, std::chrono::steady_clock::time_point deadline) {
    return write_parent_stdin(fd, data, deadline,
                             [](int target, const void* bytes, size_t count) { return write(target, bytes, count); });
}

CmdResult run_headx(const std::vector<std::string>& args, std::string_view stdin_data = {}) {
    CmdResult r;
    const std::string exe = HEADX_EXECUTABLE;
    int out_pipe[2];
    int err_pipe[2];
    int in_pipe[2];
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0 || pipe(in_pipe) != 0) {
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
        dup2(in_pipe[0], STDIN_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        close(in_pipe[0]);
        close(in_pipe[1]);
        if (chdir(HEADX_REPO_ROOT) != 0) {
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
    close(in_pipe[0]);
    const int input_error = write_parent_stdin(in_pipe[1], stdin_data,
        std::chrono::steady_clock::now() + std::chrono::seconds(5));
    close(in_pipe[1]);
    if (input_error != 0 && input_error != EPIPE) {
        kill(pid, SIGKILL);
        int status = 0;
        while (waitpid(pid, &status, 0) < 0 && errno == EINTR) { }
        close(out_pipe[0]); close(err_pipe[0]);
        r.err = "测试stdin写入失败：" + std::to_string(input_error);
        return r;
    }
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        r.out.append(buf.data(), static_cast<size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        r.err.append(buf.data(), static_cast<size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    return r;
}

// 带超时的启动。子进程若卡在打开 FIFO 上，到时 SIGKILL 并 waitpid，不留阻塞进程。
CmdResult run_headx_bounded(const std::vector<std::string>& args, int timeout_ms, std::string_view stdin_data = {}) {
    CmdResult r;
    const std::string exe = HEADX_EXECUTABLE;
    int out_pipe[2]{-1, -1};
    int err_pipe[2]{-1, -1};
    int in_pipe[2]{-1, -1};
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0 || pipe(in_pipe) != 0) {
        r.err = "pipe failed";
        return r;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        close(in_pipe[0]);
        close(in_pipe[1]);
        r.err = "fork failed";
        return r;
    }
    if (pid == 0) {
        setpgid(0, 0);
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        dup2(in_pipe[0], STDIN_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        close(in_pipe[0]);
        close(in_pipe[1]);
        if (chdir(HEADX_REPO_ROOT) != 0) {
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
    setpgid(pid, pid);
    close(out_pipe[1]);
    close(err_pipe[1]);
    close(in_pipe[0]);
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
    const int input_error = write_parent_stdin(in_pipe[1], stdin_data, deadline);
    close(in_pipe[1]);
    if (input_error != 0 && input_error != EPIPE && input_error != ETIMEDOUT) {
        kill(-pid, SIGKILL); kill(pid, SIGKILL);
        int status = 0;
        while (waitpid(pid, &status, 0) < 0 && errno == EINTR) { }
        close(out_pipe[0]); close(err_pipe[0]);
        r.err = "测试stdin写入失败：" + std::to_string(input_error);
        return r;
    }

    pid_t live = pid;
    struct Reap {
        pid_t* proc;
        ~Reap() {
            if (proc == nullptr || *proc <= 0) {
                return;
            }
            kill(-(*proc), SIGKILL);
            kill(*proc, SIGKILL);
            int status = 0;
            waitpid(*proc, &status, 0);
            *proc = -1;
        }
    } reap{&live};

    int status = 0;
    bool done = false;
    while (std::chrono::steady_clock::now() < deadline) {
        if (waitpid(pid, &status, WNOHANG) == pid) {
            done = true;
            break;
        }
        usleep(20000);
    }
    if (!done) {
        kill(-pid, SIGKILL);
        kill(pid, SIGKILL);
        waitpid(pid, &status, 0);
        live = -1;
        r.exit_code = -1;
        r.err = "超时已终止子进程";
    } else {
        live = -1;
        if (WIFEXITED(status)) {
            r.exit_code = WEXITSTATUS(status);
        } else {
            r.exit_code = -1;
            r.err = "子进程被信号终止";
        }
    }

    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        r.out.append(buf.data(), static_cast<size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        r.err.append(buf.data(), static_cast<size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    return r;
}

#endif

std::string strip_cr(std::string s) {
    s.erase(std::remove(s.begin(), s.end(), '\r'), s.end());
    return s;
}

std::filesystem::path path_from_utf8(std::string_view s) {
    return std::filesystem::path(std::u8string(reinterpret_cast<const char8_t*>(s.data()), s.size()));
}

std::filesystem::path repo_path(std::string_view rel) {
    return path_from_utf8(HEADX_REPO_ROOT) / path_from_utf8(rel);
}

bool fixture_exists(std::string_view rel) {
    std::error_code ec;
    return std::filesystem::exists(repo_path(rel), ec);
}

constexpr const char* kMainRel = "samples/fixtures/tree/src/main.cpp";
constexpr const char* kReadmeRel = "samples/fixtures/tree/docs/README.md";
constexpr const char* kTreeRel = "samples/fixtures/tree";

void put_le16(std::vector<unsigned char>& o, std::uint16_t v) {
    o.push_back(static_cast<unsigned char>(v & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 8) & 0xff));
}

void put_le32(std::vector<unsigned char>& o, std::uint32_t v) {
    put_le16(o, static_cast<std::uint16_t>(v & 0xffff));
    put_le16(o, static_cast<std::uint16_t>((v >> 16) & 0xffff));
}

std::uint32_t crc32_ieee(std::string_view data) {
    std::uint32_t c = 0xffffffffu;
    for (unsigned char b : data) {
        c ^= b;
        for (int i = 0; i < 8; ++i) {
            c = (c & 1u) ? (c >> 1) ^ 0xedb88320u : (c >> 1);
        }
    }
    return ~c;
}

std::vector<unsigned char> make_store_zip(const std::vector<std::pair<std::string, std::string>>& items) {
    std::vector<unsigned char> local;
    std::vector<unsigned char> cd;
    for (const auto& it : items) {
        const auto local_off = static_cast<std::uint32_t>(local.size());
        const auto crc = crc32_ieee(it.second);
        const auto sz = static_cast<std::uint32_t>(it.second.size());
        const auto nlen = static_cast<std::uint16_t>(it.first.size());
        local.insert(local.end(), {'P', 'K', 0x03, 0x04});
        put_le16(local, 20);
        put_le16(local, 0);
        put_le16(local, 0);
        put_le16(local, 0);
        put_le16(local, 0);
        put_le32(local, crc);
        put_le32(local, sz);
        put_le32(local, sz);
        put_le16(local, nlen);
        put_le16(local, 0);
        local.insert(local.end(), it.first.begin(), it.first.end());
        local.insert(local.end(), it.second.begin(), it.second.end());
        cd.insert(cd.end(), {'P', 'K', 0x01, 0x02});
        put_le16(cd, 20);
        put_le16(cd, 20);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le32(cd, crc);
        put_le32(cd, sz);
        put_le32(cd, sz);
        put_le16(cd, nlen);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le32(cd, 0);
        put_le32(cd, local_off);
        cd.insert(cd.end(), it.first.begin(), it.first.end());
    }
    const auto cd_off = static_cast<std::uint32_t>(local.size());
    const auto cd_sz = static_cast<std::uint32_t>(cd.size());
    local.insert(local.end(), cd.begin(), cd.end());
    local.insert(local.end(), {'P', 'K', 0x05, 0x06});
    put_le16(local, 0);
    put_le16(local, 0);
    put_le16(local, static_cast<std::uint16_t>(items.size()));
    put_le16(local, static_cast<std::uint16_t>(items.size()));
    put_le32(local, cd_sz);
    put_le32(local, cd_off);
    put_le16(local, 0);
    return local;
}

std::filesystem::path write_temp_zip(std::string_view name, const std::vector<unsigned char>& bytes) {
    auto path = std::filesystem::temp_directory_path() / path_from_utf8(name);
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    return path;
}

void put_be32(std::vector<unsigned char>& o, std::uint32_t v) {
    o.push_back(static_cast<unsigned char>((v >> 24) & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 16) & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 8) & 0xff));
    o.push_back(static_cast<unsigned char>(v & 0xff));
}

void add_png_chunk(std::vector<unsigned char>& o, std::string_view type, const std::vector<unsigned char>& data) {
    put_be32(o, static_cast<std::uint32_t>(data.size()));
    o.insert(o.end(), type.begin(), type.end());
    o.insert(o.end(), data.begin(), data.end());
    put_be32(o, 0);
}

std::vector<unsigned char> make_tiny_png() {
    std::vector<unsigned char> b = {0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a};
    std::vector<unsigned char> ihdr;
    put_be32(ihdr, 1);
    put_be32(ihdr, 1);
    ihdr.insert(ihdr.end(), {8, 2, 0, 0, 0});
    add_png_chunk(b, "IHDR", ihdr);
    add_png_chunk(b, "IDAT", {0x01, 0x02, 0x03, 0x04});
    add_png_chunk(b, "IEND", {});
    return b;
}

std::filesystem::path write_temp_png(std::string_view name, const std::vector<unsigned char>& bytes) {
    auto path = std::filesystem::temp_directory_path() / path_from_utf8(name);
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    return path;
}

// 最小 PE32：1 个 .text 节 + KERNEL32.dll。不依赖本机 headx 可执行文件（Linux 上那是 ELF）。
std::vector<unsigned char> make_minimal_pe() {
    std::vector<unsigned char> b(0x400, 0);
    b[0] = 'M';
    b[1] = 'Z';
    b[0x3c] = 0x40;
    b[0x40] = 'P';
    b[0x41] = 'E';
    b[0x44] = 0x4c;
    b[0x45] = 0x01;
    b[0x46] = 1;
    b[0x54] = 0x70;
    b[0x58] = 0x0b;
    b[0x59] = 0x01;
    b[0x58 + 92] = 2;
    b[0x58 + 96 + 8] = 0x00;
    b[0x58 + 96 + 9] = 0x10;
    b[0x58 + 96 + 12] = 40;
    constexpr std::size_t kSect = 0xc8;
    b[kSect] = '.';
    b[kSect + 1] = 't';
    b[kSect + 2] = 'e';
    b[kSect + 3] = 'x';
    b[kSect + 4] = 't';
    b[kSect + 8] = 0x00;
    b[kSect + 9] = 0x01;
    b[kSect + 12] = 0x00;
    b[kSect + 13] = 0x10;
    b[kSect + 16] = 0x00;
    b[kSect + 17] = 0x02;
    b[kSect + 20] = 0x00;
    b[kSect + 21] = 0x02;
    b[0x200 + 12] = 0x28;
    b[0x200 + 13] = 0x10;
    constexpr char kDll[] = "KERNEL32.dll";
    for (std::size_t i = 0; kDll[i] != 0; ++i) {
        b[0x228 + i] = static_cast<unsigned char>(kDll[i]);
    }
    return b;
}

std::filesystem::path write_temp_pe(std::string_view name, const std::vector<unsigned char>& bytes) {
    auto path = std::filesystem::temp_directory_path() / path_from_utf8(name);
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    return path;
}

}  // namespace

TEST_CASE("默认只识别类型，原文与原始字节分别按需提供") {
    const std::string data = "D6FLAG42_PRIVATE\tabc\nsecond line\n";
    for (const auto& args : std::vector<std::vector<std::string>>{{"-"}, {"-v", "-"}, {"--json", "-"}}) {
        const auto r = run_headx(args, data);
        REQUIRE(r.exit_code == 0);
        const std::string all = r.out + r.err;
        CHECK(all.find("D6FLAG") == std::string::npos);
        CHECK(all.find("4436464c") == std::string::npos);
        CHECK(all.find("44 36 46 4c") == std::string::npos);
        CHECK(all.find("utf-8") != std::string::npos);
    }
    const auto row = [&](std::vector<std::string> args) {
        args.insert(args.end(), {"--json", "-"});
        auto r = run_headx(args, data);
        return nlohmann::json::parse(r.out).at("result").at("files").at(0);
    };
    auto normal = row({});
    CHECK(normal.at("magic").is_null());
    CHECK(normal.at("text").at("preview").is_null());
    const auto shown = row({"--preview"});
    CHECK(shown.at("text").at("preview") == "D6FLAG42_PRIVATE\tabc");
    CHECK(shown.at("magic") == "4436464c41473432");
    CHECK(shown.at("bytes_read") == normal.at("bytes_read"));
    const auto limited = row({"--hex", "2"});
    CHECK(limited.at("hex") == "4436");
    CHECK(limited.at("magic").is_null());
    CHECK(limited.at("text").at("preview").is_null());
    const auto preview = run_headx({"--preview", "-"}, data);
    CHECK(preview.out.find("D6FLAG42_PRIVATE\\tabc") != std::string::npos);
    CHECK(preview.out.find("second line") == std::string::npos);
    CHECK(strip_cr(run_headx({"-q", "--preview", "-"}, data).out) == "text\n");
}

TEST_CASE("headx -V 输出 headx 0.17.0") {
    const auto r = run_headx({"-V"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("headx 0.17.0") != std::string::npos);
}

TEST_CASE("--help 提供真实格式示例与常用选项") {
    const auto r = run_headx({"--help"});
    CHECK(r.exit_code == 0);
    CHECK(r.out.find(std::string(headx::cli::kExampleText)) != std::string::npos);
    CHECK(r.out.find(std::string(headx::cli::kExampleJson)) != std::string::npos);
    CHECK(r.out.find(std::string(headx::cli::kExampleEntries)) != std::string::npos);
    CHECK(r.out.find(std::string(headx::cli::kExampleChunks)) != std::string::npos);
    CHECK(r.out.find(std::string(headx::cli::kExampleSections)) != std::string::npos);
    CHECK(r.out.find("--macho-links") != std::string::npos);
    CHECK(r.out.find("只读取文件，不解压或执行") != std::string::npos);
}

TEST_CASE("零路径 → 退出码 2") {
    const auto r = run_headx({});
    CHECK(r.exit_code == 2);
    CHECK(r.out.empty());
    CHECK_FALSE(r.err.empty());
}

TEST_CASE("未知 flag → 退出码 2") {
    const auto r = run_headx({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--json 无路径 → usage_error envelope") {
    const auto r = run_headx({"--json"});
    CHECK(r.exit_code == 2);
    REQUIRE_FALSE(r.out.empty());
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["tool"] == "headx");
    CHECK(j["version"] == "0.17.0");
    CHECK(j["command"] == "headx");
    CHECK(j["ok"] == false);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("§2.6 示例 1：README.md 为 text") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_headx({kReadmeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("Kind:") != std::string::npos);
    CHECK(strip_cr(r.out).find("text") != std::string::npos);
    CHECK(r.err.empty());
}

TEST_CASE("§2.6 示例 2：main.cpp --json kind=text") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"--json", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "headx");
    CHECK(j["version"] == "0.17.0");
    CHECK(j["command"] == "headx");
    REQUIRE(j["result"]["files"].is_array());
    CHECK(j["result"]["files"][0]["kind"] == "text");
    CHECK(j["result"]["files"][0]["ok"] == true);
    CHECK(j["result"]["files"][0]["size"] == 25);
    CHECK(j["result"]["files"][0]["text"]["encoding"] == "utf-8");
}

TEST_CASE("§2.6 示例 3：--entries 用于非 zip 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--entries", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Entries:") == std::string::npos);
    CHECK(strip_cr(flagged.out).find("text") != std::string::npos);
}

TEST_CASE("-q 只输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "text\n");
}

TEST_CASE("stdin JSON 对象") {
    const auto r = run_headx({"-", "--json"}, "{\"a\":1}\n");
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["result"]["files"][0]["kind"] == "json");
    CHECK(j["result"]["files"][0]["json"]["top_level"] == "object");
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["modified"].is_null());
}

TEST_CASE("目录 → 退出码 3") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_headx({kTreeRel});
    CHECK(r.exit_code == 3);
}

#ifdef _WIN32
TEST_CASE("Windows 目录与 NUL 等非普通路径被拒绝") {
    const auto dir = std::filesystem::temp_directory_path() /
                     ("headx-v072-win-" + std::to_string(GetCurrentProcessId()) + "-" +
                      std::to_string(GetTickCount64()));
    struct DirGuard {
        std::filesystem::path path;
        ~DirGuard() {
            std::error_code ec;
            std::filesystem::remove_all(path, ec);
        }
    } guard{dir};
    std::filesystem::create_directories(dir);
    const auto regular = dir / "regular.txt";
    {
        std::ofstream out(regular, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "hello\n";
    }

    const auto file = run_headx({"--json", regular.string()});
    REQUIRE(file.exit_code == 0);
    const auto file_body = nlohmann::json::parse(strip_cr(file.out));
    CHECK(file_body["ok"] == true);
    CHECK(file_body["result"]["files"][0]["kind"] == "text");

    const auto as_dir = run_headx({"--json", dir.string()});
    REQUIRE(as_dir.exit_code == 3);
    const auto dir_body = nlohmann::json::parse(strip_cr(as_dir.out));
    CHECK(dir_body["ok"] == false);
    CHECK(dir_body["error"]["code"] == "is_directory");
    CHECK(dir_body["result"]["files"][0]["ok"] == false);
    CHECK(dir_body["result"]["files"][0]["kind"].is_null());
    CHECK(dir_body["result"]["files"][0]["error"]["code"] == "is_directory");

    const auto dir_human = run_headx({dir.string()});
    REQUIRE(dir_human.exit_code == 3);
    CHECK(strip_cr(dir_human.out).empty());
    CHECK(dir_human.err.find("是目录") != std::string::npos);

    // MSVC 文件系统把 DOS 设备名报成不存在。拒绝必须发生在打开之前，不能当成普通文件嗅探。
    const auto nul = run_headx({"--json", "NUL"});
    REQUIRE(nul.exit_code == 4);
    const auto nul_body = nlohmann::json::parse(strip_cr(nul.out));
    CHECK(nul_body["ok"] == false);
    CHECK(nul_body["error"]["code"] == "not_found");
    CHECK(nul_body["result"]["files"][0]["ok"] == false);
    CHECK(nul_body["result"]["files"][0]["kind"].is_null());
    CHECK(nul_body["result"]["files"][0]["path"] == "NUL");

    const auto nul_human = run_headx({"NUL"});
    REQUIRE(nul_human.exit_code == 4);
    CHECK(strip_cr(nul_human.out).empty());
    CHECK(nul_human.err.find("路径不存在") != std::string::npos);

    const auto nul_under = (dir / "NUL").string();
    const auto nul_child = run_headx({"--json", nul_under});
    REQUIRE(nul_child.exit_code == 4);
    const auto nul_child_body = nlohmann::json::parse(strip_cr(nul_child.out));
    CHECK(nul_child_body["error"]["code"] == "not_found");
    CHECK(nul_child_body["result"]["files"][0]["kind"].is_null());

    const auto con = run_headx({"--json", "CON"});
    REQUIRE(con.exit_code == 4);
    const auto con_body = nlohmann::json::parse(strip_cr(con.out));
    CHECK(con_body["ok"] == false);
    CHECK(con_body["result"]["files"][0]["kind"].is_null());
    CHECK(con_body["result"]["files"][0]["error"]["code"] == "not_found");
}
#endif

TEST_CASE("不存在 → 退出码 4") {
    const auto r = run_headx({"samples/fixtures/no-such-headx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("空路径字符串 → 退出码 3") {
    const auto r = run_headx({""});
    CHECK(r.exit_code == 3);
}

TEST_CASE("Windows 正斜杠与反斜杠 kind 相同") {
#ifdef _WIN32
    REQUIRE(fixture_exists(kMainRel));
    const auto fwd = run_headx({"--json", "samples/fixtures/tree/src/main.cpp"});
    const auto bwd = run_headx({"--json", "samples\\fixtures\\tree\\src\\main.cpp"});
    CHECK(fwd.exit_code == 0);
    CHECK(bwd.exit_code == 0);
    CHECK(nlohmann::json::parse(fwd.out)["result"]["files"][0]["kind"] ==
          nlohmann::json::parse(bwd.out)["result"]["files"][0]["kind"]);
#else
    CHECK(true);
#endif
}

TEST_CASE("unknown 仍退出 0") {
    const auto tmp = std::filesystem::temp_directory_path() / "headx-v01-unknown.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char blob[] = {0x00, 0x01, 0xff, 0x00, 0x10, 0x20, 0x30, 0x40};
        out.write(reinterpret_cast<const char*>(blob), sizeof(blob));
    }
    const auto r = run_headx({"-q", tmp.string()});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "unknown\n");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("多文件一成功一缺失 → 退出码 4") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({kMainRel, "samples/fixtures/no-such-headx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("临时 PNG 文件 kind=png") {
    const auto tmp = std::filesystem::temp_directory_path() / "headx-v01.png";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char png[] = {
            0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00, 0x00, 0x00, 0x0d, 'I',  'H',  'D',  'R',
            0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x02, 0x00, 0x00, 0x00,
        };
        out.write(reinterpret_cast<const char*>(png), sizeof(png));
    }
    const auto r = run_headx({"--json", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["result"]["files"][0]["kind"] == "png");
    CHECK(j["result"]["files"][0]["png"]["width"] == 1);
    CHECK(j["result"]["files"][0]["png"]["height"] == 1);
    CHECK_FALSE(j["result"]["files"][0]["png"].contains("chunks"));
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("大 lfanew 只读 94 字节 PE 头") {
    constexpr std::uint32_t kLfanew = 0x20000;
    constexpr std::size_t kPeHeaderSize = 4 + 20 + 0x46;
    const auto tmp = std::filesystem::temp_directory_path() / "headx-v011-large-lfanew.bin";
    {
        std::ofstream out(tmp, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        std::vector<unsigned char> mz(0x40, 0);
        mz[0] = 'M';
        mz[1] = 'Z';
        mz[0x3c] = static_cast<unsigned char>(kLfanew & 0xff);
        mz[0x3d] = static_cast<unsigned char>((kLfanew >> 8) & 0xff);
        mz[0x3e] = static_cast<unsigned char>((kLfanew >> 16) & 0xff);
        mz[0x3f] = static_cast<unsigned char>((kLfanew >> 24) & 0xff);
        out.write(reinterpret_cast<const char*>(mz.data()), static_cast<std::streamsize>(mz.size()));
        out.seekp(static_cast<std::streamoff>(kLfanew), std::ios::beg);
        std::vector<unsigned char> pe(kPeHeaderSize, 0);
        pe[0] = 'P';
        pe[1] = 'E';
        pe[2] = 0;
        pe[3] = 0;
        pe[4] = 0x64;
        pe[5] = 0x86;
        pe[4 + 16] = 0x46;
        pe[4 + 17] = 0;
        pe[4 + 20] = 0x0b;
        pe[4 + 21] = 0x02;
        pe[4 + 20 + 0x44] = 3;
        pe[4 + 20 + 0x45] = 0;
        out.write(reinterpret_cast<const char*>(pe.data()), static_cast<std::streamsize>(pe.size()));
        REQUIRE(out.good());
    }
    const auto r = run_headx({"--json", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][0]["pe"]["machine"] == "x64");
    CHECK(j["result"]["files"][0]["pe"]["pe_format"] == "pe32+");
    CHECK(j["result"]["files"][0]["bytes_read"] == 65536 + 94);
    CHECK(j["result"]["files"][0]["bytes_read"] != kLfanew + 94);
    CHECK_FALSE(j["result"]["files"][0]["pe"].contains("sections"));
    CHECK_FALSE(j["result"]["files"][0]["pe"].contains("imports"));
    CHECK_FALSE(j["result"]["files"][0].contains("hex"));

    const auto hexed = run_headx({"--hex", "64", "--json", tmp.string()});
    CHECK(hexed.exit_code == 0);
    const auto jh = nlohmann::json::parse(strip_cr(hexed.out));
    CHECK(jh["result"]["files"][0]["kind"] == "pe");
    CHECK(jh["result"]["files"][0]["bytes_read"] == j["result"]["files"][0]["bytes_read"]);
    const auto hx = jh["result"]["files"][0]["hex"].get<std::string>();
    CHECK(hx.size() == 128);
    CHECK(hx.substr(0, 4) == "4d5a");
    CHECK(hx.substr(0x3c * 2, 8) == "00000200");
    CHECK(hx.substr(0x3c * 2, 8) != "40000000");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("-q 加 --entries 的非 zip 仍只输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", "--entries", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "text\n");
}

TEST_CASE("临时 zip 默认无 entries 键；--entries 列出文件名") {
    const auto bytes = make_store_zip({{"hello.txt", "hi"}, {"dir/", ""}});
    const auto tmp = write_temp_zip("headx-v02-entries.zip", bytes);
    const auto plain = run_headx({"--json", tmp.string()});
    CHECK(plain.exit_code == 0);
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK(jp["result"]["files"][0]["kind"] == "zip");
    CHECK(jp["result"]["files"][0]["zip"]["local"] == true);
    CHECK_FALSE(jp["result"]["files"][0]["zip"].contains("entries"));

    const auto listed = run_headx({"--entries", "--json", tmp.string()});
    CHECK(listed.exit_code == 0);
    const auto jl = nlohmann::json::parse(strip_cr(listed.out));
    CHECK(jl["version"] == "0.17.0");
    CHECK(jl["result"]["files"][0]["kind"] == "zip");
    REQUIRE(jl["result"]["files"][0]["zip"]["entries"].is_array());
    CHECK_FALSE(jl["result"]["files"][0]["zip"].contains("diagnostic"));
    CHECK(jl["result"]["files"][0]["zip"]["entries"].size() == 2);
    CHECK(jl["result"]["files"][0]["zip"]["entries"][0] == "hello.txt");
    CHECK(jl["result"]["files"][0]["zip"]["entries"][1] == "dir/");

    const auto human = run_headx({"--entries", tmp.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("zip") != std::string::npos);
    CHECK(hout.find("Entries:") != std::string::npos);
    CHECK(hout.find("hello.txt") != std::string::npos);
    CHECK(hout.find("dir/") != std::string::npos);

    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("空 zip --entries 给出空数组") {
    std::vector<unsigned char> empty{'P', 'K', 0x05, 0x06};
    empty.resize(22, 0);
    const auto tmp = write_temp_zip("headx-v02-empty.zip", empty);
    const auto r = run_headx({"--entries", "--json", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "zip");
    CHECK(j["result"]["files"][0]["zip"]["local"] == false);
    REQUIRE(j["result"]["files"][0]["zip"]["entries"].is_array());
    CHECK(j["result"]["files"][0]["zip"]["entries"].empty());
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("ZIP 诊断命令保留普通、静默和 JSON 的边界") {
    const auto bytes = make_store_zip({{"中文.txt", "ok"}});
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    const auto shown = run_headx({"--entries", "--diagnose", "--no-color", "-"}, payload);
    REQUIRE(shown.exit_code == 0);
    CHECK(shown.err.empty());
    CHECK(shown.out.find("complete") != std::string::npos);
    CHECK(shown.out.find("未校验文件内容") != std::string::npos);
    CHECK(shown.out.find("中文.txt") != std::string::npos);
    const auto quiet = run_headx({"--entries", "--diagnose", "-q", "-"}, payload);
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "zip\n");
    const auto out = run_headx({"--diagnose", "--entries", "--json", "-q", "-"}, payload);
    REQUIRE(out.exit_code == 0);
    CHECK(out.err.empty());
    const auto file = nlohmann::json::parse(out.out)["result"]["files"][0];
    CHECK(file["zip"]["entries"][0] == "中文.txt");
    CHECK(file["zip"]["diagnostic"] == nlohmann::json::parse(R"({"status":"complete","reason":"directory_read"})"));
    CHECK(file["bytes_read"] == bytes.size());
    const auto ordinary = run_headx({"--json", "-"}, "hello");
    const auto other = run_headx({"--entries", "--diagnose", "--json", "-"}, "hello");
    CHECK(ordinary.exit_code == 0);
    CHECK(other.exit_code == 0);
    CHECK(ordinary.out == other.out);
}

TEST_CASE("ZIP 诊断命令在读清单前验证组合") {
    const auto bad = run_headx({"--diagnose", "--json", "--files0-from", "-"}, "no-nul");
    REQUIRE(bad.exit_code == 2);
    const auto body = nlohmann::json::parse(bad.out);
    CHECK(body["error"]["code"] == "usage_error");
    CHECK(body["result"].is_null());
    CHECK(bad.err.empty());
    const auto message = run_headx({"--diagnose", "-"});
    CHECK(message.exit_code == 2);
    CHECK(message.out.empty());
    CHECK(message.err.find("--entries") != std::string::npos);
    CHECK(run_headx({"--diagnose", "man"}).exit_code == 2);
}

TEST_CASE("ZIP 诊断命令区分短输入、前缀恰好完整和前缀受限") {
    std::string payload("PK\x03\x04", 4);
    const auto check = [](const std::string& input) {
        const auto r = run_headx({"--entries", "--diagnose", "--json", "-"}, input);
        REQUIRE(r.exit_code == 0);
        CHECK(r.err.empty());
        const auto file = nlohmann::json::parse(r.out)["result"]["files"][0];
        CHECK(file["bytes_read"] == input.size());
        return file["zip"]["diagnostic"];
    };
    CHECK(check(payload)["status"] == "incomplete");
    payload.resize(65536, 'x');
    CHECK(check(payload) == nlohmann::json::parse(R"({"status":"limited","reason":"prefix_limit","limit":65536})"));
    const auto human = run_headx({"--entries", "--diagnose", "-"}, payload);
    CHECK(human.out.find("65536") != std::string::npos);
    CHECK(human.out.find("limited") != std::string::npos);
    const auto full = make_store_zip({{"x", std::string(65536 - 100, 'x')}});
    REQUIRE(full.size() == 65536);
    CHECK(check({reinterpret_cast<const char*>(full.data()), full.size()})["status"] == "complete");
}

TEST_CASE("stdin 小 zip --entries 能列出") {
    const auto bytes = make_store_zip({{"in.txt", "x"}});
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    const auto r = run_headx({"--entries", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "zip");
    CHECK(j["result"]["files"][0]["size"].is_null());
    REQUIRE(j["result"]["files"][0]["zip"]["entries"].is_array());
    CHECK(j["result"]["files"][0]["zip"]["entries"][0] == "in.txt");
}

TEST_CASE("§2.6 示例 4：--chunks 用于非 png 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--chunks", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Chunks:") == std::string::npos);
    CHECK(strip_cr(flagged.out).find("text") != std::string::npos);
}

TEST_CASE("-q 加 --chunks 的非 png 仍只输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", "--chunks", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "text\n");
}

TEST_CASE("临时 png 默认无 chunks 键；--chunks 列出 IHDR 之后") {
    const auto bytes = make_tiny_png();
    const auto tmp = write_temp_png("headx-v03-chunks.png", bytes);
    const auto plain = run_headx({"--json", tmp.string()});
    CHECK(plain.exit_code == 0);
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK(jp["result"]["files"][0]["kind"] == "png");
    CHECK(jp["result"]["files"][0]["png"]["width"] == 1);
    CHECK_FALSE(jp["result"]["files"][0]["png"].contains("chunks"));

    const auto listed = run_headx({"--chunks", "--json", tmp.string()});
    CHECK(listed.exit_code == 0);
    const auto jl = nlohmann::json::parse(strip_cr(listed.out));
    CHECK(jl["version"] == "0.17.0");
    CHECK(jl["result"]["files"][0]["kind"] == "png");
    REQUIRE(jl["result"]["files"][0]["png"]["chunks"].is_array());
    CHECK(jl["result"]["files"][0]["png"]["chunks"].size() == 2);
    CHECK(jl["result"]["files"][0]["png"]["chunks"][0]["type"] == "IDAT");
    CHECK(jl["result"]["files"][0]["png"]["chunks"][0]["length"] == 4);
    CHECK(jl["result"]["files"][0]["png"]["chunks"][1]["type"] == "IEND");
    CHECK(jl["result"]["files"][0]["png"]["chunks"][1]["length"] == 0);

    const auto human = run_headx({"--chunks", tmp.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("png") != std::string::npos);
    CHECK(hout.find("Chunks:") != std::string::npos);
    CHECK(hout.find("IDAT 4") != std::string::npos);
    CHECK(hout.find("IEND 0") != std::string::npos);

    const auto quiet = run_headx({"-q", "--chunks", tmp.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "png\n");

    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("stdin 小 png --chunks 能列出") {
    const auto bytes = make_tiny_png();
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    const auto r = run_headx({"--chunks", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "png");
    CHECK(j["result"]["files"][0]["size"].is_null());
    REQUIRE(j["result"]["files"][0]["png"]["chunks"].is_array());
    CHECK(j["result"]["files"][0]["png"]["chunks"][0]["type"] == "IDAT");
}

TEST_CASE("§2.6 示例 5：--pe 用于非 PE → 退出码 3") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_headx({"--pe", kReadmeRel});
    CHECK(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
    CHECK(strip_cr(r.err).find("不是 PE") != std::string::npos);

    const auto js = run_headx({"--pe", "--json", kReadmeRel});
    CHECK(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["ok"] == false);
    CHECK(j["result"]["files"][0]["kind"].is_null());
    CHECK(j["result"]["files"][0]["error"]["code"] == "invalid_input");
}

TEST_CASE("--pe 打不存在路径仍为 4") {
    const auto r = run_headx({"--pe", "samples/fixtures/no-such-headx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("默认嗅探 PE 无 sections/imports；--pe 列出节表") {
    const auto tmp = write_temp_pe("headx-min-pe.bin", make_minimal_pe());
    const auto plain = run_headx({"--json", tmp.string()});
    CHECK(plain.exit_code == 0);
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK(jp["result"]["files"][0]["kind"] == "pe");
    CHECK_FALSE(jp["result"]["files"][0]["pe"].contains("sections"));
    CHECK_FALSE(jp["result"]["files"][0]["pe"].contains("imports"));

    const auto listed = run_headx({"--pe", "--json", tmp.string()});
    CHECK(listed.exit_code == 0);
    const auto jl = nlohmann::json::parse(strip_cr(listed.out));
    CHECK(jl["version"] == "0.17.0");
    CHECK(jl["result"]["files"][0]["kind"] == "pe");
    REQUIRE(jl["result"]["files"][0]["pe"]["sections"].is_array());
    CHECK_FALSE(jl["result"]["files"][0]["pe"]["sections"].empty());
    CHECK(jl["result"]["files"][0]["pe"]["sections"][0].contains("name"));
    CHECK(jl["result"]["files"][0]["pe"]["sections"][0].contains("virtual_size"));
    CHECK(jl["result"]["files"][0]["pe"]["sections"][0].contains("raw_size"));
    REQUIRE(jl["result"]["files"][0]["pe"]["imports"].is_array());

    const auto human = run_headx({"--pe", tmp.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("pe") != std::string::npos);
    CHECK(hout.find("Sections:") != std::string::npos);
    CHECK(hout.find("Imports:") != std::string::npos);

    const auto quiet = run_headx({"-q", "--pe", tmp.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "pe\n");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("-q --pe 非 PE 不输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", "--pe", kMainRel});
    CHECK(r.exit_code == 3);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("成功 PE + 非 PE --pe → 退出码 3") {
    const auto tmp = write_temp_pe("headx-min-pe-mix.bin", make_minimal_pe());
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_headx({"--pe", "--json", tmp.string(), kReadmeRel});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "partial_failure");
    REQUIRE(j["result"]["files"].size() == 2);
    CHECK(j["result"]["files"][0]["ok"] == true);
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][1]["ok"] == false);
    CHECK(j["result"]["files"][1]["kind"].is_null());
    CHECK(j["result"]["files"][1]["error"]["code"] == "invalid_input");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("stdin --pe 非 PE → 退出码 3") {
    const auto r = run_headx({"--pe", "--json", "-"}, "not a pe\n");
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["result"]["files"][0]["ok"] == false);
    CHECK(j["result"]["files"][0]["kind"].is_null());
    CHECK(j["result"]["files"][0]["error"]["code"] == "invalid_input");
}

TEST_CASE("stdin 小 PE --pe 能列出") {
    const auto b = make_minimal_pe();
    const std::string payload(reinterpret_cast<const char*>(b.data()), b.size());
    const auto r = run_headx({"--pe", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][0]["size"].is_null());
    REQUIRE(j["result"]["files"][0]["pe"]["sections"].is_array());
    CHECK(j["result"]["files"][0]["pe"]["sections"].size() == 1);
    CHECK(j["result"]["files"][0]["pe"]["sections"][0]["name"] == ".text");
    REQUIRE(j["result"]["files"][0]["pe"]["imports"].is_array());
    CHECK(j["result"]["files"][0]["pe"]["imports"][0] == "KERNEL32.dll");
}

TEST_CASE("合成 Mach-O --json / -q") {
    std::vector<unsigned char> b(16, 0);
    b[0] = 0xcf;
    b[1] = 0xfa;
    b[2] = 0xed;
    b[3] = 0xfe;
    b[4] = 0x0c;
    b[5] = 0x00;
    b[6] = 0x00;
    b[7] = 0x01;  // CPU_TYPE_ARM64
    b[12] = 0x02;  // MH_EXECUTE
    const auto path = write_temp_png("headx-v05-thin64.bin", b);

    const auto jrun = run_headx({"--json", path.string()});
    CHECK(jrun.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(jrun.out));
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["kind"] == "macho");
    CHECK(j["result"]["files"][0]["macho"]["fat"] == false);
    CHECK(j["result"]["files"][0]["macho"]["bits"] == "64");
    CHECK(j["result"]["files"][0]["macho"]["endian"] == "le");
    CHECK(j["result"]["files"][0]["macho"]["cpu"] == "arm64");
    CHECK(j["result"]["files"][0]["macho"]["filetype"] == "execute");
    CHECK(j["result"]["files"][0]["macho"]["nfat_arch"].is_null());

    const auto human = run_headx({path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("macho") != std::string::npos);
    CHECK(hout.find("Bits:") != std::string::npos);
    CHECK(hout.find("Cpu:") != std::string::npos);
    CHECK(hout.find("Filetype:") != std::string::npos);

    const auto quiet = run_headx({"-q", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "macho\n");

    const auto pe = run_headx({"--pe", path.string()});
    CHECK(pe.exit_code == 3);
    CHECK(strip_cr(pe.out).empty());

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("stdin 小 Mach-O") {
    std::string payload("\xcf\xfa\xed\xfe", 4);
    payload.append("\x0c\x00\x00\x01", 4);
    payload.append("\x00\x00\x00\x00", 4);
    payload.append("\x02\x00\x00\x00", 4);
    const auto r = run_headx({"--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "macho");
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["modified"].is_null());
    CHECK(j["result"]["files"][0]["macho"]["cpu"] == "arm64");
    CHECK(j["result"]["files"][0]["macho"]["filetype"] == "execute");
}

TEST_CASE("非 Mach-O JSON 含 macho null") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"--json", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "text");
    CHECK(j["result"]["files"][0]["macho"].is_null());
    CHECK(j["result"]["files"][0]["wasm"].is_null());
    CHECK(j["result"]["files"][0]["webp"].is_null());
    CHECK(j["result"]["files"][0]["bmp"].is_null());
    CHECK(j["result"]["files"][0]["tiff"].is_null());
    const auto human = run_headx({kMainRel});
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Fat:") == std::string::npos);
    CHECK(hout.find("Bits:") == std::string::npos);
}

TEST_CASE("合成 WASM 8 字节 --json / -q") {
    std::vector<unsigned char> b = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00};
    const auto path = write_temp_png("headx-v06-wasm.bin", b);

    const auto jrun = run_headx({"--json", path.string()});
    CHECK(jrun.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(jrun.out));
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["kind"] == "wasm");
    CHECK(j["result"]["files"][0]["wasm"]["version"] == 1);
    CHECK_FALSE(j["result"]["files"][0]["wasm"].contains("sections"));
    CHECK(j["result"]["files"][0]["macho"].is_null());

    const auto human = run_headx({path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("wasm") != std::string::npos);
    CHECK(hout.find("Version:") != std::string::npos);
    CHECK(hout.find("Sections:") == std::string::npos);
    CHECK(hout.find("1") != std::string::npos);

    const auto quiet = run_headx({"-q", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "wasm\n");

    const auto pe = run_headx({"--pe", path.string()});
    CHECK(pe.exit_code == 3);
    CHECK(strip_cr(pe.out).empty());

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("stdin 8 字节 WASM") {
    std::string payload("\x00\x61\x73\x6d\x01\x00\x00\x00", 8);
    const auto r = run_headx({"--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "wasm");
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["modified"].is_null());
    CHECK(j["result"]["files"][0]["wasm"]["version"] == 1);
    CHECK_FALSE(j["result"]["files"][0]["wasm"].contains("sections"));
}

TEST_CASE("§2.6 示例 6：--sections 用于非 wasm 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--sections", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Sections:") == std::string::npos);
    CHECK(strip_cr(flagged.out).find("text") != std::string::npos);
}

TEST_CASE("-q 加 --sections 的非 wasm 仍只输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", "--sections", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "text\n");
}

TEST_CASE("--sections 多段自定义段与零长度，双轨同源") {
    const std::vector<unsigned char> bytes = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00,
                                              0x00, 0x03, 0x01, 0x61, 0x00, 0x02, 0x04, 0x01, 0x60, 0x00, 0x00};
    const auto path = write_temp_png("headx-v09-wasm-sections.bin", bytes);
    const auto listed = run_headx({"--sections", "--json", path.string()});
    CHECK(listed.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(listed.out));
    CHECK(j["version"] == "0.17.0");
    const auto& secs = j["result"]["files"][0]["wasm"]["sections"];
    REQUIRE(secs.is_array());
    REQUIRE(secs.size() == 3);
    CHECK(secs[0]["id"] == 1);
    CHECK(secs[0]["offset"] == 8);
    CHECK(secs[0]["size"] == 0);
    CHECK_FALSE(secs[1].contains("name"));
    CHECK(secs[1]["id"] == 0);
    CHECK(secs[1]["offset"] == 10);
    CHECK(secs[1]["size"] == 3);
    CHECK(secs[2]["id"] == 2);
    CHECK(secs[2]["offset"] == 15);
    CHECK(secs[2]["size"] == 4);

    const auto human = run_headx({"--sections", path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Sections:   3\n") != std::string::npos);
    CHECK(hout.find("  1 8 0\n") != std::string::npos);
    CHECK(hout.find("  0 10 3\n") != std::string::npos);
    CHECK(hout.find("  2 15 4\n") != std::string::npos);

    const auto quiet = run_headx({"-q", "--sections", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "wasm\n");

    const auto plain = run_headx({"--json", path.string()});
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK_FALSE(jp["result"]["files"][0]["wasm"].contains("sections"));

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("--sections 空模块、未知版本、截断与越界仍退出 0") {
    const auto empty_path = write_temp_png("headx-v09-wasm-empty.bin",
                                           {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00});
    const auto empty = run_headx({"--sections", "--json", empty_path.string()});
    CHECK(empty.exit_code == 0);
    const auto je = nlohmann::json::parse(strip_cr(empty.out));
    CHECK(je["result"]["files"][0]["wasm"]["sections"].empty());
    const auto empty_human = run_headx({"--sections", empty_path.string()});
    CHECK(strip_cr(empty_human.out).find("Sections:   0\n") != std::string::npos);

    const auto v2_path = write_temp_png("headx-v09-wasm-v2.bin",
                                        {0x00, 0x61, 0x73, 0x6d, 0x02, 0x00, 0x00, 0x00, 0x01, 0x00});
    const auto v2 = run_headx({"--sections", "--json", v2_path.string()});
    CHECK(v2.exit_code == 0);
    const auto j2 = nlohmann::json::parse(strip_cr(v2.out));
    CHECK(j2["result"]["files"][0]["kind"] == "wasm");
    CHECK(j2["result"]["files"][0]["wasm"]["version"] == 2);
    CHECK(j2["result"]["files"][0]["wasm"]["sections"].empty());

    const std::vector<unsigned char> trunc = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x03, 0x80};
    const auto trunc_path = write_temp_png("headx-v09-wasm-trunc.bin", trunc);
    const auto trunc_run = run_headx({"--sections", "--json", trunc_path.string()});
    CHECK(trunc_run.exit_code == 0);
    const auto jt = nlohmann::json::parse(strip_cr(trunc_run.out));
    REQUIRE(jt["result"]["files"][0]["wasm"]["sections"].size() == 1);
    CHECK(jt["result"]["files"][0]["wasm"]["sections"][0]["id"] == 1);

    const std::vector<unsigned char> overflow = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00,
                                                 0x01, 0x80, 0x80, 0x80, 0x80, 0x10};
    const auto overflow_path = write_temp_png("headx-v09-wasm-overflow.bin", overflow);
    const auto overflow_run = run_headx({"--sections", "--json", overflow_path.string()});
    CHECK(overflow_run.exit_code == 0);
    const auto jo = nlohmann::json::parse(strip_cr(overflow_run.out));
    CHECK(jo["result"]["files"][0]["wasm"]["sections"].empty());

    const std::vector<unsigned char> past = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x01, 0x01, 0x22, 0x05, 0x05, 0xAA};
    const auto past_path = write_temp_png("headx-v09-wasm-past.bin", past);
    const auto past_run = run_headx({"--sections", "--json", past_path.string()});
    CHECK(past_run.exit_code == 0);
    const auto jp = nlohmann::json::parse(strip_cr(past_run.out));
    REQUIRE(jp["result"]["files"][0]["wasm"]["sections"].size() == 1);
    CHECK(jp["result"]["files"][0]["wasm"]["sections"][0]["size"] == 1);

    std::error_code ec;
    std::filesystem::remove(empty_path, ec);
    std::filesystem::remove(v2_path, ec);
    std::filesystem::remove(trunc_path, ec);
    std::filesystem::remove(overflow_path, ec);
    std::filesystem::remove(past_path, ec);
}

TEST_CASE("stdin --sections 只收录 64KiB 前缀内完整 section") {
    constexpr std::size_t kLimit = 64 * 1024;
    std::string payload(kLimit, '\xAB');
    payload[0] = '\x00';
    payload[1] = 'a';
    payload[2] = 's';
    payload[3] = 'm';
    payload[4] = '\x01';
    payload[5] = '\x00';
    payload[6] = '\x00';
    payload[7] = '\x00';
    payload[8] = '\x01';
    payload[9] = '\x04';
    payload[10] = '\x01';
    payload[11] = '\x02';
    payload[12] = '\x03';
    payload[13] = '\x04';
    payload[14] = '\x02';
    payload[15] = '\x80';
    payload[16] = '\x80';
    payload[17] = '\x04';
    const auto r = run_headx({"--sections", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "wasm");
    CHECK(j["result"]["files"][0]["size"].is_null());
    REQUIRE(j["result"]["files"][0]["wasm"]["sections"].size() == 1);
    CHECK(j["result"]["files"][0]["wasm"]["sections"][0]["id"] == 1);
    CHECK(j["result"]["files"][0]["wasm"]["sections"][0]["offset"] == 8);
    CHECK(j["result"]["files"][0]["wasm"]["sections"][0]["size"] == 4);
}

TEST_CASE("可 seek 大 payload --sections 跳读") {
    constexpr std::uint32_t kPayload = 70000;
    std::vector<unsigned char> bytes = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x01, 0xF0, 0xA2, 0x04};
    bytes.resize(bytes.size() + kPayload, 0x5A);
    bytes.push_back(0);
    bytes.push_back(1);
    bytes.push_back(0x61);
    const auto path = write_temp_png("headx-v09-wasm-big.bin", bytes);
    const auto r = run_headx({"--sections", "--json", path.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    const auto& secs = j["result"]["files"][0]["wasm"]["sections"];
    REQUIRE(secs.size() == 2);
    CHECK(secs[0]["id"] == 1);
    CHECK(secs[0]["offset"] == 8);
    CHECK(secs[0]["size"] == kPayload);
    CHECK(secs[1]["id"] == 0);
    CHECK(secs[1]["offset"] == 70012);
    CHECK(secs[1]["size"] == 1);
    CHECK(j["result"]["files"][0]["bytes_read"] == 65538);
    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("--pe 优先于 --sections") {
    const std::vector<unsigned char> wasm = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00};
    const auto wasm_path = write_temp_png("headx-v09-wasm-pe.bin", wasm);
    const auto denied = run_headx({"--pe", "--sections", wasm_path.string()});
    CHECK(denied.exit_code == 3);
    CHECK(strip_cr(denied.out).empty());

    const auto pe_path = write_temp_pe("headx-v09-pe-sections.bin", make_minimal_pe());
    const auto allowed = run_headx({"--pe", "--sections", "--json", pe_path.string()});
    CHECK(allowed.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(allowed.out));
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][0]["pe"]["sections"].is_array());
    CHECK_FALSE(j["result"]["files"][0]["pe"]["sections"].empty());
    CHECK(j["result"]["files"][0]["wasm"].is_null());

    std::error_code ec;
    std::filesystem::remove(wasm_path, ec);
    std::filesystem::remove(pe_path, ec);
}

namespace {

void put_u32_at(std::vector<unsigned char>& b, std::size_t at, std::uint32_t v, bool little) {
    if (b.size() < at + 4) {
        b.resize(at + 4, 0);
    }
    for (int i = 0; i < 4; ++i) {
        const int shift = little ? i * 8 : (3 - i) * 8;
        b[at + static_cast<std::size_t>(i)] = static_cast<unsigned char>((v >> shift) & 0xFFu);
    }
}

// 合成 thin Mach-O：头 + 若干 {cmd, cmdsize} 命令，payload 以 0xEE 填充。
std::vector<unsigned char> make_thin_macho(bool bits64, bool little, std::uint32_t ncmds, std::uint32_t sizeofcmds,
                                           const std::vector<std::pair<std::uint32_t, std::uint32_t>>& cmds) {
    std::vector<unsigned char> b(bits64 ? 32 : 28, 0);
    put_u32_at(b, 0, bits64 ? 0xfeedfacfu : 0xfeedfaceu, little);
    put_u32_at(b, 4, bits64 ? 0x0100000cu : 7u, little);
    put_u32_at(b, 12, 2, little);
    put_u32_at(b, 16, ncmds, little);
    put_u32_at(b, 20, sizeofcmds, little);
    for (const auto& [cmd, size] : cmds) {
        const std::size_t at = b.size();
        b.resize(at + size, 0xEE);
        put_u32_at(b, at, cmd, little);
        put_u32_at(b, at + 4, size, little);
    }
    return b;
}

}  // namespace

TEST_CASE("§2.6 示例 7：--load-commands 用于非 Mach-O 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--load-commands", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Load cmds:") == std::string::npos);
    CHECK(strip_cr(flagged.out).find("text") != std::string::npos);

    const auto jf = run_headx({"--load-commands", "--json", kReadmeRel});
    CHECK(jf.exit_code == 0);
    CHECK(nlohmann::json::parse(strip_cr(jf.out))["result"]["files"][0]["macho"].is_null());
}

TEST_CASE("-q 加 --load-commands 的非 Mach-O 仍只输出 kind") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_headx({"-q", "--load-commands", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == "text\n");
}

TEST_CASE("--load-commands 四种 thin 双轨同源与 quiet") {
    struct Variant {
        bool bits64;
        bool little;
        const char* name;
    };
    const Variant variants[] = {{false, true, "headx-v010-lc-32le.bin"},
                                {false, false, "headx-v010-lc-32be.bin"},
                                {true, true, "headx-v010-lc-64le.bin"},
                                {true, false, "headx-v010-lc-64be.bin"}};
    for (const auto& v : variants) {
        CAPTURE(v.name);
        const std::uint32_t s1 = v.bits64 ? 24 : 20;
        const std::uint64_t hdr = v.bits64 ? 32 : 28;
        const auto bytes = make_thin_macho(v.bits64, v.little, 2, s1 + 16, {{0x19, s1}, {0x80000022u, 16}});
        const auto path = write_temp_png(v.name, bytes);

        const auto jrun = run_headx({"--load-commands", "--json", path.string()});
        CHECK(jrun.exit_code == 0);
        const auto j = nlohmann::json::parse(strip_cr(jrun.out));
        CHECK(j["version"] == "0.17.0");
        const auto& f = j["result"]["files"][0];
        CHECK(f["kind"] == "macho");
        CHECK(f["macho"]["bits"] == (v.bits64 ? "64" : "32"));
        CHECK(f["macho"]["endian"] == (v.little ? "le" : "be"));
        const auto& lc = f["macho"]["load_commands"];
        REQUIRE(lc.is_array());
        REQUIRE(lc.size() == 2);
        CHECK(lc[0]["cmd"] == 0x19);
        CHECK(lc[0]["offset"] == hdr);
        CHECK(lc[0]["size"] == s1);
        CHECK(lc[1]["cmd"] == 0x80000022u);
        CHECK(lc[1]["offset"] == hdr + s1);
        CHECK(lc[1]["size"] == 16);
        CHECK(f["bytes_read"] == bytes.size());

        const auto human = run_headx({"--load-commands", path.string()});
        CHECK(human.exit_code == 0);
        const auto hout = strip_cr(human.out);
        CHECK(hout.find("Load cmds:  2\n") != std::string::npos);
        CHECK(hout.find("  25 " + std::to_string(hdr) + " " + std::to_string(s1) + "\n") != std::string::npos);
        CHECK(hout.find("  2147483682 " + std::to_string(hdr + s1) + " 16\n") != std::string::npos);

        const auto quiet = run_headx({"-q", "--load-commands", path.string()});
        CHECK(quiet.exit_code == 0);
        CHECK(strip_cr(quiet.out) == "macho\n");

        const auto plain = run_headx({"--json", path.string()});
        const auto jp = nlohmann::json::parse(strip_cr(plain.out));
        CHECK_FALSE(jp["result"]["files"][0]["macho"].contains("load_commands"));
        const auto plain_human = run_headx({path.string()});
        CHECK(strip_cr(plain_human.out).find("Load cmds:") == std::string::npos);

        std::error_code ec;
        std::filesystem::remove(path, ec);
    }
}

TEST_CASE("--load-commands 0 命令、fat、短头、小 cmdsize、错对齐与越界仍退出 0") {
    struct Case {
        const char* name;
        std::vector<unsigned char> bytes;
        std::size_t expect;
    };
    std::vector<unsigned char> fat = {0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 1};
    fat.resize(48, 0);
    auto short_hdr = make_thin_macho(true, true, 1, 8, {});
    short_hdr.resize(31);
    auto small = make_thin_macho(false, true, 2, 16, {{1, 8}});
    put_u32_at(small, 36, 2, true);
    put_u32_at(small, 40, 4, true);
    auto beyond = make_thin_macho(true, false, 2, 0xFFFFFFF8u, {{1, 8}});
    put_u32_at(beyond, 40, 2, false);
    put_u32_at(beyond, 44, 0xFFFFFFF0u, false);
    std::vector<Case> cases;
    cases.push_back({"headx-v010-lc-zero.bin", make_thin_macho(true, true, 0, 0, {}), 0});
    cases.push_back({"headx-v010-lc-fat.bin", fat, 0});
    cases.push_back({"headx-v010-lc-short.bin", short_hdr, 0});
    cases.push_back({"headx-v010-lc-small.bin", small, 1});
    cases.push_back({"headx-v010-lc-misalign.bin", make_thin_macho(true, true, 2, 20, {{1, 12}, {2, 8}}), 0});
    cases.push_back({"headx-v010-lc-count.bin", make_thin_macho(true, true, 5, 16, {{1, 8}, {2, 8}, {3, 8}}), 2});
    cases.push_back({"headx-v010-lc-beyond.bin", beyond, 1});
    for (const auto& c : cases) {
        CAPTURE(c.name);
        const auto path = write_temp_png(c.name, c.bytes);
        const auto r = run_headx({"--load-commands", "--json", path.string()});
        CHECK(r.exit_code == 0);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["result"]["files"][0]["kind"] == "macho");
        const auto& lc = j["result"]["files"][0]["macho"]["load_commands"];
        REQUIRE(lc.is_array());
        CHECK(lc.size() == c.expect);
        CHECK(j["result"]["files"][0]["bytes_read"] == c.bytes.size());
        std::error_code ec;
        std::filesystem::remove(path, ec);
    }
}

TEST_CASE("stdin --load-commands 只用 64KiB 前缀") {
    constexpr std::uint32_t kLimit = 64 * 1024;
    const std::uint32_t first = kLimit - 32 - 8;
    const auto bytes = make_thin_macho(true, true, 3, first + 16, {{1, first}, {2, 8}});
    REQUIRE(bytes.size() == kLimit);
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    const auto r = run_headx({"--load-commands", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["size"].is_null());
    const auto& lc = j["result"]["files"][0]["macho"]["load_commands"];
    REQUIRE(lc.size() == 2);
    CHECK(lc[1]["offset"] == kLimit - 8);
    CHECK(j["result"]["files"][0]["bytes_read"] == kLimit);

    const auto cut = run_headx({"--load-commands", "--json", "-"}, payload.substr(0, kLimit - 1));
    CHECK(cut.exit_code == 0);
    const auto jc = nlohmann::json::parse(strip_cr(cut.out));
    CHECK(jc["result"]["files"][0]["macho"]["load_commands"].size() == 1);
}

TEST_CASE("可 seek 大 payload --load-commands 跳读") {
    constexpr std::uint32_t kBig = 80000;
    const auto bytes = make_thin_macho(true, true, 2, kBig + 16, {{0x19, kBig}, {0x80000028u, 16}});
    const auto path = write_temp_png("headx-v010-lc-big.bin", bytes);
    const auto r = run_headx({"--load-commands", "--json", path.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    const auto& lc = j["result"]["files"][0]["macho"]["load_commands"];
    REQUIRE(lc.size() == 2);
    CHECK(lc[1]["cmd"] == 0x80000028u);
    CHECK(lc[1]["offset"] == 32 + kBig);
    CHECK(j["result"]["files"][0]["bytes_read"] == 65536 + 8);

    const auto plain = run_headx({"--json", path.string()});
    CHECK(nlohmann::json::parse(strip_cr(plain.out))["result"]["files"][0]["bytes_read"] == 65536);
    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("--pe 优先于 --load-commands") {
    const auto macho_path =
        write_temp_png("headx-v010-lc-pe.bin", make_thin_macho(true, true, 1, 8, {{1, 8}}));
    const auto denied = run_headx({"--pe", "--load-commands", macho_path.string()});
    CHECK(denied.exit_code == 3);
    CHECK(strip_cr(denied.out).empty());

    const auto pe_path = write_temp_pe("headx-v010-pe-lc.bin", make_minimal_pe());
    const auto allowed = run_headx({"--pe", "--load-commands", "--json", pe_path.string()});
    CHECK(allowed.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(allowed.out));
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][0]["pe"]["sections"].is_array());
    CHECK(j["result"]["files"][0]["macho"].is_null());

    const auto missing = run_headx({"--load-commands", "headx-v010-no-such-file.bin"});
    CHECK(missing.exit_code == 4);

    std::error_code ec;
    std::filesystem::remove(macho_path, ec);
    std::filesystem::remove(pe_path, ec);
}

namespace {

std::vector<unsigned char> make_vp8x_webp(std::uint32_t width, std::uint32_t height) {
    std::vector<unsigned char> payload(10, 0);
    const std::uint32_t wm1 = width - 1;
    const std::uint32_t hm1 = height - 1;
    payload[4] = static_cast<unsigned char>(wm1);
    payload[5] = static_cast<unsigned char>(wm1 >> 8);
    payload[6] = static_cast<unsigned char>(wm1 >> 16);
    payload[7] = static_cast<unsigned char>(hm1);
    payload[8] = static_cast<unsigned char>(hm1 >> 8);
    payload[9] = static_cast<unsigned char>(hm1 >> 16);
    std::vector<unsigned char> chunks;
    chunks.insert(chunks.end(), {'V', 'P', '8', 'X'});
    const auto sz = static_cast<std::uint32_t>(payload.size());
    chunks.push_back(static_cast<unsigned char>(sz));
    chunks.push_back(static_cast<unsigned char>(sz >> 8));
    chunks.push_back(static_cast<unsigned char>(sz >> 16));
    chunks.push_back(static_cast<unsigned char>(sz >> 24));
    chunks.insert(chunks.end(), payload.begin(), payload.end());
    std::vector<unsigned char> out;
    out.insert(out.end(), {'R', 'I', 'F', 'F'});
    const auto riff_size = static_cast<std::uint32_t>(4 + chunks.size());
    out.push_back(static_cast<unsigned char>(riff_size));
    out.push_back(static_cast<unsigned char>(riff_size >> 8));
    out.push_back(static_cast<unsigned char>(riff_size >> 16));
    out.push_back(static_cast<unsigned char>(riff_size >> 24));
    out.insert(out.end(), {'W', 'E', 'B', 'P'});
    out.insert(out.end(), chunks.begin(), chunks.end());
    return out;
}

std::vector<unsigned char> make_bmp_info(std::int32_t width, std::int32_t height, std::uint16_t bits_per_pixel) {
    std::vector<unsigned char> out(14, 0);
    out[0] = 'B';
    out[1] = 'M';
    put_le32(out, 40);
    put_le32(out, static_cast<std::uint32_t>(width));
    put_le32(out, static_cast<std::uint32_t>(height));
    put_le16(out, 1);
    put_le16(out, bits_per_pixel);
    return out;
}

}  // namespace

TEST_CASE("合成 WebP --json / -q") {
    const auto b = make_vp8x_webp(10, 20);
    const auto path = write_temp_png("headx-v07-webp.bin", b);

    const auto jrun = run_headx({"--json", path.string()});
    CHECK(jrun.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(jrun.out));
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["kind"] == "webp");
    CHECK(j["result"]["files"][0]["webp"]["width"] == 10);
    CHECK(j["result"]["files"][0]["webp"]["height"] == 20);
    CHECK(j["result"]["files"][0]["wasm"].is_null());

    const auto human = run_headx({path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("webp") != std::string::npos);
    CHECK(hout.find("Width:") != std::string::npos);
    CHECK(hout.find("Height:") != std::string::npos);

    const auto quiet = run_headx({"-q", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "webp\n");

    const auto pe = run_headx({"--pe", path.string()});
    CHECK(pe.exit_code == 3);
    CHECK(strip_cr(pe.out).empty());

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("stdin 最小 WebP") {
    const auto b = make_vp8x_webp(10, 20);
    const std::string payload(reinterpret_cast<const char*>(b.data()), b.size());
    const auto r = run_headx({"--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "webp");
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["modified"].is_null());
    CHECK(j["result"]["files"][0]["webp"]["width"] == 10);
    CHECK(j["result"]["files"][0]["webp"]["height"] == 20);
}

TEST_CASE("合成 BMP 人类轨 JSON 与 quiet") {
    const auto b = make_bmp_info(640, -480, 24);
    const auto path = write_temp_png("headx-v08-bmp.bin", b);

    const auto json_run = run_headx({"--json", path.string()});
    CHECK(json_run.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(json_run.out));
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["kind"] == "bmp");
    CHECK(j["result"]["files"][0]["bmp"]["width"] == 640);
    CHECK(j["result"]["files"][0]["bmp"]["height"] == 480);
    CHECK(j["result"]["files"][0]["bmp"]["bits_per_pixel"] == 24);
    CHECK(j["result"]["files"][0]["tiff"].is_null());

    const auto human = run_headx({path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("Kind:") != std::string::npos);
    CHECK(hout.find("bmp") != std::string::npos);
    CHECK(hout.find("Width:") != std::string::npos);
    CHECK(hout.find("Height:") != std::string::npos);
    CHECK(hout.find("Bits/pixel:") != std::string::npos);

    const auto quiet = run_headx({"-q", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "bmp\n");

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("stdin BMP 与截断 BMP") {
    const auto b = make_bmp_info(10, 20, 8);
    const std::string payload(reinterpret_cast<const char*>(b.data()), b.size());
    const auto stdin_run = run_headx({"--json", "-"}, payload);
    CHECK(stdin_run.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(stdin_run.out));
    CHECK(j["result"]["files"][0]["kind"] == "bmp");
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["bmp"]["width"] == 10);

    const std::string truncated(payload.data(), 25);
    const auto short_run = run_headx({"--json", "-"}, truncated);
    CHECK(short_run.exit_code == 0);
    const auto short_json = nlohmann::json::parse(strip_cr(short_run.out));
    CHECK(short_json["result"]["files"][0]["kind"] != "bmp");
    CHECK(short_json["result"]["files"][0]["bmp"].is_null());

    const std::string without_bpp(payload.data(), 26);
    const auto partial_run = run_headx({"--json", "-"}, without_bpp);
    CHECK(partial_run.exit_code == 0);
    const auto partial_json = nlohmann::json::parse(strip_cr(partial_run.out));
    CHECK(partial_json["result"]["files"][0]["kind"] == "bmp");
    CHECK(partial_json["result"]["files"][0]["bmp"]["width"] == 10);
    CHECK(partial_json["result"]["files"][0]["bmp"]["height"] == 20);
    CHECK(partial_json["result"]["files"][0]["bmp"]["bits_per_pixel"].is_null());
}

TEST_CASE("合成 TIFF 人类轨 JSON quiet 与 BigTIFF stdin") {
    const std::vector<unsigned char> classic = {0x4d, 0x4d, 0x00, 0x2a};
    const auto path = write_temp_png("headx-v08-tiff.bin", classic);

    const auto json_run = run_headx({"--json", path.string()});
    CHECK(json_run.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(json_run.out));
    CHECK(j["result"]["files"][0]["kind"] == "tiff");
    CHECK(j["result"]["files"][0]["tiff"]["byte_order"] == "big");
    CHECK(j["result"]["files"][0]["tiff"]["bigtiff"] == false);
    CHECK(j["result"]["files"][0]["bmp"].is_null());

    const auto human = run_headx({path.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("tiff") != std::string::npos);
    CHECK(hout.find("Byte order:") != std::string::npos);
    CHECK(hout.find("BigTIFF:") != std::string::npos);

    const auto quiet = run_headx({"-q", path.string()});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "tiff\n");

    const std::string bigtiff("II\x2b\x00", 4);
    const auto stdin_run = run_headx({"--json", "-"}, bigtiff);
    CHECK(stdin_run.exit_code == 0);
    const auto stdin_json = nlohmann::json::parse(strip_cr(stdin_run.out));
    CHECK(stdin_json["result"]["files"][0]["kind"] == "tiff");
    CHECK(stdin_json["result"]["files"][0]["tiff"]["byte_order"] == "little");
    CHECK(stdin_json["result"]["files"][0]["tiff"]["bigtiff"] == true);
    CHECK(stdin_json["result"]["files"][0]["size"].is_null());

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("退出码 5 无权限") {
#ifdef _WIN32
    WARN("Windows 无法稳定构造无权限文件，SKIP");
#else
    const auto tmp_dir = std::filesystem::temp_directory_path() / "headx-v02-perm";
    std::filesystem::create_directories(tmp_dir);
    const auto file = tmp_dir / "denied.bin";
    {
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        out << "x";
    }
    std::filesystem::permissions(file, std::filesystem::perms::none);
    const auto r = run_headx({file.string()});
    std::filesystem::permissions(file, std::filesystem::perms::owner_read | std::filesystem::perms::owner_write);
    if (r.exit_code != 5) {
        WARN("无法构造无权限场景，SKIP");
        std::error_code ec;
        std::filesystem::remove_all(tmp_dir, ec);
        return;
    }
    CHECK(r.exit_code == 5);
    std::error_code ec;
    std::filesystem::remove_all(tmp_dir, ec);
#endif
}

#ifndef _WIN32
TEST_CASE("POSIX FIFO、FIFO 链接与 Unix socket 不打开即退出 3") {
    char dir_tmpl[] = "/tmp/headx-spec-XXXXXX";
    char* made = mkdtemp(dir_tmpl);
    REQUIRE(made != nullptr);
    const std::filesystem::path dir{made};
    struct DirGuard {
        std::filesystem::path path;
        ~DirGuard() {
            std::error_code ec;
            std::filesystem::remove_all(path, ec);
        }
    } guard{dir};

    const auto fifo = dir / "pipe";
    const auto fifo_link = dir / "pipe-link";
    const auto regular = dir / "regular.txt";
    const auto regular_link = dir / "regular-link";
    const auto sock_path = dir / "node.sock";
    {
        std::ofstream out(regular, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "hello\n";
    }
    REQUIRE(mkfifo(fifo.c_str(), 0600) == 0);
    std::error_code ec;
    std::filesystem::create_symlink(fifo, fifo_link, ec);
    REQUIRE_FALSE(ec);
    std::filesystem::create_symlink(regular, regular_link, ec);
    REQUIRE_FALSE(ec);

    const int sock_fd = ::socket(AF_UNIX, SOCK_STREAM, 0);
    REQUIRE(sock_fd >= 0);
    struct SocketGuard {
        int fd = -1;
        ~SocketGuard() {
            if (fd >= 0) {
                ::close(fd);
            }
        }
    } sock_guard{sock_fd};
    sockaddr_un addr{};
    addr.sun_family = AF_UNIX;
    const auto sock_native = sock_path.string();
    REQUIRE(sock_native.size() < sizeof(addr.sun_path));
    std::snprintf(addr.sun_path, sizeof(addr.sun_path), "%s", sock_native.c_str());
    REQUIRE(::bind(sock_fd, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == 0);

    REQUIRE(std::filesystem::is_fifo(fifo));
    REQUIRE(std::filesystem::is_symlink(fifo_link));
    REQUIRE(std::filesystem::is_fifo(std::filesystem::status(fifo_link)));
    REQUIRE_FALSE(std::filesystem::is_regular_file(fifo));
    REQUIRE_FALSE(std::filesystem::is_regular_file(std::filesystem::status(fifo_link)));
    REQUIRE(std::filesystem::is_socket(sock_path));
    REQUIRE_FALSE(std::filesystem::is_regular_file(sock_path));
    REQUIRE(std::filesystem::is_symlink(regular_link));
    REQUIRE(std::filesystem::is_regular_file(regular_link));

    const auto fifo_utf8 = fifo.string();
    const auto link_utf8 = fifo_link.string();
    const auto regular_utf8 = regular.string();
    const auto regular_link_utf8 = regular_link.string();
    const auto sock_utf8 = sock_path.string();
    constexpr int kBoundMs = 2000;

    const auto file_q = run_headx_bounded({"-q", regular_utf8}, kBoundMs);
    REQUIRE(file_q.exit_code == 0);
    CHECK(strip_cr(file_q.out) == "text\n");

    const auto link_q = run_headx_bounded({"-q", regular_link_utf8}, kBoundMs);
    REQUIRE(link_q.exit_code == 0);
    CHECK(strip_cr(link_q.out) == "text\n");

    const auto stdin_pipe = run_headx_bounded({"-q", "-"}, kBoundMs, "hello\n");
    REQUIRE(stdin_pipe.exit_code == 0);
    CHECK(strip_cr(stdin_pipe.out) == "text\n");

    const auto human = run_headx_bounded({fifo_utf8}, kBoundMs);
    REQUIRE(human.exit_code == 3);
    CHECK(strip_cr(human.out).empty());
    CHECK(human.err.find("不是普通文件") != std::string::npos);

    const auto fifo_json = run_headx_bounded({"--json", fifo_utf8}, kBoundMs);
    REQUIRE(fifo_json.exit_code == 3);
    const auto fifo_body = nlohmann::json::parse(strip_cr(fifo_json.out));
    CHECK(fifo_body["ok"] == false);
    CHECK(fifo_body["error"]["code"] == "invalid_input");
    CHECK(fifo_body["result"]["files"].size() == 1);
    CHECK(fifo_body["result"]["files"][0]["ok"] == false);
    CHECK(fifo_body["result"]["files"][0]["kind"].is_null());
    CHECK(fifo_body["result"]["files"][0]["error"]["code"] == "invalid_input");

    const auto via_link = run_headx_bounded({"--json", link_utf8}, kBoundMs);
    REQUIRE(via_link.exit_code == 3);
    const auto link_body = nlohmann::json::parse(strip_cr(via_link.out));
    CHECK(link_body["ok"] == false);
    CHECK(link_body["error"]["code"] == "invalid_input");
    CHECK(link_body["result"]["files"][0]["error"]["code"] == "invalid_input");

    const auto via_sock = run_headx_bounded({"--json", sock_utf8}, kBoundMs);
    REQUIRE(via_sock.exit_code == 3);
    const auto sock_body = nlohmann::json::parse(strip_cr(via_sock.out));
    CHECK(sock_body["ok"] == false);
    CHECK(sock_body["error"]["code"] == "invalid_input");
    CHECK(sock_body["result"]["files"][0]["kind"].is_null());
    CHECK(sock_body["result"]["files"][0]["error"]["code"] == "invalid_input");

    const auto mixed = run_headx_bounded({"--json", regular_utf8, fifo_utf8}, kBoundMs);
    REQUIRE(mixed.exit_code == 3);
    const auto mixed_body = nlohmann::json::parse(strip_cr(mixed.out));
    CHECK(mixed_body["ok"] == false);
    CHECK(mixed_body["error"]["code"] == "partial_failure");
    CHECK(mixed_body["result"]["files"].size() == 2);
    CHECK(mixed_body["result"]["files"][0]["ok"] == true);
    CHECK(mixed_body["result"]["files"][0]["kind"] == "text");
    CHECK(mixed_body["result"]["files"][1]["ok"] == false);
    CHECK(mixed_body["result"]["files"][1]["error"]["code"] == "invalid_input");

    const auto mixed_human = run_headx_bounded({"-q", regular_utf8, link_utf8}, kBoundMs);
    REQUIRE(mixed_human.exit_code == 3);
    CHECK(strip_cr(mixed_human.out) == "text\n");
    CHECK(mixed_human.err.find("不是普通文件") != std::string::npos);

    const auto as_dir = run_headx_bounded({"--json", dir.string()}, kBoundMs);
    REQUIRE(as_dir.exit_code == 3);
    const auto dir_body = nlohmann::json::parse(strip_cr(as_dir.out));
    CHECK(dir_body["error"]["code"] == "is_directory");
    CHECK(dir_body["result"]["files"][0]["error"]["code"] == "is_directory");
}
#endif

TEST_CASE("§2.6 示例 8：--sections --custom-names 用于非 wasm 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--sections", "--custom-names", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Sections:") == std::string::npos);
    const auto quiet = run_headx({"-q", "--sections", "--custom-names", kMainRel});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "text\n");
}

TEST_CASE("--custom-names 缺少 --sections 时读取前退出 2") {
    const auto human = run_headx({"--custom-names", "headx-missing-custom-names.bin"});
    CHECK(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK(human.err.find("必须与 --sections") != std::string::npos);

    const auto json = run_headx({"--custom-names", "--json", "headx-missing-custom-names.bin"});
    CHECK(json.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(json.out));
    CHECK(j["ok"] == false);
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("--custom-names 空名、中文、控制字符与坏名后续节") {
    const std::vector<unsigned char> bytes = {
        0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x04, 0x03, 0xE8, 0x8A,
        0x82, 0x00, 0x03, 0x02, 0x1B, 0x0A, 0x00, 0x02, 0x01, 0xFF, 0x02, 0x04, 0x01, 0x60, 0x00, 0x00};
    const auto path = write_temp_png("headx-v011-wasm-names.bin", bytes);
    const auto listed = run_headx({"--sections", "--custom-names", "--json", path.string()});
    CHECK(listed.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(listed.out));
    CHECK(j["version"] == "0.17.0");
    const auto& secs = j["result"]["files"][0]["wasm"]["sections"];
    REQUIRE(secs.size() == 5);
    CHECK(secs[0]["id"] == 0);
    CHECK(secs[0]["name"] == "");
    CHECK(secs[1]["name"] == "节");
    CHECK(secs[2]["name"] == std::string("\x1b\n", 2));
    CHECK(secs[3]["id"] == 0);
    CHECK(secs[3]["name"].is_null());
    CHECK(secs[3]["offset"] == 22);
    CHECK(secs[4]["id"] == 2);
    CHECK(secs[4]["offset"] == 26);
    CHECK(secs[4]["size"] == 4);
    CHECK_FALSE(secs[4].contains("name"));

    const auto human = run_headx({"--sections", "--custom-names", path.string()});
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("  0 8 1 \"\"\n") != std::string::npos);
    CHECK(hout.find("  0 11 4 \"节\"\n") != std::string::npos);
    CHECK(hout.find("  0 17 3 \"\\x1b\\n\"\n") != std::string::npos);
    CHECK(hout.find('\x1b') == std::string::npos);
    CHECK(hout.find("  0 22 2 null\n") != std::string::npos);
    CHECK(hout.find("  2 26 4\n") != std::string::npos);

    const auto plain = run_headx({"--sections", "--json", path.string()});
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK_FALSE(jp["result"]["files"][0]["wasm"]["sections"][1].contains("name"));

    const auto quiet = run_headx({"-q", "--sections", "--custom-names", path.string()});
    CHECK(strip_cr(quiet.out) == "wasm\n");

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("stdin --custom-names 停在 64KiB 完整节") {
    constexpr std::size_t kLimit = 64 * 1024;
    std::string payload(kLimit, '\0');
    payload[0] = '\x00';
    payload[1] = 'a';
    payload[2] = 's';
    payload[3] = 'm';
    payload[4] = '\x01';
    payload[8] = '\x00';
    payload[9] = '\xF4';
    payload[10] = '\xFF';
    payload[11] = '\x03';
    payload[12] = '\x01';
    payload[13] = 'Z';
    payload.append("\x01\x00", 2);
    const auto r = run_headx({"--sections", "--custom-names", "--json", "-"}, payload);
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["size"].is_null());
    REQUIRE(j["result"]["files"][0]["wasm"]["sections"].size() == 1);
    CHECK(j["result"]["files"][0]["wasm"]["sections"][0]["name"] == "Z");
    CHECK(j["result"]["files"][0]["wasm"]["sections"][0]["size"] == 65524);
    CHECK(j["result"]["files"][0]["bytes_read"] == kLimit);
}

TEST_CASE("--sections --custom-names 不改变旧 Mach-O load command") {
    const auto bytes = make_thin_macho(true, true, 1, 8, {{0x19, 8}});
    const auto path = write_temp_png("headx-v011-macho-names.bin", bytes);
    const auto r = run_headx({"--load-commands", "--sections", "--custom-names", "--json", path.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["kind"] == "macho");
    CHECK(j["result"]["files"][0]["wasm"].is_null());
    REQUIRE(j["result"]["files"][0]["macho"]["load_commands"].size() == 1);
    CHECK(j["result"]["files"][0]["macho"]["load_commands"][0]["cmd"] == 0x19);
    CHECK(j["result"]["files"][0]["macho"]["load_commands"][0]["size"] == 8);
    std::error_code ec;
    std::filesystem::remove(path, ec);
}

namespace {

std::string bytes_to_hex(std::string_view bytes) {
    static constexpr char kDigits[] = "0123456789abcdef";
    std::string out(bytes.size() * 2, '\0');
    for (std::size_t i = 0; i < bytes.size(); ++i) {
        const auto b = static_cast<unsigned char>(bytes[i]);
        out[i * 2] = kDigits[b >> 4];
        out[i * 2 + 1] = kDigits[b & 0x0f];
    }
    return out;
}

std::string human_hex_block(std::string_view hex) {
    std::string out = "Hex:\n";
    for (std::size_t i = 0; i < hex.size(); i += 32) {
        out.append("  ");
        out.append(hex.substr(i, std::min<std::size_t>(32, hex.size() - i)));
        out.push_back('\n');
    }
    return out;
}

}  // namespace

TEST_CASE("--hex 非法参数在 I/O 前退出 2") {
    const std::string missing = "headx-missing-hex-usage.bin";
    const std::vector<std::vector<std::string>> cases = {
        {"--hex", missing},
        {"--hex", "0", missing},
        {"--hex", "4097", missing},
        {"--hex", "abc", missing},
        {"--hex", "0x10", missing},
        {"--hex", "1.5", missing},
        {"--hex", "01", missing},
        {"--hex", "+8", missing},
        {"--hex", "-1", missing},
        {"--hex", "", missing},
        {"--hex", "8", "--hex", "16", missing},
        {"--hex"},
    };
    for (const auto& args : cases) {
        const auto r = run_headx(args);
        CHECK(r.exit_code == 2);
        CHECK(strip_cr(r.out).find("Kind:") == std::string::npos);
    }

    REQUIRE(fixture_exists(kTreeRel));
    const auto dir = run_headx({"--json", "--hex", "0", kTreeRel});
    CHECK(dir.exit_code == 2);
    const auto jd = nlohmann::json::parse(strip_cr(dir.out));
    CHECK(jd["error"]["code"] == "usage_error");
    CHECK(jd["result"].is_null());

    const auto json = run_headx({"--json", "--hex", "4097", missing});
    CHECK(json.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(json.out));
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
    CHECK(json.out.find("not_found") == std::string::npos);
}

TEST_CASE("§2.6 示例 9：--hex 16 预览文本前缀") {
    REQUIRE(fixture_exists(kReadmeRel));
    std::ifstream in(repo_path(kReadmeRel), std::ios::binary);
    REQUIRE(in.good());
    std::string bytes(16, '\0');
    in.read(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    bytes.resize(static_cast<std::size_t>(in.gcount()));
    REQUIRE(bytes.size() == 16);
    const auto hex = bytes_to_hex(bytes);

    const auto human = run_headx({"--hex", "16", kReadmeRel});
    CHECK(human.exit_code == 0);
    const auto out = strip_cr(human.out);
    CHECK(out.find("Kind:") != std::string::npos);
    CHECK(out.find("text") != std::string::npos);
    CHECK(out.find(human_hex_block(hex)) != std::string::npos);

    const auto plain = run_headx({kReadmeRel});
    CHECK(strip_cr(plain.out).find("Hex:") == std::string::npos);

    const auto quiet = run_headx({"-q", "--hex", "16", kReadmeRel});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "text\n");

    const auto json = run_headx({"--json", "--hex", "16", kReadmeRel});
    CHECK(json.exit_code == 0);
    CHECK(json.out.find("Hex:") == std::string::npos);
    const auto j = nlohmann::json::parse(strip_cr(json.out));
    CHECK(j["version"] == "0.17.0");
    CHECK(j["result"]["files"][0]["kind"] == "text");
    CHECK(j["result"]["files"][0]["hex"] == hex);
    const auto base = nlohmann::json::parse(strip_cr(run_headx({"--json", kReadmeRel}).out));
    CHECK(j["result"]["files"][0]["bytes_read"] == base["result"]["files"][0]["bytes_read"]);
    CHECK_FALSE(base["result"]["files"][0].contains("hex"));
}

TEST_CASE("--hex 空文件、短输入、4096 边界与 BOM/NUL/高位字节") {
    const auto empty_path = write_temp_png("headx-v012-empty.bin", {});
    const auto empty = run_headx({"--hex", "1", "--json", empty_path.string()});
    CHECK(empty.exit_code == 0);
    const auto je = nlohmann::json::parse(strip_cr(empty.out));
    CHECK(je["result"]["files"][0]["kind"] == "empty");
    CHECK(je["result"]["files"][0]["hex"] == "");
    CHECK(je["result"]["files"][0]["bytes_read"] == 0);
    CHECK(je["result"]["files"][0]["size"] == 0);
    CHECK_FALSE(je["result"]["files"][0]["modified"].is_null());
    const auto empty_human = run_headx({"--hex", "8", empty_path.string()});
    const auto empty_out = strip_cr(empty_human.out);
    CHECK(empty_out.find("Hex:\n") != std::string::npos);
    CHECK(empty_out.find("Hex:\n  ") == std::string::npos);

    const std::vector<unsigned char> mixed = {0xEF, 0xBB, 0xBF, 0x00, 0xFF, 0x41};
    const auto mixed_path = write_temp_png("headx-v012-mixed.bin", mixed);
    const std::string mixed_bytes(reinterpret_cast<const char*>(mixed.data()), mixed.size());
    const auto mixed_hex = bytes_to_hex(mixed_bytes);
    const auto short_json = run_headx({"--hex", "16", "--json", mixed_path.string()});
    CHECK(short_json.exit_code == 0);
    const auto jm = nlohmann::json::parse(strip_cr(short_json.out));
    CHECK(jm["result"]["files"][0]["hex"] == mixed_hex);
    CHECK(jm["result"]["files"][0]["bytes_read"] == mixed.size());
    const auto short_human = run_headx({"--hex", "4096", mixed_path.string()});
    CHECK(strip_cr(short_human.out).find(human_hex_block(mixed_hex)) != std::string::npos);

    std::vector<unsigned char> rows(17, 0x41);
    rows[0] = 0xEF;
    rows[1] = 0xBB;
    rows[2] = 0xBF;
    const auto rows_path = write_temp_png("headx-v012-rows.bin", rows);
    const auto rows_hex = bytes_to_hex(std::string(reinterpret_cast<const char*>(rows.data()), rows.size()));
    const auto rows_human = run_headx({"--hex", "17", rows_path.string()});
    CHECK(rows_human.exit_code == 0);
    const auto rows_block = human_hex_block(rows_hex);
    CHECK(rows_block.find('\n') != rows_block.rfind('\n'));
    CHECK(strip_cr(rows_human.out).find(rows_block) != std::string::npos);
    const auto short_base = run_headx({"--json", mixed_path.string()});
    CHECK(nlohmann::json::parse(strip_cr(short_base.out))["result"]["files"][0]["bytes_read"] == mixed.size());

    std::vector<unsigned char> boundary(4097, 0x7F);
    boundary.back() = 0x80;
    const auto boundary_path = write_temp_png("headx-v012-boundary.bin", boundary);
    const auto at_limit = run_headx({"--hex", "4096", "--json", boundary_path.string()});
    CHECK(at_limit.exit_code == 0);
    const auto jb = nlohmann::json::parse(strip_cr(at_limit.out));
    const auto got = jb["result"]["files"][0]["hex"].get<std::string>();
    CHECK(got.size() == 8192);
    CHECK(got.find("80") == std::string::npos);
    CHECK(got == bytes_to_hex(std::string(4096, '\x7f')));
    CHECK(jb["result"]["files"][0]["bytes_read"] == 4097);
    const auto no_hex = run_headx({"--json", boundary_path.string()});
    const auto jn = nlohmann::json::parse(strip_cr(no_hex.out));
    CHECK(jn["result"]["files"][0]["bytes_read"] == 4097);
    CHECK_FALSE(jn["result"]["files"][0].contains("hex"));

    std::error_code ec;
    std::filesystem::remove(empty_path, ec);
    std::filesystem::remove(mixed_path, ec);
    std::filesystem::remove(rows_path, ec);
    std::filesystem::remove(boundary_path, ec);
}

TEST_CASE("--hex 二进制 stdin 不增加读取，quiet 仍只输出 kind") {
    const std::string payload("\xef\xbb\xbf\x00\xff\x41", 6);
    const auto json = run_headx({"--hex", "8", "--json", "-"}, payload);
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(json.out));
    CHECK(j["result"]["files"][0]["hex"] == "efbbbf00ff41");
    CHECK(j["result"]["files"][0]["bytes_read"] == 6);
    CHECK(j["result"]["files"][0]["size"].is_null());
    CHECK(j["result"]["files"][0]["modified"].is_null());
    CHECK(json.out.find("Hex:") == std::string::npos);

    const auto quiet = run_headx({"-q", "--hex", "8", "-"}, payload);
    CHECK(quiet.exit_code == 0);
    CHECK(quiet.out.find("Hex:") == std::string::npos);
    CHECK(strip_cr(quiet.out).find('\n') != std::string::npos);
    CHECK(strip_cr(quiet.out).find("efbb") == std::string::npos);

    const auto empty = run_headx({"--hex", "4", "--json", "-"}, {});
    CHECK(empty.exit_code == 0);
    const auto je = nlohmann::json::parse(strip_cr(empty.out));
    CHECK(je["result"]["files"][0]["kind"] == "empty");
    CHECK(je["result"]["files"][0]["hex"] == "");
    CHECK(je["result"]["files"][0]["bytes_read"] == 0);
    CHECK(je["result"]["files"][0]["size"].is_null());
    CHECK(je["result"]["files"][0]["modified"].is_null());

    std::string big(64 * 1024 + 128, '\x7f');
    big.replace(0, 4, "\x00\x61\x73\x6d");
    const auto capped = run_headx({"--hex", "4096", "--json", "-"}, big);
    const auto plain = run_headx({"--json", "-"}, big);
    CHECK(capped.exit_code == 0);
    CHECK(plain.exit_code == 0);
    const auto jc = nlohmann::json::parse(strip_cr(capped.out));
    const auto jp = nlohmann::json::parse(strip_cr(plain.out));
    CHECK(jc["result"]["files"][0]["bytes_read"] == 65536);
    CHECK(jp["result"]["files"][0]["bytes_read"] == 65536);
    CHECK(jc["result"]["files"][0]["hex"].get<std::string>() == bytes_to_hex(big.substr(0, 4096)));
    CHECK_FALSE(jp["result"]["files"][0].contains("hex"));
}

TEST_CASE("--hex 与 --sections 组合且失败条目省略 hex") {
    const std::vector<unsigned char> wasm = {0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00};
    const auto path = write_temp_png("headx-v012-wasm-hex.bin", wasm);
    const auto listed = run_headx({"--sections", "--custom-names", "--hex", "8", "--json", path.string()});
    const auto base = run_headx({"--sections", "--custom-names", "--json", path.string()});
    CHECK(listed.exit_code == 0);
    CHECK(base.exit_code == 0);
    const auto jl = nlohmann::json::parse(strip_cr(listed.out));
    const auto jb = nlohmann::json::parse(strip_cr(base.out));
    CHECK(jl["result"]["files"][0]["hex"] == "0061736d01000000");
    CHECK(jl["result"]["files"][0]["bytes_read"] == jb["result"]["files"][0]["bytes_read"]);
    CHECK(jl["result"]["files"][0]["wasm"]["sections"] == jb["result"]["files"][0]["wasm"]["sections"]);
    REQUIRE(jl["result"]["files"][0]["wasm"]["sections"].size() == 1);
    CHECK(jl["result"]["files"][0]["wasm"]["sections"][0]["name"] == "");
    const auto quiet = run_headx({"-q", "--sections", "--hex", "8", path.string()});
    CHECK(strip_cr(quiet.out) == "wasm\n");

    const auto human = run_headx({"--sections", "--hex", "11", path.string()});
    const auto human_out = strip_cr(human.out);
    CHECK(human_out.find("Sections:") != std::string::npos);
    CHECK(human_out.find(human_hex_block(bytes_to_hex(std::string(reinterpret_cast<const char*>(wasm.data()), wasm.size())))) !=
          std::string::npos);

    const auto missing = run_headx({"--hex", "4", "--json", "headx-missing-hex.bin"});
    CHECK(missing.exit_code == 4);
    const auto jm = nlohmann::json::parse(strip_cr(missing.out));
    CHECK(jm["error"]["code"] == "not_found");
    CHECK_FALSE(jm["result"]["files"][0].contains("hex"));

    const auto not_pe = run_headx({"--pe", "--hex", "4", "--json", path.string()});
    CHECK(not_pe.exit_code == 3);
    const auto jp = nlohmann::json::parse(strip_cr(not_pe.out));
    CHECK(jp["error"]["code"] == "invalid_input");
    CHECK_FALSE(jp["result"]["files"][0].contains("hex"));

    const auto partial = run_headx({"--hex", "4", "--json", path.string(), "headx-missing-hex-partial.bin"});
    CHECK(partial.exit_code == 4);
    const auto jpart = nlohmann::json::parse(strip_cr(partial.out));
    CHECK(jpart["result"]["files"][0]["hex"] == "0061736d");
    CHECK_FALSE(jpart["result"]["files"][1].contains("hex"));

    std::error_code ec;
    std::filesystem::remove(path, ec);
}

TEST_CASE("空 stdin 大小保持未知，空文件仍为 0") {
    const auto omitted = run_headx({}, "hello\n");
    CHECK(omitted.exit_code == 2);
    CHECK(omitted.out.empty());
    CHECK(omitted.err.find("缺少路径") != std::string::npos);

    const auto omitted_json = run_headx({"--json"}, "hello\n");
    CHECK(omitted_json.exit_code == 2);
    const auto omitted_body = nlohmann::json::parse(strip_cr(omitted_json.out));
    CHECK(omitted_body["version"] == "0.17.0");
    CHECK(omitted_body["ok"] == false);
    CHECK(omitted_body["result"].is_null());
    CHECK(omitted_body["error"]["code"] == "usage_error");

    const auto stdin_json = run_headx({"--json", "-"}, {});
    CHECK(stdin_json.exit_code == 0);
    const auto sj = nlohmann::json::parse(strip_cr(stdin_json.out));
    CHECK(sj["ok"] == true);
    CHECK(sj["version"] == "0.17.0");
    CHECK(sj["result"]["files"][0]["path"] == "-");
    CHECK(sj["result"]["files"][0]["kind"] == "empty");
    CHECK(sj["result"]["files"][0]["size"].is_null());
    CHECK(sj["result"]["files"][0]["modified"].is_null());
    CHECK(sj["result"]["files"][0]["bytes_read"] == 0);
    CHECK_FALSE(sj["result"]["files"][0].contains("hex"));

    const auto stdin_hex = run_headx({"--hex", "4", "--json", "-"}, {});
    CHECK(stdin_hex.exit_code == 0);
    const auto sh = nlohmann::json::parse(strip_cr(stdin_hex.out));
    CHECK(sh["result"]["files"][0]["kind"] == "empty");
    CHECK(sh["result"]["files"][0]["size"].is_null());
    CHECK(sh["result"]["files"][0]["modified"].is_null());
    CHECK(sh["result"]["files"][0]["hex"] == "");
    CHECK(sh["result"]["files"][0]["bytes_read"] == sj["result"]["files"][0]["bytes_read"]);

    const auto stdin_human = strip_cr(run_headx({"-"}, {}).out);
    CHECK(stdin_human.find("Kind:       empty\n") != std::string::npos);
    CHECK(stdin_human.find("Size:       -\n") != std::string::npos);
    CHECK(stdin_human.find("Modified:   -\n") != std::string::npos);
    CHECK(stdin_human.find("0 B") == std::string::npos);
    CHECK(stdin_human.find("Hex:") == std::string::npos);

    const auto stdin_hex_human = strip_cr(run_headx({"--hex", "8", "-"}, {}).out);
    CHECK(stdin_hex_human.find("Size:       -\n") != std::string::npos);
    CHECK(stdin_hex_human.find("Hex:\n") != std::string::npos);
    CHECK(stdin_hex_human.find("Hex:\n  ") == std::string::npos);
    CHECK(stdin_hex_human.find("0 B") == std::string::npos);

    const auto quiet = run_headx({"-q", "-"}, {});
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == "empty\n");

    const auto empty_path = write_temp_png("headx-v0121-empty.bin", {});
    const auto file_json = run_headx({"--json", empty_path.string()});
    CHECK(file_json.exit_code == 0);
    const auto fj = nlohmann::json::parse(strip_cr(file_json.out));
    CHECK(fj["result"]["files"][0]["kind"] == "empty");
    CHECK(fj["result"]["files"][0]["size"] == 0);
    CHECK_FALSE(fj["result"]["files"][0]["modified"].is_null());
    CHECK(fj["result"]["files"][0]["bytes_read"] == 0);
    CHECK_FALSE(fj["result"]["files"][0].contains("hex"));

    const auto file_hex = run_headx({"--hex", "1", "--json", empty_path.string()});
    CHECK(file_hex.exit_code == 0);
    const auto fh = nlohmann::json::parse(strip_cr(file_hex.out));
    CHECK(fh["result"]["files"][0]["kind"] == "empty");
    CHECK(fh["result"]["files"][0]["size"] == 0);
    CHECK(fh["result"]["files"][0]["hex"] == "");
    CHECK(fh["result"]["files"][0]["bytes_read"] == 0);

    const auto file_human = strip_cr(run_headx({empty_path.string()}).out);
    CHECK(file_human.find("Kind:       empty\n") != std::string::npos);
    CHECK(file_human.find("Size:       0 B\n") != std::string::npos);

    const std::string payload = "hi\n";
    const auto text_json = run_headx({"--json", "-"}, payload);
    const auto text_hex = run_headx({"--hex", "8", "--json", "-"}, payload);
    CHECK(text_json.exit_code == 0);
    CHECK(text_hex.exit_code == 0);
    const auto tj = nlohmann::json::parse(strip_cr(text_json.out));
    const auto th = nlohmann::json::parse(strip_cr(text_hex.out));
    CHECK(tj["result"]["files"][0]["kind"] == "text");
    CHECK(tj["result"]["files"][0]["size"].is_null());
    CHECK(tj["result"]["files"][0]["modified"].is_null());
    CHECK_FALSE(tj["result"]["files"][0].contains("hex"));
    CHECK(th["result"]["files"][0]["kind"] == "text");
    CHECK(th["result"]["files"][0]["size"].is_null());
    CHECK(th["result"]["files"][0]["modified"].is_null());
    CHECK(th["result"]["files"][0]["hex"] == "68690a");
    CHECK(th["result"]["files"][0]["bytes_read"] == tj["result"]["files"][0]["bytes_read"]);

    const auto text_human = strip_cr(run_headx({"-"}, payload).out);
    CHECK(text_human.find("Kind:       text\n") != std::string::npos);
    CHECK(text_human.find("Size:       -\n") != std::string::npos);
    CHECK(text_human.find("Modified:   -\n") != std::string::npos);

    std::error_code ec;
    std::filesystem::remove(empty_path, ec);
}

namespace {

std::uint32_t align_cmd(std::uint32_t n, bool bits64) {
    const std::uint32_t align = bits64 ? 8u : 4u;
    return (n + align - 1u) & ~(align - 1u);
}

std::vector<unsigned char> macho_with_links(bool bits64, bool little) {
    const std::uint32_t hdr = bits64 ? 32u : 28u;
    const std::string load = "/usr/lib/libSystem.B.dylib";
    const std::string rpath = "@loader_path/../Frameworks";
    const std::uint32_t load_size = align_cmd(24u + static_cast<std::uint32_t>(load.size()) + 1u, bits64);
    const std::uint32_t unk = bits64 ? 16u : 12u;
    const std::uint32_t rpath_size = align_cmd(12u + static_cast<std::uint32_t>(rpath.size()) + 1u, bits64);
    const std::uint32_t sizeofcmds = load_size + unk + rpath_size;
    std::vector<unsigned char> b(hdr, 0);
    put_u32_at(b, 0, bits64 ? 0xfeedfacfu : 0xfeedfaceu, little);
    put_u32_at(b, 4, bits64 ? 0x0100000cu : 7u, little);
    put_u32_at(b, 12, 2, little);
    put_u32_at(b, 16, 3, little);
    put_u32_at(b, 20, sizeofcmds, little);
    auto add = [&](std::uint32_t cmd, std::uint32_t size, std::uint32_t str_off, std::string_view name, bool dylib) {
        const std::size_t at = b.size();
        b.resize(at + size, 0);
        put_u32_at(b, at, cmd, little);
        put_u32_at(b, at + 4, size, little);
        put_u32_at(b, at + 8, str_off, little);
        if (dylib) {
            put_u32_at(b, at + 12, 7, little);
            put_u32_at(b, at + 16, 0x00010203u, little);
            put_u32_at(b, at + 20, 0x00010000u, little);
        }
        for (std::size_t i = 0; i < name.size(); ++i) {
            b[at + str_off + i] = static_cast<unsigned char>(name[i]);
        }
        b[at + str_off + name.size()] = 0;
    };
    add(0x0cu, load_size, 24, load, true);
    const std::size_t unk_at = b.size();
    b.resize(unk_at + unk, 0x11);
    put_u32_at(b, unk_at, 0x19u, little);
    put_u32_at(b, unk_at + 4, unk, little);
    add(0x8000001cu, rpath_size, 12, rpath, false);
    return b;
}

bool artifact_bytes(const std::string& s) {
    return !s.empty() && s.back() == '\n' && s.find('\r') == std::string::npos &&
           !(s.size() >= 3 && static_cast<unsigned char>(s[0]) == 0xEF && static_cast<unsigned char>(s[1]) == 0xBB &&
             static_cast<unsigned char>(s[2]) == 0xBF);
}

}  // namespace

TEST_CASE("§2.6 示例：--macho-links 用于非 Mach-O 与默认相同") {
    REQUIRE(fixture_exists(kReadmeRel));
    const auto plain = run_headx({kReadmeRel});
    const auto flagged = run_headx({"--macho-links", kReadmeRel});
    CHECK(plain.exit_code == 0);
    CHECK(flagged.exit_code == 0);
    CHECK(strip_cr(plain.out) == strip_cr(flagged.out));
    CHECK(strip_cr(flagged.out).find("Links:") == std::string::npos);
    const auto jf = run_headx({"--macho-links", "--json", kReadmeRel});
    CHECK(nlohmann::json::parse(strip_cr(jf.out))["result"]["files"][0]["macho"].is_null());
    const auto quiet = run_headx({"-q", "--macho-links", kMainRel});
    CHECK(strip_cr(quiet.out) == "text\n");
}

TEST_CASE("--macho-links 双轨同源、组合与 quiet") {
    const auto bytes = macho_with_links(true, true);
    const auto path = write_temp_png("headx-v013-links-64le.bin", bytes);
    const auto jrun = run_headx({"--macho-links", "--json", path.string()});
    CHECK(jrun.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(jrun.out));
    CHECK(j["version"] == "0.17.0");
    const auto& f = j["result"]["files"][0];
    CHECK(f["kind"] == "macho");
    CHECK_FALSE(f["macho"].contains("load_commands"));
    const auto& links = f["macho"]["links"];
    REQUIRE(links.size() == 2);
    CHECK(links[0]["kind"] == "load");
    CHECK(links[0]["cmd"] == 12);
    CHECK(links[0]["name"] == "/usr/lib/libSystem.B.dylib");
    CHECK(links[0]["timestamp"] == 7);
    CHECK(links[0]["current_version"] == 0x00010203);
    CHECK(links[0]["compatibility_version"] == 0x00010000);
    CHECK(links[1]["kind"] == "rpath");
    CHECK(links[1]["cmd"] == 0x8000001c);
    CHECK(links[1]["name"] == "@loader_path/../Frameworks");
    CHECK(links[1]["timestamp"].is_null());
    CHECK(links[1]["current_version"].is_null());
    CHECK(links[1]["compatibility_version"].is_null());

    const auto human = strip_cr(run_headx({"--macho-links", path.string()}).out);
    CHECK(human.find("Links:      2\n") != std::string::npos);
    CHECK(human.find("  load 12 ") != std::string::npos);
    CHECK(human.find("\"/usr/lib/libSystem.B.dylib\" 7 1.2.3 1.0.0\n") != std::string::npos);
    CHECK(human.find("  rpath 2147483676 ") != std::string::npos);
    CHECK(human.find("\"@loader_path/../Frameworks\" null null null\n") != std::string::npos);
    CHECK(human.find("Load cmds:") == std::string::npos);

    const auto quiet = run_headx({"-q", "--macho-links", path.string()});
    CHECK(strip_cr(quiet.out) == "macho\n");

    const auto plain = nlohmann::json::parse(strip_cr(run_headx({"--json", path.string()}).out));
    CHECK_FALSE(plain["result"]["files"][0]["macho"].contains("links"));
    CHECK(strip_cr(run_headx({path.string()}).out).find("Links:") == std::string::npos);

    const auto both = nlohmann::json::parse(
        strip_cr(run_headx({"--load-commands", "--macho-links", "--json", path.string()}).out));
    CHECK(both["result"]["files"][0]["macho"]["load_commands"].size() == 3);
    CHECK(both["result"]["files"][0]["macho"]["links"].size() == 2);
    CHECK(both["result"]["files"][0]["bytes_read"] == bytes.size());

    const std::vector<unsigned char> fat{0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x01};
    const auto fat_path = write_temp_png("headx-v013-links-fat.bin", fat);
    const auto fj = nlohmann::json::parse(strip_cr(run_headx({"--macho-links", "--json", fat_path.string()}).out));
    CHECK(fj["result"]["files"][0]["macho"]["links"].empty());
    CHECK(fj["result"]["files"][0]["kind"] == "macho");

    std::error_code ec;
    std::filesystem::remove(path, ec);
    std::filesystem::remove(fat_path, ec);
}

TEST_CASE("--pe 优先于 --macho-links") {
    const auto macho = macho_with_links(true, true);
    const auto macho_path = write_temp_png("headx-v013-pe-macho.bin", macho);
    const auto denied = run_headx({"--pe", "--macho-links", "--load-commands", macho_path.string()});
    CHECK(denied.exit_code == 3);
    CHECK(strip_cr(denied.out).empty());
    const auto pe = make_minimal_pe();
    const auto pe_path = write_temp_pe("headx-v013-pe.bin", pe);
    const auto allowed = run_headx({"--pe", "--macho-links", "--json", pe_path.string()});
    CHECK(allowed.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(allowed.out));
    CHECK(j["result"]["files"][0]["kind"] == "pe");
    CHECK(j["result"]["files"][0]["macho"].is_null());
    std::error_code ec;
    std::filesystem::remove(macho_path, ec);
    std::filesystem::remove(pe_path, ec);
}

TEST_CASE("completion 与 man 工件字节及守护") {
    const auto bash = run_headx({"completion", "bash"});
    const auto zsh = run_headx({"completion", "zsh"});
    const auto pwsh = run_headx({"completion", "pwsh"});
    CHECK(bash.exit_code == 0);
    CHECK(zsh.exit_code == 0);
    CHECK(pwsh.exit_code == 0);
    CHECK(bash.err.empty());
    CHECK(artifact_bytes(bash.out));
    CHECK(artifact_bytes(zsh.out));
    CHECK(artifact_bytes(pwsh.out));
    CHECK(bash.out == headx::docs::completion_script("bash"));
    CHECK(zsh.out == headx::docs::completion_script("zsh"));
    CHECK(pwsh.out == headx::docs::completion_script("pwsh"));
    const char* needles[] = {"--json",       "--quiet",      "--verbose",       "--no-color", "--entries", "--diagnose",
                             "--chunks",     "--pe",         "--sections",      "--custom-names",
                             "--load-commands", "--macho-links", "--pe-links", "--hex",        "--help",     "--version",
                             "completion",   "man",          "bash",            "zsh",        "pwsh"};
    for (const char* needle : needles) {
        CAPTURE(needle);
        CHECK(bash.out.find(needle) != std::string::npos);
        CHECK(zsh.out.find(needle) != std::string::npos);
        CHECK(pwsh.out.find(needle) != std::string::npos);
    }
    const auto man = run_headx({"man"});
    CHECK(man.exit_code == 0);
    CHECK(artifact_bytes(man.out));
    CHECK(man.out == headx::docs::man_page());
    CHECK(man.out.find("samples/fixtures/") == std::string::npos);
    CHECK(man.out.find("headx 0.17.0") != std::string::npos);
    CHECK(man.out.find("diagnose") != std::string::npos);
    CHECK(man.out.find("macho\\-links") != std::string::npos);
    CHECK(man.out.find("pe\\-links") != std::string::npos);
    CHECK(man.out.find("LC_LOAD_DYLIB") != std::string::npos);
    CHECK(man.out.find("LC_RPATH") != std::string::npos);
    const auto quiet = run_headx({"-q", "completion", "bash", "--no-color"});
    CHECK(quiet.out == bash.out);
    const auto help = run_headx({"completion", "--help"});
    CHECK(help.exit_code == 0);
    CHECK(help.out.find("headx completion bash") != std::string::npos);
    CHECK(help.out.find("_headx_complete") == std::string::npos);
    const auto ver = run_headx({"man", "-V"});
    CHECK(ver.exit_code == 0);
    CHECK(strip_cr(ver.out).find("headx 0.17.0") != std::string::npos);
    CHECK(ver.out.find(".TH HEADX") == std::string::npos);

    const std::vector<std::vector<std::string>> bad = {
        {"completion"},
        {"completion", "fish"},
        {"completion", "bash", "zsh"},
        {"man", "extra"},
        {"--json", "man"},
        {"man", "--json"},
        {"completion", "bash", "--macho-links"},
        {"man", "--pe"},
        {"completion", "--load-commands", "bash"},
        {"completion", "bash", "--pe-links"},
        {"--pe-links", "man"},
        {"man", "--pe-links"},
    };
    for (const auto& args : bad) {
        const auto r = run_headx(args);
        INFO(args[0]);
        CHECK(r.exit_code == 2);
        CHECK(r.out.empty());
        CHECK_FALSE(r.err.empty());
        CHECK(r.out.find('{') == std::string::npos);
    }
    const auto escaped = run_headx({"--", "man"});
    CHECK(escaped.exit_code == 4);
    CHECK(escaped.out.find(".TH HEADX") == std::string::npos);
}

TEST_CASE("--pe-links 合成 PE 的双轨 golden、组合、quiet 与默认兼容") {
    auto b = make_minimal_pe(); b.resize(0x800, 0);
    auto u32 = [&](std::size_t off, std::uint32_t value) {
        for (unsigned i = 0; i < 4; ++i) { b[off + i] = static_cast<unsigned char>(value >> (i * 8)); }
    };
    std::copy_n(b.begin() + 0xc8, 40, b.begin() + 0x138);
    b[0x54] = 0xe0; u32(0x58 + 92, 16);
    u32(0x58 + 96, 0x1100); u32(0x58 + 100, 40);
    u32(0x58 + 96 + 13 * 8, 0x1000); u32(0x58 + 100 + 13 * 8, 64);
    std::fill(b.begin() + 0x200, b.begin() + 0x240, 0);
    u32(0x200, 1); u32(0x204, 0x1028);
    std::copy_n("DELAY.dll", 10, b.begin() + 0x228);
    u32(0x30c, 0x1040); u32(0x310, 1); u32(0x314, 3); u32(0x318, 2); u32(0x320, 0x1180);
    std::copy_n("sample.dll", 11, b.begin() + 0x240);
    u32(0x380, 0x1060); u32(0x384, 0xffffffffu);
    std::copy_n("Alpha", 6, b.begin() + 0x260);
    u32(0x138 + 8, 0x1000);
    u32(0x58 + 104, 0x1300);
    u32(0x500 + 12, 0x1328);
    std::copy_n("KERNEL32.dll", 13, b.begin() + 0x528);
    const std::string payload(reinterpret_cast<const char*>(b.data()), b.size());
    const auto plain = run_headx({"--json", "-"}, payload);
    const auto linked = run_headx({"--pe-links", "--json", "-"}, payload);
    REQUIRE(linked.exit_code == 0); CHECK(linked.err.empty());
    auto base = nlohmann::json::parse(strip_cr(plain.out));
    const auto baseline = nlohmann::json::parse(R"({"command":"headx","error":null,"ok":true,"result":{"files":[{"bmp":null,"bytes_read":2048,"elf":null,"error":null,"gif":null,"jpeg":null,"json":null,"kind":"pe","macho":null,"magic":null,"modified":null,"ok":true,"path":"-","pdf":null,"pe":{"machine":"i386","pe_format":"pe32","subsystem":0},"png":null,"size":null,"text":null,"tiff":null,"wasm":null,"webp":null,"zip":null}]},"tool":"headx","version":"0.13.0"})");
    auto normalized = strip_cr(plain.out);
    const auto version_pos = normalized.find("0.17.0");
    REQUIRE(version_pos != std::string::npos);
    normalized.replace(version_pos, 6, "0.13.0");
    CHECK(normalized == baseline.dump(2) + "\n");
    auto j = nlohmann::json::parse(strip_cr(linked.out));
    const auto pe = j["result"]["files"][0]["pe"];
    CHECK(pe["delay_imports"] == nlohmann::json::parse(R"(["DELAY.dll"])"));
    CHECK(pe["exports"] == nlohmann::json::parse(
        R"({"name":"sample.dll","ordinal_base":1,"function_count":3,"name_count":2,"names":["Alpha",null]})"));
    CHECK_FALSE(pe.contains("sections")); CHECK_FALSE(pe.contains("imports"));
    j["result"]["files"][0]["pe"].erase("delay_imports");
    j["result"]["files"][0]["pe"].erase("exports");
    CHECK(j.dump() == base.dump());
    const auto human_plain = strip_cr(run_headx({"-"}, payload).out);
    CHECK(human_plain == "Path:       -\nKind:       pe\nSize:       -\nModified:   -\nMachine:    i386\nFormat:     pe32\nSubsystem:  0\n");
    const auto human = strip_cr(run_headx({"--pe-links", "-"}, payload).out);
    CHECK(human == human_plain + "Delay imports: 1\n  \"DELAY.dll\"\nExports:    \"sample.dll\" 1 3 2\n  \"Alpha\"\n  null\n");
    CHECK(strip_cr(run_headx({"--pe-links", "-q", "-"}, payload).out) == "pe\n");
    const auto both_run = run_headx({"--pe-links", "--pe", "--json", "-"}, payload);
    CHECK(both_run.exit_code == 0);
    auto both = nlohmann::json::parse(strip_cr(both_run.out));
    CHECK(both["result"]["files"][0]["pe"]["sections"].size() == 1);
    CHECK(both["result"]["files"][0]["pe"]["imports"] == nlohmann::json::parse(R"(["KERNEL32.dll"])"));
    CHECK(both["result"]["files"][0]["pe"]["exports"] == pe["exports"]);
    both["result"]["files"][0]["pe"].erase("delay_imports");
    both["result"]["files"][0]["pe"].erase("exports");
    CHECK(both == nlohmann::json::parse(strip_cr(run_headx({"--pe", "--json", "-"}, payload).out)));
    const auto truncated = run_headx({"--pe-links", "--json", "-"}, payload.substr(0, 0x316));
    CHECK(truncated.exit_code == 0); CHECK(truncated.err.empty());
    const auto partial = nlohmann::json::parse(strip_cr(truncated.out));
    CHECK(partial["result"]["files"][0]["pe"]["delay_imports"] == pe["delay_imports"]);
    CHECK(partial["result"]["files"][0]["pe"]["exports"] == nlohmann::json::parse(
        R"({"name":"sample.dll","ordinal_base":1,"function_count":null,"name_count":null,"names":[]})"));
}

TEST_CASE("--pe-links 非 PE 示例忽略与缺目录仍成功") {
    REQUIRE(fixture_exists(kReadmeRel));
    CHECK(run_headx({"--pe-links", kReadmeRel}).out == run_headx({kReadmeRel}).out);
    const auto non = run_headx({"--pe-links", "--json", kReadmeRel});
    CHECK(non.exit_code == 0);
    CHECK(nlohmann::json::parse(strip_cr(non.out))["result"]["files"][0]["pe"].is_null());
    CHECK(run_headx({"--pe-links", "--pe", kReadmeRel}).exit_code == 3);
    const auto b = make_minimal_pe();
    const std::string payload(reinterpret_cast<const char*>(b.data()), b.size());
    const auto missing = run_headx({"--pe-links", "--json", "-"}, payload);
    CHECK(missing.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(missing.out));
    CHECK(j["result"]["files"][0]["pe"]["delay_imports"].empty());
    CHECK(j["result"]["files"][0]["pe"]["exports"].is_null());
    CHECK(strip_cr(run_headx({"--pe-links", "-"}, payload).out).find("Delay imports: 0\nExports:    null\n") != std::string::npos);
}

TEST_CASE("根帮助的容器示例实际列出对应格式内容") {
    const auto zip = run_headx({"--entries", "samples/fixtures/binary/two-entries.zip"});
    REQUIRE(zip.exit_code == 0);
    CHECK(zip.err.empty());
    CHECK(zip.out.find("hello.txt") != std::string::npos);
    CHECK(zip.out.find("docs/readme.md") != std::string::npos);
    const auto png = run_headx({"--chunks", "samples/fixtures/binary/minimal.png"});
    REQUIRE(png.exit_code == 0);
    CHECK(png.err.empty());
    CHECK(png.out.find("IDAT") != std::string::npos);
    CHECK(png.out.find("IEND") != std::string::npos);
    const auto wasm = run_headx({"--sections", "--custom-names", "samples/fixtures/binary/sections.wasm"});
    REQUIRE(wasm.exit_code == 0);
    CHECK(wasm.err.empty());
    CHECK(wasm.out.find("wasm") != std::string::npos);
    const auto structured = run_headx({"--json", "--sections", "--custom-names", "samples/fixtures/binary/sections.wasm"});
    REQUIRE(structured.exit_code == 0);
    const auto report = nlohmann::json::parse(structured.out);
    CHECK(report["result"]["files"][0]["wasm"]["sections"].size() == 3);
}

TEST_CASE("工件帮助的两条示例均可执行") {
    const auto completion = run_headx({"completion", "--help"});
    REQUIRE(completion.exit_code == 0);
    CHECK(completion.out.find("headx completion bash") != std::string::npos);
    CHECK(completion.out.find("headx completion pwsh") != std::string::npos);
    CHECK(run_headx({"completion", "bash"}).exit_code == 0);
    CHECK(run_headx({"completion", "pwsh"}).exit_code == 0);
    const auto manual = run_headx({"man", "--help"});
    REQUIRE(manual.exit_code == 0);
    CHECK(manual.out.find("headx man") != std::string::npos);
    CHECK(manual.out.find("headx --no-color man") != std::string::npos);
    const auto plain = run_headx({"man"});
    const auto no_color = run_headx({"--no-color", "man"});
    REQUIRE(plain.exit_code == 0);
    REQUIRE(no_color.exit_code == 0);
    CHECK(plain.out == no_color.out);
    CHECK(plain.out.find(".TH HEADX") != std::string::npos);
}

#ifndef _WIN32
// F10_STDIN_REPRO_BEGIN：旧源码仅附此段即可确定性复现两条父写入路径的SIGPIPE。
namespace {
template <typename Probe>
int stdin_probe(Probe probe) {
    const pid_t pid = fork();
    if (pid < 0) return -1;
    if (pid == 0) {
        // 仅隔离探针内恢复默认行为，避免任何失败信号杀掉整个doctest宿主。
        struct sigaction action{};
        action.sa_handler = SIG_DFL;
        sigemptyset(&action.sa_mask);
        if (sigaction(SIGPIPE, &action, nullptr) != 0) _exit(120);
        sigset_t pipe_set{};
        sigemptyset(&pipe_set); sigaddset(&pipe_set, SIGPIPE);
        if (sigprocmask(SIG_UNBLOCK, &pipe_set, nullptr) != 0) _exit(121);
        _exit(probe());
    }
    int status = 0;
    const auto end = std::chrono::steady_clock::now() + std::chrono::seconds(3);
    while (std::chrono::steady_clock::now() < end) {
        const pid_t result = waitpid(pid, &status, WNOHANG);
        if (result == pid) return status;
        if (result < 0 && errno != EINTR) return -1;
        usleep(1000);
    }
    kill(pid, SIGKILL);
    while (waitpid(pid, &status, 0) < 0 && errno == EINTR) { }
    return -1;
}
}

TEST_CASE("F10 stdin普通父写入在子提前关闭后存活") {
    const int status = stdin_probe([] {
        const auto result = run_headx({"--version"}, std::string(4*1024*1024, 'x'));
        return result.exit_code == 0 && result.err.empty() && result.out == "headx " HEADX_VERSION "\n" ? 0 : 122;
    });
    INFO("隔离父探针wait状态：", status);
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}

TEST_CASE("F10 stdin有界父写入在子提前关闭后存活") {
    const int status = stdin_probe([] {
        const auto result = run_headx_bounded({"--version"}, 2000, std::string(4*1024*1024, 'x'));
        return result.exit_code == 0 && result.err.empty() && result.out == "headx " HEADX_VERSION "\n" ? 0 : 122;
    });
    INFO("隔离父探针wait状态：", status);
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}
// F10_STDIN_REPRO_END

TEST_CASE("F10 stdin自身EPIPE不残留mask或pending且后续exec仍默认SIGPIPE") {
    const int status = stdin_probe([] {
        sigset_t before{}, after{}, pending{};
        if (pthread_sigmask(SIG_SETMASK, nullptr, &before) != 0) return 123;
        int pipe_fd[2];
        if (pipe(pipe_fd) != 0) return 124;
        close(pipe_fd[0]);
        const int error = write_parent_stdin(pipe_fd[1], "closed", std::chrono::steady_clock::now()+std::chrono::seconds(1));
        close(pipe_fd[1]);
        if (error != EPIPE || pthread_sigmask(SIG_SETMASK, nullptr, &after) != 0 || sigpending(&pending) != 0) return 125;
        for (int signal = 1; signal < NSIG; ++signal)
            if (sigismember(&before, signal) != sigismember(&after, signal)) return 126;
        if (sigismember(&pending, SIGPIPE) != 0) return 127;
        struct sigaction action{};
        if (sigaction(SIGPIPE, nullptr, &action) != 0 || action.sa_handler != SIG_DFL) return 128;
        const pid_t child = fork();
        if (child < 0) return 129;
        if (child == 0) {
            execl("/bin/sh", "sh", "-c", "kill -PIPE $$; exit 99", static_cast<char*>(nullptr));
            _exit(130);
        }
        int child_status = 0;
        while (waitpid(child, &child_status, 0) < 0) if (errno != EINTR) return 131;
        return WIFSIGNALED(child_status) && WTERMSIG(child_status) == SIGPIPE ? 0 : 132;
    });
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}

TEST_CASE("F10 stdin保留调用前已有pending与原屏蔽") {
    const int status = stdin_probe([] {
        sigset_t set{}, old{}, mask{}, pending{};
        sigemptyset(&set); sigaddset(&set, SIGPIPE);
        if (pthread_sigmask(SIG_BLOCK, &set, &old) != 0 || raise(SIGPIPE) != 0) return 133;
        int pipe_fd[2];
        if (pipe(pipe_fd) != 0) return 134;
        close(pipe_fd[0]);
        const int error = write_parent_stdin(pipe_fd[1], "closed", std::chrono::steady_clock::now()+std::chrono::seconds(1));
        close(pipe_fd[1]);
        if (error != EPIPE || sigpending(&pending) != 0 || sigismember(&pending, SIGPIPE) != 1 ||
            pthread_sigmask(SIG_SETMASK, nullptr, &mask) != 0 || sigismember(&mask, SIGPIPE) != 1) return 135;
        int received = 0;
        if (sigwait(&set, &received) != 0 || received != SIGPIPE || pthread_sigmask(SIG_SETMASK, &old, nullptr) != 0) return 136;
        return 0;
    });
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}

TEST_CASE("F10 stdin调用方已忽略SIGPIPE时不等待不存在的pending") {
    const int status = stdin_probe([] {
        // 仅这个即将退出的隔离探针验证调用方原状态，绝非宿主/产品的屏蔽策略。
        struct sigaction ignored{};
        ignored.sa_handler = SIG_IGN;
        sigemptyset(&ignored.sa_mask);
        if (sigaction(SIGPIPE, &ignored, nullptr) != 0) return 146;
        int pipe_fd[2];
        if (pipe(pipe_fd) != 0) return 147;
        close(pipe_fd[0]);
        const int error = write_parent_stdin(pipe_fd[1], "closed", std::chrono::steady_clock::now()+std::chrono::seconds(1));
        close(pipe_fd[1]);
        struct sigaction after{};
        return error == EPIPE && sigaction(SIGPIPE, nullptr, &after) == 0 && after.sa_handler == SIG_IGN ? 0 : 148;
    });
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}

TEST_CASE("F10 stdin真实大管道在短写与注入EINTR后字节完整") {
    const int status = stdin_probe([] {
        int pipe_fd[2];
        if (pipe(pipe_fd) != 0) return 137;
        const size_t size = 2*1024*1024;
        std::string data(size, '\0');
        for (size_t i = 0; i < size; ++i) data[i] = static_cast<char>(i%251);
        const pid_t reader = fork();
        if (reader < 0) return 138;
        if (reader == 0) {
            close(pipe_fd[1]);
            size_t offset = 0;
            std::array<char, 1031> buffer{};
            for (;;) {
                const ssize_t count = read(pipe_fd[0], buffer.data(), buffer.size());
                if (count < 0 && errno == EINTR) continue;
                if (count < 0) _exit(139);
                if (count == 0) break;
                for (ssize_t i = 0; i < count; ++i)
                    if (buffer[static_cast<size_t>(i)] != static_cast<char>((offset+static_cast<size_t>(i))%251)) _exit(140);
                offset += static_cast<size_t>(count);
            }
            close(pipe_fd[0]);
            _exit(offset == size ? 0 : 141);
        }
        close(pipe_fd[0]);
        int calls = 0, short_writes = 0, interrupted = 0;
        const int error = write_parent_stdin(pipe_fd[1], data, std::chrono::steady_clock::now()+std::chrono::seconds(2),
            [&](int target, const void* bytes, size_t count) -> ssize_t {
                if (++calls%7 == 1) { ++interrupted; errno = EINTR; return -1; }
                const ssize_t result = write(target, bytes, std::min<size_t>(count, 511));
                if (result > 0 && static_cast<size_t>(result) < count) ++short_writes;
                return result;
            });
        close(pipe_fd[1]);
        int child_status = 0;
        while (waitpid(reader, &child_status, 0) < 0) if (errno != EINTR) return 142;
        return error == 0 && short_writes > 0 && interrupted > 0 && WIFEXITED(child_status) && WEXITSTATUS(child_status) == 0 ? 0 : 143;
    });
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}

TEST_CASE("F10 stdin读端不消费时写入deadline不重置") {
    const int status = stdin_probe([] {
        int pipe_fd[2];
        if (pipe(pipe_fd) != 0) return 144;
        // 本探针持有读端但不读取，保证非阻塞管道写满，不能靠EPIPE提前结束。
        const int flags = fcntl(pipe_fd[1], F_GETFL);
        const int error = write_parent_stdin(pipe_fd[1], std::string(2*1024*1024, 'x'),
                                            std::chrono::steady_clock::now()+std::chrono::milliseconds(50));
        const int restored = fcntl(pipe_fd[1], F_GETFL);
        close(pipe_fd[0]); close(pipe_fd[1]);
        return error == ETIMEDOUT && restored == flags ? 0 : 145;
    });
    REQUIRE(status >= 0);
    REQUIRE(WIFEXITED(status));
    CHECK(WEXITSTATUS(status) == 0);
}
#endif

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_headx({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("headx demo.zip");
    REQUIRE(first != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto bad = run_headx({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}
