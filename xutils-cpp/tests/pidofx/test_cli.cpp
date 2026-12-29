#include "cli/help.hpp"
#include "core/started.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cstdint>
#include <ctime>
#include <filesystem>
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
#include <windows.h>
#endif

#if defined(__linux__)
#include <sys/prctl.h>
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

CmdResult run_pidofx(const std::vector<std::string>& args, bool broken_stdout = false) {
    CmdResult r;
    const std::filesystem::path exe{PIDOFX_EXECUTABLE};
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
    const std::wstring workdir = utf8_to_wide(PIDOFX_REPO_ROOT);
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

#else

#include <cstdio>
#include <sys/wait.h>
#include <unistd.h>

CmdResult run_pidofx(const std::vector<std::string>& args) {
    CmdResult r;
    const std::string exe = PIDOFX_EXECUTABLE;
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
        if (chdir(PIDOFX_REPO_ROOT) != 0) {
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

#endif

std::string strip_cr(std::string s) {
    s.erase(std::remove(s.begin(), s.end(), '\r'), s.end());
    return s;
}

}  // namespace

TEST_CASE("--help 含十三条示例与退出码表") {
    const auto r = run_pidofx({"--help"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK(out.find(std::string(pidofx::cli::kExampleSelf)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJson)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleCommandLine)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJsonCommandLine)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleParent)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJsonParent)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExamplePaths)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJsonPaths)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleStarted)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJsonStarted)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleMemory)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleJsonMemory)) != std::string::npos);
    CHECK(out.find(std::string(pidofx::cli::kExampleDiagnostics)) != std::string::npos);
    CHECK(out.find("ppid_status") != std::string::npos);
    CHECK(out.find("当前可见") != std::string::npos);
    CHECK(out.find("15 字节") != std::string::npos);
    CHECK(out.find("TASK_COMM_LEN") != std::string::npos);
    CHECK(out.find("当前 pidofx 只按进程名匹配") != std::string::npos);
    CHECK(out.find("退出码：") != std::string::npos);
}

TEST_CASE("示例 1：pidofx pidofx 退出 0") {
    const auto r = run_pidofx({"pidofx"});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
}

TEST_CASE("示例 2：pidofx --json pidofx envelope") {
    const auto r = run_pidofx({"--json", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["command"] == "pidofx");
    CHECK(j["ok"] == true);
    CHECK(j["error"].is_null());
    CHECK(j["result"]["platform"].is_string());
    CHECK(j["result"]["queries"].is_array());
    CHECK(j["result"]["queries"][0] == "pidofx");
    CHECK(j["result"]["processes"].is_array());
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    CHECK(j["result"]["processes"][0]["pid"].is_number_unsigned());
    CHECK(j["result"]["processes"][0]["name"].is_string());
    CHECK_FALSE(j["result"]["processes"][0].contains("command_line"));
    CHECK_FALSE(j["result"]["processes"][0].contains("ppid"));
    CHECK_FALSE(j["result"]["processes"][0].contains("ppid_status"));
    CHECK_FALSE(j["result"]["processes"][0].contains("exe_path"));
    CHECK_FALSE(j["result"]["processes"][0].contains("started_at"));
    CHECK_FALSE(j["result"]["processes"][0].contains("rss_bytes"));
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
}

TEST_CASE("-V 输出版本") {
    const auto r = run_pidofx({"-V"});
    REQUIRE(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("pidofx " PIDOFX_VERSION) != std::string::npos);
}

TEST_CASE("未知选项给出中文指引，JSON 保留原始解析错误") {
    const auto human = run_pidofx({"--xutils-unknown-option"});
    REQUIRE(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK(human.err.find("参数错误") != std::string::npos);
    CHECK(human.err.find("pidofx --help") != std::string::npos);
    const auto machine = run_pidofx({"--json", "--xutils-unknown-option"});
    REQUIRE(machine.exit_code == 2);
    CHECK(machine.err.empty());
    const auto body = nlohmann::json::parse(machine.out);
    CHECK(body["error"]["code"] == "usage_error");
    const auto cause = body["error"]["message"].get<std::string>();
    CHECK_FALSE(cause.empty());
    CHECK(cause.find("pidofx --help") == std::string::npos);
    CHECK(cause == "names is required");
    CHECK(human.err.find("无法识别参数：--xutils-unknown-option") != std::string::npos);
    CHECK(human.err.find(cause) == std::string::npos);
}

TEST_CASE("未知 flag 退出 2") {
    const auto r = run_pidofx({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("无进程名退出 2") {
    const auto r = run_pidofx({});
    CHECK(r.exit_code == 2);
}

TEST_CASE("空进程名退出 3") {
    const auto r = run_pidofx({""});
    CHECK(r.exit_code == 3);
    const auto js = run_pidofx({"--json", ""});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("零匹配退出 1") {
    const auto r = run_pidofx({"--json", "no-such-pidofx-name-xyz"});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_match");
    CHECK(j["result"].is_null());
}

TEST_CASE("示例 3：pidofx --command-line pidofx 退出 0") {
    const auto r = run_pidofx({"--command-line", "pidofx"});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
}

TEST_CASE("示例 4：按命令行匹配的 JSON 不回显原文或查询词") {
    const auto r = run_pidofx({"--json", "--command-line", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    REQUIRE(j["result"]["processes"].is_array());
    REQUIRE_FALSE(j["result"]["processes"].empty());
    CHECK(j["result"]["processes"][0]["pid"].is_number_unsigned());
    CHECK(j["result"]["processes"][0]["name"].is_string());
    CHECK_FALSE(j["result"]["processes"][0].contains("command_line"));
    CHECK(j["result"]["queries"].is_null());
    CHECK(j["result"]["command_line_unavailable"].is_number_unsigned());
    CHECK_FALSE(j["result"]["processes"][0].contains("ppid"));
    CHECK_FALSE(j["result"]["processes"][0].contains("ppid_status"));
    CHECK_FALSE(j["result"]["processes"][0].contains("exe_path"));
    CHECK_FALSE(j["result"]["processes"][0].contains("started_at"));
    CHECK_FALSE(j["result"]["processes"][0].contains("rss_bytes"));
}

TEST_CASE("-v --command-line 人类轨仅 PID 和名称") {
    const auto r = run_pidofx({"-v", "--command-line", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    const auto tab1 = line.find('\t');
    REQUIRE(tab1 != std::string::npos);
    CHECK(line.find('\t', tab1 + 1) == std::string::npos);
}

TEST_CASE("显式显示命令行不改变进程名匹配方式") {
    const auto report = run_pidofx({"--show-command-line", "--json", "pidofx"});
    REQUIRE(report.exit_code == 0);
    const auto result = nlohmann::json::parse(report.out).at("result");
    CHECK(result.at("queries") == nlohmann::json::array({"pidofx"}));
    CHECK(result.at("command_line_unavailable").is_number_unsigned());
    bool found_self = false;
    for (const auto& row : result.at("processes")) {
        const auto& value = row.at("command_line");
        if (value.is_string() && value.get<std::string>().find("--show-command-line") != std::string::npos)
            found_self = true;
    }
    CHECK(found_self);
}

bool parse_rfc3339_parts(std::string_view s, int& y, int& mo, int& d, int& h, int& mi, int& se) {
    if (s.size() != 20 || s[4] != '-' || s[7] != '-' || s[10] != 'T' || s[13] != ':' || s[16] != ':' || s[19] != 'Z') {
        return false;
    }
    auto digits = [&](std::size_t off, std::size_t n, int& out) {
        out = 0;
        for (std::size_t i = 0; i < n; ++i) {
            const char c = s[off + i];
            if (c < '0' || c > '9') {
                return false;
            }
            out = out * 10 + (c - '0');
        }
        return true;
    };
    return digits(0, 4, y) && digits(5, 2, mo) && digits(8, 2, d) && digits(11, 2, h) && digits(14, 2, mi) &&
           digits(17, 2, se);
}

bool is_rfc3339_utc(std::string_view s) {
    int y = 0;
    int mo = 0;
    int d = 0;
    int h = 0;
    int mi = 0;
    int se = 0;
    if (!parse_rfc3339_parts(s, y, mo, d, h, mi, se)) {
        return false;
    }
    return y >= 1970 && mo >= 1 && mo <= 12 && d >= 1 && d <= 31 && h >= 0 && h <= 23 && mi >= 0 && mi <= 59 &&
           se >= 0 && se <= 60;
}

std::int64_t rfc3339_to_unix(std::string_view s) {
    std::tm tm{};
    int y = 0;
    int mo = 0;
    int d = 0;
    int h = 0;
    int mi = 0;
    int se = 0;
    if (!parse_rfc3339_parts(s, y, mo, d, h, mi, se)) {
        return -1;
    }
    tm.tm_year = y - 1900;
    tm.tm_mon = mo - 1;
    tm.tm_mday = d;
    tm.tm_hour = h;
    tm.tm_min = mi;
    tm.tm_sec = se;
#ifdef _WIN32
    return static_cast<std::int64_t>(_mkgmtime(&tm));
#else
    return static_cast<std::int64_t>(timegm(&tm));
#endif
}

bool is_decimal_uint(std::string_view s) {
    if (s.empty()) {
        return false;
    }
    for (char c : s) {
        if (c < '0' || c > '9') {
            return false;
        }
    }
    return true;
}

TEST_CASE("示例 5：pidofx --parent pidofx 人类轨 pid TAB ppid") {
    const auto r = run_pidofx({"--parent", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    std::size_t start = 0;
    int lines = 0;
    while (start < out.size()) {
        auto nl = out.find('\n', start);
        const std::string line = out.substr(start, nl == std::string::npos ? std::string::npos : nl - start);
        if (!line.empty()) {
            const auto tab = line.find('\t');
            REQUIRE(tab != std::string::npos);
            CHECK(is_decimal_uint(line.substr(0, tab)));
            CHECK(is_decimal_uint(line.substr(tab + 1)));
            CHECK(line.find('\t', tab + 1) == std::string::npos);
            ++lines;
        }
        if (nl == std::string::npos) {
            break;
        }
        start = nl + 1;
    }
    CHECK(lines >= 1);
}

TEST_CASE("示例 6：pidofx --json --parent pidofx 含 ppid") {
    const auto r = run_pidofx({"--json", "--parent", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    REQUIRE(j["result"]["processes"].is_array());
    REQUIRE_FALSE(j["result"]["processes"].empty());
    for (const auto& p : j["result"]["processes"]) {
        CHECK(p["pid"].is_number_unsigned());
        CHECK(p["name"].is_string());
        CHECK(p["ppid"].is_number_unsigned());
        CHECK_FALSE(p.contains("ppid_status"));
        CHECK_FALSE(p.contains("command_line"));
        CHECK_FALSE(p.contains("exe_path"));
        CHECK_FALSE(p.contains("started_at"));
        CHECK_FALSE(p.contains("rss_bytes"));
    }
}

TEST_CASE("示例 13：pidofx --json --parent --diagnostics pidofx") {
    const auto r = run_pidofx({"--json", "--parent", "--diagnostics", "pidofx"});
    REQUIRE(r.exit_code == 0);
    REQUIRE(r.err.empty());
    const auto j = nlohmann::json::parse(r.out);
    REQUIRE(j["ok"] == true);
    bool available = false;
    for (const auto& row : j["result"]["processes"]) {
        REQUIRE(row["ppid"].is_number_unsigned());
        REQUIRE(row["ppid_status"].is_string());
        if (row["ppid_status"] == "available") {
            available = true;
        } else {
            CHECK(row["ppid_status"] == "unavailable");
            CHECK(row["ppid"] == 0);
        }
    }
    CHECK(available);
}

TEST_CASE("单独启用父进程诊断为用法错误") {
    const auto human = run_pidofx({"--diagnostics", "pidofx"});
    CHECK(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK(human.err.find("--parent") != std::string::npos);
    const auto machine = run_pidofx({"--json", "--diagnostics", "pidofx"});
    CHECK(machine.exit_code == 2);
    const auto j = nlohmann::json::parse(machine.out);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("-q --parent 人类轨仍一行一个 PID") {
    const auto r = run_pidofx({"-q", "--parent", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    CHECK(line.find('\t') == std::string::npos);
    CHECK(is_decimal_uint(line));
}

TEST_CASE("-v --parent 人类轨三列") {
    const auto r = run_pidofx({"-v", "--parent", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    const auto tab1 = line.find('\t');
    REQUIRE(tab1 != std::string::npos);
    const auto tab2 = line.find('\t', tab1 + 1);
    REQUIRE(tab2 != std::string::npos);
    CHECK(is_decimal_uint(line.substr(0, tab1)));
    CHECK(is_decimal_uint(line.substr(tab1 + 1, tab2 - tab1 - 1)));
}

TEST_CASE("示例 7：pidofx --paths pidofx 人类轨 pid TAB exe_path") {
    const auto r = run_pidofx({"--paths", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    std::size_t start = 0;
    int lines = 0;
    while (start < out.size()) {
        auto nl = out.find('\n', start);
        const std::string line = out.substr(start, nl == std::string::npos ? std::string::npos : nl - start);
        if (!line.empty()) {
            const auto tab = line.find('\t');
            REQUIRE(tab != std::string::npos);
            CHECK(is_decimal_uint(line.substr(0, tab)));
            ++lines;
        }
        if (nl == std::string::npos) {
            break;
        }
        start = nl + 1;
    }
    CHECK(lines >= 1);
}

TEST_CASE("示例 8：pidofx --json --paths pidofx 含 exe_path") {
    const auto r = run_pidofx({"--json", "--paths", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    REQUIRE(j["result"]["processes"].is_array());
    REQUIRE_FALSE(j["result"]["processes"].empty());
    bool saw_self_path = false;
    for (const auto& p : j["result"]["processes"]) {
        CHECK(p["pid"].is_number_unsigned());
        CHECK(p["name"].is_string());
        CHECK(p.contains("exe_path"));
        const bool path_ok = p["exe_path"].is_string() || p["exe_path"].is_null();
        CHECK(path_ok);
        CHECK_FALSE(p.contains("command_line"));
        CHECK_FALSE(p.contains("ppid"));
        CHECK_FALSE(p.contains("started_at"));
        CHECK_FALSE(p.contains("rss_bytes"));
        if (p["exe_path"].is_string()) {
            auto path = p["exe_path"].get<std::string>();
            for (char& c : path) {
                if (c >= 'A' && c <= 'Z') {
                    c = static_cast<char>(c - 'A' + 'a');
                }
            }
            if (path.find("pidofx") != std::string::npos) {
                saw_self_path = true;
            }
        }
    }
    CHECK(saw_self_path);
}

TEST_CASE("-q --paths 人类轨仍一行一个 PID") {
    const auto r = run_pidofx({"-q", "--paths", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    CHECK(line.find('\t') == std::string::npos);
    CHECK(is_decimal_uint(line));
}

TEST_CASE("-v --paths 人类轨三列") {
    const auto r = run_pidofx({"-v", "--paths", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    const auto tab1 = line.find('\t');
    REQUIRE(tab1 != std::string::npos);
    const auto tab2 = line.find('\t', tab1 + 1);
    REQUIRE(tab2 != std::string::npos);
    CHECK(is_decimal_uint(line.substr(0, tab1)));
}

TEST_CASE("示例 9：pidofx --started pidofx 人类轨 pid TAB started_at") {
    const auto r = run_pidofx({"--started", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    std::size_t start = 0;
    int lines = 0;
    while (start < out.size()) {
        auto nl = out.find('\n', start);
        const std::string line = out.substr(start, nl == std::string::npos ? std::string::npos : nl - start);
        if (!line.empty()) {
            const auto tab = line.find('\t');
            REQUIRE(tab != std::string::npos);
            CHECK(is_decimal_uint(line.substr(0, tab)));
            const auto rest = line.substr(tab + 1);
            CHECK(line.find('\t', tab + 1) == std::string::npos);
            if (!rest.empty()) {
                CHECK(is_rfc3339_utc(rest));
            }
            ++lines;
        }
        if (nl == std::string::npos) {
            break;
        }
        start = nl + 1;
    }
    CHECK(lines >= 1);
}

TEST_CASE("示例 10：pidofx --json --started pidofx 含 started_at") {
    const auto r = run_pidofx({"--json", "--started", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    REQUIRE(j["result"]["processes"].is_array());
    REQUIRE_FALSE(j["result"]["processes"].empty());
    bool saw_rfc = false;
    for (const auto& p : j["result"]["processes"]) {
        CHECK(p["pid"].is_number_unsigned());
        CHECK(p["name"].is_string());
        CHECK(p.contains("started_at"));
        const bool ok = p["started_at"].is_string() || p["started_at"].is_null();
        CHECK(ok);
        CHECK_FALSE(p.contains("command_line"));
        CHECK_FALSE(p.contains("ppid"));
        CHECK_FALSE(p.contains("exe_path"));
        CHECK_FALSE(p.contains("rss_bytes"));
        if (!p["started_at"].is_string()) {
            continue;
        }
        const auto ts = p["started_at"].get<std::string>();
        CHECK(is_rfc3339_utc(ts));
        saw_rfc = true;
#ifdef _WIN32
        const auto pid = p["pid"].get<std::uint32_t>();
        const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
        if (proc != nullptr) {
            FILETIME create{};
            FILETIME exit_t{};
            FILETIME kernel{};
            FILETIME user{};
            if (GetProcessTimes(proc, &create, &exit_t, &kernel, &user) != 0) {
                ULARGE_INTEGER u{};
                u.LowPart = create.dwLowDateTime;
                u.HighPart = create.dwHighDateTime;
                const auto unix = pidofx::core::filetime_100ns_to_unix_sec(u.QuadPart);
                const auto got = rfc3339_to_unix(ts);
                if (unix && got >= 0) {
                    const auto diff = *unix > got ? *unix - got : got - *unix;
                    CHECK(diff <= 2);
                }
            }
            CloseHandle(proc);
        }
#endif
    }
    CHECK(saw_rfc);
}

TEST_CASE("-q --started 人类轨仍一行一个 PID") {
    const auto r = run_pidofx({"-q", "--started", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    CHECK(line.find('\t') == std::string::npos);
    CHECK(is_decimal_uint(line));
}

TEST_CASE("-v --started 人类轨三列") {
    const auto r = run_pidofx({"-v", "--started", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    const auto tab1 = line.find('\t');
    REQUIRE(tab1 != std::string::npos);
    const auto tab2 = line.find('\t', tab1 + 1);
    REQUIRE(tab2 != std::string::npos);
    CHECK(is_decimal_uint(line.substr(0, tab1)));
    const auto mid = line.substr(tab1 + 1, tab2 - tab1 - 1);
    if (!mid.empty()) {
        CHECK(is_rfc3339_utc(mid));
    }
}

TEST_CASE("示例 11：pidofx --memory pidofx 人类轨 pid TAB rss_bytes") {
    const auto r = run_pidofx({"--memory", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    std::size_t start = 0;
    int lines = 0;
    while (start < out.size()) {
        auto nl = out.find('\n', start);
        const std::string line = out.substr(start, nl == std::string::npos ? std::string::npos : nl - start);
        if (!line.empty()) {
            const auto tab = line.find('\t');
            REQUIRE(tab != std::string::npos);
            CHECK(is_decimal_uint(line.substr(0, tab)));
            const auto rest = line.substr(tab + 1);
            CHECK(line.find('\t', tab + 1) == std::string::npos);
            if (!rest.empty()) {
                CHECK(is_decimal_uint(rest));
            }
            ++lines;
        }
        if (nl == std::string::npos) {
            break;
        }
        start = nl + 1;
    }
    CHECK(lines >= 1);
}

TEST_CASE("示例 12：pidofx --json --memory pidofx 含 rss_bytes") {
    const auto r = run_pidofx({"--json", "--memory", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["tool"] == "pidofx");
    CHECK(j["version"] == PIDOFX_VERSION);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"].get<int>() >= 1);
    REQUIRE(j["result"]["processes"].is_array());
    REQUIRE_FALSE(j["result"]["processes"].empty());
    bool saw_positive = false;
    for (const auto& p : j["result"]["processes"]) {
        CHECK(p["pid"].is_number_unsigned());
        CHECK(p["name"].is_string());
        CHECK(p.contains("rss_bytes"));
        const bool ok = p["rss_bytes"].is_number_unsigned() || p["rss_bytes"].is_null();
        CHECK(ok);
        CHECK_FALSE(p.contains("command_line"));
        CHECK_FALSE(p.contains("ppid"));
        CHECK_FALSE(p.contains("exe_path"));
        CHECK_FALSE(p.contains("started_at"));
        if (p["rss_bytes"].is_number_unsigned() && p["rss_bytes"].get<std::uint64_t>() > 0) {
            saw_positive = true;
        }
    }
    CHECK(saw_positive);
}

TEST_CASE("-q --memory 人类轨仍一行一个 PID") {
    const auto r = run_pidofx({"-q", "--memory", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    CHECK(line.find('\t') == std::string::npos);
    CHECK(is_decimal_uint(line));
}

TEST_CASE("-v --memory 人类轨三列") {
    const auto r = run_pidofx({"-v", "--memory", "pidofx"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    const auto nl = out.find('\n');
    const std::string line = nl == std::string::npos ? out : out.substr(0, nl);
    const auto tab1 = line.find('\t');
    REQUIRE(tab1 != std::string::npos);
    const auto tab2 = line.find('\t', tab1 + 1);
    REQUIRE(tab2 != std::string::npos);
    CHECK(is_decimal_uint(line.substr(0, tab1)));
    const auto mid = line.substr(tab1 + 1, tab2 - tab1 - 1);
    if (!mid.empty()) {
        CHECK(is_decimal_uint(mid));
    }
}

TEST_CASE("退出码 5 快照失败无法构造则 skip" * doctest::skip(true)) {
    // Windows CreateToolhelp32Snapshot 在本机常规权限下不会失败；Linux 无法在不破坏 /proc 的情况下构造。
    // 禁止把退出 5 写成 Windows 必过用例。单 PID 路径读失败也不得写成退出 5。
}

#if defined(__linux__)
TEST_CASE("Linux comm精确15字节保留末尾CR和LF及Unicode") {
    // 只修改本测试进程的comm，退出作用域自动恢复，不启动或操作无关进程。
    struct CommGuard {
        char original[16]{};
        CommGuard() { REQUIRE(prctl(PR_GET_NAME, original) == 0); }
        ~CommGuard() { prctl(PR_SET_NAME, original); }
    } guard;
    for (const std::string name : {std::string("r5comm12345678\r"),
                                  std::string("r5comm12345678\n"),
                                  std::string("进程r5abcdefg")}) {
        REQUIRE(name.size() == 15);
        REQUIRE(prctl(PR_SET_NAME, name.c_str()) == 0);
        const auto result = run_pidofx({"--json", name});
        REQUIRE(result.exit_code == 0);
        REQUIRE(result.err.empty());
        const auto body = nlohmann::json::parse(result.out);
        bool found = false;
        for (const auto& row : body["result"]["processes"]) {
            if (row["pid"] == static_cast<std::uint32_t>(getpid())) {
                CHECK(row["name"] == name);
                found = true;
            }
        }
        CHECK(found);
        const auto partial = run_pidofx({"--json", name.substr(0, name.size() - 1)});
        CHECK(partial.exit_code == 1);
    }
}
#endif

#ifdef _WIN32
TEST_CASE("Windows真实无读端stdout使成功路径退出1") {
    const std::string query = "pidofx";
    for (const auto& args : {std::vector<std::string>{query}, {"--json", query},
                             {"-q", query}, {"-vv", query}, {"--help"}, {"--version"}}) {
        const auto result = run_pidofx(args, true);
        CHECK(result.exit_code == 1);
        CHECK(result.out.empty());
        CHECK(result.err.find("无法写入标准输出") != std::string::npos);
        CHECK(result.err.find("\"tool\"") == std::string::npos);
    }

}
#endif

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_pidofx({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("pidofx pidofx");
    REQUIRE(first != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto bad = run_pidofx({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}
