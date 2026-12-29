#include "cli/help.hpp"
#ifdef __linux__
#include "core/ext.hpp"
#include "core/glob.hpp"
#include "core/watch.hpp"
#endif

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <limits>
#include <fstream>
#include <set>
#include <sstream>
#include <string>
#include <string_view>
#include <thread>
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
#include <csignal>
#include <fcntl.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>
#endif

namespace {

struct CmdResult {
    int exit_code = -1;
    int wait_result = -1;
    int observed_exit = -1;
    bool stopped_by_test = false;
    bool exit_query_ok = false;
    unsigned long exit_query_error = 0;
    unsigned long wait_error = 0;
    bool terminate_ok = false;
    unsigned long terminate_error = 0;
    int terminate_wait = -1;
    unsigned long terminate_wait_error = 0;
    bool final_exit_query_ok = false;
    unsigned long final_exit_query_error = 0;
    unsigned long stdout_pipe_error = 0;
    unsigned long stderr_pipe_error = 0;
    std::string out;
    std::string err;
};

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

CmdResult run_watchfile(const std::vector<std::string>& args, const std::filesystem::path& cwd = {}) {
    CmdResult r;
    const std::filesystem::path exe{WATCHFILE_EXECUTABLE};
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
    if (!CreatePipe(&out_r, &out_w, &sa, 1 << 20) || !CreatePipe(&err_r, &err_w, &sa, 1 << 16) ||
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
    std::wstring workdir;
    if (!cwd.empty()) {
        workdir = cwd.wstring();
    }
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

struct Running {
    HANDLE process = nullptr;
    HANDLE thread = nullptr;
    HANDLE out_r = nullptr;
    HANDLE err_r = nullptr;
};

// 只读取PeekNamedPipe已确认可用的字节。终止/API失败时也不等待EOF，避免有界父等待后再阻塞。
std::string read_available_pipe(HANDLE pipe, unsigned long& api_error) {
    std::string bytes;
    std::array<char, 4096> buffer{};
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(250);
    for (;;) {
        if (std::chrono::steady_clock::now() >= deadline || bytes.size() >= 2 * 1024 * 1024) {
            api_error = ERROR_TIMEOUT;
            break;
        }
        DWORD available = 0;
        if (!PeekNamedPipe(pipe, nullptr, 0, nullptr, &available, nullptr)) {
            const DWORD error = GetLastError();
            api_error = error == ERROR_BROKEN_PIPE ? 0 : error;
            break;
        }
        if (available == 0) {
            break;
        }
        DWORD read = 0;
        if (!ReadFile(pipe, buffer.data(), std::min(available, static_cast<DWORD>(buffer.size())), &read, nullptr)) {
            api_error = GetLastError();
            break;
        }
        bytes.append(buffer.data(), read);
        if (read == 0) {
            break;
        }
    }
    return bytes;
}

void close_running(Running& p, CmdResult& r, DWORD wait_ms) {
    if (p.process != nullptr) {
        r.wait_result = static_cast<int>(WaitForSingleObject(p.process, wait_ms));
        r.wait_error = r.wait_result == static_cast<int>(WAIT_FAILED) ? GetLastError() : 0;
        DWORD code = 1;
        r.exit_query_ok = GetExitCodeProcess(p.process, &code) != FALSE;
        r.exit_query_error = r.exit_query_ok ? 0 : GetLastError();
        r.observed_exit = r.exit_query_ok ? static_cast<int>(code) : -1;
        r.exit_code = r.observed_exit;
        if ((!r.exit_query_ok && r.wait_result != WAIT_OBJECT_0) ||
            (r.exit_query_ok && code == STILL_ACTIVE)) {
            r.stopped_by_test = true;
            r.terminate_ok = TerminateProcess(p.process, 1) != FALSE;
            r.terminate_error = r.terminate_ok ? 0 : GetLastError();
            r.terminate_wait = static_cast<int>(WaitForSingleObject(p.process, 2000));
            r.terminate_wait_error = r.terminate_wait == static_cast<int>(WAIT_FAILED) ? GetLastError() : 0;
            DWORD final_code = STILL_ACTIVE;
            r.final_exit_query_ok = GetExitCodeProcess(p.process, &final_code) != FALSE;
            r.final_exit_query_error = r.final_exit_query_ok ? 0 : GetLastError();
            r.exit_code = r.final_exit_query_ok && final_code != STILL_ACTIVE ? static_cast<int>(final_code) : -1;
        }
        CloseHandle(p.process);
        p.process = nullptr;
    }
    if (p.thread != nullptr) {
        CloseHandle(p.thread);
        p.thread = nullptr;
    }
    if (p.out_r != nullptr) {
        r.out = read_available_pipe(p.out_r, r.stdout_pipe_error);
        CloseHandle(p.out_r);
        p.out_r = nullptr;
    }
    if (p.err_r != nullptr) {
        r.err = read_available_pipe(p.err_r, r.stderr_pipe_error);
        CloseHandle(p.err_r);
        p.err_r = nullptr;
    }
}

bool start_watchfile(const std::vector<std::string>& args, Running& p) {
    const std::filesystem::path exe{WATCHFILE_EXECUTABLE};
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
    if (!CreatePipe(&out_r, &out_w, &sa, 1 << 20) || !CreatePipe(&err_r, &err_w, &sa, 1 << 16)) {
        return false;
    }
    SetHandleInformation(out_r, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(err_r, HANDLE_FLAG_INHERIT, 0);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = out_w;
    si.hStdError = err_w;
    si.hStdInput = GetStdHandle(STD_INPUT_HANDLE);

    PROCESS_INFORMATION pi{};
    std::wstring mutable_cmd = wcmd;
    const BOOL ok = CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr, nullptr, &si, &pi);
    CloseHandle(out_w);
    CloseHandle(err_w);
    if (!ok) {
        CloseHandle(out_r);
        CloseHandle(err_r);
        return false;
    }
    p.process = pi.hProcess;
    p.thread = pi.hThread;
    p.out_r = out_r;
    p.err_r = err_r;
    return true;
}

#else

CmdResult run_watchfile(const std::vector<std::string>& args, const std::filesystem::path& cwd = {}) {
    CmdResult r;
    const std::string exe = WATCHFILE_EXECUTABLE;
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
        if (!cwd.empty() && chdir(cwd.string().c_str()) != 0) {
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

struct Running {
    pid_t pid = -1;
    int out_r = -1;
    int err_r = -1;
};

std::string read_fd(int fd) {
    std::string acc;
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(fd, buf.data(), buf.size())) > 0) {
        acc.append(buf.data(), static_cast<std::size_t>(n));
    }
    return acc;
}

bool start_watchfile(const std::vector<std::string>& args, Running& p) {
    const std::string exe = WATCHFILE_EXECUTABLE;
    int out_pipe[2];
    int err_pipe[2];
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0) {
        return false;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        return false;
    }
    if (pid == 0) {
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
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
    p.pid = pid;
    p.out_r = out_pipe[0];
    p.err_r = err_pipe[0];
    return true;
}

void close_running(Running& p, CmdResult& r, int wait_ms) {
    if (p.pid > 0) {
        int elapsed = 0;
        int status = 0;
        while (elapsed < wait_ms) {
            const pid_t w = waitpid(p.pid, &status, WNOHANG);
            if (w > 0) {
                r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
                r.observed_exit = r.exit_code;
                p.pid = -1;
                break;
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
            elapsed += 50;
        }
        if (p.pid > 0) {
            r.stopped_by_test = true;
            kill(p.pid, SIGTERM);
            waitpid(p.pid, &status, 0);
            r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
            p.pid = -1;
        }
    }
    if (p.out_r >= 0) {
        r.out = read_fd(p.out_r);
        close(p.out_r);
        p.out_r = -1;
    }
    if (p.err_r >= 0) {
        r.err = read_fd(p.err_r);
        close(p.err_r);
        p.err_r = -1;
    }
}

#endif

std::string strip_cr(std::string s) {
    s.erase(std::remove(s.begin(), s.end(), '\r'), s.end());
    return s;
}

unsigned long long milliseconds_rep_limit() {
    using Rep = std::chrono::milliseconds::rep;
    return static_cast<unsigned long long>(std::numeric_limits<Rep>::max());
}

void expect_duration_rejected(const std::string& text) {
    const auto deb = run_watchfile({"--json", ".", "--debounce", text});
    REQUIRE(deb.exit_code == 3);
    const auto deb_json = nlohmann::json::parse(strip_cr(deb.out));
    CHECK(deb_json["version"] == WATCHFILE_VERSION);
    CHECK(deb_json["ok"] == false);
    CHECK(deb_json["error"]["code"] == "invalid_input");
    CHECK(deb_json["result"].is_null());

    const auto timeout = run_watchfile({"--json", ".", "--once", "--timeout", text});
    REQUIRE(timeout.exit_code == 3);
    const auto timeout_json = nlohmann::json::parse(strip_cr(timeout.out));
    CHECK(timeout_json["version"] == WATCHFILE_VERSION);
    CHECK(timeout_json["ok"] == false);
    CHECK(timeout_json["error"]["code"] == "invalid_input");
    CHECK(timeout_json["result"].is_null());
}

void expect_duration_accepted(const std::string& text) {
    // 不存在的路径：时长已被接受，随后 not_found，不会打开监视。
    const auto deb = run_watchfile({"--json", "no-such-watchfile-duration-bound", "--debounce", text});
    REQUIRE(deb.exit_code == 4);
    const auto deb_json = nlohmann::json::parse(strip_cr(deb.out));
    CHECK(deb_json["version"] == WATCHFILE_VERSION);
    CHECK(deb_json["ok"] == false);
    CHECK(deb_json["error"]["code"] == "not_found");
    CHECK(deb_json["result"].is_null());

    const auto timeout = run_watchfile({"--json", "no-such-watchfile-duration-bound", "--once", "--timeout", text});
    REQUIRE(timeout.exit_code == 4);
    const auto timeout_json = nlohmann::json::parse(strip_cr(timeout.out));
    CHECK(timeout_json["version"] == WATCHFILE_VERSION);
    CHECK(timeout_json["ok"] == false);
    CHECK(timeout_json["error"]["code"] == "not_found");
    CHECK(timeout_json["result"].is_null());
}

std::filesystem::path make_temp_dir() {
    const auto base = std::filesystem::temp_directory_path() / "watchfile-v0.3-tests";
    std::error_code ec;
    std::filesystem::create_directories(base, ec);
    auto dir = base / ("t-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    std::filesystem::create_directories(dir, ec);
    return dir;
}

std::string path_utf8(const std::filesystem::path& p) {
    const auto u8 = p.u8string();
    return {u8.begin(), u8.end()};
}

// 固定hash夹具先在监视范围外完整写入并关闭，再同卷发布；不假设创建事件代表写端完成。
void publish_complete_file(const std::filesystem::path& target, std::string_view bytes) {
    const auto staging = make_temp_dir();
    const auto file = staging / "complete.tmp";
    {
        std::ofstream out(file, std::ios::binary);
        REQUIRE(out.is_open());
        out.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
        out.close();
        REQUIRE_FALSE(out.fail());
    }
    std::error_code ec;
    std::filesystem::rename(file, target, ec);
    INFO(ec.message());
    REQUIRE_FALSE(ec);
    std::filesystem::remove(staging, ec);
}

// 不先截断。一次写完更长的正文，避免 --once 在空文件窗口里读到第一拍。
bool overwrite_file(const std::filesystem::path& dest, std::string_view bytes) {
#ifdef _WIN32
    const HANDLE file = CreateFileW(dest.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                    nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_WRITE_THROUGH, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return false;
    }
    DWORD written = 0;
    const BOOL ok = WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr);
    CloseHandle(file);
    return ok != FALSE && written == bytes.size();
#else
    const int fd = ::open(dest.c_str(), O_WRONLY);
    if (fd < 0) {
        return false;
    }
    std::size_t left = bytes.size();
    const char* p = bytes.data();
    while (left > 0) {
        const ssize_t n = ::write(fd, p, left);
        if (n < 0) {
            if (errno == EINTR) {
                continue;
            }
            ::close(fd);
            return false;
        }
        if (n == 0) {
            ::close(fd);
            return false;
        }
        p += n;
        left -= static_cast<std::size_t>(n);
    }
    const int closed = ::close(fd);
    return closed == 0;
#endif
}

bool jsonl_path_has(const std::string& out, std::string_view a, std::string_view b) {
    std::istringstream ss(strip_cr(out));
    std::string line;
    while (std::getline(ss, line)) {
        if (line.empty()) {
            continue;
        }
        const auto j = nlohmann::json::parse(line, nullptr, false);
        if (j.is_discarded() || !j.contains("result") || !j["result"].is_object()) {
            continue;
        }
        const auto p = j["result"].value("path", std::string{});
        if (p.find(a) != std::string::npos && p.find(b) != std::string::npos) {
            return true;
        }
    }
    return false;
}

bool process_alive(const Running& p) {
#ifdef _WIN32
    if (p.process == nullptr) {
        return false;
    }
    DWORD code = 0;
    if (!GetExitCodeProcess(p.process, &code)) {
        return false;
    }
    return code == STILL_ACTIVE;
#else
    if (p.pid <= 0) {
        return false;
    }
    int status = 0;
    const pid_t w = waitpid(p.pid, &status, WNOHANG);
    return w == 0;
#endif
}

}  // namespace

#ifdef _WIN32
TEST_CASE("父等待API失败时保留错误且不等待仍开着的管道EOF") {
    Running proc;
    HANDLE writer = nullptr;
    REQUIRE(CreatePipe(&proc.out_r, &writer, nullptr, 0));
    DWORD written = 0;
    REQUIRE(WriteFile(writer, "pending", 7, &written, nullptr));
    // 不用-1：Windows把它解释为本进程伪句柄。关闭一个真实事件后不再创建新句柄。
    const HANDLE closed_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    REQUIRE(closed_event != nullptr);
    REQUIRE(CloseHandle(closed_event));
    proc.process = closed_event;
    CmdResult result;
    const auto start = std::chrono::steady_clock::now();
    close_running(proc, result, 0);
    CloseHandle(writer);
    CHECK(std::chrono::steady_clock::now() - start < std::chrono::seconds(1));
    CHECK(result.exit_code == -1);
    CHECK_FALSE(result.exit_query_ok);
    CHECK(result.exit_query_error != 0);
    CHECK(result.wait_error != 0);
    CHECK_FALSE(result.terminate_ok);
    CHECK(result.terminate_error != 0);
    CHECK(result.out == "pending");
}
#endif

TEST_CASE("--help 含两个真实任务、十条负例与退出码表") {
    const auto r = run_watchfile({"--help"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK(out.find(std::string(watchfile::cli::kExampleIdle)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleEvent)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleThenWindows)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleThenPosix)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleJson)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleMissing)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleRecursive)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleExclude)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleInitial)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleHash)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleDiff)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExampleExt)) != std::string::npos);
    CHECK(out.find(std::string(watchfile::cli::kExamplePoll)) != std::string::npos);
    CHECK(out.find("退出码：") != std::string::npos);
    CHECK(out.find("result.overflowed") != std::string::npos);
    CHECK(out.find("有效 UTF-8，否则退出 3，本批不执行 --then") != std::string::npos);
    CHECK(out.find("重新扫描目录") != std::string::npos);
}

TEST_CASE("示例 1：空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("示例 2：JSON 超时 envelope") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--json", "--once", "--timeout", "200ms"}, dir);
    REQUIRE(r.exit_code == 124);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "watchfile");
    CHECK(j["version"] == WATCHFILE_VERSION);
    CHECK(j["command"] == "watchfile");
    CHECK(j["ok"] == false);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "timeout");
}

TEST_CASE("示例 3：路径不存在退出 4") {
    const auto r = run_watchfile({"no-such-watchfile-path"});
    CHECK(r.exit_code == 4);
    const auto js = run_watchfile({"--json", "no-such-watchfile-path"});
    REQUIRE(js.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("示例 4：--recursive 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--recursive", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("示例 5：--exclude 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--exclude", "*.tmp", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("未知选项在人类轨给出准确名称，JSON 保留原始诊断") {
    const auto dir = make_temp_dir();
    const auto text = run_watchfile({"--xutils-unknown-option"}, dir);
    CHECK(text.exit_code == 2);
    CHECK(text.out.empty());
    CHECK(strip_cr(text.err) ==
          "watchfile: 无法识别参数：--xutils-unknown-option\n请核对监视路径和选项，运行 watchfile --help 查看用法。\n");

    const auto data = run_watchfile({"--json", "--xutils-unknown-option"}, dir);
    REQUIRE(data.exit_code == 2);
    CHECK(data.err.empty());
    const auto j = nlohmann::json::parse(strip_cr(data.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["error"]["message"] == "path is required");
    CHECK(j["result"].is_null());
}

TEST_CASE("示例 6：--initial 无 --then 退出 2") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--initial", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 2);
    CHECK(strip_cr(r.out).empty());
    const auto js = run_watchfile({"--json", ".", "--initial", "--once", "--timeout", "200ms"}, dir);
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

TEST_CASE("示例 7：--hash 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--hash", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("示例 8：--diff 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--diff", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("示例 9：--ext 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--ext", "txt", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("示例 10：--poll 空闲超时退出 124") {
    const auto dir = make_temp_dir();
    const auto r = run_watchfile({".", "--poll", "100ms", "--once", "--timeout", "200ms"}, dir);
    CHECK(r.exit_code == 124);
    CHECK(strip_cr(r.out).empty());
    const auto js = run_watchfile({".", "--json", "--poll", "100ms", "--once", "--timeout", "200ms"}, dir);
    REQUIRE(js.exit_code == 124);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["version"] == WATCHFILE_VERSION);
    CHECK(j["error"]["code"] == "timeout");
    CHECK(j["result"].is_null());
}

TEST_CASE("--poll 缺值、0 与低于 50ms 无效，50ms 可接受") {
    const auto missing = run_watchfile({".", "--poll"});
    CHECK(missing.exit_code == 2);
    for (const char* bad : {"0", "0ms", "0s", "49ms", "1ms"}) {
        const auto r = run_watchfile({"--json", ".", "--poll", bad});
        REQUIRE(r.exit_code == 3);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "invalid_input");
        CHECK(j["result"].is_null());
        CHECK(j["version"] == WATCHFILE_VERSION);
    }
    const auto accepted = run_watchfile({"--json", "no-such-watchfile-poll-path", "--poll", "50ms"});
    REQUIRE(accepted.exit_code == 4);
    const auto aj = nlohmann::json::parse(strip_cr(accepted.out));
    CHECK(aj["error"]["code"] == "not_found");
    CHECK(aj["version"] == WATCHFILE_VERSION);
}

TEST_CASE("-V 输出版本") {
    const auto r = run_watchfile({"-V"});
    REQUIRE(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("watchfile " WATCHFILE_VERSION) != std::string::npos);
}

TEST_CASE("未知 flag 退出 2") {
    const auto r = run_watchfile({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--timeout 未配 --once 退出 2") {
    const auto r = run_watchfile({".", "--timeout", "200ms"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--then 无命令退出 2") {
    const auto r = run_watchfile({".", "--then"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--exclude 缺值退出 2") {
    const auto r = run_watchfile({".", "--exclude"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--ext 缺值退出 2") {
    const auto r = run_watchfile({".", "--ext"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("空或非法 --ext 在打开监视前退出 3") {
    const auto empty = run_watchfile({".", "--ext", ""});
    CHECK(empty.exit_code == 3);
    for (const char* bad : {".", "..txt", "txt.md", "txt,md", "*.txt", "a b", "文档"}) {
        const auto js = run_watchfile({"--json", ".", "--ext", bad});
        REQUIRE(js.exit_code == 3);
        const auto j = nlohmann::json::parse(strip_cr(js.out));
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "invalid_input");
        CHECK(j["result"].is_null());
    }
}

TEST_CASE("合法 --ext 不在监视前拒绝") {
    const std::vector<std::vector<std::string>> cases = {
        {"no-such-watchfile-path", "--ext", "txt"},
        {"no-such-watchfile-path", "--ext", ".txt"},
        {"no-such-watchfile-path", "--ext", "txt", "--ext", ".txt"},
        {"no-such-watchfile-path", "--ext", "txt", "--ext", "TXT"},
        {"no-such-watchfile-path", "--ext", "log-file"},
        {"no-such-watchfile-path", "--ext", "_a"},
    };
    for (const auto& args : cases) {
        const auto r = run_watchfile(args);
        CHECK(r.exit_code == 4);
    }
    const auto js = run_watchfile({"--json", "no-such-watchfile-path", "--ext", "txt", "--ext", ".txt"});
    REQUIRE(js.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

void expect_not_found_json(const std::vector<std::string>& args) {
    const auto r = run_watchfile(args);
    INFO(r.out);
    INFO(r.err);
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["version"] == WATCHFILE_VERSION);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("--ext 不吞位置路径：等号、重复、选项在路径前后") {
    const char* missing = "no-such-watchfile-ext-path";
    expect_not_found_json({"--ext", "txt", missing, "--json"});
    expect_not_found_json({"--ext=txt", missing, "--json"});
    expect_not_found_json({missing, "--ext", "txt", "--json"});
    expect_not_found_json({missing, "--ext=txt", "--json"});
    expect_not_found_json({"--ext", "txt", "--ext", "md", missing, "--json"});
    expect_not_found_json({"--ext", "txt", missing, "--ext", ".md", "--json"});
    expect_not_found_json({"--ext", "txt", "--ext", ".txt", missing, "--json"});
    expect_not_found_json({"--json", "--ext", "TXT", missing, "--ext", "log-file"});
}

TEST_CASE("--ext 缺 path 与未知后缀不因吞参改变退出码") {
    const auto missing_path = run_watchfile({"--ext", "txt", "--json"});
    REQUIRE(missing_path.exit_code == 2);
    const auto missing_json = nlohmann::json::parse(strip_cr(missing_path.out));
    CHECK(missing_json["ok"] == false);
    CHECK(missing_json["error"]["code"] == "usage_error");
    CHECK(missing_json["result"].is_null());
    const auto missing_human = run_watchfile({"--ext=txt"});
    CHECK(missing_human.exit_code == 2);
    CHECK(strip_cr(missing_human.out).empty());

    const auto missing_value = run_watchfile({"--json", "--ext"});
    REQUIRE(missing_value.exit_code == 2);
    const auto value_json = nlohmann::json::parse(strip_cr(missing_value.out));
    CHECK(value_json["error"]["code"] == "usage_error");
    CHECK(value_json["result"].is_null());

    const auto unknown = run_watchfile({"--ext", "*.txt", "no-such-watchfile-path", "--json"});
    REQUIRE(unknown.exit_code == 3);
    const auto unknown_json = nlohmann::json::parse(strip_cr(unknown.out));
    CHECK(unknown_json["ok"] == false);
    CHECK(unknown_json["error"]["code"] == "invalid_input");
    CHECK(unknown_json["result"].is_null());
    const auto csv = run_watchfile({"--ext=txt,md", "no-such-watchfile-path", "--json"});
    REQUIRE(csv.exit_code == 3);
    CHECK(nlohmann::json::parse(strip_cr(csv.out))["error"]["code"] == "invalid_input");
}

TEST_CASE("--exclude 在路径前不吞位置参数") {
    expect_not_found_json({"--exclude", "*.tmp", "no-such-watchfile-exclude-path", "--json"});
    expect_not_found_json({"--exclude=*.log", "no-such-watchfile-exclude-path", "--json"});
    expect_not_found_json({"no-such-watchfile-exclude-path", "--exclude", "*.tmp", "--exclude", "*.log", "--json"});
}

TEST_CASE("空 --exclude 与非法 glob 退出 3") {
    const auto empty = run_watchfile({".", "--exclude", ""});
    CHECK(empty.exit_code == 3);
    const auto js = run_watchfile({"--json", ".", "--exclude", "["});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("非法 --debounce 退出 3") {
    const auto r = run_watchfile({".", "--debounce", "abc"});
    CHECK(r.exit_code == 3);
    const auto js = run_watchfile({"--json", ".", "--debounce", "-1ms"});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
}

TEST_CASE("duration 边界 JSON：恰好可表示、超过一单位、超长数字、正常值") {
    const auto limit = milliseconds_rep_limit();
    const std::string huge(40, '9');
    const auto exact_ms = std::to_string(limit) + "ms";
    const auto exact_s = std::to_string(limit / 1000ULL) + "s";
    const auto exact_m = std::to_string(limit / 60000ULL) + "m";
    const auto over_ms = std::to_string(limit + 1ULL) + "ms";
    const auto over_s = std::to_string(limit / 1000ULL + 1ULL) + "s";
    const auto over_m = std::to_string(limit / 60000ULL + 1ULL) + "m";

    expect_duration_accepted(exact_ms);
    expect_duration_accepted(exact_s);
    expect_duration_accepted(exact_m);
    for (const char* normal : {"300ms", "2s", "1m", "0", "0ms", "0s", "0m"}) {
        expect_duration_accepted(normal);
    }

    expect_duration_rejected(over_ms);
    expect_duration_rejected(over_s);
    expect_duration_rejected(over_m);
    expect_duration_rejected(huge + "ms");
    expect_duration_rejected(huge + "s");
    expect_duration_rejected(huge + "m");
}

TEST_CASE("空 path 退出 3") {
    const auto r = run_watchfile({""});
    CHECK(r.exit_code == 3);
}

#if defined(_WIN32) || defined(__linux__)
TEST_CASE("写入文件后 --once --json 看到事件") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "probe.txt");
        f << "hi\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "watchfile");
    CHECK(j["version"] == WATCHFILE_VERSION);
#ifdef _WIN32
    CHECK(j["result"]["backend"] == "read_directory_changes");
#else
    CHECK(j["result"]["backend"] == "inotify");
#endif
    const auto kind = j["result"]["kind"].get<std::string>();
    CHECK((kind == "created" || kind == "modified"));
    CHECK(j["result"].at("overflowed") == false);
    CHECK(j["result"]["path"].get<std::string>().find("probe.txt") != std::string::npos);
    CHECK_FALSE(j["result"].contains("hash"));
    CHECK_FALSE(j["result"].contains("diff"));
    CHECK_FALSE(j["result"].contains("truncated"));
}

TEST_CASE("非递归看不见子目录文件") {
    const auto dir = make_temp_dir();
    std::filesystem::create_directories(dir / "nested");
    { std::ofstream file(dir / "nested" / "probe.txt", std::ios::binary); file << "old\n"; }
    const std::string dir_s = path_utf8(dir);
    // 创建文件也可能改变直接子目录的元数据；这对用例只观察 txt 文件事件。
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    // 仅改已有子文件，避免创建条目合法改变直接子目录的元数据。
    REQUIRE(overwrite_file(dir / "nested" / "probe.txt", "new\n"));
    CmdResult r;
    close_running(proc, r, 9000);
    REQUIRE(r.exit_code == 124);
    const auto timeout = nlohmann::json::parse(strip_cr(r.out));
    CHECK(timeout["ok"] == false);
    CHECK(timeout["error"]["code"] == "timeout");
}

TEST_CASE("--recursive 已有子树能看到 nested/probe.txt") {
    const auto dir = make_temp_dir();
    std::filesystem::create_directories(dir / "nested");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--recursive", "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "nested" / "probe.txt");
        f << "hi\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(jsonl_path_has(r.out, "nested", "probe.txt"));
#ifdef _WIN32
    CHECK(j["result"]["backend"] == "read_directory_changes");
#else
    CHECK(j["result"]["backend"] == "inotify");
#endif
}

TEST_CASE("--recursive 新建子目录补 watch") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--recursive", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    std::filesystem::create_directories(dir / "child");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "child" / "probe.txt");
        f << "hi\n";
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    CmdResult r;
    close_running(proc, r, 2000);
    CHECK(jsonl_path_has(r.out, "child", "probe.txt"));
}

TEST_CASE("--exclude *.tmp 丢掉噪声后看到 keep.txt") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--exclude", "*.tmp"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "noise.tmp");
        f << "tmp\n";
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    {
        std::ofstream f(dir / "keep.txt");
        f << "keep\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["version"] == WATCHFILE_VERSION);
    const auto p = j["result"].value("path", std::string{});
    CHECK(p.find("keep.txt") != std::string::npos);
    CHECK(p.find(".tmp") == std::string::npos);
}

TEST_CASE("--exclude 写在路径前仍丢掉 *.tmp") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {"--exclude", "*.tmp", dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "noise.tmp");
        f << "tmp\n";
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    {
        std::ofstream f(dir / "keep.txt");
        f << "keep\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    const auto p = j["result"].value("path", std::string{});
    CHECK(p.find("keep.txt") != std::string::npos);
    CHECK(p.find(".tmp") == std::string::npos);
}

TEST_CASE("--hash --json 写入普通文件带 64 hex") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--hash", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    publish_complete_file(dir / "probe.txt", "abc");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["version"] == WATCHFILE_VERSION);
    REQUIRE(j["result"].contains("hash"));
    const auto hex = j["result"]["hash"].get<std::string>();
    CHECK(hex == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
}

TEST_CASE("--hash 人类轨含同一 hex") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--hash", "--once", "--timeout", "8s", "--debounce", "0"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    publish_complete_file(dir / "probe.txt", "abc");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("probe.txt") != std::string::npos);
    CHECK(out.find("hash=ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad") != std::string::npos);
}

TEST_CASE("--hash 同内容 touch 丢弃后改内容才输出") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--hash", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    publish_complete_file(dir / "keep.txt", "v1");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    std::filesystem::last_write_time(
        dir / "keep.txt", std::filesystem::file_time_type::clock::now() + std::chrono::seconds(2));
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    REQUIRE(overwrite_file(dir / "keep.txt", "v2"));
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    CmdResult r;
    close_running(proc, r, 2000);
    std::vector<std::string> hashes;
    std::istringstream ss(strip_cr(r.out));
    std::string line;
    while (std::getline(ss, line)) {
        if (line.empty()) {
            continue;
        }
        const auto j = nlohmann::json::parse(line, nullptr, false);
        if (j.is_discarded() || !j.contains("result") || !j["result"].is_object()) {
            continue;
        }
        if (!j["result"].contains("hash") || !j["result"]["hash"].is_string()) {
            continue;
        }
        const auto p = j["result"].value("path", std::string{});
        if (p.find("keep.txt") == std::string::npos) {
            continue;
        }
        hashes.push_back(j["result"]["hash"].get<std::string>());
    }
    REQUIRE(hashes.size() >= 2);
    CHECK(hashes.front() != hashes.back());
    const std::set<std::string> uniq(hashes.begin(), hashes.end());
    CHECK(uniq.size() == hashes.size());
}

TEST_CASE("--diff --json 预置文本改一行含该行") {
    const auto dir = make_temp_dir();
    {
        std::ofstream f(dir / "keep.txt", std::ios::binary);
        f << "line1\nold\nline3\n";
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--diff", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(overwrite_file(dir / "keep.txt", "line1\nCHANGED_LINE\nline3\n"));
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["version"] == WATCHFILE_VERSION);
    REQUIRE(j["result"].contains("diff"));
    REQUIRE(j["result"].contains("truncated"));
    const auto diff = j["result"]["diff"].get<std::string>();
    CHECK(diff.find("CHANGED_LINE") != std::string::npos);
    CHECK(j["result"]["truncated"].get<bool>() == false);
}

TEST_CASE("--diff 人类轨含同一行") {
    const auto dir = make_temp_dir();
    {
        std::ofstream f(dir / "keep.txt", std::ios::binary);
        f << "line1\nold\nline3\n";
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--diff", "--once", "--timeout", "8s", "--debounce", "0"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(overwrite_file(dir / "keep.txt", "line1\nCHANGED_LINE\nline3\n"));
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("keep.txt") != std::string::npos);
    CHECK(out.find("CHANGED_LINE") != std::string::npos);
    CHECK(out.find("--- a/keep.txt") != std::string::npos);
}

TEST_CASE("--diff 新建文件无旧内容省略 diff") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--diff", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "new.txt", std::ios::binary);
        f << "fresh\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK_FALSE(j["result"].contains("diff"));
    CHECK_FALSE(j["result"].contains("truncated"));
}

TEST_CASE("--diff 二进制省略 diff") {
    const auto dir = make_temp_dir();
    {
        std::ofstream f(dir / "bin.dat", std::ios::binary);
        f << 'a' << '\0' << 'b';
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--diff", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "bin.dat", std::ios::binary | std::ios::trunc);
        f << 'c' << '\0' << 'd';
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK_FALSE(j["result"].contains("diff"));
}

TEST_CASE("--diff 超限截断 truncated=true") {
    const auto dir = make_temp_dir();
    std::string old_t;
    std::string new_t;
    for (int i = 0; i < 400; ++i) {
        old_t += "old-line-" + std::to_string(i) + "-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n";
        new_t += "new-line-" + std::to_string(i) + "-yyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy\n";
    }
    {
        std::ofstream f(dir / "big.txt", std::ios::binary);
        f << old_t;
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--diff", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "big.txt", std::ios::binary | std::ios::trunc);
        f << new_t;
    }
    CmdResult r;
    close_running(proc, r, 8000);
    INFO("父等待结果=", r.wait_result, " 子进程终止前退出码=", r.observed_exit,
         " GetExitCodeProcess成功=", r.exit_query_ok, " API错误=", r.exit_query_error,
         " 等待API错误=", r.wait_error, " TerminateProcess成功=", r.terminate_ok,
         " 终止API错误=", r.terminate_error, " 终止后等待=", r.terminate_wait,
         " 终止后等待错误=", r.terminate_wait_error, " 最终退出查询成功=", r.final_exit_query_ok,
         " 最终退出查询错误=", r.final_exit_query_error,
         " stdout读取错误=", r.stdout_pipe_error, " stderr读取错误=", r.stderr_pipe_error,
         " 父强制停止=", r.stopped_by_test, " stdout=", r.out, " stderr=", r.err);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    REQUIRE(j["result"].contains("diff"));
    CHECK(j["result"]["truncated"].get<bool>() == true);
    CHECK(j["result"]["diff"].get<std::string>().size() <= 4096);
}
#endif

#if defined(_WIN32) || defined(__linux__)
TEST_CASE("--once --timeout --initial --then 合法命令后超时 124") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
#ifdef _WIN32
    const auto r = run_watchfile(
        {dir_s, "--once", "--timeout", "200ms", "--initial", "--then", "--", "cmd.exe", "/c", "exit", "0"}, dir);
#else
    const auto r = run_watchfile(
        {dir_s, "--once", "--timeout", "200ms", "--initial", "--then", "--", "/bin/true"}, dir);
#endif
    CHECK(r.exit_code == 124);
}

#if defined(__linux__)
TEST_CASE("Linux --then 运行无 shebang 的可执行脚本") {
    const auto root = make_temp_dir();
    const auto watch = root / "watch";
    std::filesystem::create_directory(watch);
    const auto script = root / "noshebang.sh";
    const auto marker = root / "ran.out";
    {
        std::ofstream out(script, std::ios::binary);
        // 标记放在监视根之外。写在监视目录里会变成 --once 事件，退出码是 0 而不是超时。
        out << "printf 'ran\\n' > ../ran.out\n";
    }
    REQUIRE(::chmod(script.c_str(), 0755) == 0);
    const auto r = run_watchfile({path_utf8(watch), "--once", "--timeout", "200ms", "--initial", "--then", "--",
                                  path_utf8(script)},
                                 watch);
    CHECK(r.exit_code == 124);
    std::ifstream in(marker);
    std::string line;
    std::getline(in, line);
    CHECK(line == "ran");
}
#endif

TEST_CASE("--initial --then 找不到命令立即退出 4") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    const auto r = run_watchfile(
        {dir_s, "--json", "--once", "--timeout", "8s", "--initial", "--then", "--", "no-such-watchfile-cmd-xyz"}, dir);
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "command_not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("无 --initial 时 --then 找不到命令空闲超时仍 124") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    const auto r = run_watchfile(
        {dir_s, "--once", "--timeout", "200ms", "--then", "--", "no-such-watchfile-cmd-xyz"}, dir);
    CHECK(r.exit_code == 124);
}

TEST_CASE("--once --initial --then 非 0 退出 1 且 result 为 null") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
#ifdef _WIN32
    const auto r = run_watchfile({dir_s, "--json", "--once", "--timeout", "8s", "--initial", "--then", "--", "cmd.exe",
                                  "/c", "exit", "1"},
                                 dir);
#else
    const auto r =
        run_watchfile({dir_s, "--json", "--once", "--timeout", "8s", "--initial", "--then", "--", "/bin/false"}, dir);
#endif
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "then_failed");
    CHECK(j["result"].is_null());
}

TEST_CASE("--once --then 成功启动后退出 126 与 127 保留 then_exit_code") {
    const std::string echo = WATCHFILE_ARGV_ECHO;
    for (const int code : {126, 127}) {
        const auto dir = make_temp_dir();
        const std::string dir_s = path_utf8(dir);
        Running proc;
        REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--then", "--", echo,
                                  "exit", std::to_string(code)},
                                 proc));
        std::this_thread::sleep_for(std::chrono::milliseconds(400));
        {
            std::ofstream f(dir / "probe.txt");
            f << "hi\n";
        }
        CmdResult r;
        close_running(proc, r, 8000);
        REQUIRE(r.exit_code == 1);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "then_failed");
        REQUIRE(j["result"].is_object());
        CHECK(j["result"]["then_exit_code"] == code);
    }
}
#endif

#ifdef _WIN32
TEST_CASE("--once --then 找不到命令退出 4") {
    const auto dir = make_temp_dir();
    const auto diru8 = dir.u8string();
    const std::string dir_s(diru8.begin(), diru8.end());
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--then", "--", "no-such-watchfile-cmd-xyz"},
        proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "probe.txt");
        f << "hi\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "command_not_found");
}

TEST_CASE("--once --then 非 0 退出 1") {
    const auto dir = make_temp_dir();
    const auto diru8 = dir.u8string();
    const std::string dir_s(diru8.begin(), diru8.end());
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--then", "--", "cmd.exe", "/c", "exit", "1"},
        proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "probe.txt");
        f << "hi\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "then_failed");
    REQUIRE(j["result"].is_object());
    CHECK(j["result"]["then_exit_code"] == 1);
}
#endif

#if defined(_WIN32) || defined(__linux__)

namespace {

void write_text(const std::filesystem::path& path, std::string_view text) {
    std::ofstream out(path, std::ios::binary);
    out << text;
}

std::vector<std::string> then_exit_zero() {
#ifdef _WIN32
    return {"--then", "--", "cmd.exe", "/c", "exit", "0"};
#else
    return {"--then", "--", "/bin/true"};
#endif
}

void require_rename(const std::filesystem::path& from, const std::filesystem::path& to) {
    std::error_code ec;
    std::filesystem::rename(from, to, ec);
    INFO(from.string());
    INFO(to.string());
    INFO(ec.message());
    REQUIRE_FALSE(ec);
}

}  // namespace

TEST_CASE("--ext txt 丢掉 noise.log 后看到 keep.txt") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["version"] == WATCHFILE_VERSION);
    const auto p = j["result"].value("path", std::string{});
    CHECK(p.find("keep.txt") != std::string::npos);
    CHECK(p.find("noise.log") == std::string::npos);
    CHECK_FALSE(j["result"].contains("ext"));
    CHECK_FALSE(j["result"].contains("hash"));
    CHECK_FALSE(j["result"].contains("diff"));
}

TEST_CASE("--ext 重复并集保留 txt 与 md，大小写和其它后缀仍丢掉") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running md;
    REQUIRE(start_watchfile(
        {"--ext=txt", dir_s, "--ext", "md", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, md));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(md));
    write_text(dir / "notes.TXT", "upper\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(md));
    write_text(dir / "keep.md", "md\n");
    CmdResult md_result;
    close_running(md, md_result, 8000);
    REQUIRE(md_result.exit_code == 0);
    const auto md_json = nlohmann::json::parse(strip_cr(md_result.out));
    CHECK(md_json["version"] == WATCHFILE_VERSION);
    const auto md_path = md_json["result"].value("path", std::string{});
    CHECK(md_path.find("keep.md") != std::string::npos);
    CHECK(md_path.find("noise.log") == std::string::npos);
    CHECK(md_path.find("notes.TXT") == std::string::npos);

    Running txt;
    REQUIRE(start_watchfile(
        {dir_s, "--ext", "txt", "--ext=md", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, txt));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "other.TXT", "upper\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(txt));
    write_text(dir / "keep.txt", "txt\n");
    CmdResult txt_result;
    close_running(txt, txt_result, 8000);
    REQUIRE(txt_result.exit_code == 0);
    const auto txt_json = nlohmann::json::parse(strip_cr(txt_result.out));
    const auto txt_path = txt_json["result"].value("path", std::string{});
    CHECK(txt_path.find("keep.txt") != std::string::npos);
    CHECK(txt_path.find("other.TXT") == std::string::npos);
    CHECK(txt_path.find("keep.md") == std::string::npos);
}

TEST_CASE("--ext 人类轨只打印命中路径") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--ext", ".txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("keep.txt") != std::string::npos);
    CHECK(out.find("noise.log") == std::string::npos);
}

TEST_CASE("--ext 后缀边界：.env、无后缀、大小写不一致不结束") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / ".env", "secret\n");
    write_text(dir / "README", "readme\n");
    write_text(dir / "notes.TXT", "upper\n");
#if !defined(_WIN32)
    write_text(dir / "trail.", "dot\n");
#endif
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    const auto p = j["result"].value("path", std::string{});
    CHECK(p.find("keep.txt") != std::string::npos);
    CHECK(p.find("README") == std::string::npos);
    CHECK(p.find("notes.TXT") == std::string::npos);
}

TEST_CASE("--ext env 不匹配 .env，匹配 note.env") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "env"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / ".env", "secret\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "note.env", "note\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto p = nlohmann::json::parse(strip_cr(r.out))["result"].value("path", std::string{});
    CHECK(p.find("note.env") != std::string::npos);
    CHECK(p != ".env");
}

TEST_CASE("--ext 词法命中名为 keep.txt 的目录") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    std::filesystem::create_directory(dir / "keep.txt");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto p = nlohmann::json::parse(strip_cr(r.out))["result"].value("path", std::string{});
    CHECK(p.find("keep.txt") != std::string::npos);
}

TEST_CASE("--ext rename 新名命中则保留") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    require_rename(dir / "noise.log", dir / "keep.txt");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["kind"] == "renamed");
    CHECK(j["result"].value("path", std::string{}).find("keep.txt") != std::string::npos);
    CHECK(j["result"].value("old_path", std::string{}).find("noise.log") != std::string::npos);
}

TEST_CASE("--ext rename 旧名命中则保留") {
    const auto dir = make_temp_dir();
    write_text(dir / "keep.txt", "keep\n");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    require_rename(dir / "keep.txt", dir / "gone.md");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["kind"] == "renamed");
    CHECK(j["result"].value("path", std::string{}).find("gone.md") != std::string::npos);
    CHECK(j["result"].value("old_path", std::string{}).find("keep.txt") != std::string::npos);
}

#ifdef __linux__
TEST_CASE("inotify 跨读取配对重命名，移出仍能在期限内交付") {
    using namespace watchfile::core;
    const auto dir = make_temp_dir();
    const auto outside = make_temp_dir();
    write_text(dir / "keep.txt", "keep\n");
    WatchConfig config;
    config.watch_dir = dir;
    config.user_path = path_utf8(dir);
    config.filter_utf8 = "keep.txt";
    auto opened = open_watch(config);
    REQUIRE(opened.watcher != nullptr);
    SUBCASE("IN_MOVED_FROM 恰好填满 4096 字节，下一次 read 才能取得新名") {
        // 先排队 127 条 32 字节的短名事件。文件过滤在读取之后，不影响缓冲区边界。
        for (int i = 0; i < 127; ++i) {
            REQUIRE(std::filesystem::create_directory(dir / std::to_string(i)));
        }
        require_rename(dir / "keep.txt", dir / "dropped.tmp");
        const auto batch = opened.watcher->wait(std::chrono::seconds{1});
        REQUIRE(batch.events.size() == 1);
        const auto& event = batch.events.front();
        CHECK(event.kind == EventKind::Renamed);
        CHECK(event.path == "dropped.tmp");
        CHECK(event.old_path == "keep.txt");
        CHECK(event_ext_allowed(event.path, event.old_path, {"txt"}));
        CHECK(event_excluded(event.path, event.old_path, {"*.tmp"}));
    }
    SUBCASE("移出监视目录没有配对，不能等待下一条无关事件") {
        require_rename(dir / "keep.txt", outside / "gone.txt");
        const auto batch = opened.watcher->wait(std::chrono::milliseconds{1});
        REQUIRE(batch.events.size() == 1);
        CHECK(batch.events.front().kind == EventKind::Deleted);
        CHECK(batch.events.front().path == "keep.txt");
        CHECK(opened.watcher->wait(std::chrono::milliseconds{0}).events.empty());
    }
}
#endif

TEST_CASE("--exclude 任一侧命中优先于 --ext") {
    const auto dir = make_temp_dir();
    write_text(dir / "keep.txt", "keep\n");
    write_text(dir / "noise.tmp", "tmp\n");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--exclude", "*.tmp",
                             "--ext", "txt"},
                            proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    require_rename(dir / "keep.txt", dir / "dropped.tmp");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(proc));
    require_rename(dir / "noise.tmp", dir / "also-dropped.txt");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(proc));
    write_text(dir / "other.txt", "other\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto p = nlohmann::json::parse(strip_cr(r.out))["result"].value("path", std::string{});
    CHECK(p.find("other.txt") != std::string::npos);
    CHECK(p.find("dropped.tmp") == std::string::npos);
    CHECK(p.find("also-dropped.txt") == std::string::npos);
}

TEST_CASE("--ext 全过滤不延长防抖，once 仍超时 124") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--once", "--timeout", "3s", "--debounce", "30s", "--json", "--ext", "txt"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(300));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(process_alive(proc));
    CmdResult r;
    close_running(proc, r, 5000);
    REQUIRE(r.exit_code == 124);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "timeout");
    CHECK(j["result"].is_null());
}

TEST_CASE("--ext 与 --then：噪声不跑命令，命中后退出 0") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    std::vector<std::string> args = {dir_s, "--once", "--timeout", "8s", "--debounce", "0", "--json", "--ext", "txt"};
    const auto then_args = then_exit_zero();
    args.insert(args.end(), then_args.begin(), then_args.end());
    Running proc;
    REQUIRE(start_watchfile(args, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"].value("path", std::string{}).find("keep.txt") != std::string::npos);
    CHECK(j["result"]["then_exit_code"] == 0);
}

TEST_CASE("--ext 与 --hash：噪声不结束，命中文件带 hex") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--hash", "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "abc");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    require_rename(dir / "noise.log", dir / "keep.txt");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["kind"] == "renamed");
    CHECK(j["result"].value("old_path", std::string{}).find("noise.log") != std::string::npos);
    CHECK(j["result"].value("path", std::string{}).find("keep.txt") != std::string::npos);
    CHECK(j["result"]["hash"] == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    CHECK_FALSE(j["result"].contains("diff"));
}

TEST_CASE("--ext 与 --diff：噪声不结束，命中文件带 diff") {
    const auto dir = make_temp_dir();
    write_text(dir / "keep.txt", "old\n");
    write_text(dir / "noise.log", "log\n");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--diff", "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(overwrite_file(dir / "noise.log", "CHANGED_LOG\n"));
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    REQUIRE(overwrite_file(dir / "keep.txt", "CHANGED_EXT\n"));
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"].value("path", std::string{}).find("keep.txt") != std::string::npos);
    REQUIRE(j["result"].contains("diff"));
    CHECK(j["result"]["diff"].get<std::string>().find("CHANGED_EXT") != std::string::npos);
    CHECK(j["result"]["diff"].get<std::string>().find("CHANGED_LOG") == std::string::npos);
}

TEST_CASE("--ext 不是读取隔离：被滤修改不更新 diff 快照，rename 后相对启动预读") {
    const auto dir = make_temp_dir();
    write_text(dir / "notes.log", "OLDLOG\n");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--diff", "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    REQUIRE(overwrite_file(dir / "notes.log", "NEWLOG\n"));
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    require_rename(dir / "notes.log", dir / "notes.txt");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["kind"] == "renamed");
    CHECK(j["result"].value("path", std::string{}).find("notes.txt") != std::string::npos);
    REQUIRE(j["result"].contains("diff"));
    const auto diff = j["result"]["diff"].get<std::string>();
    CHECK(diff.find("OLDLOG") != std::string::npos);
    CHECK(diff.find("NEWLOG") != std::string::npos);
}

TEST_CASE("--ext 无后缀目录创建、移入、改名后仍监视匹配文件") {
    const auto dir = make_temp_dir();
    const auto outside = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--recursive", "--ext", "txt", "--once", "--timeout", "8s", "--debounce", "0",
                             "--json"},
                            proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    std::filesystem::create_directories(dir / "stage");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    std::filesystem::create_directories(outside / "incoming");
    require_rename(outside / "incoming", dir / "stage" / "incoming");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    require_rename(dir / "stage" / "incoming", dir / "stage" / "final");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    write_text(dir / "stage" / "final" / "noise.log", "log\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "stage" / "final" / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    CHECK(jsonl_path_has(r.out, "final", "keep.txt"));
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    const auto p = j["result"].value("path", std::string{});
    CHECK(p.find("noise.log") == std::string::npos);
}

void expect_poll_kind(const std::filesystem::path& dir, const char* kind, bool human) {
    const std::string dir_s = path_utf8(dir);
    std::vector<std::string> args = {dir_s, "--poll", "100ms", "--once", "--timeout", "8s", "--debounce", "0"};
    if (!human) {
        args.push_back("--json");
    } else {
        args.push_back("-v");
    }
    Running proc;
    REQUIRE(start_watchfile(args, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    if (std::string(kind) == "created") {
        std::ofstream f(dir / "probe.txt");
        f << "created\n";
    } else if (std::string(kind) == "modified") {
        REQUIRE(overwrite_file(dir / "probe.txt", "modified-body\n"));
    } else {
        std::filesystem::remove(dir / "probe.txt");
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find('\\') == std::string::npos);
    if (human) {
        CHECK(out.find(kind) != std::string::npos);
        CHECK(out.find("probe.txt") != std::string::npos);
        CHECK(out.find("backend=poll") != std::string::npos);
        return;
    }
    const auto j = nlohmann::json::parse(out);
    CHECK(j["ok"] == true);
    CHECK(j["version"] == WATCHFILE_VERSION);
    CHECK(j["result"]["kind"] == kind);
    CHECK(j["result"]["path"] == "probe.txt");
    CHECK(j["result"]["backend"] == "poll");
    CHECK(j["result"]["old_path"].is_null());
    CHECK_FALSE(j["result"].contains("hash"));
    CHECK_FALSE(j["result"].contains("diff"));
    CHECK_FALSE(j["result"].contains("truncated"));
}

TEST_CASE("--poll 最大合法间隔不提前采集，最大超时仍能收到变化") {
    const auto limit = std::to_string(milliseconds_rep_limit()) + "ms";
    const auto dir = make_temp_dir();
    const auto marker = dir / "record.txt";
    // 轮询后端在 --initial 之前完成基线快照，助手创建文件，无需猜测启动耗时。
    auto run = [&](const std::string& timeout, const std::string& interval, const std::string& debounce, int expected) {
        Running proc;
        REQUIRE(start_watchfile({path_utf8(dir), "--once", "--json", "--timeout", timeout, "--poll", interval,
                                 "--debounce", debounce, "--initial", "--then", "--", WATCHFILE_ARGV_ECHO,
                                 "dump", path_utf8(marker)}, proc));
        CmdResult r;
        close_running(proc, r, 5000);
        REQUIRE_FALSE(r.stopped_by_test);
        REQUIRE(r.exit_code == expected);
        CHECK(r.err.empty());
        CHECK(std::filesystem::is_regular_file(marker));
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        if (expected == 124) {
            CHECK(j["ok"] == false);
            CHECK(j["error"]["code"] == "timeout");
        } else {
            CHECK(j["ok"] == true);
            CHECK(j["result"]["backend"] == "poll");
            CHECK(j["result"]["path"] == "record.txt");
            CHECK(j["result"]["then_exit_code"] == 0);
        }
    };
    SUBCASE("最大超时") { run(limit, "50ms", "0", 0); }
    SUBCASE("最大轮询间隔") { run("500ms", limit, "0", 124); }
    SUBCASE("超时时已有待输出事件") { run("1000ms", "50ms", limit, 0); }
    SUBCASE("零超时") { run("0", "50ms", "0", 124); }
}

TEST_CASE("--poll 创建、修改、删除：人类轨与 JSON") {
    {
        const auto dir = make_temp_dir();
        expect_poll_kind(dir, "created", true);
    }
    {
        const auto dir = make_temp_dir();
        expect_poll_kind(dir, "created", false);
    }
    {
        const auto dir = make_temp_dir();
        write_text(dir / "probe.txt", "old\n");
        expect_poll_kind(dir, "modified", true);
    }
    {
        const auto dir = make_temp_dir();
        write_text(dir / "probe.txt", "old\n");
        expect_poll_kind(dir, "modified", false);
    }
    {
        const auto dir = make_temp_dir();
        write_text(dir / "probe.txt", "gone\n");
        expect_poll_kind(dir, "deleted", true);
    }
    {
        const auto dir = make_temp_dir();
        write_text(dir / "probe.txt", "gone\n");
        expect_poll_kind(dir, "deleted", false);
    }
}

TEST_CASE("--poll --recursive 子目录路径使用 /") {
    const auto dir = make_temp_dir();
    std::filesystem::create_directories(dir / "nested");
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile(
        {dir_s, "--poll", "100ms", "--recursive", "--once", "--timeout", "8s", "--debounce", "0", "--json"}, proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    {
        std::ofstream f(dir / "nested" / "probe.txt");
        f << "nested\n";
    }
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["backend"] == "poll");
    CHECK(j["result"]["kind"] == "created");
    CHECK(j["result"]["path"] == "nested/probe.txt");
    CHECK(j["result"]["path"].get<std::string>().find('\\') == std::string::npos);
}

TEST_CASE("--poll 组合 --ext 与 --exclude") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    Running proc;
    REQUIRE(start_watchfile({dir_s, "--poll", "100ms", "--ext", "txt", "--exclude", "*.log", "--once", "--timeout", "8s",
                             "--debounce", "0", "--json"},
                            proc));
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    write_text(dir / "noise.log", "log\n");
    write_text(dir / "noise.tmp", "tmp\n");
    std::this_thread::sleep_for(std::chrono::milliseconds(500));
    REQUIRE(process_alive(proc));
    write_text(dir / "keep.txt", "keep\n");
    CmdResult r;
    close_running(proc, r, 8000);
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["backend"] == "poll");
    const auto path = j["result"].value("path", std::string{});
    CHECK(path.find("keep.txt") != std::string::npos);
    CHECK(path.find("noise") == std::string::npos);
    CHECK(path.find('\\') == std::string::npos);
}

TEST_CASE("--initial 不受 --ext 影响，空闲仍 124") {
    const auto dir = make_temp_dir();
    const std::string dir_s = path_utf8(dir);
    std::vector<std::string> args = {dir_s, "--once", "--timeout", "200ms", "--ext", "txt", "--initial"};
    const auto then_args = then_exit_zero();
    args.insert(args.end(), then_args.begin(), then_args.end());
    const auto r = run_watchfile(args, dir);
    CHECK(r.exit_code == 124);
}

#endif

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_watchfile({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("watchfile watchfile-demo --once");
    REQUIRE(first != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto bad = run_watchfile({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}
