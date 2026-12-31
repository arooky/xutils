#include "cli/help.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <memory>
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
#include <windows.h>
#else
#include <csignal>
#include <cstdio>
#include <sys/wait.h>
#if defined(__linux__)
#include <sys/prctl.h>
#endif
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

struct CloseWinHandle {
    void operator()(HANDLE h) const { CloseHandle(h); }
};
using WinHandle = std::unique_ptr<void, CloseWinHandle>;

[[noreturn]] void win_error(const char* api, DWORD code = GetLastError()) {
    throw std::runtime_error(std::string(api) + " 失败，Win32=" + std::to_string(code));
}

struct Pipe {
    WinHandle reader;
    WinHandle writer;

    explicit Pipe(bool input = false) {
        SECURITY_ATTRIBUTES sa{sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE};
        HANDLE r = nullptr;
        HANDLE w = nullptr;
        // 默认 4 KiB 管道在大树输出时易被轮询间隙反复写满。保留双路
        // 每轮各读一块与原超时；1 MiB stderr 回归仍须多轮才能写完。
        if (!CreatePipe(&r, &w, &sa, input ? 0 : 256 * 1024)) win_error("CreatePipe");
        reader.reset(r);
        writer.reset(w);
        if (!SetHandleInformation(input ? w : r, HANDLE_FLAG_INHERIT, 0)) {
            win_error("SetHandleInformation");
        }
    }

    // 每轮每条流最多读一块，避免任一流持续写入时饿死另一流和超时检查。
    bool read_chunk(std::string& output) const {
        DWORD available = 0;
        if (!PeekNamedPipe(reader.get(), nullptr, 0, nullptr, &available, nullptr)) {
            const DWORD error = GetLastError();
            if (error == ERROR_BROKEN_PIPE) return false;
            win_error("PeekNamedPipe", error);
        }
        if (!available) return false;
        char buf[16384];
        DWORD n = 0;
        if (!ReadFile(reader.get(), buf, std::min<DWORD>(available, sizeof(buf)), &n, nullptr)) {
            win_error("ReadFile");
        }
        output.append(buf, n);
        return n != 0;
    }
};

struct ChildTimeout : std::runtime_error {
    using std::runtime_error::runtime_error;
};

CmdResult run_child(std::string_view exe, const std::vector<std::string>& args,
                    std::chrono::milliseconds timeout = std::chrono::seconds{30}) {
    std::string cmdline = quote_win(exe);
    for (const auto& a : args) {
        cmdline.push_back(' ');
        cmdline += quote_win(a);
    }
    INFO("命令行 " << cmdline);
    std::wstring cmd = utf8_to_wide(cmdline);
    const std::wstring workdir = utf8_to_wide(PROCTREE_REPO_ROOT);
    Pipe out, err, in(true);
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = out.writer.get();
    si.hStdError = err.writer.get();
    si.hStdInput = in.reader.get();

    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, TRUE, 0, nullptr,
                        workdir.c_str(), &si, &pi)) {
        win_error("CreateProcessW");
    }
    WinHandle process(pi.hProcess);
    WinHandle thread(pi.hThread);
    out.writer.reset();
    err.writer.reset();
    in.reader.reset();
    in.writer.reset();

    CmdResult r;
    const auto deadline = std::chrono::steady_clock::now() + timeout;
    bool exited = false;
    try {
        for (;;) {
            if (std::chrono::steady_clock::now() >= deadline) {
                throw ChildTimeout(cmdline + " 超时 " + std::to_string(timeout.count()) +
                                   "ms，pid=" + std::to_string(pi.dwProcessId) +
                                   "，stdout 字节数=" + std::to_string(r.out.size()) +
                                   "，stderr 字节数=" + std::to_string(r.err.size()));
            }
            const bool got_out = out.read_chunk(r.out);
            const bool got_err = err.read_chunk(r.err);
            // 收到进程退出信号后再读完剩余数据，不依赖所有写句柄关闭。
            if (exited) {
                if (!got_out && !got_err) break;
                continue;
            }
            const DWORD wait = WaitForSingleObject(process.get(), got_out || got_err ? 0 : 5);
            if (wait == WAIT_FAILED) win_error("WaitForSingleObject");
            exited = wait == WAIT_OBJECT_0;
        }
    } catch (...) {
        if (!exited) {
            const BOOL stopped = TerminateProcess(process.get(), 1);
            const DWORD error = stopped ? ERROR_SUCCESS : GetLastError();
            const DWORD wait = WaitForSingleObject(process.get(), 2000);
            if (wait == WAIT_FAILED) win_error("WaitForSingleObject(回收)");
            if (wait != WAIT_OBJECT_0) {
                throw std::runtime_error("子进程回收超时，pid=" + std::to_string(pi.dwProcessId) +
                                         "，TerminateProcess 错误码=" + std::to_string(error));
            }
        }
        throw;
    }
    DWORD code = 0;
    if (!GetExitCodeProcess(process.get(), &code)) win_error("GetExitCodeProcess");
    r.exit_code = static_cast<int>(code);
    return r;
}

CmdResult run_proctree(const std::vector<std::string>& args) {
    return run_child(PROCTREE_EXECUTABLE, args);
}

struct ScopedChild {
    HANDLE process = nullptr;
    HANDLE thread = nullptr;
    DWORD pid = 0;

    ~ScopedChild() {
        if (process != nullptr) {
            TerminateProcess(process, 1);
            WaitForSingleObject(process, 5000);
            CloseHandle(process);
        }
        if (thread != nullptr) {
            CloseHandle(thread);
        }
    }
};

bool spawn_sleeper(ScopedChild& child) {
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    wchar_t cmd[] = L"ping.exe -n 30 127.0.0.1";
    if (!CreateProcessW(nullptr, cmd, nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) {
        return false;
    }
    child.process = pi.hProcess;
    child.thread = pi.hThread;
    child.pid = pi.dwProcessId;
    return true;
}

#else

CmdResult run_proctree(const std::vector<std::string>& args) {
    CmdResult r;
    const std::string exe = PROCTREE_EXECUTABLE;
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
        if (chdir(PROCTREE_REPO_ROOT) != 0) {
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

struct ScopedChild {
    pid_t pid = -1;
    ~ScopedChild() {
        if (pid > 0) {
            kill(pid, SIGTERM);
            waitpid(pid, nullptr, 0);
        }
    }
};

bool spawn_sleeper(ScopedChild& child) {
    const pid_t pid = fork();
    if (pid < 0) {
        return false;
    }
    if (pid == 0) {
        execlp("sleep", "sleep", "30", static_cast<char*>(nullptr));
        _exit(127);
    }
    child.pid = pid;
    return true;
}

#endif

std::string strip_cr(std::string s) {
    s.erase(std::remove(s.begin(), s.end(), '\r'), s.end());
    return s;
}

template <typename Json>
Json* find_json_pid(Json& root, std::uint32_t pid) {
    std::vector<Json*> pending{&root};
    while (!pending.empty()) {
        auto* node = pending.back();
        pending.pop_back();
        if (node->contains("pid") && node->at("pid") == pid) return node;
        if (!node->contains("children") || !node->at("children").is_array()) continue;
        for (auto& child : node->at("children")) pending.push_back(&child);
    }
    return nullptr;
}

bool json_contains_pid(const nlohmann::json& node, std::uint32_t pid) {
    return find_json_pid(node, pid) != nullptr;
}

std::string duration_text(unsigned long long n, std::string_view unit) {
    return std::to_string(n) + std::string(unit);
}

// 对照解析后的 DOM 逐字节核验，不让库的递归 dump 或副本压垮测试进程的调用栈。
// 每次逆序压入一层的键值与闭括号，标量转义和对象键排序以库为准。
bool canonical_json(std::string_view bytes, const nlohmann::json& root, bool pretty) {
    using Json = nlohmann::json;
    struct Token {
        const Json* value;
        std::size_t depth;
        const std::string* key = nullptr;
        bool comma = false;
        bool closing = false;
    };
    const auto consume = [&](std::string_view expected) {
        if (!bytes.starts_with(expected)) return false;
        bytes.remove_prefix(expected.size());
        return true;
    };
    std::string spaces;
    std::vector<Token> pending{{&root, 0}};
    while (!pending.empty()) {
        const auto token = pending.back();
        pending.pop_back();
        const auto& value = *token.value;
        if (token.comma && !consume(",")) return false;
        if (pretty && (token.depth || token.closing)) {
            spaces.resize(token.depth * 2, ' ');
            if (!consume("\n") || !consume(spaces)) return false;
        }
        if (token.closing) {
            if (!consume(value.is_object() ? "}" : "]")) return false;
        } else {
            if (token.key && (!consume(Json(*token.key).dump()) || !consume(pretty ? ": " : ":"))) return false;
            if (value.is_primitive() || value.empty()) {
                if (!consume(value.dump())) return false;
                continue;
            }
            if (!consume(value.is_object() ? "{" : "[")) return false;
            pending.push_back({&value, token.depth, nullptr, false, true});
            const auto start = value.cbegin();
            auto it = value.cend();
            while (it != start) {
                --it;
                pending.push_back({&it.value(), token.depth + 1, value.is_object() ? &it.key() : nullptr, it != start});
            }
        }
    }
    return bytes == "\n";
}

}  // namespace

TEST_CASE("JSON 规范校对与库一致，拒绝非规范空白、键序和行尾") {
    const auto j = nlohmann::json::parse(R"({"b":"\n","a":[true,{},[],-2,null,{"引号\"":0.5}]})");
    CHECK(canonical_json(j.dump(2) + "\n", j, true));
    CHECK(canonical_json(j.dump() + "\n", j, false));
    CHECK_FALSE(canonical_json(j.dump(4) + "\n", j, true));
    CHECK_FALSE(canonical_json(j.dump() + "\n\n", j, false));
    const auto reordered = nlohmann::json::parse(R"({"b":1,"a":2})");
    CHECK_FALSE(canonical_json("{\"b\":1,\"a\":2}\n", reordered, false));
}

TEST_CASE("深层 JSONL 解析、校对和查找 PID 不递归") {
    std::string line;
    for (int i = 0; i < 2000; ++i) line += "{\"children\":[";
    line += "{\"pid\":17}";
    for (int i = 0; i < 2000; ++i) line += "]}";
    line += '\n';
    const auto j = nlohmann::json::parse(line);
    CHECK(canonical_json(line, j, false));
    CHECK(json_contains_pid(j, 17));
    CHECK_FALSE(json_contains_pid(j, 18));
}

#ifdef _WIN32
TEST_CASE("Windows 子进程先写满 stderr 再输出 stdout，两路都完整") {
    const auto r = run_child(PROCTREE_PIPE_PROBE, {"flood"});
    REQUIRE(r.exit_code == 0);
    CHECK(r.out == "done");
    REQUIRE(r.err.size() == 1024 * 1024);
    CHECK(r.err.find_first_not_of('E') == std::string::npos);
}

TEST_CASE("Windows 大树输出量级的 16 MiB 数据在默认超时内完整排空") {
    const auto r = run_child(PROCTREE_PIPE_PROBE, {"large"});
    REQUIRE(r.exit_code == 0);
    REQUIRE(r.out.size() == 16 * 1024 * 1024);
    CHECK(r.out.find_first_not_of('T') == std::string::npos);
    CHECK(r.err.empty());
}

TEST_CASE("Windows 挂起子进程被有界回收，不能误判为产品退出 124") {
    const auto start = std::chrono::steady_clock::now();
    CHECK_THROWS_AS(run_child(PROCTREE_PIPE_PROBE, {"hang"}, std::chrono::seconds{2}), ChildTimeout);
    CHECK(std::chrono::steady_clock::now() - start < std::chrono::seconds{10});
}
#endif

TEST_CASE("--help 按任务介绍十条示例并指向完整手册") {
    const auto r = run_proctree({"--help"});
    REQUIRE(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK(out.find(std::string(proctree::cli::kExampleAll)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleJson)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleName)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleAncestors)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleQuiet)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleShow)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleDot)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleWatchOnce)) != std::string::npos);
    CHECK(out.find(std::string(proctree::cli::kExampleWatchJson)) != std::string::npos);
    CHECK(out.find("proctree --name proctree --json --minimal --show memory --diagnostics") != std::string::npos);
    CHECK(out.find("查看进程关系") != std::string::npos);
    CHECK(out.find("保存结果或观察变化") != std::string::npos);
    CHECK(out.find("proctree --man") != std::string::npos);
    CHECK(out.find("TASK_COMM_LEN") != std::string::npos);
    CHECK(out.find("15 字节") != std::string::npos);
    CHECK(r.err.empty());
}

TEST_CASE("[artifacts] 手册和补全独立输出 UTF8 LF 文本") {
    const auto man = run_proctree({"--man"});
    REQUIRE(man.exit_code == 0);
    CHECK(man.err.empty());
    CHECK(man.out.starts_with(".TH PROCTREE 1"));
    CHECK(man.out.find("15 字节") != std::string::npos);
    CHECK(man.out.find("TASK_COMM_LEN") != std::string::npos);
    CHECK(man.out.find(".SH EXIT STATUS") != std::string::npos);
    CHECK(man.out.find('\r') == std::string::npos);
    for (const std::string shell : {"bash", "zsh", "pwsh"}) {
        CAPTURE(shell);
        const auto script = run_proctree({"--completion", shell});
        REQUIRE(script.exit_code == 0);
        CHECK(script.err.empty());
        CHECK(script.out.starts_with("#"));
        CHECK(script.out.find('\r') == std::string::npos);
        CHECK(script.out.find("--pid") != std::string::npos);
        CHECK(script.out.find("--minimal") != std::string::npos);
        CHECK(script.out.find("--full") != std::string::npos);
        CHECK(script.out.find("--diagnostics") != std::string::npos);
        CHECK(script.out.find("--timeout") != std::string::npos);
        const auto attached = run_proctree({"--completion=" + shell});
        CHECK(attached.exit_code == 0);
        CHECK(attached.err.empty());
        CHECK(attached.out == script.out);
    }
}

TEST_CASE("[artifacts] 混用和非法管理参数只向 stderr 报错") {
    for (const auto& args : std::vector<std::vector<std::string>>{
             {"--completion"}, {"--completion", "fish"}, {"--completion="},
             {"--completion", "bash", "--json"}, {"--json", "--completion", "bash"},
             {"--completion", "bash", "--help"}, {"--man", "--help"},
             {"--man", "--pid", "1"}, {"--man", "--json"}, {"--quiet", "--man"},
             {"--man=x"}, {"--man", "--man"}, {"--man", "--completion", "bash"}}) {
        CAPTURE(args);
        const auto result = run_proctree(args);
        CHECK(result.exit_code == 2);
        CHECK(result.out.empty());
        CHECK_FALSE(result.err.empty());
    }
}

TEST_CASE("[artifacts] 名称值与管理入口同名仍属于查询") {
    const auto result = run_proctree({"--name=--man", "--json"});
    CHECK(result.exit_code == 1);
    CHECK_FALSE(result.out.starts_with(".TH"));
    CHECK(nlohmann::json::parse(result.out).contains("result"));
}

TEST_CASE("示例 10：精简机器结果按列查询，诊断不触发额外字段") {
    const auto result = run_proctree({"--name", "proctree", "--json", "--minimal", "--show", "memory", "--diagnostics"});
    REQUIRE(result.exit_code == 0);
    CHECK(result.err.empty());
    const auto document = nlohmann::json::parse(result.out);
    const auto& body = document.at("result");
    CHECK(body.at("query").at("minimal") == true);
    CHECK_FALSE(body.contains("dot"));
    const auto& root = body.at("roots").at(0);
    CHECK(root.size() == 6);
    CHECK(root.contains("memory"));
    CHECK_FALSE(root.contains("cmdline"));
    CHECK_FALSE(root.contains("user"));
    CHECK(root.at("field_status").at("user") == "not_requested");
    CHECK(root.at("field_status").at("memory") == (root.at("memory").is_null() ? "unavailable" : "available"));

    const auto once = run_proctree({"--name", "proctree", "--json", "--minimal", "-q", "-v", "--watch", "--once"});
    REQUIRE(once.exit_code == 0);
    const auto tick = nlohmann::json::parse(once.out);
    CHECK(canonical_json(strip_cr(once.out), tick, false));
    CHECK(tick["result"]["roots"][0].size() == 4);
    CHECK_FALSE(tick["result"].contains("dot"));

    const auto bad = run_proctree({"--minimal"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--json") != std::string::npos);
    const auto missing = run_proctree({"--minimal", "--json", "--diagnostics", "--name", "proctree-no-such-name-xyz"});
    REQUIRE(missing.exit_code == 1);
    const auto error = nlohmann::json::parse(missing.out);
    CHECK(error.at("result").is_null());
    CHECK(error.at("error").at("code") == "no_match");
    const auto text = run_proctree({"--name", "proctree", "--format", "dot", "--diagnostics"});
    CHECK(text.exit_code == 0);
    CHECK(text.out.starts_with("digraph"));
    CHECK(text.err.find("memory=not_requested") != std::string::npos);
    const auto quiet = run_proctree({"--name", "proctree", "--diagnostics", "-q"});
    CHECK(quiet.exit_code == 0);
    CHECK(quiet.err.empty());
}

TEST_CASE("示例 1：proctree 退出 0") {
    const auto r = run_proctree({});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
}

TEST_CASE("示例 2：proctree --json envelope") {
    const auto r = run_proctree({"--json"});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(canonical_json(strip_cr(r.out), j, true));
    CHECK(j["tool"] == "proctree");
    CHECK(j["version"] == "0.8.1");
    CHECK(j["command"] == "proctree");
    CHECK(j["ok"] == true);
    CHECK(j["error"].is_null());
    CHECK(j["result"]["platform"].is_string());
    CHECK(j["result"]["query"]["kind"] == "all");
    CHECK(j["result"]["query"]["ancestors"] == false);
    CHECK(j["result"]["query"]["show"].is_array());
    CHECK(j["result"]["query"]["show"].empty());
    CHECK(j["result"]["query"]["format"] == "tree");
    CHECK(j["result"]["query"]["watch"] == false);
    CHECK(j["result"]["query"]["once"] == false);
    CHECK(j["result"]["query"]["interval"].is_null());
    CHECK_FALSE(j["result"].contains("dot"));
    CHECK(j["result"]["query"]["minimal"] == true);
    CHECK(j["result"]["target_truncated"] == false);
    CHECK(j["result"]["roots"].is_array());
    CHECK(j["result"]["process_count"].get<int>() >= 1);
    REQUIRE_FALSE(j["result"]["roots"].empty());
    const auto& root = j["result"]["roots"][0];
    CHECK(root.size() == 4);
    CHECK_FALSE(root.contains("cmdline"));
    CHECK_FALSE(root.contains("user"));
    CHECK_FALSE(root.contains("memory"));
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
}

TEST_CASE("显式 --json --full 保留全部字段和 DOT，拒绝含糊的选项组合") {
    const auto r = run_proctree({"--json", "--full", "--name", "proctree"});
    REQUIRE(r.exit_code == 0);
    const auto result = nlohmann::json::parse(r.out).at("result");
    CHECK(result.at("dot").get<std::string>().starts_with("digraph"));
    CHECK_FALSE(result.at("query").contains("minimal"));
    const auto& root = result.at("roots").at(0);
    CHECK(root.contains("cmdline"));
    CHECK(root.contains("memory"));
    CHECK(root.contains("user"));
    CHECK(run_proctree({"--full"}).exit_code == 2);
    const auto bad = run_proctree({"--json", "--minimal", "--full"});
    REQUIRE(bad.exit_code == 2);
    CHECK(nlohmann::json::parse(bad.out).at("error").at("code") == "usage_error");
}

TEST_CASE("示例 3：proctree --name proctree 自发现") {
    const auto r = run_proctree({"--name", "proctree"});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
}

TEST_CASE("示例 4：proctree --name proctree --ancestors") {
    const auto r = run_proctree({"--name", "proctree", "--ancestors"});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
    const auto js = run_proctree({"--json", "--name", "proctree", "--ancestors"});
    REQUIRE(js.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["query"]["kind"] == "name");
    CHECK(j["result"]["query"]["ancestors"] == true);
    CHECK(j["result"]["process_count"].get<int>() >= 1);
}

TEST_CASE("示例 6：proctree --name proctree --format dot") {
    const auto r = run_proctree({"--name", "proctree", "--format", "dot"});
    CHECK(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK(out.find("digraph") != std::string::npos);
    const auto js = run_proctree({"--json", "--name", "proctree", "--format", "dot"});
    REQUIRE(js.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["query"]["format"] == "dot");
    REQUIRE(j["result"]["dot"].is_string());
    CHECK(j["result"]["dot"].get<std::string>().find("digraph") != std::string::npos);
}

TEST_CASE("示例 7：proctree --watch --once 能结束") {
    const auto r = run_proctree({"--watch", "--once"});
    CHECK(r.exit_code == 0);
    const std::string out = strip_cr(r.out);
    CHECK_FALSE(out.empty());
    CHECK(out.find("\x1b[2J") == std::string::npos);
}

TEST_CASE("示例 8：proctree --json --watch --once JSONL 一行") {
    const auto r = run_proctree({"--json", "--watch", "--once"});
    REQUIRE(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    REQUIRE_FALSE(out.empty());
    CHECK(out.front() != '[');
    CHECK(out.back() == '\n');
    CHECK(out.find('\n') == out.size() - 1);
    const auto j = nlohmann::json::parse(out);
    CHECK(canonical_json(out, j, false));
    CHECK(j.is_object());
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "proctree");
    CHECK(j["version"] == "0.8.1");
    CHECK(j["result"]["query"]["watch"] == true);
    CHECK(j["result"]["query"]["once"] == true);
    CHECK(j["result"]["query"]["interval"] == "1s");
    CHECK(j["result"]["process_count"].get<int>() >= 1);
}

TEST_CASE("--once / --interval 无 --watch 退出 2") {
    CHECK(run_proctree({"--once"}).exit_code == 2);
    CHECK(run_proctree({"--interval", "1s"}).exit_code == 2);
    const auto js = run_proctree({"--json", "--once"});
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("--timeout 无 --once 退出 2") {
    CHECK(run_proctree({"--timeout", "1s"}).exit_code == 2);
    CHECK(run_proctree({"--watch", "--timeout", "1s"}).exit_code == 2);
    const auto js = run_proctree({"--json", "--watch", "--timeout", "1s"});
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("--watch --interval 0 退出 3") {
    CHECK(run_proctree({"--watch", "--once", "--interval", "0"}).exit_code == 3);
    CHECK(run_proctree({"--watch", "--once", "--interval", "0ms"}).exit_code == 3);
    CHECK(run_proctree({"--watch", "--once", "--interval", "abc"}).exit_code == 3);
}

TEST_CASE("超界 duration 退出 3 且 JSON envelope 为 invalid_input") {
    const auto max_ms =
        static_cast<unsigned long long>(std::chrono::milliseconds::max().count());
    const std::string over[] = {
        duration_text(max_ms + 1, "ms"),
        duration_text(max_ms / 1000ULL + 1, "s"),
        duration_text(max_ms / 60000ULL + 1, "m"),
    };
    for (const auto& text : over) {
        CHECK(run_proctree({"--watch", "--once", "--interval", text}).exit_code == 3);
        const auto interval_js =
            run_proctree({"--json", "--watch", "--once", "--interval", text});
        REQUIRE(interval_js.exit_code == 3);
        std::string interval_out = strip_cr(interval_js.out);
        while (!interval_out.empty() &&
               (interval_out.back() == '\n' || interval_out.back() == '\r')) {
            interval_out.pop_back();
        }
        CHECK(interval_out.find('\n') == std::string::npos);
        const auto ij = nlohmann::json::parse(interval_out);
        CHECK(ij["ok"] == false);
        CHECK(ij["tool"] == "proctree");
        CHECK(ij["version"] == "0.8.1");
        CHECK(ij["error"]["code"] == "invalid_input");
        CHECK(ij["result"].is_null());

        CHECK(run_proctree({"--watch", "--once", "--timeout", text}).exit_code == 3);
        const auto timeout_js =
            run_proctree({"--json", "--watch", "--once", "--timeout", text});
        REQUIRE(timeout_js.exit_code == 3);
        std::string timeout_out = strip_cr(timeout_js.out);
        while (!timeout_out.empty() &&
               (timeout_out.back() == '\n' || timeout_out.back() == '\r')) {
            timeout_out.pop_back();
        }
        CHECK(timeout_out.find('\n') == std::string::npos);
        const auto tj = nlohmann::json::parse(timeout_out);
        CHECK(tj["ok"] == false);
        CHECK(tj["tool"] == "proctree");
        CHECK(tj["version"] == "0.8.1");
        CHECK(tj["error"]["code"] == "invalid_input");
        CHECK(tj["result"].is_null());
    }
}

TEST_CASE("--watch --once --timeout 0 退出 124") {
    const auto r = run_proctree({"--watch", "--once", "--timeout", "0"});
    CHECK(r.exit_code == 124);
    CHECK(run_proctree({"--watch", "--once", "--timeout", "0ms"}).exit_code == 124);
    const auto js = run_proctree({"--json", "--watch", "--once", "--timeout", "0"});
    REQUIRE(js.exit_code == 124);
    std::string out = strip_cr(js.out);
    while (!out.empty() && (out.back() == '\n' || out.back() == '\r')) {
        out.pop_back();
    }
    CHECK(out.find('\n') == std::string::npos);
    const auto j = nlohmann::json::parse(out);
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "timeout");
    CHECK(j["result"].is_null());
}

TEST_CASE("未知 --format 退出 2") {
    const auto r = run_proctree({"--format", "mermaid"});
    CHECK(r.exit_code == 2);
    const auto js = run_proctree({"--json", "--format", "json"});
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
    CHECK(run_proctree({"--format", "tree"}).exit_code == 2);
    CHECK(run_proctree({"--format", "DOT"}).exit_code == 2);
    CHECK(run_proctree({"--format", ""}).exit_code == 2);
}

TEST_CASE("-V 输出版本") {
    const auto r = run_proctree({"-V"});
    REQUIRE(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("proctree 0.8.1") != std::string::npos);
}

TEST_CASE("未知选项给出中文指引，JSON 保留原始解析错误") {
    const auto human = run_proctree({"--xutils-unknown-option"});
    REQUIRE(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK(human.err.find("参数错误") != std::string::npos);
    CHECK(human.err.find("proctree --help") != std::string::npos);
    const auto machine = run_proctree({"--json", "--xutils-unknown-option"});
    REQUIRE(machine.exit_code == 2);
    CHECK(machine.err.empty());
    const auto body = nlohmann::json::parse(machine.out);
    CHECK(body["error"]["code"] == "usage_error");
    const auto cause = body["error"]["message"].get<std::string>();
    CHECK_FALSE(cause.empty());
    CHECK(cause.find("proctree --help") == std::string::npos);
    CHECK(cause == "The following argument was not expected: --xutils-unknown-option");
    CHECK(human.err.find("无法识别参数：--xutils-unknown-option") != std::string::npos);
    CHECK(human.err.find(cause) == std::string::npos);
}

TEST_CASE("未知 flag 退出 2") {
    const auto r = run_proctree({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--pid 与 --name 互斥退出 2") {
    const auto r = run_proctree({"--pid", "1", "--name", "x"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("单独 --ancestors 退出 2") {
    const auto r = run_proctree({"--ancestors"});
    CHECK(r.exit_code == 2);
    const auto js = run_proctree({"--json", "--ancestors"});
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

TEST_CASE("非法 --depth 退出 2") {
    const auto r = run_proctree({"--depth", "-1"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("非法 --show 列名退出 2") {
    const auto r = run_proctree({"--show", "cpu"});
    CHECK(r.exit_code == 2);
    const auto js = run_proctree({"--json", "--show", "cpu"});
    REQUIRE(js.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

TEST_CASE("空 --show 退出 2") {
    const auto r = run_proctree({"--show", ""});
    CHECK(r.exit_code == 2);
}

TEST_CASE("空 --name 退出 3") {
    const auto r = run_proctree({"--name", ""});
    CHECK(r.exit_code == 3);
    const auto js = run_proctree({"--json", "--name", ""});
    REQUIRE(js.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("--pid 不存在退出 4") {
    const auto r = run_proctree({"--json", "--pid", "4294967294"});
    REQUIRE(r.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_found");
    CHECK(j["result"].is_null());
}

TEST_CASE("--name 零匹配退出 1") {
    const auto r = run_proctree({"--json", "--name", "no-such-proctree-name-xyz"});
    REQUIRE(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "no_match");
}

TEST_CASE("真实 Spawn 子进程后 --pid 能看到它") {
    ScopedChild child;
    REQUIRE(spawn_sleeper(child));
#ifdef _WIN32
    const std::uint32_t pid = child.pid;
#else
    const std::uint32_t pid = static_cast<std::uint32_t>(child.pid);
#endif
    const auto r = run_proctree({"--json", "--pid", std::to_string(pid)});
    REQUIRE(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    REQUIRE_FALSE(j["result"]["roots"].empty());
    CHECK(j["result"]["roots"][0]["pid"] == pid);
    bool found = false;
    for (const auto& root : j["result"]["roots"]) {
        if (json_contains_pid(root, pid)) {
            found = true;
        }
    }
    CHECK(found);
}

TEST_CASE("真实 Spawn 子进程后 --pid --ancestors 含父进程") {
    ScopedChild child;
    REQUIRE(spawn_sleeper(child));
#ifdef _WIN32
    const std::uint32_t pid = child.pid;
#else
    const std::uint32_t pid = static_cast<std::uint32_t>(child.pid);
#endif
    const auto r = run_proctree({"--json", "--pid", std::to_string(pid), "--ancestors"});
    REQUIRE(r.exit_code == 0);
    auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["query"]["ancestors"] == true);
    CHECK(j["result"]["query"]["kind"] == "pid");
#ifdef _WIN32
    CHECK(j["result"]["platform"] == "windows");
#elif defined(__linux__)
    CHECK(j["result"]["platform"] == "linux");
#endif
    REQUIRE_FALSE(j["result"]["roots"].empty());
    bool found = false;
    nlohmann::json* target = nullptr;
    for (auto& root : j["result"]["roots"]) {
        if (json_contains_pid(root, pid)) {
            found = true;
        }
        if (target == nullptr) {
            target = find_json_pid(root, pid);
        }
    }
    CHECK(found);
    REQUIRE(target != nullptr);
    const auto ppid = (*target)["ppid"].get<std::uint32_t>();
    if (ppid != pid) {
        bool parent_in_tree = false;
        for (const auto& root : j["result"]["roots"]) {
            if (json_contains_pid(root, ppid)) {
                parent_in_tree = true;
            }
        }
        if (parent_in_tree) {
            CHECK(j["result"]["roots"][0]["pid"] != pid);
            CHECK(j["result"]["process_count"].get<int>() >= 2);
        }
    }
}

TEST_CASE("真实 Spawn 子进程后 --json --pid --show path,memory,user") {
    ScopedChild child;
    REQUIRE(spawn_sleeper(child));
#ifdef _WIN32
    const std::uint32_t pid = child.pid;
#else
    const std::uint32_t pid = static_cast<std::uint32_t>(child.pid);
#endif
    const auto r = run_proctree({"--json", "--pid", std::to_string(pid), "--show", "path,memory,user"});
    REQUIRE(r.exit_code == 0);
    auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["query"]["show"] == nlohmann::json::array({"path", "memory", "user"}));
    nlohmann::json* target = nullptr;
    for (auto& root : j["result"]["roots"]) {
        if (target == nullptr) {
            target = find_json_pid(root, pid);
        }
    }
    REQUIRE(target != nullptr);
    CHECK(target->contains("memory"));
    CHECK(target->contains("user"));
#ifdef _WIN32
    CHECK(target->contains("exe_path"));
    CHECK_FALSE(target->contains("exe"));
#else
    CHECK_FALSE(target->contains("exe_path"));
    CHECK(target->contains("exe"));
#endif
    if (!(*target)["memory"].is_null()) {
        CHECK((*target)["memory"].is_number_integer());
        CHECK((*target)["memory"].get<std::uint64_t>() > 0);
    }
    if (!(*target)["user"].is_null()) {
        CHECK((*target)["user"].is_string());
        CHECK_FALSE((*target)["user"].get<std::string>().empty());
    }
}

TEST_CASE("真实 Spawn 子进程后 --format dot 与 JSON 同源") {
    ScopedChild child;
    REQUIRE(spawn_sleeper(child));
#ifdef _WIN32
    const std::uint32_t pid = child.pid;
#else
    const std::uint32_t pid = static_cast<std::uint32_t>(child.pid);
#endif
    const std::string pid_s = std::to_string(pid);
    const auto human = run_proctree({"--pid", pid_s, "--format", "dot"});
    REQUIRE(human.exit_code == 0);
    const std::string human_dot = strip_cr(human.out);
    CHECK(human_dot.find("digraph") != std::string::npos);
    CHECK(human_dot.find(pid_s) != std::string::npos);

    const auto js = run_proctree({"--json", "--pid", pid_s, "--format", "dot"});
    REQUIRE(js.exit_code == 0);
    auto j = nlohmann::json::parse(strip_cr(js.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["query"]["format"] == "dot");
    REQUIRE(j["result"]["dot"].is_string());
    CHECK(strip_cr(j["result"]["dot"].get<std::string>()) == human_dot);
    CHECK(json_contains_pid(j["result"]["roots"][0], pid));

    const auto shown = run_proctree({"--pid", pid_s, "--format", "dot", "--show", "path"});
    REQUIRE(shown.exit_code == 0);
    CHECK(strip_cr(shown.out).find("digraph") != std::string::npos);
}

TEST_CASE("退出码 5 快照失败无法构造则 skip" * doctest::skip(true)) {
    // Windows CreateToolhelp32Snapshot 在本机常规权限下不会失败；Linux 无法在不破坏 /proc 的情况下构造。
    // 禁止把退出 5 写成 Windows 必过用例。
}

TEST_CASE("节点名称、路径与账户单行显示，JSON 保留原值") {
    using proctree::core::ShowColumn;
    proctree::output::QueryResult report;
    report.platform = "windows";
    auto& proc = report.roots.emplace_back().proc;
    proc.pid = 42;
    proc.name = "中文\n\\n\x1b[31m\u202e";
    proc.exe_path = "C:\\临时\\程序\t.exe";
    proc.user = "用户\r\u2066名";
    proctree::output::RenderOptions opts;
    opts.no_color = true;
    opts.show = {ShowColumn::Path, ShowColumn::User};
    std::ostringstream out, err;
    SUBCASE("选择路径列") {
        proctree::output::write_query(out, err, report, opts);
        CHECK(out.str() == "中文\\n\\\\n\\x1b[31m\\u202e [42]  C:\\\\临时\\\\程序\\t.exe  用户\\r\\u2066名\n");
    }
    SUBCASE("详细模式自动附带路径") {
        report.platform = "linux";
        proc.exe = "目录/\u2028\u2029\x7f\xc2\x9b";
        opts.show.clear();
        opts.verbose = 1;
        proctree::output::write_query(out, err, report, opts);
        CHECK(out.str() == "中文\\n\\\\n\\x1b[31m\\u202e [42]  目录/\\u2028\\u2029\\x7f\\u009b\n");
    }
    SUBCASE("JSON") {
        opts.json = true;
        proctree::output::write_query(out, err, report, opts);
        const auto node = nlohmann::json::parse(out.str()).at("result").at("roots").at(0);
        CHECK(node.at("name") == proc.name);
        CHECK(node.at("exe_path") == *proc.exe_path);
        CHECK(node.at("user") == *proc.user);
    }
    CHECK(err.str().empty());
}

TEST_CASE("非法列名的人读诊断转义，JSON 提供原名") {
    const std::string column = "列\t名\n\\n\x1b[31m\u202e";
    const auto text = run_proctree({"--show", column});
    CHECK(text.exit_code == 2);
    CHECK(text.out.empty());
    CHECK(strip_cr(text.err) == "proctree: 非法 --show 列名：列\\t名\\n\\\\n\\x1b[31m\\u202e\n");
    const auto json = run_proctree({"--json", "--show", column});
    CHECK(json.exit_code == 2);
    CHECK(json.err.empty());
    CHECK(nlohmann::json::parse(json.out)["error"]["message"] == "非法 --show 列名：" + column);
}

#if defined(__linux__)
TEST_CASE("Linux 真实 comm 按原名匹配，树节点区分控制字符与字面转义") {
    // 只设置本测试进程，作用域结束恢复；查询拉起真正CLI并读取真实/proc。
    struct CommGuard {
        char original[16]{};
        CommGuard() { REQUIRE(prctl(PR_GET_NAME, original) == 0); }
        ~CommGuard() { prctl(PR_SET_NAME, original); }
    } guard;
    const auto self = static_cast<std::uint32_t>(getpid());
    // 多份 CTest 会同时运行同一夹具，按 PID 隔离，仍精确断言名称和唯一命中。
    const auto prefix = "pt" + std::to_string(self);
    REQUIRE(prefix.size() <= 9);
    auto boundary = prefix;
    boundary.resize(14, 'x');
    auto unicode = "进程" + prefix;
    unicode.resize(15, 'x');
    REQUIRE(boundary.size() + 1 == 15);
    REQUIRE(unicode.size() == 15);
    const std::vector<std::pair<std::string, std::string>> cases = {
        {prefix + "c\r", prefix + "c\\r"}, {prefix + "l\n", prefix + "l\\n"},
        {prefix + "l\\n", prefix + "l\\\\n"}, {prefix + "r\n\n", prefix + "r\\n\\n"},
        {prefix + "m\r\n", prefix + "m\\r\\n"}, {prefix + "\t\x1b\u202e", prefix + "\\t\\x1b\\u202e"},
        {boundary + "\r", boundary + "\\r"}, {boundary + "\n", boundary + "\\n"}, {unicode, unicode}};
    for (const auto& [name, shown] : cases) {
        CAPTURE(name);
        REQUIRE(name.size() <= 15);
        REQUIRE(prctl(PR_SET_NAME, name.c_str()) == 0);
        const auto r = run_proctree({"--json", "--name", name, "--depth", "0"});
        REQUIRE(r.exit_code == 0);
        REQUIRE(r.err.empty());
        const auto j = nlohmann::json::parse(r.out);
        REQUIRE(j["ok"] == true);
        bool found = false;
        for (const auto& node : j["result"]["roots"]) {
            CHECK(node["name"] == name);
            if (node["pid"] == self) { found = true; }
        }
        CHECK(found);
        const auto by_pid = run_proctree({"--json", "--pid", std::to_string(self), "--depth", "0"});
        REQUIRE(by_pid.exit_code == 0);
        CHECK(nlohmann::json::parse(by_pid.out)["result"]["roots"][0]["name"] == name);
        const auto human = run_proctree({"--name", name, "--depth", "0", "--no-color"});
        CHECK(human.exit_code == 0);
        CHECK(human.out == shown + " [" + std::to_string(self) + "]\n");
        CHECK(human.err.empty());
        const auto quiet = run_proctree({"--name", name, "--depth", "0", "-q", "-vv"});
        CHECK(quiet.exit_code == 0);
        CHECK(quiet.out == std::to_string(self) + "\n");
        CHECK(quiet.err.empty());
        for (const auto& wrong : {name.substr(0, name.size() - 1), name + "x"}) {
            const auto miss = run_proctree({"--json", "--name", wrong});
            CHECK(miss.exit_code == 1);
            const auto error = nlohmann::json::parse(miss.out);
            CHECK(error["ok"] == false);
            CHECK(error["error"]["code"] == "no_match");
            CHECK(miss.err.empty());
        }
    }
}
#endif

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_proctree({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("proctree --name proctree");
    REQUIRE(first != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto bad = run_proctree({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}

TEST_CASE("示例 9：proctree --name proctree -q 只输出 PID") {
    const auto result = run_proctree({"--name", "proctree", "-q"});
    REQUIRE(result.exit_code == 0);
    CHECK(result.err.empty());
    const auto text = strip_cr(result.out);
    REQUIRE_FALSE(text.empty());
    CHECK(text.back() == '\n');
    CHECK(text.front() != '\n');
    CHECK(text.find("\n\n") == std::string::npos);
    CHECK(text.find_first_not_of("0123456789\n") == std::string::npos);
}
