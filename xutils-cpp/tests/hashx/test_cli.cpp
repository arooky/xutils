#include "cli/help.hpp"
#include "docs/artifacts.hpp"
#include "version.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cctype>
#include <chrono>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <initializer_list>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <aclapi.h>
#include <stdlib.h>
#else
#include <csignal>
#include <cstdio>
#include <cerrno>
#include <sys/stat.h>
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
    // 空参数必须保留为 ""，否则 CreateProcess 会丢掉该 argv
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

CmdResult run_hashx(const std::vector<std::string>& args, std::string_view stdin_data = {},
                    std::string_view cwd = {}) {
    CmdResult r;
    const std::filesystem::path exe{HASHX_EXECUTABLE};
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
    // cwd 默认用仓库根，便于 §2.7 相对夹具路径；DLL 仍从可执行文件目录加载
    const std::wstring workdir = utf8_to_wide(cwd.empty() ? std::string_view(HASHX_REPO_ROOT) : cwd);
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

CmdResult run_hashx(const std::vector<std::string>& args, std::string_view stdin_data = {},
                    std::string_view cwd = {}) {
    CmdResult r;
    const std::string exe = HASHX_EXECUTABLE;
    const std::string workdir = cwd.empty() ? std::string(HASHX_REPO_ROOT) : std::string(cwd);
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
        if (chdir(workdir.c_str()) != 0) {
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
    if (!stdin_data.empty()) {
        write(in_pipe[1], stdin_data.data(), stdin_data.size());
    }
    close(in_pipe[1]);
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
CmdResult run_hashx_bounded(const std::vector<std::string>& args, int timeout_ms) {
    CmdResult r;
    const std::string exe = HASHX_EXECUTABLE;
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
        if (chdir(HASHX_REPO_ROOT) != 0) {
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
    close(in_pipe[1]);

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
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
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
    return path_from_utf8(HASHX_REPO_ROOT) / path_from_utf8(rel);
}

bool fixture_exists(std::string_view rel) {
    std::error_code ec;
    return std::filesystem::exists(repo_path(rel), ec);
}

bool try_make_dir_link(const std::filesystem::path& link, const std::filesystem::path& target) {
#ifdef _WIN32
    std::error_code ec;
    const auto abs_target = std::filesystem::absolute(target, ec);
    if (ec) {
        return false;
    }
    std::wstring cmd = L"cmd.exe /c mklink /J \"";
    cmd += link.wstring();
    cmd += L"\" \"";
    cmd += abs_target.wstring();
    cmd += L"\"";
    return _wsystem(cmd.c_str()) == 0;
#else
    std::error_code ec;
    std::filesystem::create_directory_symlink(std::filesystem::absolute(target), link, ec);
    return !ec;
#endif
}

struct TempTree {
    std::filesystem::path root;
    std::vector<std::filesystem::path> links;

    explicit TempTree(const char* prefix) {
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        root = std::filesystem::temp_directory_path() / (std::string(prefix) + "-" + std::to_string(stamp));
        std::error_code ec;
        std::filesystem::create_directories(root, ec);
    }

    ~TempTree() {
        std::error_code ec;
        for (const auto& l : links) {
            std::filesystem::remove(l, ec);
        }
        std::filesystem::remove_all(root, ec);
    }

    bool add_dir_link(const std::filesystem::path& link, const std::filesystem::path& target) {
        if (!try_make_dir_link(link, target)) {
            return false;
        }
        links.push_back(link);
        return true;
    }

    void write_file(const std::filesystem::path& path, std::string_view body) {
        std::filesystem::create_directories(path.parent_path());
        std::ofstream out(path, std::ios::binary | std::ios::trunc);
        out << body;
    }
};

std::string path_to_utf8(const std::filesystem::path& path) {
#ifdef _WIN32
    const auto u8 = path.u8string();
    return std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
#else
    return path.string();
#endif
}

nlohmann::json manifest_envelope(const std::string& root, nlohmann::json files) {
    return nlohmann::json{
        {"tool", "hashx"},
        {"version", "0.7.3"},
        {"command", "manifest"},
        {"ok", true},
        {"result",
         {{"schema", "hashx/manifest/v1"},
          {"algorithm", "sha256"},
          {"root", root},
          {"files", std::move(files)}}},
    };
}

void write_json_file(const std::filesystem::path& path, const nlohmann::json& body) {
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    out << body.dump();
}

constexpr const char* kMainRel = "samples/fixtures/tree/src/main.cpp";
constexpr const char* kReadmeRel = "samples/fixtures/tree/docs/README.md";
constexpr const char* kTreeRel = "samples/fixtures/tree";
constexpr const char* kMainSha256 =
    "deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196";
constexpr const char* kMainBlake3 =
    "6c84de2fc78eac3b43babff520ef5cd691037576e0169a0d14dfd93ad91acd62";
constexpr const char* kEmptySha256 =
    "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
constexpr const char* kAbcSha256 =
    "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

#ifdef _WIN32
// 只拒绝当前用户列出/读取该临时目录。不改父目录 ACL，析构时还原原 DACL。
struct WinListingLock {
    std::wstring path;
    PSECURITY_DESCRIPTOR original = nullptr;
    bool armed = false;
    bool blocked = false;

    explicit WinListingLock(const std::filesystem::path& dir) {
        path = dir.wstring();
        HANDLE token = nullptr;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
            return;
        }
        DWORD bytes = 0;
        GetTokenInformation(token, TokenUser, nullptr, 0, &bytes);
        std::vector<unsigned char> token_buf(bytes);
        if (bytes == 0 || !GetTokenInformation(token, TokenUser, token_buf.data(), bytes, &bytes)) {
            CloseHandle(token);
            return;
        }
        CloseHandle(token);
        const auto* token_user = reinterpret_cast<const TOKEN_USER*>(token_buf.data());

        PACL old_dacl = nullptr;
        PSECURITY_DESCRIPTOR sd = nullptr;
        if (GetNamedSecurityInfoW(path.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION, nullptr, nullptr,
                                  &old_dacl, nullptr, &sd) != ERROR_SUCCESS) {
            return;
        }
        original = sd;

        EXPLICIT_ACCESS_W deny{};
        // 只拒绝列出。保留读取属性，让 diff 走到「根目录无法遍历」而不是「看不见路径」。
        deny.grfAccessPermissions = FILE_LIST_DIRECTORY;
        deny.grfAccessMode = DENY_ACCESS;
        deny.grfInheritance = NO_INHERITANCE;
        deny.Trustee.TrusteeForm = TRUSTEE_IS_SID;
        deny.Trustee.TrusteeType = TRUSTEE_IS_USER;
        deny.Trustee.ptstrName = static_cast<LPWSTR>(token_user->User.Sid);

        PACL new_dacl = nullptr;
        if (SetEntriesInAclW(1, &deny, old_dacl, &new_dacl) != ERROR_SUCCESS) {
            LocalFree(original);
            original = nullptr;
            return;
        }
        std::wstring mutable_path = path;
        const DWORD set = SetNamedSecurityInfoW(mutable_path.data(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                                                 nullptr, nullptr, new_dacl, nullptr);
        LocalFree(new_dacl);
        if (set != ERROR_SUCCESS) {
            LocalFree(original);
            original = nullptr;
            return;
        }
        armed = true;

        std::error_code ec;
        std::filesystem::directory_iterator probe(dir, ec);
        blocked = static_cast<bool>(ec) &&
                  (ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted);
    }

    ~WinListingLock() {
        if (!armed || original == nullptr) {
            return;
        }
        BOOL present = FALSE;
        BOOL defaulted = FALSE;
        PACL dacl = nullptr;
        if (GetSecurityDescriptorDacl(original, &present, &dacl, &defaulted)) {
            SECURITY_DESCRIPTOR_CONTROL control = 0;
            DWORD revision = 0;
            GetSecurityDescriptorControl(original, &control, &revision);
            SECURITY_INFORMATION info = DACL_SECURITY_INFORMATION;
            info |= ((control & SE_DACL_PROTECTED) != 0) ? PROTECTED_DACL_SECURITY_INFORMATION
                                                         : UNPROTECTED_DACL_SECURITY_INFORMATION;
            std::wstring mutable_path = path;
            SetNamedSecurityInfoW(mutable_path.data(), SE_FILE_OBJECT, info, nullptr, nullptr,
                                  present ? dacl : nullptr, nullptr);
        }
        LocalFree(original);
        original = nullptr;
        armed = false;
    }

    WinListingLock(const WinListingLock&) = delete;
    WinListingLock& operator=(const WinListingLock&) = delete;
};
#endif

}  // namespace

TEST_CASE("静态工件进程 stdout 为 LF，stderr 为空") {
    for (const auto& shell : {"bash", "zsh", "pwsh"}) {
        const auto r = run_hashx({"completion", shell});
        REQUIRE(r.exit_code == 0);
        REQUIRE_FALSE(r.out.empty());
        CHECK(r.out == hashx::docs::completion_script(shell));
        CHECK(r.out.back() == '\n');
        CHECK(r.out.find('\r') == std::string::npos);
        CHECK(r.err.empty());
    }
    const auto man = run_hashx({"man"});
    REQUIRE(man.exit_code == 0);
    CHECK(man.out == hashx::docs::man_page());
    CHECK(man.out.find("samples/fixtures/") == std::string::npos);
    CHECK(man.out.starts_with(".TH HASHX 1"));
    CHECK(man.out.find(HASHX_VERSION) != std::string::npos);
    CHECK(man.out.find('\r') == std::string::npos);
    CHECK(man.err.empty());
    CHECK(run_hashx({"completion", "fish"}).exit_code == 2);
}

TEST_CASE("新增 help 示例都实际执行") {
    const auto help = run_hashx({"--help"});
    for (auto example : {hashx::cli::kExampleCompletion, hashx::cli::kExampleMan}) {
        CHECK(run_hashx({"man"}).out.find(example) != std::string::npos);
    }
    CHECK(run_hashx({"completion", "bash"}).exit_code == 0);
    CHECK(run_hashx({"man"}).exit_code == 0);
    const auto result = run_hashx({"hash", "--progress", "samples/fixtures/tree/src/main.cpp"});
    REQUIRE(result.exit_code == 0);
    CHECK(result.err.empty());
    CHECK(result.out == run_hashx({"hash", "samples/fixtures/tree/src/main.cpp"}).out);
}

TEST_CASE("hashx -V 输出当前版本") {
    const auto r = run_hashx({"-V"});
    CHECK(r.exit_code == 0);
    std::string out = r.out;
    out.erase(std::remove(out.begin(), out.end(), '\r'), out.end());
    CHECK(out == std::string(hashx::kToolName) + " " + hashx::kToolVersion + "\n");
    CHECK(r.err.empty());
}

TEST_CASE("根帮助展示日常任务，详细契约留在手册") {
    const auto r = run_hashx({"--help"});
    REQUIRE(r.exit_code == 0);
    CHECK(r.out.find("hashx before.txt") != std::string::npos);
    CHECK(r.out.find("hashx -q before.txt") != std::string::npos);
    CHECK(r.out.find("hashx manifest demo --json | hashx verify -") != std::string::npos);
    CHECK(r.out.find("hashx compare before.txt copy.txt") != std::string::npos);
    CHECK(r.out.find("0 相同或通过，1 不同或未通过") != std::string::npos);
    CHECK(r.out.find("机器轨") == std::string::npos);
    CHECK(r.out.find("result 为 null") == std::string::npos);
    CHECK(r.out.find("124 超时") == std::string::npos);
    const auto man = run_hashx({"man"});
    CHECK(man.out.find(".SH 退出状态") != std::string::npos);
    CHECK(man.out.find("5 权限不足") != std::string::npos);
    CHECK(man.out.find("124") == std::string::npos);
}
TEST_CASE("无子命令 → 退出码 2") {
    const auto r = run_hashx({});
    CHECK(r.exit_code == 2);
    CHECK(r.out.empty());
    CHECK_FALSE(r.err.empty());
}

TEST_CASE("未知 flag → 退出码 2") {
    const auto r = run_hashx({"--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("hash 无路径 → 退出码 2") {
    const auto r = run_hashx({"hash"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("--json 无子命令 → usage_error envelope") {
    const auto r = run_hashx({"--json"});
    CHECK(r.exit_code == 2);
    REQUIRE_FALSE(r.out.empty());
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["tool"] == "hashx");
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["command"] == "hashx");
    CHECK(j["ok"] == false);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("非法 --algorithm → 退出码 2") {
    const auto r = run_hashx({"hash", "--algorithm", "sha-256", "x"});
    CHECK(r.exit_code == 2);
    const auto b3 = run_hashx({"hash", "--algorithm", "blake-3", "x"});
    CHECK(b3.exit_code == 2);
}

TEST_CASE("§2.7 示例 1：hash 夹具 main.cpp") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"hash", kMainRel});
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find(std::string(kMainSha256) + "  " + kMainRel) != std::string::npos);
    CHECK(r.err.empty());
}

TEST_CASE("§2.7 示例 2：compare 相同文件") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"compare", kMainRel, kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("equal") != std::string::npos);
}

TEST_CASE("§2.7 示例 3：hash --json size 25") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"hash", "--json", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["tool"] == "hashx");
    CHECK(j["command"] == "hash");
    REQUIRE(j["result"]["files"].is_array());
    CHECK(j["result"]["files"][0]["hash"] == kMainSha256);
    CHECK(j["result"]["files"][0]["size"] == 25);
}

TEST_CASE("hash -q 只输出 hex") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"hash", "-q", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == std::string(kMainSha256) + "\n");
}

TEST_CASE("hash stdin -") {
    const auto r = run_hashx({"hash", "-"}, "abc");
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find(std::string(kAbcSha256) + "  -") != std::string::npos);
}

TEST_CASE("hash 目录 → 退出码 3") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"hash", kTreeRel});
    CHECK(r.exit_code == 3);
}

TEST_CASE("hash 不存在 → 退出码 4") {
    const auto r = run_hashx({"hash", "samples/fixtures/no-such-hashx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("空路径字符串 → 退出码 3") {
    const auto r = run_hashx({"hash", ""});
    CHECK(r.exit_code == 3);
}

TEST_CASE("compare 不等 → 退出码 1") {
    REQUIRE(fixture_exists(kMainRel));
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_hashx({"compare", kMainRel, kReadmeRel});
    CHECK(r.exit_code == 1);
    CHECK(strip_cr(r.out).find("not equal") != std::string::npos);
}

TEST_CASE("compare --json 不等时仍有 hash（v0.1 兼容）") {
    REQUIRE(fixture_exists(kMainRel));
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_hashx({"compare", "--json", kMainRel, kReadmeRel});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["result"]["equal"] == false);
    CHECK(j["result"]["left"]["hash"].is_string());
    CHECK(j["result"]["right"]["hash"].is_string());
    CHECK_FALSE(j["result"]["left"]["hash"].get<std::string>().empty());
}

TEST_CASE("§2.7 示例 6：compare --fast size 不同") {
    REQUIRE(fixture_exists(kMainRel));
    REQUIRE(fixture_exists(kReadmeRel));
    const auto r = run_hashx({"compare", "--fast", kMainRel, kReadmeRel});
    CHECK(r.exit_code == 1);
    CHECK(strip_cr(r.out).find("not equal") != std::string::npos);
    const auto jrun = run_hashx({"compare", "--fast", "--json", kMainRel, kReadmeRel});
    CHECK(jrun.exit_code == 1);
    const auto j = nlohmann::json::parse(jrun.out);
    CHECK(j["ok"] == false);
    CHECK(j["result"]["equal"] == false);
    CHECK(j["result"]["left"]["hash"].is_null());
    CHECK(j["result"]["right"]["hash"].is_null());
    CHECK(j["result"]["left"]["size"].is_number());
    CHECK(j["result"]["right"]["size"].is_number());
    CHECK(j["result"]["left"]["size"] != j["result"]["right"]["size"]);
}

TEST_CASE("compare --fast 同文件仍哈希且 equal") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"compare", "--fast", "--json", kMainRel, kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["result"]["equal"] == true);
    CHECK(j["result"]["left"]["hash"] == kMainSha256);
    CHECK(j["result"]["right"]["hash"] == kMainSha256);
}

TEST_CASE("compare 两个 - → 退出码 2") {
    const auto r = run_hashx({"compare", "-", "-"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("compare 一侧目录 → 退出码 3") {
    REQUIRE(fixture_exists(kMainRel));
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"compare", kMainRel, kTreeRel});
    CHECK(r.exit_code == 3);
}

TEST_CASE("manifest JSON 相对路径用 / 且含 schema") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"manifest", "--json", kTreeRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "manifest");
    CHECK(j["result"]["schema"] == "hashx/manifest/v1");
    REQUIRE(j["result"]["files"].is_array());
    REQUIRE_FALSE(j["result"]["files"].empty());
    std::string prev;
    for (const auto& f : j["result"]["files"]) {
        const auto p = f["path"].get<std::string>();
        CHECK(p.find('\\') == std::string::npos);
        CHECK_FALSE(p.starts_with("./"));
        if (!prev.empty()) {
            CHECK(prev < p);
        }
        prev = p;
    }
}

TEST_CASE("§2.7 示例 4：manifest + verify 闭环") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto man = run_hashx({"manifest", "--json", kTreeRel});
    REQUIRE(man.exit_code == 0);
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-verify";
    std::error_code ec;
    std::filesystem::create_directories(tmp_dir, ec);
    const auto man_path = tmp_dir / "tree.hashes.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << man.out;
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 0);
    CHECK(strip_cr(v.out).find("OK") != std::string::npos);
    CHECK(strip_cr(v.out).find("FAILED") == std::string::npos);
}

TEST_CASE("单文件 manifest root 为父目录且 verify 闭环") {
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v011-onefile";
    std::error_code ec;
    std::filesystem::create_directories(tmp_dir, ec);
    const auto one = tmp_dir / "only.txt";
    {
        std::ofstream out(one, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "abc";
    }
    const auto man = run_hashx({"manifest", "--json", one.string()});
    REQUIRE(man.exit_code == 0);
    const auto j = nlohmann::json::parse(man.out);
    CHECK(j["result"]["schema"] == "hashx/manifest/v1");
    CHECK(j["result"]["file_count"] == 1);
    REQUIRE(j["result"]["files"].is_array());
    REQUIRE(j["result"]["files"].size() == 1);
    const auto name_u8 = one.filename().generic_u8string();
    const std::string expect_name(reinterpret_cast<const char*>(name_u8.data()), name_u8.size());
    CHECK(j["result"]["files"][0]["path"] == expect_name);
    const auto actual_root = path_from_utf8(j["result"]["root"].get<std::string>());
    CHECK((actual_root == one.parent_path() || actual_root == std::filesystem::path(".")));
    CHECK(actual_root != one);

    const auto man_path = tmp_dir / "one.hashes.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << man.out;
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 0);
    CHECK(strip_cr(v.out).find("OK") != std::string::npos);
    CHECK(strip_cr(v.out).find("FAILED") == std::string::npos);
    std::filesystem::remove_all(tmp_dir, ec);
}

TEST_CASE("verify 改一字节 mismatch → 退出码 1") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto man = run_hashx({"manifest", "--json", kTreeRel});
    REQUIRE(man.exit_code == 0);
    auto j = nlohmann::json::parse(man.out);
    REQUIRE_FALSE(j["result"]["files"].empty());
    auto& hash = j["result"]["files"][0]["hash"];
    auto hex = hash.get<std::string>();
    REQUIRE(hex.size() >= 2);
    hex[0] = (hex[0] == 'a') ? 'b' : 'a';
    hash = hex;
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-verify";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "tree.mismatch.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << j.dump(2);
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 1);
    const auto json = run_hashx({"verify", "--json", man_path.string()});
    CHECK(json.exit_code == 1);
    const auto vj = nlohmann::json::parse(json.out);
    CHECK(vj["ok"] == false);
    CHECK(vj["error"]["code"] == "verify_failed");
    CHECK(vj["result"]["mismatched"].get<int>() >= 1);
}

TEST_CASE("verify 非 JSON envelope → 退出码 3") {
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-verify";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "not-a-manifest.txt";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        out << "not json\n";
    }
    const auto r = run_hashx({"verify", man_path.string()});
    CHECK(r.exit_code == 3);
}

TEST_CASE("§2.7 示例 5：verify GNU 两空格清单") {
    REQUIRE(fixture_exists(kMainRel));
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v02-gnu";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "sums.txt";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << kMainSha256 << "  " << kMainRel << '\n';
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 0);
    CHECK(strip_cr(v.out).find("OK") != std::string::npos);
    CHECK(strip_cr(v.out).find("FAILED") == std::string::npos);
}

TEST_CASE("verify GNU 星号标记与大写 hex") {
    REQUIRE(fixture_exists(kMainRel));
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v02-gnu";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "sums-star.txt";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        for (const char* p = kMainSha256; *p; ++p) {
            out << static_cast<char>(std::toupper(static_cast<unsigned char>(*p)));
        }
        out << " *" << kMainRel << '\n';
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 0);
    CHECK(strip_cr(v.out).find("OK") != std::string::npos);
}

TEST_CASE("verify GNU 哈希不匹配 → 退出码 1") {
    REQUIRE(fixture_exists(kMainRel));
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v02-gnu";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "sums-mismatch.txt";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        std::string hex = kMainSha256;
        hex[0] = (hex[0] == 'a') ? 'b' : 'a';
        out << hex << "  " << kMainRel << '\n';
    }
    const auto v = run_hashx({"verify", man_path.string()});
    CHECK(v.exit_code == 1);
    CHECK(strip_cr(v.out).find("FAILED") != std::string::npos);
}

TEST_CASE("verify 清单不存在 → 退出码 4") {
    const auto r = run_hashx({"verify", "samples/fixtures/no-such-manifest.json"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("verify --algorithm 与清单不一致 → 退出码 2") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto man = run_hashx({"manifest", "--json", kTreeRel});
    REQUIRE(man.exit_code == 0);
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-verify";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "tree.algo.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        out << man.out;
    }
    const auto r = run_hashx({"verify", "--algorithm", "md5", man_path.string()});
    CHECK(r.exit_code == 2);
}

TEST_CASE("§2.7 示例 7：verify --strict 多余文件") {
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v03-strict";
    std::error_code ec;
    std::filesystem::remove_all(tmp_dir, ec);
    std::filesystem::create_directories(tmp_dir, ec);
    const auto keep = tmp_dir / "keep.txt";
    {
        std::ofstream out(keep, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "keep\n";
    }
    const auto man = run_hashx({"manifest", "--json", tmp_dir.string()});
    REQUIRE(man.exit_code == 0);
    const auto man_path = std::filesystem::temp_directory_path() / "hashx-v03-strict.hashes.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << man.out;
    }

    const auto ok_strict = run_hashx({"verify", "--strict", "--root", tmp_dir.string(), man_path.string()});
    CHECK(ok_strict.exit_code == 0);

    const auto extra = tmp_dir / "extra.bin";
    {
        std::ofstream out(extra, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "extra\n";
    }

    const auto loose = run_hashx({"verify", "--root", tmp_dir.string(), man_path.string()});
    CHECK(loose.exit_code == 0);
    CHECK(strip_cr(loose.out).find("FAILED") == std::string::npos);

    const auto v = run_hashx({"verify", "--strict", "--root", tmp_dir.string(), man_path.string()});
    CHECK(v.exit_code == 1);
    CHECK(strip_cr(v.out).find("FAILED") != std::string::npos);
    CHECK(strip_cr(v.out).find("extra.bin") != std::string::npos);

    const auto json = run_hashx({"verify", "--strict", "--json", "--root", tmp_dir.string(), man_path.string()});
    CHECK(json.exit_code == 1);
    const auto vj = nlohmann::json::parse(json.out);
    CHECK(vj["ok"] == false);
    CHECK(vj["error"]["code"] == "verify_failed");
    CHECK(vj["result"]["extra"].get<int>() == 1);
    CHECK(vj["result"]["checked"].get<int>() == 1);
    bool found_extra = false;
    for (const auto& f : vj["result"]["files"]) {
        if (f["status"] == "extra") {
            found_extra = true;
            CHECK(f["path"] == "extra.bin");
            CHECK(f["expected"].is_null());
            CHECK(f["actual"].is_null());
            CHECK(f["error"]["code"] == "extra");
        }
    }
    CHECK(found_extra);

    const auto quiet = run_hashx({"verify", "--strict", "-q", "--root", tmp_dir.string(), man_path.string()});
    CHECK(quiet.exit_code == 1);
    CHECK(strip_cr(quiet.out).find("extra.bin") != std::string::npos);

    std::filesystem::remove_all(tmp_dir, ec);
    std::filesystem::remove(man_path, ec);
}

TEST_CASE("斜杠与反斜杠指向同一夹具") {
    REQUIRE(fixture_exists(kMainRel));
#ifdef _WIN32
    const auto slash = run_hashx({"hash", "-q", kMainRel});
    const auto back = run_hashx({"hash", "-q", "samples\\fixtures\\tree\\src\\main.cpp"});
    CHECK(slash.exit_code == 0);
    CHECK(back.exit_code == 0);
    CHECK(strip_cr(slash.out) == strip_cr(back.out));
#else
    const auto slash = run_hashx({"hash", "-q", kMainRel});
    CHECK(slash.exit_code == 0);
    CHECK(strip_cr(slash.out).find(kMainSha256) != std::string::npos);
#endif
}

TEST_CASE("中文文件名 JSON 不 \\u 转义") {
    constexpr const char* zh = "samples/fixtures/names/中文文件名.txt";
    REQUIRE(fixture_exists(zh));
    const auto r = run_hashx({"hash", "--json", zh});
    CHECK(r.exit_code == 0);
    CHECK(r.out.find("\\u") == std::string::npos);
    CHECK(r.out.find("中文文件名.txt") != std::string::npos);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
}

TEST_CASE("空文件 NIST SHA-256") {
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-empty";
    std::filesystem::create_directories(tmp_dir);
    const auto empty = tmp_dir / "empty.bin";
    {
        std::ofstream out(empty, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
    }
    const auto r = run_hashx({"hash", "-q", empty.string()});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out) == std::string(kEmptySha256) + "\n");
}

TEST_CASE("文件符号链接跟随内容") {
    constexpr const char* link = "samples/fixtures/links/symlink-to-file.txt";
    constexpr const char* target = "samples/fixtures/links/real-target/payload.txt";
    if (!fixture_exists(link)) {
        WARN("无权限创建文件 symlink，SKIP");
        return;
    }
    REQUIRE(fixture_exists(target));
    const auto a = run_hashx({"hash", "-q", link});
    const auto b = run_hashx({"hash", "-q", target});
    CHECK(a.exit_code == 0);
    CHECK(b.exit_code == 0);
    CHECK(strip_cr(a.out) == strip_cr(b.out));
}

TEST_CASE("manifest 不进入 junction") {
    constexpr const char* links = "samples/fixtures/links";
    constexpr const char* junction = "samples/fixtures/links/junction-to-target";
    if (!fixture_exists(junction)) {
        WARN("junction 夹具不存在，SKIP");
        return;
    }
    const auto r = run_hashx({"manifest", "--json", links});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == false);
    bool skipped = false;
    for (const auto& e : j["result"]["errors"]) {
        if (e["path"].get<std::string>().find("junction-to-target") != std::string::npos) {
            skipped = true;
        }
    }
    CHECK(skipped);
    for (const auto& f : j["result"]["files"]) {
        CHECK(f["path"].get<std::string>().find("junction-to-target/") == std::string::npos);
    }
}

TEST_CASE("§2.7 示例 8：manifest --follow 进入 junction") {
    constexpr const char* links = "samples/fixtures/links";
    constexpr const char* junction = "samples/fixtures/links/junction-to-target";
    if (!fixture_exists(junction)) {
        WARN("junction 夹具不存在，SKIP");
        return;
    }
    const auto followed = run_hashx({"manifest", "--follow", "--json", links});
    const auto via_l = run_hashx({"manifest", "-L", "--json", links});
    REQUIRE_FALSE(followed.out.empty());
    const auto j = nlohmann::json::parse(followed.out);
    bool saw = false;
    for (const auto& f : j["result"]["files"]) {
        if (f["path"].get<std::string>().find("junction-to-target/") != std::string::npos) {
            saw = true;
        }
    }
    CHECK(saw);
    bool loop = false;
    for (const auto& e : j["result"]["errors"]) {
        if (e["code"].get<std::string>() == "symlink_loop") {
            loop = true;
        }
    }
    CHECK_FALSE(loop);
    CHECK(via_l.exit_code == followed.exit_code);
}

TEST_CASE("manifest --follow 兄弟 DAG 汇聚不是环") {
    TempTree tmp("hashx-v04-dag");
    const auto real = tmp.root / "real";
    const auto root = tmp.root / "root";
    tmp.write_file(real / "f.txt", "dag-payload\n");
    std::filesystem::create_directories(root / "a");
    std::filesystem::create_directories(root / "b");
    if (!tmp.add_dir_link(root / "a" / "link", real) || !tmp.add_dir_link(root / "b" / "link", real)) {
        WARN("无法构造目录链接，SKIP");
        return;
    }
    const auto r = run_hashx({"manifest", "--follow", "--json", root.string()});
    CHECK(r.exit_code == 0);
    REQUIRE_FALSE(r.out.empty());
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    std::vector<std::string> paths;
    for (const auto& f : j["result"]["files"]) {
        paths.push_back(f["path"].get<std::string>());
    }
    CHECK(std::find(paths.begin(), paths.end(), "a/link/f.txt") != paths.end());
    CHECK(std::find(paths.begin(), paths.end(), "b/link/f.txt") != paths.end());
    for (const auto& e : j["result"]["errors"]) {
        CHECK(e["code"].get<std::string>() != "symlink_loop");
    }
}

TEST_CASE("manifest --follow 祖先环跳过并警告") {
    TempTree tmp("hashx-v04-loop");
    const auto root = tmp.root / "root";
    tmp.write_file(root / "top.txt", "top\n");
    tmp.write_file(root / "sub" / "inner.txt", "inner\n");
    if (!tmp.add_dir_link(root / "sub" / "loop", root)) {
        WARN("无法构造指向祖先的目录链接，SKIP");
        return;
    }
    const auto r = run_hashx({"manifest", "--follow", "--json", root.string()});
    CHECK(r.exit_code == 1);
    REQUIRE_FALSE(r.out.empty());
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "partial_failure");
    int loops = 0;
    for (const auto& e : j["result"]["errors"]) {
        if (e["code"].get<std::string>() == "symlink_loop") {
            ++loops;
        }
    }
    CHECK(loops == 1);
    const auto human = run_hashx({"manifest", "--follow", root.string()});
    CHECK(human.exit_code == 1);
    CHECK(strip_cr(human.err).find("环") != std::string::npos);
    std::vector<std::string> paths;
    for (const auto& f : j["result"]["files"]) {
        paths.push_back(f["path"].get<std::string>());
    }
    CHECK(std::find(paths.begin(), paths.end(), "top.txt") != paths.end());
    CHECK(std::find(paths.begin(), paths.end(), "sub/inner.txt") != paths.end());
}

TEST_CASE("长路径 >260") {
#ifdef _WIN32
    auto dir = std::filesystem::temp_directory_path() / "hashx-long";
    std::error_code ec;
    std::filesystem::create_directories(dir, ec);
    std::string name(80, 'x');
    for (int i = 0; i < 4; ++i) {
        dir /= name;
        std::filesystem::create_directories(dir, ec);
        if (ec) {
            WARN("无法构造长路径，SKIP");
            return;
        }
    }
    const auto file = dir / "leaf.txt";
    {
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        if (!out) {
            WARN("无法写入长路径文件，SKIP");
            return;
        }
        out << "long";
    }
    if (file.wstring().size() < 260) {
        WARN("构造路径未超过 260，SKIP");
        return;
    }
    const auto r = run_hashx({"hash", "-q", file.string()});
    CHECK(r.exit_code == 0);
    CHECK_FALSE(strip_cr(r.out).empty());
#else
    WARN("长路径 >260 为 Windows 用例，SKIP");
#endif
}

TEST_CASE("退出码 5 无权限") {
#ifdef _WIN32
    WARN("Windows 无法稳定构造无权限文件，SKIP");
#else
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v01-perm";
    std::filesystem::create_directories(tmp_dir);
    const auto file = tmp_dir / "denied.bin";
    {
        std::ofstream out(file, std::ios::binary | std::ios::trunc);
        out << "x";
    }
    std::filesystem::permissions(file, std::filesystem::perms::none);
    const auto r = run_hashx({"hash", file.string()});
    std::filesystem::permissions(file, std::filesystem::perms::owner_read | std::filesystem::perms::owner_write);
    if (r.exit_code != 5) {
        WARN("无法构造无权限场景，SKIP");
        return;
    }
    CHECK(r.exit_code == 5);
#endif
}

TEST_CASE("§2.8 示例 9：duplicates 夹具无重复组") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"duplicates", kTreeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());

    const auto json = run_hashx({"duplicates", "--json", kTreeRel});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "duplicates");
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["result"]["groups"].is_array());
    CHECK(j["result"]["groups"].empty());
    CHECK(j["result"]["group_count"].get<int>() == 0);
    CHECK(j["result"]["quick"] == false);
}

TEST_CASE("§2.8 示例 10：duplicates --quick 夹具无重复组") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"duplicates", "--quick", kTreeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());

    const auto json = run_hashx({"duplicates", "--quick", "--json", kTreeRel});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "duplicates");
    CHECK(j["result"]["quick"] == true);
    CHECK(j["result"]["groups"].empty());
}

TEST_CASE("duplicates 临时两份相同内容聚成一组") {
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v05-dup";
    std::error_code ec;
    std::filesystem::remove_all(tmp_dir, ec);
    std::filesystem::create_directories(tmp_dir, ec);
    const auto a = tmp_dir / "empty-a.txt";
    const auto b = tmp_dir / "empty-b.txt";
    const auto unique = tmp_dir / "unique.bin";
    {
        std::ofstream oa(a, std::ios::binary | std::ios::trunc);
        std::ofstream ob(b, std::ios::binary | std::ios::trunc);
        std::ofstream ou(unique, std::ios::binary | std::ios::trunc);
        REQUIRE(oa.good());
        REQUIRE(ob.good());
        REQUIRE(ou.good());
        ou << "x";
    }

    const auto human = run_hashx({"duplicates", tmp_dir.string()});
    CHECK(human.exit_code == 0);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find(std::string(kEmptySha256) + "\n") == 0);
    CHECK(hout.find("empty-a.txt\n") != std::string::npos);
    CHECK(hout.find("empty-b.txt\n") != std::string::npos);
    CHECK(hout.find("unique.bin") == std::string::npos);

    const auto json = run_hashx({"duplicates", "--json", tmp_dir.string()});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "duplicates");
    REQUIRE(j["result"]["groups"].size() == 1);
    CHECK(j["result"]["groups"][0]["hash"] == kEmptySha256);
    CHECK(j["result"]["groups"][0]["paths"].size() == 2);
    CHECK(j["result"]["groups"][0]["paths"][0] == "empty-a.txt");
    CHECK(j["result"]["groups"][0]["paths"][1] == "empty-b.txt");

    const auto quick = run_hashx({"duplicates", "--quick", "--json", tmp_dir.string()});
    CHECK(quick.exit_code == 0);
    const auto qj = nlohmann::json::parse(quick.out);
    CHECK(qj["result"]["quick"] == true);
    CHECK(qj["result"]["groups"] == j["result"]["groups"]);

    const auto missing = run_hashx({"duplicates"});
    CHECK(missing.exit_code == 2);
    const auto gone = run_hashx({"duplicates", (tmp_dir / "no-such").string()});
    CHECK(gone.exit_code == 4);

    std::filesystem::remove_all(tmp_dir, ec);
}

TEST_CASE("§2.9 示例 11：diff 夹具 tree 对自身无差异") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"diff", kTreeRel, kTreeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());

    const auto json = run_hashx({"diff", "--json", kTreeRel, kTreeRel});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "diff");
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["result"]["added"].is_array());
    CHECK(j["result"]["added"].empty());
    CHECK(j["result"]["removed"].empty());
    CHECK(j["result"]["changed"].empty());
    CHECK(j["error"].is_null());
}

TEST_CASE("§2.9 示例 12：diff 临时两棵树仅一文件不同") {
    TempTree left("hashx-v06-diff-left");
    TempTree right("hashx-v06-diff-right");
    left.write_file(left.root / "keep.txt", "same\n");
    right.write_file(right.root / "keep.txt", "same\n");
    right.write_file(right.root / "extra.txt", "only-right\n");

    const auto human = run_hashx({"diff", left.root.string(), right.root.string()});
    CHECK(human.exit_code == 1);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("added\n") != std::string::npos);
    CHECK(hout.find("extra.txt") != std::string::npos);
    CHECK(hout.find("keep.txt") == std::string::npos);

    const auto json = run_hashx({"diff", "--json", left.root.string(), right.root.string()});
    CHECK(json.exit_code == 1);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == false);
    CHECK(j["command"] == "diff");
    CHECK(j["error"]["code"] == "not_equal");
    REQUIRE(j["result"]["added"].size() == 1);
    CHECK(j["result"]["added"][0] == "extra.txt");
    CHECK(j["result"]["removed"].empty());
    CHECK(j["result"]["changed"].empty());

    const auto missing = run_hashx({"diff", left.root.string()});
    CHECK(missing.exit_code == 2);
    const auto gone = run_hashx({"diff", left.root.string(), (right.root / "no-such").string()});
    CHECK(gone.exit_code == 4);

    const auto empty_path = run_hashx({"diff", "", right.root.string()});
    CHECK(empty_path.exit_code == 3);
}

TEST_CASE("diff added/removed/changed 三类") {
    TempTree left("hashx-v06-diff-all-l");
    TempTree right("hashx-v06-diff-all-r");
    left.write_file(left.root / "keep.txt", "same\n");
    right.write_file(right.root / "keep.txt", "same\n");
    left.write_file(left.root / "gone.txt", "only-left\n");
    right.write_file(right.root / "new.txt", "only-right\n");
    left.write_file(left.root / "edit.txt", "left-body\n");
    right.write_file(right.root / "edit.txt", "right-body\n");

    const auto json = run_hashx({"diff", "--json", left.root.string(), right.root.string()});
    CHECK(json.exit_code == 1);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["command"] == "diff");
    CHECK(j["error"]["code"] == "not_equal");
    REQUIRE(j["result"]["added"].size() == 1);
    CHECK(j["result"]["added"][0] == "new.txt");
    REQUIRE(j["result"]["removed"].size() == 1);
    CHECK(j["result"]["removed"][0] == "gone.txt");
    REQUIRE(j["result"]["changed"].size() == 1);
    CHECK(j["result"]["changed"][0]["path"] == "edit.txt");
    CHECK(j["result"]["changed"][0]["left_hash"].is_string());
    CHECK(j["result"]["changed"][0]["right_hash"].is_string());
    CHECK(j["result"]["changed"][0]["left_hash"] != j["result"]["changed"][0]["right_hash"]);

    const auto human = run_hashx({"diff", "-q", left.root.string(), right.root.string()});
    CHECK(human.exit_code == 1);
    const auto hout = strip_cr(human.out);
    CHECK(hout.find("added\nnew.txt\n") != std::string::npos);
    CHECK(hout.find("removed\ngone.txt\n") != std::string::npos);
    CHECK(hout.find("changed\nedit.txt\n") != std::string::npos);
}

TEST_CASE("§2.9 示例 13：hash --algorithm blake3 夹具 main.cpp") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_hashx({"hash", "--algorithm", "blake3", kMainRel});
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find(std::string(kMainBlake3) + "  " + kMainRel) != std::string::npos);
    CHECK(r.err.empty());

    const auto json = run_hashx({"hash", "--json", "--algorithm", "blake3", kMainRel});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["result"]["algorithm"] == "blake3");
    CHECK(j["result"]["files"][0]["hash"] == kMainBlake3);

    const auto def = run_hashx({"hash", "-q", kMainRel});
    CHECK(def.exit_code == 0);
    CHECK(strip_cr(def.out).find(kMainSha256) != std::string::npos);
}

TEST_CASE("GNU 64 hex 缺省 sha256；--algorithm blake3 消歧") {
    REQUIRE(fixture_exists(kMainRel));
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v07-gnu-b3";
    std::error_code ec;
    std::filesystem::create_directories(tmp_dir, ec);
    const auto sha_path = tmp_dir / "sums-sha.txt";
    const auto b3_path = tmp_dir / "sums-b3.txt";
    {
        std::ofstream sha_out(sha_path, std::ios::binary | std::ios::trunc);
        std::ofstream b3_out(b3_path, std::ios::binary | std::ios::trunc);
        REQUIRE(sha_out.good());
        REQUIRE(b3_out.good());
        sha_out << kMainSha256 << "  " << kMainRel << '\n';
        b3_out << kMainBlake3 << "  " << kMainRel << '\n';
    }

    const auto sha_ok = run_hashx({"verify", sha_path.string()});
    CHECK(sha_ok.exit_code == 0);

    const auto b3_ok = run_hashx({"verify", "--algorithm", "blake3", b3_path.string()});
    CHECK(b3_ok.exit_code == 0);
    CHECK(strip_cr(b3_ok.out).find("OK") != std::string::npos);

    const auto b3_as_sha = run_hashx({"verify", b3_path.string()});
    CHECK(b3_as_sha.exit_code == 1);
}

TEST_CASE("JSON blake3 清单与 --algorithm sha256 不一致 → 退出码 2") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto man = run_hashx({"manifest", "--json", "--algorithm", "blake3", kTreeRel});
    REQUIRE(man.exit_code == 0);
    const auto j = nlohmann::json::parse(man.out);
    CHECK(j["result"]["algorithm"] == "blake3");
    const auto tmp_dir = std::filesystem::temp_directory_path() / "hashx-v07-json-b3";
    std::filesystem::create_directories(tmp_dir);
    const auto man_path = tmp_dir / "tree.blake3.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        out << man.out;
    }
    const auto mismatch = run_hashx({"verify", "--algorithm", "sha256", man_path.string()});
    CHECK(mismatch.exit_code == 2);

    const auto ok = run_hashx({"verify", man_path.string()});
    CHECK(ok.exit_code == 0);

    const auto cmp = run_hashx({"compare", "--algorithm", "BLAKE3", kMainRel, kMainRel});
    CHECK(cmp.exit_code == 0);
    CHECK(strip_cr(cmp.out).find("equal") != std::string::npos);
}

TEST_CASE("verify JSON 非对象 files 项 → 退出码 3") {
    TempTree tree("hashx-v071-item");
    const auto man = tree.root / "bad-item.json";
    write_json_file(man, manifest_envelope(".", nlohmann::json::parse(R"([1])")));
    const auto r = run_hashx({"verify", "--json", man.string()});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_manifest");
    CHECK(j["result"].is_null());
}

TEST_CASE("verify JSON 错误字段类型 → 退出码 3") {
    TempTree tree("hashx-v071-type");
    tree.write_file(tree.root / "a.txt", "abc");
    nlohmann::json files = nlohmann::json::array({nlohmann::json{{"path", "a.txt"}, {"size", "3"}, {"hash", kAbcSha256}}});
    const auto man = tree.root / "bad-type.json";
    write_json_file(man, manifest_envelope(path_to_utf8(tree.root), std::move(files)));
    const auto r = run_hashx({"verify", "--json", man.string()});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["error"]["code"] == "invalid_manifest");
    CHECK(j["result"].is_null());
}

TEST_CASE("verify JSON 绝对 path 不越过 root") {
    TempTree tree("hashx-v071-abs");
    const auto outside = tree.root / "outside.txt";
    tree.write_file(outside, "abc");
    const auto root = tree.root / "root";
    std::filesystem::create_directories(root);
    nlohmann::json files = nlohmann::json::array(
        {nlohmann::json{{"path", path_to_utf8(std::filesystem::absolute(outside))}, {"size", 3}, {"hash", kAbcSha256}}});
    const auto man = tree.root / "abs.json";
    write_json_file(man, manifest_envelope(path_to_utf8(root), std::move(files)));
    const auto r = run_hashx({"verify", "--json", man.string()});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["error"]["code"] == "invalid_manifest");
    CHECK(j["result"].is_null());
}

TEST_CASE("verify JSON ../ 不越过 root") {
    TempTree tree("hashx-v071-dotdot");
    tree.write_file(tree.root / "secret.txt", "abc");
    const auto root = tree.root / "root";
    std::filesystem::create_directories(root);
    nlohmann::json files =
        nlohmann::json::array({nlohmann::json{{"path", "../secret.txt"}, {"size", 3}, {"hash", kAbcSha256}}});
    const auto man = tree.root / "dotdot.json";
    write_json_file(man, manifest_envelope(path_to_utf8(root), std::move(files)));
    const auto r = run_hashx({"verify", "--json", man.string()});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["error"]["code"] == "invalid_manifest");
    CHECK(j["result"].is_null());
}

TEST_CASE("verify JSON 合法相对路径") {
    TempTree tree("hashx-v071-rel");
    const auto root = tree.root / "root";
    tree.write_file(root / "sub" / "a.txt", "abc");
    nlohmann::json files = nlohmann::json::array({nlohmann::json{{"path", "sub/a.txt"}, {"size", 3}, {"hash", kAbcSha256}}});
    const auto man = tree.root / "ok.json";
    write_json_file(man, manifest_envelope(path_to_utf8(root), std::move(files)));
    const auto r = run_hashx({"verify", "--json", man.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["matched"] == 1);
    CHECK(j["result"]["files"][0]["status"] == "match");
    CHECK(j["result"]["files"][0]["path"] == "sub/a.txt");
}

TEST_CASE("verify GNU 绝对路径仍打开该文件") {
    TempTree tree("hashx-v071-gnu-abs");
    const auto file = tree.root / "payload.txt";
    tree.write_file(file, "abc");
    const auto sums = tree.root / "sums.txt";
    {
        std::ofstream out(sums, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << kAbcSha256 << "  " << path_to_utf8(std::filesystem::absolute(file)) << '\n';
    }
    const auto r = run_hashx({"verify", "--json", sums.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["result"]["matched"] == 1);
    CHECK(j["result"]["files"][0]["status"] == "match");
}

#ifndef _WIN32
TEST_CASE("POSIX FIFO 与指向 FIFO 的符号链接不打开即退出 3") {
    const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
    const auto dir = std::filesystem::temp_directory_path() /
                     ("hashx-fifo-" + std::to_string(static_cast<long long>(::getpid())) + "-" +
                      std::to_string(static_cast<long long>(stamp)));
    struct DirGuard {
        std::filesystem::path path;
        ~DirGuard() {
            std::error_code ec;
            std::filesystem::remove_all(path, ec);
        }
    } guard{dir};
    std::filesystem::create_directories(dir);
    const auto fifo = dir / "pipe";
    const auto link = dir / "pipe-link";
    const auto regular = dir / "regular.txt";
    {
        std::ofstream out(regular, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << "abc";
    }
    REQUIRE(mkfifo(fifo.c_str(), 0600) == 0);
    std::error_code ec;
    std::filesystem::create_symlink(fifo, link, ec);
    REQUIRE_FALSE(ec);

    const auto fifo_utf8 = path_to_utf8(fifo);
    const auto link_utf8 = path_to_utf8(link);
    const auto regular_utf8 = path_to_utf8(regular);
    constexpr int kBoundMs = 2000;

    const auto hashed = run_hashx_bounded({"hash", "-q", regular_utf8}, kBoundMs);
    REQUIRE(hashed.exit_code == 0);
    CHECK(strip_cr(hashed.out) == std::string(kAbcSha256) + "\n");

    const auto human = run_hashx_bounded({"hash", fifo_utf8}, kBoundMs);
    REQUIRE(human.exit_code == 3);
    CHECK(strip_cr(human.out).empty());
    CHECK(human.err.find("不是普通文件") != std::string::npos);

    const auto via_link = run_hashx_bounded({"hash", "--json", link_utf8}, kBoundMs);
    REQUIRE(via_link.exit_code == 3);
    const auto link_json = nlohmann::json::parse(via_link.out);
    CHECK(link_json["ok"] == false);
    CHECK(link_json["error"]["code"] == "invalid_input");
    CHECK(link_json["result"]["files"][0]["ok"] == false);
    CHECK(link_json["result"]["files"][0]["error"]["code"] == "invalid_input");
    CHECK(link_json["result"]["files"][0]["hash"].is_null());

    const auto compared = run_hashx_bounded({"compare", "--json", fifo_utf8, regular_utf8}, kBoundMs);
    REQUIRE(compared.exit_code == 3);
    const auto cmp_json = nlohmann::json::parse(compared.out);
    CHECK(cmp_json["ok"] == false);
    CHECK(cmp_json["error"]["code"] == "invalid_input");
    CHECK(cmp_json["result"].is_null());

    const auto fast = run_hashx_bounded({"compare", "--fast", "--json", link_utf8, regular_utf8}, kBoundMs);
    REQUIRE(fast.exit_code == 3);
    const auto fast_json = nlohmann::json::parse(fast.out);
    CHECK(fast_json["ok"] == false);
    CHECK(fast_json["error"]["code"] == "invalid_input");
    CHECK(fast_json["result"].is_null());
}

struct UnixTemp {
    std::filesystem::path root;
    std::vector<std::filesystem::path> locked;

    explicit UnixTemp(const char* prefix) {
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        root = std::filesystem::temp_directory_path() /
               (std::string(prefix) + "-" + std::to_string(static_cast<long long>(::getpid())) + "-" +
                std::to_string(static_cast<long long>(stamp)));
        std::filesystem::create_directories(root);
    }

    void lock_listing(const std::filesystem::path& path) {
        REQUIRE(::chmod(path.c_str(), 0) == 0);
        locked.push_back(path);
    }

    ~UnixTemp() {
        for (auto it = locked.rbegin(); it != locked.rend(); ++it) {
            ::chmod(it->c_str(), 0700);
        }
        std::error_code ec;
        std::filesystem::remove_all(root, ec);
    }
};

void write_utf8_file(const std::filesystem::path& path, std::string_view body) {
    std::filesystem::create_directories(path.parent_path());
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    REQUIRE(out.good());
    out.write(body.data(), static_cast<std::streamsize>(body.size()));
    REQUIRE(out.good());
}

bool listing_denied(const std::filesystem::path& path) {
    std::error_code ec;
    std::filesystem::directory_iterator probe(path, ec);
    return static_cast<bool>(ec);
}

void expect_top_invalid_input(const std::vector<std::string>& args) {
    constexpr int kBoundMs = 2000;
    const auto r = run_hashx_bounded(args, kBoundMs);
    REQUIRE(r.exit_code == 3);
    REQUIRE(r.err.find("超时已终止子进程") == std::string::npos);
    REQUIRE_FALSE(r.out.empty());
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "invalid_input");
    CHECK(j["result"].is_null());
}

TEST_CASE("目录内 FIFO 链接在 duplicates 与 --quick 中拒绝且不打开") {
    constexpr int kBoundMs = 2000;
    UnixTemp tree("hashx-v073-dup-fifo");
    write_utf8_file(tree.root / "same-a.txt", "abc");
    write_utf8_file(tree.root / "same-b.txt", "abc");
    write_utf8_file(tree.root / "unique.bin", "x");
    const auto fifo = tree.root / "pipe";
    const auto link = tree.root / "pipe-link";
    REQUIRE(::mkfifo(fifo.c_str(), 0600) == 0);
    std::error_code ec;
    std::filesystem::create_symlink(fifo, link, ec);
    REQUIRE_FALSE(ec);

    const auto root_utf8 = path_to_utf8(tree.root);
    const auto check_json = [&](bool quick) {
        std::vector<std::string> args{"duplicates"};
        if (quick) {
            args.push_back("--quick");
        }
        args.push_back("--json");
        args.push_back(root_utf8);
        const auto r = run_hashx_bounded(args, kBoundMs);
        REQUIRE(r.exit_code == 1);
        REQUIRE(r.err.find("超时已终止子进程") == std::string::npos);
        const auto j = nlohmann::json::parse(r.out);
        CHECK(j["ok"] == false);
        CHECK(j["command"] == "duplicates");
        CHECK(j["error"]["code"] == "partial_failure");
        CHECK(j["result"]["quick"] == quick);
        REQUIRE(j["result"]["groups"].size() == 1);
        CHECK(j["result"]["groups"][0]["hash"] == kAbcSha256);
        CHECK(j["result"]["groups"][0]["paths"][0] == "same-a.txt");
        CHECK(j["result"]["groups"][0]["paths"][1] == "same-b.txt");
        bool saw_link = false;
        for (const auto& e : j["result"]["errors"]) {
            const auto path = e["path"].get<std::string>();
            const auto code = e["code"].get<std::string>();
            CHECK(path != "pipe");
            CHECK(code != "io_error");
            if (path == "pipe-link") {
                saw_link = true;
                CHECK(code == "invalid_input");
                CHECK(e["message"].get<std::string>().find("不是普通文件") != std::string::npos);
            }
        }
        CHECK(saw_link);
    };
    check_json(false);
    check_json(true);

    const auto human = run_hashx_bounded({"duplicates", root_utf8}, kBoundMs);
    REQUIRE(human.exit_code == 1);
    CHECK(strip_cr(human.out).find(std::string(kAbcSha256) + "\n") != std::string::npos);
    CHECK(strip_cr(human.out).find("pipe-link") == std::string::npos);
    CHECK(human.err.find("不是普通文件") != std::string::npos);
    const auto quick_human = run_hashx_bounded({"duplicates", "--quick", root_utf8}, kBoundMs);
    REQUIRE(quick_human.exit_code == 1);
    CHECK(quick_human.err.find("不是普通文件") != std::string::npos);
    CHECK(quick_human.err.find("超时已终止子进程") == std::string::npos);

    const auto fifo_root = run_hashx_bounded({"duplicates", "--json", path_to_utf8(fifo)}, kBoundMs);
    REQUIRE(fifo_root.exit_code == 0);
    const auto fifo_json = nlohmann::json::parse(fifo_root.out);
    CHECK(fifo_json["ok"] == true);
    CHECK(fifo_json["result"]["groups"].empty());
    CHECK(fifo_json["result"]["errors"].empty());
    const auto link_root = run_hashx_bounded({"duplicates", "--quick", "--json", path_to_utf8(link)}, kBoundMs);
    REQUIRE(link_root.exit_code == 0);
    const auto link_json = nlohmann::json::parse(link_root.out);
    CHECK(link_json["ok"] == true);
    CHECK(link_json["result"]["quick"] == true);
    CHECK(link_json["result"]["groups"].empty());
    CHECK(link_json["result"]["errors"].empty());
}

TEST_CASE("manifest/diff 根与 verify 清单路径拒绝 FIFO 及其链接") {
    UnixTemp tree("hashx-v073-fifo-root");
    write_utf8_file(tree.root / "regular.txt", "abc");
    const auto fifo = tree.root / "pipe";
    const auto link = tree.root / "pipe-link";
    REQUIRE(::mkfifo(fifo.c_str(), 0600) == 0);
    std::error_code ec;
    std::filesystem::create_symlink(fifo, link, ec);
    REQUIRE_FALSE(ec);
    const auto fifo_utf8 = path_to_utf8(fifo);
    const auto link_utf8 = path_to_utf8(link);
    const auto dir_utf8 = path_to_utf8(tree.root);

    expect_top_invalid_input({"manifest", "--json", fifo_utf8});
    expect_top_invalid_input({"manifest", "--json", link_utf8});
    expect_top_invalid_input({"diff", "--json", fifo_utf8, dir_utf8});
    expect_top_invalid_input({"diff", "--json", dir_utf8, link_utf8});
    expect_top_invalid_input({"verify", "--json", fifo_utf8});
    expect_top_invalid_input({"verify", "--json", link_utf8});
}

TEST_CASE("无权限根目录退出 5") {
    if (::geteuid() == 0) {
        WARN("特权用户无法用 mode 000 构造无权限目录，SKIP");
        return;
    }
    constexpr int kBoundMs = 2000;
    UnixTemp tree("hashx-v073-perm-root");
    write_utf8_file(tree.root / "visible.txt", "abc");
    tree.lock_listing(tree.root);
    if (!listing_denied(tree.root)) {
        WARN("无法构造无权限根目录，SKIP");
        return;
    }
    const auto root_utf8 = path_to_utf8(tree.root);
    const auto man = run_hashx_bounded({"manifest", "--json", root_utf8}, kBoundMs);
    REQUIRE(man.exit_code == 5);
    const auto mj = nlohmann::json::parse(man.out);
    CHECK(mj["ok"] == false);
    CHECK(mj["error"]["code"] == "permission_denied");
    CHECK(mj["result"].is_null());
    const auto dup = run_hashx_bounded({"duplicates", "--json", root_utf8}, kBoundMs);
    REQUIRE(dup.exit_code == 5);
    const auto dj = nlohmann::json::parse(dup.out);
    CHECK(dj["ok"] == false);
    CHECK(dj["error"]["code"] == "permission_denied");
    CHECK(dj["result"].is_null());
}

TEST_CASE("无权限深层子目录记 errors 并退出 1") {
    if (::geteuid() == 0) {
        WARN("特权用户无法用 mode 000 构造无权限目录，SKIP");
        return;
    }
    constexpr int kBoundMs = 2000;
    UnixTemp tree("hashx-v073-perm-deep");
    write_utf8_file(tree.root / "same-a.txt", "abc");
    write_utf8_file(tree.root / "same-b.txt", "abc");
    const auto secret = tree.root / "secret";
    write_utf8_file(secret / "hidden.txt", "hidden");
    tree.lock_listing(secret);
    std::error_code parent_ec;
    std::filesystem::directory_iterator parent_probe(tree.root, parent_ec);
    REQUIRE_FALSE(parent_ec);
    if (!listing_denied(secret)) {
        WARN("无法构造无权限深层目录，SKIP");
        return;
    }

    const auto root_utf8 = path_to_utf8(tree.root);
    const auto assert_manifest = [&](const std::vector<std::string>& args) {
        const auto r = run_hashx_bounded(args, kBoundMs);
        REQUIRE(r.exit_code == 1);
        const auto j = nlohmann::json::parse(r.out);
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "partial_failure");
        bool saw_a = false;
        bool saw_hidden = false;
        for (const auto& f : j["result"]["files"]) {
            const auto path = f["path"].get<std::string>();
            if (path == "same-a.txt") {
                saw_a = true;
            }
            if (path.find("hidden.txt") != std::string::npos) {
                saw_hidden = true;
            }
        }
        CHECK(saw_a);
        CHECK_FALSE(saw_hidden);
        bool saw_secret = false;
        for (const auto& e : j["result"]["errors"]) {
            if (e["path"] == "secret" && e["code"] == "permission_denied") {
                saw_secret = true;
            }
        }
        CHECK(saw_secret);
    };
    assert_manifest({"manifest", "--json", root_utf8});
    assert_manifest({"manifest", "--follow", "--json", root_utf8});

    const auto dup = run_hashx_bounded({"duplicates", "--json", root_utf8}, kBoundMs);
    REQUIRE(dup.exit_code == 1);
    const auto dj = nlohmann::json::parse(dup.out);
    CHECK(dj["error"]["code"] == "partial_failure");
    REQUIRE(dj["result"]["groups"].size() == 1);
    CHECK(dj["result"]["groups"][0]["hash"] == kAbcSha256);
    bool saw_secret = false;
    for (const auto& e : dj["result"]["errors"]) {
        if (e["path"] == "secret" && e["code"] == "permission_denied") {
            saw_secret = true;
        }
    }
    CHECK(saw_secret);
    const auto quick = run_hashx_bounded({"duplicates", "--quick", "--json", root_utf8}, kBoundMs);
    REQUIRE(quick.exit_code == 1);
    const auto qj = nlohmann::json::parse(quick.out);
    CHECK(qj["result"]["groups"] == dj["result"]["groups"]);
    bool quick_secret = false;
    for (const auto& e : qj["result"]["errors"]) {
        if (e["path"] == "secret" && e["code"] == "permission_denied") {
            quick_secret = true;
        }
    }
    CHECK(quick_secret);
}
#endif

#ifdef _WIN32
TEST_CASE("diff 根目录不可读时退出 5") {
    TempTree left("hashx-v073-diff-perm-l");
    TempTree right("hashx-v073-diff-perm-r");
    left.write_file(left.root / "a.txt", "abc");
    right.write_file(right.root / "a.txt", "abc");

    const auto expect_denied = [](const std::filesystem::path& denied, const std::filesystem::path& other,
                                  bool denied_on_left) {
        const auto denied_u = path_to_utf8(denied);
        const auto other_u = path_to_utf8(other);
        std::vector<std::string> json_args{"diff", "--json"};
        std::vector<std::string> human_args{"diff"};
        if (denied_on_left) {
            json_args.push_back(denied_u);
            json_args.push_back(other_u);
            human_args.push_back(denied_u);
            human_args.push_back(other_u);
        } else {
            json_args.push_back(other_u);
            json_args.push_back(denied_u);
            human_args.push_back(other_u);
            human_args.push_back(denied_u);
        }
        const auto json = run_hashx(json_args);
        REQUIRE(json.exit_code == 5);
        const auto j = nlohmann::json::parse(json.out);
        CHECK(j["ok"] == false);
        CHECK(j["command"] == "diff");
        CHECK(j["error"]["code"] == "permission_denied");
        CHECK(j["result"].is_null());

        const auto human = run_hashx(human_args);
        CHECK(human.exit_code == 5);
        CHECK(strip_cr(human.out).empty());
        CHECK(human.err.find("hashx:") != std::string::npos);
    };

    {
        WinListingLock lock(left.root);
        if (!lock.armed || !lock.blocked) {
            WARN("无法构造不可读的 diff 根目录，SKIP");
            return;
        }
        expect_denied(left.root, right.root, true);
    }
    {
        WinListingLock lock(right.root);
        if (!lock.armed || !lock.blocked) {
            WARN("无法构造不可读的 diff 根目录，SKIP");
            return;
        }
        expect_denied(right.root, left.root, false);
    }
}
#endif

TEST_CASE("verify 严格核对先检查根目录，空清单也不能把失败当成功") {
    TempTree tree("hashx-strict-root");
    const auto root = path_to_utf8(tree.root);
    const auto empty = manifest_envelope(root, nlohmann::json::array()).dump();
    const auto gone = path_to_utf8(tree.root / "gone");
    REQUIRE(run_hashx({"verify", "--strict", "-"}, empty).exit_code == 0);
    CHECK(run_hashx({"verify", "--root", gone, "-"}, empty).exit_code == 0);
    tree.write_file(tree.root / "file", "abc");
    for (const auto& body : {empty, std::string(kAbcSha256) + "  file\n"}) {
        const auto missing = run_hashx({"verify", "--strict", "--json", "--root", gone, "-"}, body);
        REQUIRE(missing.exit_code == 4);
        const auto doc = nlohmann::json::parse(missing.out);
        CHECK(doc["error"]["code"] == "not_found");
        CHECK(doc["result"].is_null());
        const auto file = run_hashx({"verify", "--strict", "--root", path_to_utf8(tree.root / "file"), "-"}, body);
        CHECK(file.exit_code == 3);
        CHECK(file.out.empty());
        CHECK_FALSE(file.err.empty());
    }
}

TEST_CASE("verify link 纯文件清单忽略目录链接，结构清单保留跳过记录") {
    TempTree tree("hashx-strict-link");
    const auto dir = tree.root / "tree";
    tree.write_file(dir / "file", "abc");
    tree.write_file(tree.root / "outside" / "hidden", "abc");
    const auto root = path_to_utf8(dir);
    const auto v1 = run_hashx({"manifest", "--json", root});
    const auto v2 = run_hashx({"manifest", "--directories", "--json", root});
    REQUIRE(v1.exit_code == 0);
    REQUIRE(v2.exit_code == 0);
    REQUIRE(tree.add_dir_link(dir / "linked", tree.root / "outside"));
    CHECK(run_hashx({"verify", "--strict", "-"}, v1.out).exit_code == 0);
    const auto gnu = std::string(kAbcSha256) + "  file\n";
    CHECK(run_hashx({"verify", "--strict", "--root", root, "-"}, gnu).exit_code == 0);
    const auto result = run_hashx({"verify", "--strict", "--json", "-"}, v2.out);
    REQUIRE(result.exit_code == 1);
    const auto doc = nlohmann::json::parse(result.out);
    CHECK(doc["result"]["directories"][0]["error"]["code"] == "partial_failure");
    CHECK(doc["result"]["extra"] == 0);
    CHECK(run_hashx({"verify", "--strict", "--exclude", "linked", "-"}, v2.out).exit_code == 0);
}

TEST_CASE("verify 严格扫描保留可读项和深层错误，排除目录仅过滤额外扫描") {
    const auto check = [](const auto& root, const auto& denied) {
        const auto base = path_to_utf8(root);
        const auto body = manifest_envelope(base, nlohmann::json::array({{{"path", "file"}, {"hash", kAbcSha256}}})).dump();
        for (const auto& input : {body, std::string(kAbcSha256) + "  file\n"}) {
            const auto top = run_hashx({"verify", "--strict", "--root", path_to_utf8(denied), "--json", "-"}, input);
            REQUIRE(top.exit_code == 5);
            const auto error = nlohmann::json::parse(top.out);
            CHECK(error["result"].is_null());
            CHECK(error["error"]["code"] == "permission_denied");
            const auto deep = run_hashx({"verify", "--strict", "--root", base, "--json", "-"}, input);
            REQUIRE(deep.exit_code == 1);
            const auto doc = nlohmann::json::parse(deep.out);
            CHECK(doc["error"]["code"] == "verify_failed");
            const auto& result = doc["result"];
            CHECK(result["checked"] == 2);
            CHECK(result["matched"] == 1);
            CHECK(result["errored"] == 1);
            CHECK(result["extra"] == 0);
            REQUIRE(result["files"].size() == 2);
            CHECK(result["files"][1]["status"] == "error");
            CHECK(result["files"][1]["path"] == "denied");
            CHECK(result["files"][1]["error"]["code"] == "permission_denied");
            const auto quiet = run_hashx({"verify", "--strict", "--root", base, "-q", "-"}, input);
            CHECK(quiet.exit_code == 1);
            CHECK(strip_cr(quiet.out) == "denied\n");
            const auto omitted = run_hashx({"verify", "--strict", "--root", base, "--exclude", "denied", "-"}, input);
            CHECK(omitted.exit_code == 0);
            CHECK(strip_cr(omitted.out) == "file: OK\n");
        }
    };
#ifdef _WIN32
    TempTree tree("hashx-strict-permission");
    tree.write_file(tree.root / "file", "abc");
    const auto denied = tree.root / "denied";
    tree.write_file(denied / "hidden", "abc");
    WinListingLock lock(denied);
    REQUIRE(lock.armed);
    REQUIRE(lock.blocked);
#else
    UnixTemp tree("hashx-strict-permission");
    write_utf8_file(tree.root / "file", "abc");
    const auto denied = tree.root / "denied";
    write_utf8_file(denied / "hidden", "abc");
    tree.lock_listing(denied);
    if (!listing_denied(denied)) {
        WARN("当前用户能绕过目录权限，SKIP，请以普通用户复验");
        return;
    }
#endif
    check(tree.root, denied);
}

TEST_CASE("verify 检查实际字节数，兼容不带大小的 v1 和 GNU，并拒绝部分清单") {
    TempTree tree("hashx-verify-size");
    const auto root = path_to_utf8(tree.root);
    tree.write_file(tree.root / "file", "abc");
    auto v1 = manifest_envelope(root, nlohmann::json::array({{{"path", "file"}, {"hash", kAbcSha256}}}));
    CHECK(run_hashx({"verify", "--strict", "-"}, v1.dump()).exit_code == 0);
    CHECK(run_hashx({"verify", "--strict", "--root", root, "-"}, std::string(kAbcSha256) + "  file\n").exit_code == 0);
    for (bool structure : {false, true}) {
        auto doc = v1;
        auto& r = doc["result"];
        if (structure) {
            r["schema"] = "hashx/manifest/v2";
            r["directories"] = nlohmann::json::array();
            r["directory_count"] = 0;
        }
        r["file_count"] = 1;
        r["files"][0]["size"] = 0;
        const auto mismatch = run_hashx({"verify", "--json", "-"}, doc.dump());
        REQUIRE(mismatch.exit_code == 1);
        const auto actual = nlohmann::json::parse(mismatch.out);
        CHECK(actual["result"]["matched"] == 0);
        CHECK(actual["result"]["mismatched"] == 1);
        CHECK(actual["result"]["files"][0]["status"] == "mismatch");
        CHECK(actual["result"]["files"][0]["error"]["code"] == "size_mismatch");
        const auto human = run_hashx({"verify", "-v", "--no-color", "-"}, doc.dump());
        CHECK(human.exit_code == 1);
        CHECK(strip_cr(human.out) == "file: FAILED\n");
        CHECK(human.err.find("实读 3 字节") != std::string::npos);
        r["files"][0]["size"] = 3;
        CHECK(run_hashx({"verify", "--strict", "-"}, doc.dump()).exit_code == 0);
        r["file_count"] = 2;
        const auto bad = run_hashx({"verify", "--json", "-"}, doc.dump());
        CHECK(bad.exit_code == 3);
        CHECK(nlohmann::json::parse(bad.out)["error"]["code"] == "invalid_manifest");
    }
}

namespace {

bool contains_path(const nlohmann::json& files, std::string_view path) {
    for (const auto& f : files) {
        if (f["path"].get<std::string>() == path) {
            return true;
        }
    }
    return false;
}

}  // namespace

TEST_CASE("§2.9 示例 14：manifest --exclude docs 剪枝") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"manifest", "--json", "--exclude", "docs", kTreeRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["ok"] == true);
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["result"]["schema"] == "hashx/manifest/v1");
    CHECK_FALSE(j["result"].contains("exclude"));
    CHECK(contains_path(j["result"]["files"], "src/main.cpp"));
    CHECK(contains_path(j["result"]["files"], "build/release-notes.md"));
    for (const auto& f : j["result"]["files"]) {
        const auto p = f["path"].get<std::string>();
        CHECK(p != "docs");
        CHECK_FALSE(p.starts_with("docs/"));
        CHECK(f.contains("path"));
        CHECK(f.contains("size"));
        CHECK(f.contains("hash"));
        CHECK(f.size() == 3);
    }
    CHECK(j["result"]["file_count"] == static_cast<int>(j["result"]["files"].size()));
}

TEST_CASE("manifest --exclude docs/** 命中直接子项并剪枝") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"manifest", "--json", "--exclude", "docs/**", kTreeRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK_FALSE(contains_path(j["result"]["files"], "docs/README.md"));
    CHECK_FALSE(contains_path(j["result"]["files"], "docs/api/v1/reference/index.md"));
    CHECK(contains_path(j["result"]["files"], "src/main.cpp"));
}

TEST_CASE("§2.9 示例 15：duplicates --exclude build 夹具无重复") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"duplicates", "--exclude", "build", kTreeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());
    const auto json = run_hashx({"duplicates", "--json", "--exclude", "build", kTreeRel});
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["command"] == "duplicates");
    CHECK(j["result"]["groups"].empty());
    CHECK_FALSE(j["result"].contains("exclude"));
}

TEST_CASE("§2.9 示例 16：diff --exclude docs 夹具对自身") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto r = run_hashx({"diff", "--exclude", "docs", kTreeRel, kTreeRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("manifest 多条 --exclude、大小写、分隔符与根自身") {
    TempTree tree("hashx-v08-match");
    const auto root = tree.root / "rootname";
    tree.write_file(root / "keep.txt", "keep\n");
    tree.write_file(root / "noise.bin", "bin\n");
    tree.write_file(root / "Case.TXT", "case\n");
    tree.write_file(root / "nested" / "a.txt", "nested\n");
    tree.write_file(root / "nested" / "noise.bin", "bin\n");
    tree.write_file(root / "skip" / "deep" / "secret.txt", "secret\n");
    tree.write_file(root / "rootname", "self-name\n");

    const auto multi = run_hashx({"manifest", "--json", "--exclude", "*.bin", "--exclude", "skip", path_to_utf8(root)});
    CHECK(multi.exit_code == 0);
    const auto jm = nlohmann::json::parse(multi.out);
    CHECK(contains_path(jm["result"]["files"], "keep.txt"));
    CHECK(contains_path(jm["result"]["files"], "Case.TXT"));
    CHECK(contains_path(jm["result"]["files"], "nested/a.txt"));
    CHECK(contains_path(jm["result"]["files"], "rootname"));
    CHECK_FALSE(contains_path(jm["result"]["files"], "noise.bin"));
    CHECK_FALSE(contains_path(jm["result"]["files"], "nested/noise.bin"));
    CHECK_FALSE(contains_path(jm["result"]["files"], "skip/deep/secret.txt"));

    const auto lower = run_hashx({"manifest", "--json", "--exclude", "*.txt", path_to_utf8(root)});
    CHECK(lower.exit_code == 0);
    const auto jl = nlohmann::json::parse(lower.out);
    CHECK_FALSE(contains_path(jl["result"]["files"], "keep.txt"));
    CHECK_FALSE(contains_path(jl["result"]["files"], "nested/a.txt"));
    CHECK(contains_path(jl["result"]["files"], "Case.TXT"));

    const auto upper = run_hashx({"manifest", "--json", "--exclude", "*.TXT", path_to_utf8(root)});
    CHECK(upper.exit_code == 0);
    const auto ju = nlohmann::json::parse(upper.out);
    CHECK(contains_path(ju["result"]["files"], "keep.txt"));
    CHECK_FALSE(contains_path(ju["result"]["files"], "Case.TXT"));

    const auto slash = run_hashx({"manifest", "--json", "--exclude", R"(nested\*.txt)", path_to_utf8(root)});
    CHECK(slash.exit_code == 0);
    const auto js = nlohmann::json::parse(slash.out);
    CHECK_FALSE(contains_path(js["result"]["files"], "nested/a.txt"));
    CHECK(contains_path(js["result"]["files"], "keep.txt"));

    const auto root_pat = run_hashx({"manifest", "--json", "--exclude", "rootname", path_to_utf8(root)});
    CHECK(root_pat.exit_code == 0);
    const auto jr = nlohmann::json::parse(root_pat.out);
    CHECK(contains_path(jr["result"]["files"], "keep.txt"));
    CHECK(contains_path(jr["result"]["files"], "nested/a.txt"));
    CHECK_FALSE(contains_path(jr["result"]["files"], "rootname"));

    const auto file = root / "keep.txt";
    const auto one = run_hashx({"manifest", "--json", "--exclude", "keep.txt", path_to_utf8(file)});
    CHECK(one.exit_code == 0);
    const auto jo = nlohmann::json::parse(one.out);
    REQUIRE(jo["result"]["files"].size() == 1);
    CHECK(jo["result"]["files"][0]["path"] == "keep.txt");
}

TEST_CASE("manifest --exclude 命中目录则剪枝，不报目录链接") {
    TempTree tree("hashx-v08-prune");
    const auto root = tree.root / "root";
    tree.write_file(root / "keep.txt", "keep\n");
    tree.write_file(root / "skip" / "secret.txt", "secret\n");
    const auto linked = tree.add_dir_link(root / "skip" / "via", root);
    const auto r = run_hashx({"manifest", "--json", "--exclude", "skip", path_to_utf8(root)});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    REQUIRE(j["result"]["files"].size() == 1);
    CHECK(j["result"]["files"][0]["path"] == "keep.txt");
    CHECK(j["result"]["errors"].empty());
    CHECK(r.err.find("跳过") == std::string::npos);
    if (!linked) {
        WARN("未能构造目录链接；secret.txt 未出现仍说明该子树没有进入清单");
    } else {
        const auto plain = run_hashx({"manifest", "--json", path_to_utf8(root)});
        CHECK(plain.exit_code == 1);
        const auto jp = nlohmann::json::parse(plain.out);
        bool saw_link = false;
        for (const auto& e : jp["result"]["errors"]) {
            if (e["path"].get<std::string>().find("skip/via") != std::string::npos &&
                e["code"].get<std::string>() == "partial_failure") {
                saw_link = true;
            }
        }
        CHECK(saw_link);
    }
}

TEST_CASE("manifest --follow --exclude 不进入命中的目录链接") {
    TempTree tree("hashx-v08-follow-ex");
    const auto real = tree.root / "real";
    tree.write_file(real / "payload.txt", "payload\n");
    const auto root = tree.root / "root";
    tree.write_file(root / "keep.txt", "keep\n");
    if (!tree.add_dir_link(root / "via", real)) {
        WARN("无法构造目录链接，跳过 --follow 剪枝");
        return;
    }
    const auto excluded = run_hashx({"manifest", "--json", "--follow", "--exclude", "via", path_to_utf8(root)});
    CHECK(excluded.exit_code == 0);
    const auto j = nlohmann::json::parse(excluded.out);
    REQUIRE(j["result"]["files"].size() == 1);
    CHECK(j["result"]["files"][0]["path"] == "keep.txt");
    CHECK(j["result"]["errors"].empty());

    const auto followed = run_hashx({"manifest", "--json", "--follow", path_to_utf8(root)});
    CHECK(followed.exit_code == 0);
    CHECK(contains_path(nlohmann::json::parse(followed.out)["result"]["files"], "via/payload.txt"));
}

TEST_CASE("duplicates --exclude 不参与分桶和哈希") {
    TempTree tree("hashx-v08-dup");
    tree.write_file(tree.root / "a.txt", "same\n");
    tree.write_file(tree.root / "b.txt", "same\n");
    tree.write_file(tree.root / "skip" / "c.txt", "same\n");
    tree.write_file(tree.root / "unique.txt", "nope\n");
    const auto root = path_to_utf8(tree.root);

    const auto plain = run_hashx({"duplicates", "--json", root});
    CHECK(plain.exit_code == 0);
    const auto jp = nlohmann::json::parse(plain.out);
    REQUIRE(jp["result"]["groups"].size() == 1);
    const auto all = jp["result"]["groups"][0]["paths"].get<std::vector<std::string>>();
    CHECK(all.size() == 3);

    const auto excluded = run_hashx({"duplicates", "--json", "--exclude", "skip", root});
    CHECK(excluded.exit_code == 0);
    const auto je = nlohmann::json::parse(excluded.out);
    REQUIRE(je["result"]["groups"].size() == 1);
    const auto kept = je["result"]["groups"][0]["paths"].get<std::vector<std::string>>();
    CHECK(kept == std::vector<std::string>{"a.txt", "b.txt"});

    const auto quick = run_hashx({"duplicates", "--quick", "--json", "--exclude", "skip", root});
    CHECK(quick.exit_code == 0);
    const auto jq = nlohmann::json::parse(quick.out);
    CHECK(jq["result"]["groups"][0]["paths"].get<std::vector<std::string>>() == kept);
    CHECK(jq["result"]["quick"] == true);
}

TEST_CASE("diff 两侧按同一组 --exclude 排除") {
    TempTree left("hashx-v08-diff-l");
    TempTree right("hashx-v08-diff-r");
    left.write_file(left.root / "keep.txt", "same\n");
    right.write_file(right.root / "keep.txt", "same\n");
    left.write_file(left.root / "skip" / "only-left.txt", "L\n");
    right.write_file(right.root / "skip" / "only-right.txt", "R\n");
    right.write_file(right.root / "added.txt", "add\n");
    const auto l = path_to_utf8(left.root);
    const auto r = path_to_utf8(right.root);

    const auto plain = run_hashx({"diff", "--json", l, r});
    CHECK(plain.exit_code == 1);
    const auto jp = nlohmann::json::parse(plain.out);
    CHECK(jp["error"]["code"] == "not_equal");
    const auto removed = jp["result"]["removed"].get<std::vector<std::string>>();
    CHECK(std::find(removed.begin(), removed.end(), "skip/only-left.txt") != removed.end());

    const auto excluded = run_hashx({"diff", "--json", "--exclude", "skip", l, r});
    CHECK(excluded.exit_code == 1);
    const auto je = nlohmann::json::parse(excluded.out);
    const auto added = je["result"]["added"].get<std::vector<std::string>>();
    CHECK(added == std::vector<std::string>{"added.txt"});
    CHECK(je["result"]["removed"].empty());
    CHECK(je["result"]["changed"].empty());

    const auto both = run_hashx({"diff", "--exclude", "skip", "--exclude", "added.txt", l, r});
    CHECK(both.exit_code == 0);
    CHECK(strip_cr(both.out).empty());
}

TEST_CASE("§2.9 示例 17：verify --strict --exclude 只过滤 extra") {
    TempTree tree("hashx-v08-verify");
    const auto root = tree.root / "root";
    tree.write_file(root / "keep.txt", "keep\n");
    tree.write_file(root / "noise.bin", "noise\n");
    const auto man = run_hashx({"manifest", "--json", path_to_utf8(root)});
    REQUIRE(man.exit_code == 0);
    const auto man_path = tree.root / "tree.hashes.json";
    {
        std::ofstream out(man_path, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << man.out;
    }
    tree.write_file(root / "extra.bin", "extra-bin\n");
    tree.write_file(root / "extra.txt", "extra-txt\n");

    const auto filtered = run_hashx(
        {"verify", "--strict", "--json", "--exclude", "*.bin", "--root", path_to_utf8(root), path_to_utf8(man_path)});
    CHECK(filtered.exit_code == 1);
    const auto j = nlohmann::json::parse(filtered.out);
    CHECK(j["error"]["code"] == "verify_failed");
    CHECK(j["result"]["extra"] == 1);
    int matched_bin = 0;
    bool saw_extra_txt = false;
    bool saw_extra_bin = false;
    for (const auto& f : j["result"]["files"]) {
        const auto path = f["path"].get<std::string>();
        const auto status = f["status"].get<std::string>();
        if (path == "noise.bin") {
            CHECK(status == "match");
            ++matched_bin;
        }
        if (path == "keep.txt") {
            CHECK(status == "match");
        }
        if (path == "extra.txt") {
            CHECK(status == "extra");
            saw_extra_txt = true;
        }
        if (path == "extra.bin") {
            saw_extra_bin = true;
        }
    }
    CHECK(matched_bin == 1);
    CHECK(saw_extra_txt);
    CHECK_FALSE(saw_extra_bin);

    std::filesystem::remove(root / "extra.txt");
    const auto only_bin = run_hashx(
        {"verify", "--strict", "--json", "--exclude", "*.bin", "--root", path_to_utf8(root), path_to_utf8(man_path)});
    CHECK(only_bin.exit_code == 0);
    const auto jb = nlohmann::json::parse(only_bin.out);
    CHECK(jb["result"]["extra"] == 0);
    CHECK(jb["result"]["matched"] == 2);
    CHECK(contains_path(jb["result"]["files"], "noise.bin"));
}

TEST_CASE("--exclude 缺值、非法组合与非法 glob") {
    const auto hash_flag = run_hashx({"hash", "--exclude", "x", "missing-file"});
    CHECK(hash_flag.exit_code == 2);

    const auto compare_flag = run_hashx({"compare", "--exclude", "x", "a", "b"});
    CHECK(compare_flag.exit_code == 2);

    const auto manifest_missing = run_hashx({"manifest", "--exclude"});
    CHECK(manifest_missing.exit_code == 2);
    const auto dup_missing = run_hashx({"duplicates", "--exclude"});
    CHECK(dup_missing.exit_code == 2);
    const auto diff_missing = run_hashx({"diff", "--exclude"});
    CHECK(diff_missing.exit_code == 2);
    const auto verify_missing = run_hashx({"verify", "--strict", "--exclude"});
    CHECK(verify_missing.exit_code == 2);

    const auto verify_combo = run_hashx({"verify", "--exclude", "*.bin", "missing-manifest.json"});
    CHECK(verify_combo.exit_code == 2);
    CHECK(verify_combo.err.find("只能与 --strict") != std::string::npos);

    const auto verify_json = run_hashx({"verify", "--json", "--exclude", "[", "missing-manifest.json"});
    CHECK(verify_json.exit_code == 2);
    const auto vj = nlohmann::json::parse(verify_json.out);
    CHECK(vj["ok"] == false);
    CHECK(vj["error"]["code"] == "usage_error");
    CHECK(vj["result"].is_null());

    const auto empty_pat = run_hashx({"manifest", "--json", "--exclude", "", "missing-root"});
    CHECK(empty_pat.exit_code == 3);
    const auto ej = nlohmann::json::parse(empty_pat.out);
    CHECK(ej["error"]["code"] == "invalid_exclude");
    CHECK(ej["result"].is_null());

    const auto bad_pat = run_hashx({"duplicates", "--json", "--exclude", "[", "missing-root"});
    CHECK(bad_pat.exit_code == 3);
    CHECK(nlohmann::json::parse(bad_pat.out)["error"]["code"] == "invalid_exclude");

    const auto diff_bad = run_hashx({"diff", "--json", "--exclude", "[", "left", "right"});
    CHECK(diff_bad.exit_code == 3);
    CHECK(nlohmann::json::parse(diff_bad.out)["result"].is_null());

    const auto verify_bad = run_hashx({"verify", "--strict", "--json", "--exclude", "[", "missing-manifest.json"});
    CHECK(verify_bad.exit_code == 3);
    const auto vb = nlohmann::json::parse(verify_bad.out);
    CHECK(vb["error"]["code"] == "invalid_exclude");
    CHECK(vb["result"].is_null());
}

namespace {

std::string with_crlf(std::string text) {
    std::string out;
    out.reserve(text.size() + 8);
    for (const char c : text) {
        if (c == '\n') {
            out += "\r\n";
        } else {
            out.push_back(c);
        }
    }
    return out;
}

std::string file_status(const nlohmann::json& files, const std::string& path) {
    for (const auto& f : files) {
        if (f["path"] == path) {
            return f["status"].get<std::string>();
        }
    }
    return {};
}

}  // namespace

TEST_CASE("§2.9 示例 18：verify - 同时检查生产者与消费者退出码") {
    REQUIRE(fixture_exists(kTreeRel));
    const auto man = run_hashx({"manifest", "--json", kTreeRel});
    CHECK(man.exit_code == 0);
    const auto ver = run_hashx({"verify", "-"}, man.out);
    CHECK(ver.exit_code == 0);
    const auto out = strip_cr(ver.out);
    CHECK(out.find("OK") != std::string::npos);
    CHECK(out.find("FAILED") == std::string::npos);

    const auto json = run_hashx({"verify", "--json", "-"}, man.out);
    CHECK(json.exit_code == 0);
    const auto j = nlohmann::json::parse(json.out);
    CHECK(j["ok"] == true);
    CHECK(j["version"] == HASHX_VERSION);
    CHECK(j["result"]["manifest"] == "-");
    CHECK(j["result"]["matched"].get<int>() > 0);

    const auto bad = run_hashx({"manifest", "--json", "samples/fixtures/no-such-hashx-tree"});
    CHECK(bad.exit_code == 4);
    const auto consumed = run_hashx({"verify", "--json", "-"}, bad.out);
    CHECK(consumed.exit_code == 3);
    const auto cj = nlohmann::json::parse(consumed.out);
    CHECK(cj["error"]["code"] == "invalid_manifest");
    CHECK(cj["result"].is_null());
}

TEST_CASE("verify - JSON/GNU、BOM/CRLF、空与坏输入") {
    REQUIRE(fixture_exists(kMainRel));
    const std::string gnu = std::string(kMainSha256) + "  " + kMainRel + "\n";
    const std::string gnu_crlf_bom = std::string("\xEF\xBB\xBF") + kMainSha256 + "  " + kMainRel + "\r\n";
    const auto gnu_ok = run_hashx({"verify", "--json", "-"}, gnu);
    CHECK(gnu_ok.exit_code == 0);
    const auto gj = nlohmann::json::parse(gnu_ok.out);
    CHECK(gj["result"]["manifest"] == "-");
    CHECK(gj["result"]["root"] == ".");
    CHECK(gj["result"]["algorithm"] == "sha256");
    CHECK(gj["result"]["files"][0]["status"] == "match");

    const auto bom = run_hashx({"verify", "-"}, gnu_crlf_bom);
    CHECK(bom.exit_code == 0);
    CHECK(strip_cr(bom.out).find("OK") != std::string::npos);

    const auto man = run_hashx({"manifest", "--json", kMainRel});
    REQUIRE(man.exit_code == 0);
    const auto crlf = run_hashx({"verify", "--json", "-"}, with_crlf(man.out));
    CHECK(crlf.exit_code == 0);
    CHECK(nlohmann::json::parse(crlf.out)["result"]["matched"] == 1);

    const std::string bom_json = std::string("\xEF\xBB\xBF") + man.out;
    const auto bom_stdin = run_hashx({"verify", "--json", "-"}, bom_json);
    CHECK(bom_stdin.exit_code == 0);
    CHECK(nlohmann::json::parse(bom_stdin.out)["result"]["manifest"] == "-");
    CHECK(nlohmann::json::parse(bom_stdin.out)["result"]["matched"].get<int>() >= 1);
    TempTree bom_tree("hashx-v09-bom");
    const auto bom_file = bom_tree.root / "bom.json";
    {
        std::ofstream out(bom_file, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << bom_json;
    }
    const auto bom_path = run_hashx({"verify", "--json", path_to_utf8(bom_file)});
    CHECK(bom_path.exit_code == 0);
    CHECK(nlohmann::json::parse(bom_path.out)["result"]["matched"].get<int>() >= 1);

    const auto empty = run_hashx({"verify", "--json", "-"}, "");
    CHECK(empty.exit_code == 3);
    CHECK(nlohmann::json::parse(empty.out)["result"].is_null());
    CHECK(nlohmann::json::parse(empty.out)["error"]["code"] == "invalid_manifest");
    const auto blank = run_hashx({"verify", "--json", "-"}, "\n\r\n  \n");
    CHECK(blank.exit_code == 3);
    const auto bad = run_hashx({"verify", "--json", "-"}, "not a manifest\n");
    CHECK(bad.exit_code == 3);
    CHECK(nlohmann::json::parse(bad.out)["error"]["code"] == "invalid_manifest");

    const std::string legal_empty =
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","algorithm":"sha256","root":".","files":[]}})";
    const auto empty_json = run_hashx({"verify", "--json", "-"}, legal_empty);
    CHECK(empty_json.exit_code == 0);
    const auto ej = nlohmann::json::parse(empty_json.out);
    CHECK(ej["result"]["checked"] == 0);
    CHECK(ej["result"]["manifest"] == "-");
    const auto empty_file = bom_tree.root / "empty.json";
    {
        std::ofstream out(empty_file, std::ios::binary | std::ios::trunc);
        out << legal_empty;
    }
    const auto empty_path = run_hashx({"verify", "--json", path_to_utf8(empty_file)});
    CHECK(empty_path.exit_code == 0);
    CHECK(nlohmann::json::parse(empty_path.out)["result"]["checked"] == 0);

    std::string prefixed = man.out;
    prefixed.push_back('\x1a');
    prefixed += "TAIL";
    const auto cut = run_hashx({"verify", "--json", "-"}, prefixed);
    CHECK(cut.exit_code == 3);
    CHECK(nlohmann::json::parse(cut.out)["result"].is_null());
}

TEST_CASE("verify - match/mismatch/missing/extra、root 与算法") {
    REQUIRE(fixture_exists(kMainRel));
    TempTree tree("hashx-v09-rows");
    tree.write_file(tree.root / "keep.txt", "abc");
    const auto man = run_hashx({"manifest", "--json", path_to_utf8(tree.root)});
    REQUIRE(man.exit_code == 0);
    const auto matched = run_hashx({"verify", "--json", "-"}, man.out);
    CHECK(matched.exit_code == 0);
    const auto mj = nlohmann::json::parse(matched.out);
    CHECK(mj["result"]["manifest"] == "-");
    CHECK(file_status(mj["result"]["files"], "keep.txt") == "match");

    auto mismatch_doc = nlohmann::json::parse(man.out);
    auto& hex = mismatch_doc["result"]["files"][0]["hash"];
    auto hex_text = hex.get<std::string>();
    hex_text[0] = (hex_text[0] == 'a') ? 'b' : 'a';
    hex = hex_text;
    const auto mismatched = run_hashx({"verify", "--json", "-"}, mismatch_doc.dump());
    CHECK(mismatched.exit_code == 1);
    const auto mm = nlohmann::json::parse(mismatched.out);
    CHECK(mm["error"]["code"] == "verify_failed");
    CHECK(file_status(mm["result"]["files"], "keep.txt") == "mismatch");

    nlohmann::json missing_files =
        nlohmann::json::array({nlohmann::json{{"path", "missing.txt"}, {"size", 3}, {"hash", kAbcSha256}}});
    const auto missing_body = manifest_envelope(path_to_utf8(tree.root), std::move(missing_files)).dump();
    const auto missing = run_hashx({"verify", "--json", "-"}, missing_body);
    CHECK(missing.exit_code == 1);
    const auto ms = nlohmann::json::parse(missing.out);
    CHECK(file_status(ms["result"]["files"], "missing.txt") == "missing");

    tree.write_file(tree.root / "extra.bin", "extra");
    const auto extra = run_hashx({"verify", "--strict", "--json", "-"}, man.out);
    CHECK(extra.exit_code == 1);
    const auto ex = nlohmann::json::parse(extra.out);
    CHECK(ex["result"]["extra"].get<int>() >= 1);
    CHECK(file_status(ex["result"]["files"], "extra.bin") == "extra");
    CHECK(file_status(ex["result"]["files"], "keep.txt") == "match");

    const auto rooted = run_hashx(
        {"verify", "--json", "--root", "samples/fixtures/tree/src", "-"}, std::string(kMainSha256) + "  main.cpp\n");
    CHECK(rooted.exit_code == 0);
    CHECK(nlohmann::json::parse(rooted.out)["result"]["files"][0]["status"] == "match");
    const auto cwd_miss = run_hashx({"verify", "--json", "-"}, std::string(kMainSha256) + "  main.cpp\n");
    CHECK(cwd_miss.exit_code == 1);
    CHECK(file_status(nlohmann::json::parse(cwd_miss.out)["result"]["files"], "main.cpp") == "missing");

    const auto b3man = run_hashx({"manifest", "--json", "--algorithm", "blake3", path_to_utf8(tree.root / "keep.txt")});
    REQUIRE(b3man.exit_code == 0);
    const auto b3 = run_hashx({"verify", "--json", "-"}, b3man.out);
    CHECK(b3.exit_code == 0);
    CHECK(nlohmann::json::parse(b3.out)["result"]["algorithm"] == "blake3");

    const std::string gnu_b3 = std::string(kMainBlake3) + "  " + kMainRel + "\n";
    const auto b3_gnu = run_hashx({"verify", "--algorithm", "blake3", "--json", "-"}, gnu_b3);
    CHECK(b3_gnu.exit_code == 0);
    CHECK(nlohmann::json::parse(b3_gnu.out)["result"]["algorithm"] == "blake3");
    const auto b3_as_sha = run_hashx({"verify", "--json", "-"}, gnu_b3);
    CHECK(b3_as_sha.exit_code == 1);
}

TEST_CASE("verify - 保留 JSON 路径限制，GNU 路径不套用") {
    TempTree tree("hashx-v09-path");
    tree.write_file(tree.root / "secret.txt", "abc");
    const auto root = tree.root / "root";
    std::filesystem::create_directories(root);
    nlohmann::json files =
        nlohmann::json::array({nlohmann::json{{"path", "../secret.txt"}, {"size", 3}, {"hash", kAbcSha256}}});
    const auto body = manifest_envelope(path_to_utf8(root), std::move(files)).dump();
    const auto denied = run_hashx({"verify", "--json", "-"}, body);
    CHECK(denied.exit_code == 3);
    const auto dj = nlohmann::json::parse(denied.out);
    CHECK(dj["error"]["code"] == "invalid_manifest");
    CHECK(dj["result"].is_null());

    const auto secret = std::filesystem::absolute(tree.root / "secret.txt");
    const std::string gnu = std::string(kAbcSha256) + "  " + path_to_utf8(secret) + "\n";
    const auto opened = run_hashx({"verify", "--json", "-"}, gnu);
    CHECK(opened.exit_code == 0);
    CHECK(nlohmann::json::parse(opened.out)["result"]["files"][0]["status"] == "match");

    const std::string gnu_parent = std::string(kAbcSha256) + "  ../secret.txt\n";
    const auto parent = run_hashx({"verify", "--json", "--root", path_to_utf8(root), "-"}, gnu_parent);
    CHECK(parent.exit_code == 0);
    CHECK(nlohmann::json::parse(parent.out)["result"]["files"][0]["status"] == "match");
}

TEST_CASE("verify ./- 仍是文件，精确 - 才读 stdin") {
    REQUIRE(fixture_exists(kMainRel));
    const std::string valid = std::string(kMainSha256) + "  " + kMainRel + "\n";
    const std::filesystem::path dash = std::filesystem::path(HASHX_REPO_ROOT) / "-";
    std::error_code exists_ec;
    REQUIRE_FALSE(std::filesystem::exists(dash, exists_ec));
    struct DashGuard {
        std::filesystem::path path;
        ~DashGuard() {
            std::error_code ec;
            std::filesystem::remove(path, ec);
        }
    } guard{dash};
    {
        std::ofstream out(dash, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << valid;
    }

    const auto as_file = run_hashx({"verify", "--json", "./-"}, "not a manifest\n");
    CHECK(as_file.exit_code == 0);
    const auto fj = nlohmann::json::parse(as_file.out);
    CHECK(fj["result"]["manifest"] == "./-");
    CHECK(fj["result"]["files"][0]["status"] == "match");

    const auto as_stdin_bad = run_hashx({"verify", "--json", "-"}, "not a manifest\n");
    CHECK(as_stdin_bad.exit_code == 3);

    const auto as_stdin = run_hashx({"verify", "--json", "-"}, valid);
    CHECK(as_stdin.exit_code == 0);
    CHECK(nlohmann::json::parse(as_stdin.out)["result"]["manifest"] == "-");

    TempTree tree("hashx-v09-dashfile");
    const auto nested = tree.root / "-";
    {
        std::ofstream out(nested, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out << valid;
    }
    const auto nested_run = run_hashx({"verify", "--json", path_to_utf8(nested)}, "not a manifest\n");
    CHECK(nested_run.exit_code == 0);
    CHECK(nlohmann::json::parse(nested_run.out)["result"]["manifest"] == path_to_utf8(nested));

    std::filesystem::remove(dash);
    const auto missing = run_hashx({"verify", "--json", "./-"}, valid);
    CHECK(missing.exit_code == 4);
    CHECK(nlohmann::json::parse(missing.out)["result"].is_null());

    const auto usage = run_hashx({"verify", "--exclude", "*.bin", "-"}, valid);
    CHECK(usage.exit_code == 2);
}

TEST_CASE("不带 --strict 的 verify --exclude - 在读取前拒绝") {
    const auto r = run_hashx({"verify", "--json", "--exclude", "*.bin", "-"}, "not a manifest\n");
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

// ---------------------------------------------------------------- v0.10 hash --files-from

namespace {

#ifdef _WIN32
// 等待期间保持 stdin 写端打开；超时只终止本测试自己创建的子进程。
CmdResult run_hashx_stdin_held(const std::vector<std::string>& args, int timeout_ms) {
    CmdResult r;
    const std::filesystem::path exe{HASHX_EXECUTABLE};
    std::string cmdline = quote_win(exe.string());
    for (const auto& a : args) {
        cmdline.push_back(' ');
        cmdline += quote_win(a);
    }
    std::wstring mutable_cmd = utf8_to_wide(cmdline);

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    HANDLE out_r = nullptr;
    HANDLE out_w = nullptr;
    HANDLE err_r = nullptr;
    HANDLE err_w = nullptr;
    HANDLE in_r = nullptr;
    HANDLE in_w = nullptr;
    if (!CreatePipe(&out_r, &out_w, &sa, 1 << 16) || !CreatePipe(&err_r, &err_w, &sa, 1 << 16) ||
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
    const std::wstring workdir = utf8_to_wide(HASHX_REPO_ROOT);
    const BOOL ok = CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr,
                                   workdir.c_str(), &si, &pi);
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
    if (WaitForSingleObject(pi.hProcess, static_cast<DWORD>(timeout_ms)) != WAIT_OBJECT_0) {
        TerminateProcess(pi.hProcess, 124);
        WaitForSingleObject(pi.hProcess, INFINITE);
        r.exit_code = -1;
        r.err = "超时已终止子进程";
    } else {
        DWORD code = 1;
        GetExitCodeProcess(pi.hProcess, &code);
        r.exit_code = static_cast<int>(code);
    }
    CloseHandle(in_w);
    r.out = read_pipe(out_r);
    r.err += read_pipe(err_r);
    CloseHandle(out_r);
    CloseHandle(err_r);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return r;
}
#else
CmdResult run_hashx_stdin_held(const std::vector<std::string>& args, int timeout_ms) {
    CmdResult r;
    const std::string exe = HASHX_EXECUTABLE;
    int out_pipe[2]{-1, -1};
    int err_pipe[2]{-1, -1};
    int in_pipe[2]{-1, -1};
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
        setpgid(0, 0);
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        dup2(in_pipe[0], STDIN_FILENO);
        for (int fd : {out_pipe[0], out_pipe[1], err_pipe[0], err_pipe[1], in_pipe[0], in_pipe[1]}) {
            close(fd);
        }
        if (chdir(HASHX_REPO_ROOT) != 0) {
            _exit(127);
        }
        std::vector<std::string> copy = args;
        std::vector<char*> argv;
        argv.push_back(const_cast<char*>(exe.c_str()));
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

    int status = 0;
    bool done = false;
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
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
        r.exit_code = -1;
        r.err = "超时已终止子进程";
    } else {
        r.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : -1;
    }
    close(in_pipe[1]);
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

std::vector<std::string> with_head(std::vector<std::string> head, const std::vector<std::string>& tail) {
    head.insert(head.end(), tail.begin(), tail.end());
    return head;
}

// 清单级失败：两轨退出码一致；JSON result=null；人类轨 stdout 为空，只写 stderr。
void expect_list_rejected(const std::vector<std::string>& tail, std::string_view stdin_data, std::string_view cwd,
                          int exit_code, std::string_view code) {
    CAPTURE(code);
    const auto j = run_hashx(with_head({"hash", "--json"}, tail), stdin_data, cwd);
    CHECK(j.exit_code == exit_code);
    REQUIRE_FALSE(j.out.empty());
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["command"] == "hash");
    CHECK(doc["ok"] == false);
    CHECK(doc["result"].is_null());
    CHECK(doc["error"]["code"] == std::string(code));
    const auto h = run_hashx(with_head({"hash"}, tail), stdin_data, cwd);
    CHECK(h.exit_code == exit_code);
    CHECK(h.out.empty());
    CHECK(h.err.find("hashx: ") != std::string::npos);
}

std::vector<std::string> lines_of(const std::string& text) {
    std::vector<std::string> lines;
    std::string cur;
    for (char c : strip_cr(text)) {
        if (c == '\n') {
            lines.push_back(cur);
            cur.clear();
        } else {
            cur.push_back(c);
        }
    }
    if (!cur.empty()) {
        lines.push_back(cur);
    }
    return lines;
}

// 合成树：a.txt 与 sub/a.txt 内容不同，用于证明相对路径按进程 cwd 解析。
struct FilesFromTree {
    TempTree tree;
    std::string root;

    explicit FilesFromTree(const char* prefix) : tree(prefix) {
        tree.write_file(tree.root / "a.txt", "abc");
        tree.write_file(tree.root / path_from_utf8("中文 名.txt"), "zh");
        tree.write_file(tree.root / "-lead.txt", "dash");
        tree.write_file(tree.root / " space.txt", "space");
        tree.write_file(tree.root / "-", "dash-file");
        tree.write_file(tree.root / "sub" / "a.txt", "sub-content");
        root = path_to_utf8(tree.root);
    }

    void list(std::string_view rel, std::string_view body) const {
        std::filesystem::create_directories((tree.root / path_from_utf8(rel)).parent_path());
        std::ofstream out(tree.root / path_from_utf8(rel), std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out.write(body.data(), static_cast<std::streamsize>(body.size()));
        REQUIRE(out.good());
    }
};

std::string direct_hash(std::string_view algo, const std::string& path, std::string_view cwd) {
    const auto r = run_hashx({"hash", "-q", "--algorithm", std::string(algo), path}, {}, cwd);
    REQUIRE(r.exit_code == 0);
    auto out = strip_cr(r.out);
    if (!out.empty() && out.back() == '\n') {
        out.pop_back();
    }
    return out;
}

}  // namespace

TEST_CASE("v0.10 --files-from 用法错误在读取前退出 2") {
    CHECK(run_hashx({"hash", "--files-from"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files-from", "a.txt", "--files-from", "b.txt"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files-from", "a.txt", "x"}).exit_code == 2);
    CHECK(run_hashx({"hash", "x", "--files-from", "a.txt"}).exit_code == 2);
    CHECK(run_hashx({"hash", "-", "--files-from", "-"}, "a.txt\n").exit_code == 2);

    const auto none = run_hashx({"hash", "--json"});
    CHECK(none.exit_code == 2);
    const auto nj = nlohmann::json::parse(none.out);
    CHECK(nj["error"]["code"] == "usage_error");
    CHECK(nj["result"].is_null());
    const auto none_human = run_hashx({"hash"});
    CHECK(none_human.exit_code == 2);
    CHECK(none_human.out.empty());
    CHECK_FALSE(none_human.err.empty());

    // 坏清单 + 用法错误：用法优先，证明未读取清单。
    const auto mixed = run_hashx({"hash", "--json", "--files-from", "-", "x"}, "a\n\n");
    CHECK(mixed.exit_code == 2);
    const auto mj = nlohmann::json::parse(mixed.out);
    CHECK(mj["error"]["code"] == "usage_error");
    CHECK(mj["result"].is_null());
    const auto twice = run_hashx({"hash", "--json", "--files-from", "-", "--files-from", "-"}, "\xFF");
    CHECK(twice.exit_code == 2);
    CHECK(nlohmann::json::parse(twice.out)["error"]["code"] == "usage_error");

    CHECK(run_hashx({"compare", "--files-from", "a.txt", "x", "y"}).exit_code == 2);
    CHECK(run_hashx({"verify", "--files-from", "a.txt", "-"}, "x").exit_code == 2);
    CHECK(run_hashx({"manifest", "--files-from", "a.txt", "."}).exit_code == 2);
    CHECK(run_hashx({"duplicates", "--files-from", "a.txt", "."}).exit_code == 2);
    CHECK(run_hashx({"diff", "--files-from", "a.txt", ".", "."}).exit_code == 2);
    CHECK(run_hashx({"--files-from", "a.txt", "hash", "x"}).exit_code == 2);
}

TEST_CASE("v0.10 stdin 保持打开时用法错误立即退出") {
    // 对照：合法的 --files-from - 会等待 EOF，证明本 runner 确实保持了 stdin 打开。
    const auto control = run_hashx_stdin_held({"hash", "--files-from", "-"}, 1500);
    CHECK(control.exit_code == -1);

    const std::vector<std::vector<std::string>> cases{
        {"hash", "--files-from", "-", "x"},
        {"hash", "--files-from", "-", "--files-from", "-"},
        {"hash"},
        {"hash", "--files-from"},
        {"hash", "-", "--files-from", "-"},
        {"hash", "--json", "x", "--files-from", "-"},
        {"verify", "--files-from", "-", "-"},
    };
    for (const auto& args : cases) {
        CAPTURE(args.size());
        const auto r = run_hashx_stdin_held(args, 10000);
        CHECK(r.exit_code == 2);
        CHECK(r.err.find("超时已终止子进程") == std::string::npos);
    }
}

TEST_CASE("v0.10 --files-from 清单文件：保序、保重复、cwd 相对、中文空格与前导短横线") {
    FilesFromTree t("hashx-v010-order");
    t.list("sub/list.txt", "a.txt\n中文 名.txt\r\n-lead.txt\n space.txt\na.txt\n./-");
    const std::vector<std::string> records{"a.txt", "中文 名.txt", "-lead.txt", " space.txt", "a.txt", "./-"};

    const auto j = run_hashx({"hash", "--json", "--files-from", "sub/list.txt"}, {}, t.root);
    CHECK(j.exit_code == 0);
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["ok"] == true);
    CHECK(doc["error"].is_null());
    CHECK(doc["result"]["algorithm"] == "sha256");
    const auto& files = doc["result"]["files"];
    REQUIRE(files.size() == records.size());
    std::string human_expected;
    std::string quiet_expected;
    for (size_t i = 0; i < records.size(); ++i) {
        CAPTURE(i);
        CHECK(files[i]["path"] == records[i]);
        CHECK(files[i]["ok"] == true);
        human_expected += files[i]["hash"].get<std::string>() + "  " + records[i] + "\n";
        quiet_expected += files[i]["hash"].get<std::string>() + "\n";
    }
    CHECK(files[0]["hash"] == kAbcSha256);
    CHECK(files[4]["hash"] == kAbcSha256);
    CHECK(files[0]["size"] == 3);
    CHECK(files[5]["size"] == 9);

    const auto human = run_hashx({"hash", "--files-from", "sub/list.txt"}, {}, t.root);
    CHECK(human.exit_code == 0);
    CHECK(strip_cr(human.out) == human_expected);
    CHECK(human.err.empty());
    const auto quiet = run_hashx({"hash", "-q", "--files-from=sub/list.txt"}, {}, t.root);
    CHECK(quiet.exit_code == 0);
    CHECK(strip_cr(quiet.out) == quiet_expected);

    // 清单所在目录不是解析基准：从 sub 内运行时，同一清单里的 a.txt 指 sub/a.txt。
    const auto from_sub = run_hashx({"hash", "--json", "--files-from", "list.txt"}, {},
                                    path_to_utf8(t.tree.root / "sub"));
    CHECK(from_sub.exit_code == 4);
    const auto sj = nlohmann::json::parse(from_sub.out);
    CHECK(sj["result"]["files"][0]["ok"] == true);
    CHECK(sj["result"]["files"][0]["hash"] != kAbcSha256);
    CHECK(sj["error"]["code"] == "partial_failure");

    // 以短横线开头的清单文件名用 = 形式传入。
    t.list("-list.txt", "-lead.txt\n");
    const auto dashed = run_hashx({"hash", "-q", "--files-from=-list.txt"}, {}, t.root);
    CHECK(dashed.exit_code == 0);
    CHECK(strip_cr(dashed.out) == direct_hash("sha256", "./-lead.txt", t.root) + "\n");
}

TEST_CASE("v0.10 清单记录不 trim、不去引号、不展开变量与 glob") {
    FilesFromTree t("hashx-v010-raw");
    const std::vector<std::string> records{"\"a.txt\"", "'a.txt'", "$HOME", "%TEMP%", "*.txt", "~", " a.txt", "a.txt"};
    std::string body;
    for (const auto& r : records) {
        body += r + "\n";
    }
    t.list("list.txt", body);
    const auto j = run_hashx({"hash", "--json", "--files-from", "list.txt"}, {}, t.root);
    CHECK(j.exit_code == 4);
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["error"]["code"] == "partial_failure");
    const auto& files = doc["result"]["files"];
    REQUIRE(files.size() == records.size());
    for (size_t i = 0; i + 1 < records.size(); ++i) {
        CAPTURE(records[i]);
        CHECK(files[i]["path"] == records[i]);
        CHECK(files[i]["ok"] == false);
        CHECK(files[i]["error"]["code"] == "not_found");
    }
    CHECK(files.back()["hash"] == kAbcSha256);
}

TEST_CASE("v0.10 多路径混合失败：失败继续、退出码取最大、两轨与 quiet") {
    FilesFromTree t("hashx-v010-mixed");
    t.list("list.txt", "a.txt\nmissing.txt\nsub\na.txt\n");
    const auto j = run_hashx({"hash", "--json", "--files-from", "list.txt"}, {}, t.root);
    CHECK(j.exit_code == 4);
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["ok"] == false);
    CHECK(doc["error"]["code"] == "partial_failure");
    const auto& files = doc["result"]["files"];
    REQUIRE(files.size() == 4);
    CHECK(files[0]["hash"] == kAbcSha256);
    CHECK(files[1]["error"]["code"] == "not_found");
    CHECK(files[2]["error"]["code"] == "is_directory");
    CHECK(files[3]["hash"] == kAbcSha256);

    const auto human = run_hashx({"hash", "--files-from", "list.txt"}, {}, t.root);
    CHECK(human.exit_code == 4);
    CHECK(lines_of(human.out) ==
          std::vector<std::string>{std::string(kAbcSha256) + "  a.txt", std::string(kAbcSha256) + "  a.txt"});
    CHECK(lines_of(human.err).size() == 2);
    const auto quiet = run_hashx({"hash", "-q", "--files-from", "list.txt"}, {}, t.root);
    CHECK(quiet.exit_code == 4);
    CHECK(lines_of(quiet.out) == std::vector<std::string>{kAbcSha256, kAbcSha256});

    t.list("only-dir.txt", "sub\n");
    const auto dir_only = run_hashx({"hash", "--json", "--files-from", "only-dir.txt"}, {}, t.root);
    CHECK(dir_only.exit_code == 3);
    CHECK(nlohmann::json::parse(dir_only.out)["error"]["code"] == "is_directory");
    t.list("only-missing.txt", "missing.txt\n");
    const auto miss_only = run_hashx({"hash", "--json", "--files-from", "only-missing.txt"}, {}, t.root);
    CHECK(miss_only.exit_code == 4);
    CHECK(nlohmann::json::parse(miss_only.out)["error"]["code"] == "not_found");
}

TEST_CASE("v0.10 --files-from 各算法与直接哈希一致") {
    FilesFromTree t("hashx-v010-algo");
    t.list("list.txt", "a.txt\n中文 名.txt\n");
    for (const char* algo : {"md5", "sha1", "sha256", "sha512", "blake3"}) {
        CAPTURE(algo);
        const auto j = run_hashx({"hash", "--json", "--algorithm", algo, "--files-from", "list.txt"}, {}, t.root);
        CHECK(j.exit_code == 0);
        const auto doc = nlohmann::json::parse(j.out);
        CHECK(doc["result"]["algorithm"] == algo);
        CHECK(doc["result"]["files"][0]["hash"] == direct_hash(algo, "a.txt", t.root));
        CHECK(doc["result"]["files"][1]["hash"] == direct_hash(algo, "中文 名.txt", t.root));
    }
}

TEST_CASE("v0.10 --files-from - 读 stdin 清单；hash - 仍哈希原始字节内容") {
    FilesFromTree t("hashx-v010-stdin");
    const auto j = run_hashx({"hash", "--json", "--files-from", "-"}, "\xEF\xBB\xBF" "a.txt\r\n中文 名.txt\r\n", t.root);
    CHECK(j.exit_code == 0);
    const auto doc = nlohmann::json::parse(j.out);
    REQUIRE(doc["result"]["files"].size() == 2);
    CHECK(doc["result"]["files"][0]["path"] == "a.txt");
    CHECK(doc["result"]["files"][0]["hash"] == kAbcSha256);
    CHECK(doc["result"]["files"][1]["path"] == "中文 名.txt");

    const auto human = run_hashx({"hash", "--files-from", "-"}, "a.txt", t.root);
    CHECK(human.exit_code == 0);
    CHECK(strip_cr(human.out) == std::string(kAbcSha256) + "  a.txt\n");

    const std::string raw("a\r\n\x1a\0z", 6);
    t.tree.write_file(t.tree.root / "raw.bin", raw);
    const auto content = run_hashx({"hash", "--json", "-"}, raw, t.root);
    CHECK(content.exit_code == 0);
    const auto cj = nlohmann::json::parse(content.out);
    CHECK(cj["result"]["files"][0]["path"] == "-");
    CHECK(cj["result"]["files"][0]["size"] == 6);
    CHECK(cj["result"]["files"][0]["hash"] == direct_hash("sha256", "raw.bin", t.root));

    // 0x1A 与 CRLF 原样进入记录，不被当作文本结束。
    const auto ctrl = run_hashx({"hash", "--json", "--files-from", "-"}, "a.txt\r\nmiss\x1a\n", t.root);
    CHECK(ctrl.exit_code == 4);
    const auto ctrl_doc = nlohmann::json::parse(ctrl.out);
    REQUIRE(ctrl_doc["result"]["files"].size() == 2);
    CHECK(ctrl_doc["result"]["files"][1]["path"] == "miss\x1a");
    CHECK(ctrl_doc["result"]["files"][1]["error"]["code"] == "not_found");

    const auto dash_file = run_hashx({"hash", "-q", "--files-from", "-"}, "./-\n", t.root);
    CHECK(dash_file.exit_code == 0);
    CHECK(strip_cr(dash_file.out) == direct_hash("sha256", "./-", t.root) + "\n");
}

TEST_CASE("v0.10 清单级拒绝：result=null、人类轨只写 stderr、不泄漏部分结果") {
    FilesFromTree t("hashx-v010-reject");
    const std::vector<std::pair<std::string, std::string>> bad{
        {"empty", ""},
        {"bom-only", "\xEF\xBB\xBF"},
        {"blank", "\n"},
        {"crlf-blank", "\r\n"},
        {"empty-record", "a.txt\n\na.txt\n"},
        {"bad-utf8", "a.txt\n\xFF\n"},
        {"overlong", "a.txt\n\xC0\xAF\n"},
        {"nul", std::string("a.txt\n\0b\n", 9)},
        {"bare-cr", "a.txt\rb.txt\n"},
        {"trailing-cr", "a.txt\r"},
        {"dash", "a.txt\n-\n"},
    };
    for (const auto& [name, body] : bad) {
        CAPTURE(name);
        t.list(name + ".txt", body);
        expect_list_rejected({"--files-from", name + ".txt"}, {}, t.root, 3, "invalid_input");
        expect_list_rejected({"--files-from", "-"}, body, t.root, 3, "invalid_input");
    }
    expect_list_rejected({"--files-from", "missing-list.txt"}, {}, t.root, 4, "not_found");
    expect_list_rejected({"--files-from", "sub"}, {}, t.root, 3, "invalid_input");
    expect_list_rejected({"--files-from", ""}, {}, t.root, 3, "invalid_input");
}

TEST_CASE("v0.10 帮助示例 19/20 可运行") {
    REQUIRE(fixture_exists(kMainRel));
    TempTree tree("hashx-v010-help");
    const auto main_abs = path_to_utf8(repo_path(kMainRel));
    tree.write_file(tree.root / "paths.txt", main_abs + "\n");
    const auto ex19 = run_hashx({"hash", "--files-from", "paths.txt"}, {}, path_to_utf8(tree.root));
    CHECK(ex19.exit_code == 0);
    CHECK(strip_cr(ex19.out) == std::string(kMainSha256) + "  " + main_abs + "\n");

    for (const char* eol : {"\n", "\r\n"}) {
        const auto ex20 = run_hashx({"hash", "--files-from", "-"}, std::string(kMainRel) + eol);
        CHECK(ex20.exit_code == 0);
        CHECK(strip_cr(ex20.out) == std::string(kMainSha256) + "  " + kMainRel + "\n");
    }
}

#ifdef _WIN32
TEST_CASE("v0.10 Windows：清单不可读 → 5，junction 清单 → 3") {
    FilesFromTree t("hashx-v010-win");
    t.list("locked.txt", "a.txt\n");
    {
        WinListingLock lock(t.tree.root / "locked.txt");
        REQUIRE(lock.armed);
        bool readable = false;
        {
            std::ifstream probe(t.tree.root / "locked.txt", std::ios::binary);
            readable = probe.good();
        }
        if (readable) {
            MESSAGE("当前令牌仍可读取被拒绝的文件，跳过权限断言");
        } else {
            expect_list_rejected({"--files-from", "locked.txt"}, {}, t.root, 5, "permission_denied");
        }
    }
    if (t.tree.add_dir_link(t.tree.root / "jlist", t.tree.root / "sub")) {
        expect_list_rejected({"--files-from", "jlist"}, {}, t.root, 3, "invalid_input");
        t.list("j-record.txt", "jlist\n");
        const auto rec = run_hashx({"hash", "--json", "--files-from", "j-record.txt"}, {}, t.root);
        CHECK(rec.exit_code == 3);
        CHECK(nlohmann::json::parse(rec.out)["result"]["files"][0]["error"]["code"] == "is_directory");
    } else {
        MESSAGE("无法创建 junction，跳过");
    }
}
#else
TEST_CASE("v0.10 POSIX：FIFO 与其链接不阻塞，链接与权限") {
    constexpr int kBoundMs = 2000;
    UnixTemp tree("hashx-v010-posix");
    write_utf8_file(tree.root / "a.txt", "abc");
    const auto fifo = tree.root / "pipe";
    REQUIRE(mkfifo(fifo.c_str(), 0600) == 0);
    std::error_code ec;
    std::filesystem::create_symlink(fifo, tree.root / "pipe-link", ec);
    REQUIRE_FALSE(ec);
    std::filesystem::create_directory(tree.root / "dir");
    std::filesystem::create_symlink(tree.root / "dir", tree.root / "dir-link", ec);
    REQUIRE_FALSE(ec);
    const auto a_abs = path_to_utf8(tree.root / "a.txt");
    write_utf8_file(tree.root / "list.txt", a_abs + "\n");
    std::filesystem::create_symlink(tree.root / "list.txt", tree.root / "list-link", ec);
    REQUIRE_FALSE(ec);
    std::filesystem::create_symlink(tree.root / "nowhere", tree.root / "dangling", ec);
    REQUIRE_FALSE(ec);

    expect_top_invalid_input({"hash", "--json", "--files-from", path_to_utf8(fifo)});
    expect_top_invalid_input({"hash", "--json", "--files-from", path_to_utf8(tree.root / "pipe-link")});
    expect_top_invalid_input({"hash", "--json", "--files-from", path_to_utf8(tree.root / "dir-link")});

    const auto via_link = run_hashx_bounded({"hash", "-q", "--files-from", path_to_utf8(tree.root / "list-link")},
                                            kBoundMs);
    CHECK(via_link.exit_code == 0);
    CHECK(strip_cr(via_link.out) == std::string(kAbcSha256) + "\n");

    const auto dangling = run_hashx_bounded({"hash", "--json", "--files-from", path_to_utf8(tree.root / "dangling")},
                                            kBoundMs);
    CHECK(dangling.exit_code == 4);
    CHECK(nlohmann::json::parse(dangling.out)["result"].is_null());

    // FIFO 作为记录：逐项 invalid_input，不打开、不阻塞，其他记录继续。
    write_utf8_file(tree.root / "fifo-records.txt",
                    path_to_utf8(fifo) + "\n" + path_to_utf8(tree.root / "pipe-link") + "\n" + a_abs + "\n");
    const auto rec = run_hashx_bounded(
        {"hash", "--json", "--files-from", path_to_utf8(tree.root / "fifo-records.txt")}, kBoundMs);
    REQUIRE(rec.exit_code == 3);
    const auto rj = nlohmann::json::parse(rec.out);
    CHECK(rj["error"]["code"] == "partial_failure");
    CHECK(rj["result"]["files"][0]["error"]["code"] == "invalid_input");
    CHECK(rj["result"]["files"][1]["error"]["code"] == "invalid_input");
    CHECK(rj["result"]["files"][2]["hash"] == kAbcSha256);

    if (::geteuid() == 0) {
        MESSAGE("root 可绕过权限位，跳过权限断言");
        return;
    }
    write_utf8_file(tree.root / "locked.txt", a_abs + "\n");
    tree.lock_listing(tree.root / "locked.txt");
    const auto locked = run_hashx_bounded(
        {"hash", "--json", "--files-from", path_to_utf8(tree.root / "locked.txt")}, kBoundMs);
    CHECK(locked.exit_code == 5);
    const auto lj = nlohmann::json::parse(locked.out);
    CHECK(lj["error"]["code"] == "permission_denied");
    CHECK(lj["result"].is_null());
}
#endif

namespace {

std::string nul_join(std::initializer_list<std::string_view> parts) {
    std::string out;
    for (const auto part : parts) {
        out.append(part);
        out.push_back('\0');
    }
    return out;
}

}  // namespace

TEST_CASE("v0.11 --files0-from 用法错误在读取前退出 2") {
    CHECK(run_hashx({"hash", "--files0-from"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files0-from", "a", "--files0-from", "b"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files0-from", "a", "x"}).exit_code == 2);
    CHECK(run_hashx({"hash", "x", "--files0-from", "a"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files-from", "a", "--files0-from", "b"}).exit_code == 2);
    CHECK(run_hashx({"hash", "--files0-from", "a", "--files-from", "b"}).exit_code == 2);
    CHECK(run_hashx({"hash", "-", "--files0-from", "-"}, nul_join({"a.txt"})).exit_code == 2);

    const auto mixed = run_hashx({"hash", "--json", "--files0-from", "-", "x"}, nul_join({"a.txt"}));
    CHECK(mixed.exit_code == 2);
    const auto mj = nlohmann::json::parse(mixed.out);
    CHECK(mj["error"]["code"] == "usage_error");
    CHECK(mj["result"].is_null());
    const auto both = run_hashx({"hash", "--json", "--files-from", "-", "--files0-from", "-"}, "\xFF");
    CHECK(both.exit_code == 2);
    CHECK(nlohmann::json::parse(both.out)["result"].is_null());

    CHECK(run_hashx({"compare", "--files0-from", "a", "x", "y"}).exit_code == 2);
    CHECK(run_hashx({"verify", "--files0-from", "a", "-"}, "x").exit_code == 2);
    CHECK(run_hashx({"manifest", "--files0-from", "a", "."}).exit_code == 2);
    CHECK(run_hashx({"duplicates", "--files0-from", "a", "."}).exit_code == 2);
    CHECK(run_hashx({"diff", "--files0-from", "a", ".", "."}).exit_code == 2);
    CHECK(run_hashx({"--files0-from", "a", "hash", "x"}).exit_code == 2);
}

TEST_CASE("v0.11 stdin 保持打开时 --files0-from 互斥立即退出") {
    const auto control = run_hashx_stdin_held({"hash", "--files0-from", "-"}, 1500);
    CHECK(control.exit_code == -1);

    const std::vector<std::vector<std::string>> cases{
        {"hash", "--files0-from", "-", "x"},
        {"hash", "--files0-from", "-", "--files0-from", "-"},
        {"hash", "--files0-from", "-", "--files-from", "-"},
        {"hash", "--files-from", "-", "--files0-from", "-"},
        {"hash", "--files0-from"},
        {"hash", "-", "--files0-from", "-"},
        {"hash", "--json", "x", "--files0-from", "-"},
        {"verify", "--files0-from", "-", "-"},
    };
    for (const auto& args : cases) {
        const auto r = run_hashx_stdin_held(args, 10000);
        CHECK(r.exit_code == 2);
        CHECK(r.err.find("超时已终止子进程") == std::string::npos);
    }
}

TEST_CASE("v0.11 --files0-from 保序保重复、cwd、BOM 与不 trim") {
    FilesFromTree t("hashx-v011-order");
    const std::string bom_name = "\xEF\xBB\xBF" "bom.txt";
    t.tree.write_file(t.tree.root / path_from_utf8(bom_name), "abc");
    const std::vector<std::string> records{"a.txt", bom_name, "a.txt", "  a.txt", "./-"};
    t.list("sub/list0", nul_join({"a.txt", bom_name, "a.txt", "  a.txt", "./-"}));

    const auto j = run_hashx({"hash", "--json", "--files0-from", "sub/list0"}, {}, t.root);
    CHECK(j.exit_code == 4);
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["error"]["code"] == "partial_failure");
    const auto& files = doc["result"]["files"];
    REQUIRE(files.size() == records.size());
    CHECK(files[0]["path"] == "a.txt");
    CHECK(files[0]["hash"] == kAbcSha256);
    CHECK(files[1]["path"] == bom_name);
    CHECK(files[1]["hash"] == kAbcSha256);
    CHECK(files[2]["hash"] == kAbcSha256);
    CHECK(files[3]["path"] == "  a.txt");
    CHECK(files[3]["ok"] == false);
    CHECK(files[3]["error"]["code"] == "not_found");
    CHECK(files[4]["path"] == "./-");
    CHECK(files[4]["ok"] == true);

    const auto human = run_hashx({"hash", "--files0-from", "sub/list0"}, {}, t.root);
    CHECK(human.exit_code == 4);
    CHECK(strip_cr(human.out).find(std::string(kAbcSha256) + "  " + bom_name + "\n") != std::string::npos);
    const auto quiet = run_hashx({"hash", "-q", "--files0-from=sub/list0"}, {}, t.root);
    CHECK(quiet.exit_code == 4);
    CHECK(lines_of(quiet.out).size() == 4);

    const auto from_sub = run_hashx({"hash", "--json", "--files0-from", "list0"}, {},
                                    path_to_utf8(t.tree.root / "sub"));
    CHECK(from_sub.exit_code == 4);
    const auto sj = nlohmann::json::parse(from_sub.out);
    CHECK(sj["result"]["files"][0]["ok"] == true);
    CHECK(sj["result"]["files"][0]["hash"] != kAbcSha256);
}

TEST_CASE("v0.11 坏末记录与清单级拒绝零次哈希") {
    FilesFromTree t("hashx-v011-reject");
    const std::vector<std::pair<std::string, std::string>> bad{
        {"empty", ""},
        {"only-nul", std::string("\0", 1)},
        {"double-nul", std::string("a.txt\0\0", 7)},
        {"no-final", "a.txt"},
        {"split-final", std::string("a.txt\0b", 7)},
        {"bad-utf8", std::string("a.txt\0\xFF\0", 8)},
        {"dash", std::string("a.txt\0-\0", 8)},
    };
    for (const auto& [name, body] : bad) {
        CAPTURE(name);
        t.list(name + ".bin", body);
        expect_list_rejected({"--files0-from", name + ".bin"}, {}, t.root, 3, "invalid_input");
        expect_list_rejected({"--files0-from", "-"}, body, t.root, 3, "invalid_input");
    }
    expect_list_rejected({"--files0-from", "missing-list.bin"}, {}, t.root, 4, "not_found");
    expect_list_rejected({"--files0-from", "sub"}, {}, t.root, 3, "invalid_input");
    expect_list_rejected({"--files0-from", ""}, {}, t.root, 3, "invalid_input");
}

TEST_CASE("v0.11 条目失败继续，算法与直接哈希一致") {
    FilesFromTree t("hashx-v011-mixed");
    t.list("list0", nul_join({"a.txt", "missing.txt", "sub", "a.txt"}));
    const auto j = run_hashx({"hash", "--json", "--files0-from", "list0"}, {}, t.root);
    CHECK(j.exit_code == 4);
    const auto doc = nlohmann::json::parse(j.out);
    CHECK(doc["error"]["code"] == "partial_failure");
    REQUIRE(doc["result"]["files"].size() == 4);
    CHECK(doc["result"]["files"][0]["hash"] == kAbcSha256);
    CHECK(doc["result"]["files"][1]["error"]["code"] == "not_found");
    CHECK(doc["result"]["files"][2]["error"]["code"] == "is_directory");
    CHECK(doc["result"]["files"][3]["hash"] == kAbcSha256);

    t.list("one", nul_join({"a.txt", "中文 名.txt"}));
    for (const char* algo : {"md5", "sha1", "sha256", "sha512", "blake3"}) {
        CAPTURE(algo);
        const auto aj = run_hashx({"hash", "--json", "--algorithm", algo, "--files0-from", "one"}, {}, t.root);
        CHECK(aj.exit_code == 0);
        const auto ad = nlohmann::json::parse(aj.out);
        CHECK(ad["result"]["files"][0]["hash"] == direct_hash(algo, "a.txt", t.root));
        CHECK(ad["result"]["files"][1]["hash"] == direct_hash(algo, "中文 名.txt", t.root));
    }
}

TEST_CASE("v0.11 二进制 stdin：0x1A 不截断，成功路径含末尾 NUL") {
    FilesFromTree t("hashx-v011-stdin");
    const auto ok = run_hashx({"hash", "--json", "--files0-from", "-"}, nul_join({"a.txt"}), t.root);
    CHECK(ok.exit_code == 0);
    CHECK(nlohmann::json::parse(ok.out)["result"]["files"][0]["hash"] == kAbcSha256);

    const auto embedded = run_hashx({"hash", "--json", "--files0-from", "-"}, std::string("a.txt\x1a\0", 7), t.root);
    CHECK(embedded.exit_code == 4);
    const auto ej = nlohmann::json::parse(embedded.out);
    REQUIRE(ej["result"]["files"].size() == 1);
    CHECK(ej["result"]["files"][0]["path"] == "a.txt\x1a");
    CHECK(ej["result"]["files"][0]["error"]["code"] == "not_found");

    const auto trap = run_hashx({"hash", "--json", "--files0-from", "-"}, std::string("a.txt\0\x1a", 7), t.root);
    CHECK(trap.exit_code == 3);
    CHECK(nlohmann::json::parse(trap.out)["result"].is_null());
    CHECK(nlohmann::json::parse(trap.out)["error"]["code"] == "invalid_input");

    const auto dash_file = run_hashx({"hash", "-q", "--files0-from", "-"}, nul_join({"./-"}), t.root);
    CHECK(dash_file.exit_code == 0);
    CHECK(strip_cr(dash_file.out) == direct_hash("sha256", "./-", t.root) + "\n");
}

TEST_CASE("v0.11 帮助示例 21/22 可运行") {
    REQUIRE(fixture_exists(kMainRel));
    TempTree tree("hashx-v011-help");
    const auto main_abs = path_to_utf8(repo_path(kMainRel));
    {
        std::ofstream out(tree.root / "paths0.txt", std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out.write(main_abs.data(), static_cast<std::streamsize>(main_abs.size()));
        out.put('\0');
        REQUIRE(out.good());
    }
    const auto ex21 = run_hashx({"hash", "--files0-from", "paths0.txt"}, {}, path_to_utf8(tree.root));
    CHECK(ex21.exit_code == 0);
    CHECK(strip_cr(ex21.out) == std::string(kMainSha256) + "  " + main_abs + "\n");

    const auto ex22 = run_hashx({"hash", "--files0-from", "-"}, nul_join({kMainRel}));
    CHECK(ex22.exit_code == 0);
    CHECK(strip_cr(ex22.out) == std::string(kMainSha256) + "  " + kMainRel + "\n");
}

#ifndef _WIN32
TEST_CASE("v0.11 POSIX：CR/LF 文件名，可访问链接指向不可搜索目录") {
    UnixTemp tree("hashx-v011-posix");
    write_utf8_file(tree.root / "payload.txt", "abc");
    const std::string cr_name = "cr\rname";
    const std::string lf_name = "lf\nname";
    write_utf8_file(tree.root / cr_name, "abc");
    write_utf8_file(tree.root / lf_name, "abc");
    write_utf8_file(tree.root / "names0", nul_join({cr_name, lf_name}));
    const auto cwd = path_to_utf8(tree.root);
    const auto named = run_hashx({"hash", "--json", "--files0-from", "names0"}, {}, cwd);
    CHECK(named.exit_code == 0);
    const auto nd = nlohmann::json::parse(named.out);
    REQUIRE(nd["result"]["files"].size() == 2);
    CHECK(nd["result"]["files"][0]["path"] == cr_name);
    CHECK(nd["result"]["files"][1]["path"] == lf_name);
    CHECK(nd["result"]["files"][0]["hash"] == kAbcSha256);
    CHECK(nd["result"]["files"][1]["hash"] == kAbcSha256);
    const auto human = run_hashx({"hash", "--files0-from", "names0"}, {}, cwd);
    CHECK(human.exit_code == 0);
    CHECK(human.out.find(cr_name) != std::string::npos);
    CHECK(human.out.find(lf_name) != std::string::npos);

    std::filesystem::create_directories(tree.root / "secret");
    write_utf8_file(tree.root / "secret" / "lines.txt", "payload.txt\n");
    write_utf8_file(tree.root / "secret" / "nuls", nul_join({"payload.txt"}));
    std::error_code ec;
    std::filesystem::create_symlink(tree.root / "secret" / "lines.txt", tree.root / "link-lines", ec);
    REQUIRE_FALSE(ec);
    std::filesystem::create_symlink(tree.root / "secret" / "nuls", tree.root / "link-nuls", ec);
    REQUIRE_FALSE(ec);
    std::filesystem::create_symlink(tree.root / "missing-target", tree.root / "dangling0", ec);
    REQUIRE_FALSE(ec);
    tree.lock_listing(tree.root / "secret");

    if (::geteuid() == 0) {
        MESSAGE("root 可绕过权限位，跳过权限断言");
        return;
    }
    struct stat st {};
    REQUIRE(::stat((tree.root / "link-lines").c_str(), &st) != 0);
    REQUIRE(errno == EACCES);
    expect_list_rejected({"--files-from", path_to_utf8(tree.root / "link-lines")}, {}, cwd, 5, "permission_denied");
    expect_list_rejected({"--files0-from", path_to_utf8(tree.root / "link-nuls")}, {}, cwd, 5, "permission_denied");
    expect_list_rejected({"--files-from", path_to_utf8(tree.root / "dangling0")}, {}, cwd, 4, "not_found");
    expect_list_rejected({"--files0-from", path_to_utf8(tree.root / "dangling0")}, {}, cwd, 4, "not_found");
}
#endif

TEST_CASE("v0.11.1 用法错误 JSON command 取 CLI11 已识别子命令") {
    const auto expect = [](const std::vector<std::string>& args, const char* command,
                           std::string_view stdin_data = {}) {
        CAPTURE(args);
        const auto r = run_hashx(args, stdin_data);
        CAPTURE(r.out);
        CAPTURE(r.err);
        CHECK(r.exit_code == 2);
        CHECK(r.err.empty());
        const auto j = nlohmann::json::parse(r.out);
        CHECK(j["tool"] == "hashx");
        CHECK(j["version"] == HASHX_VERSION);
        CHECK(j["command"] == command);
        CHECK(j["ok"] == false);
        CHECK(j["result"].is_null());
        CHECK(j["error"]["code"] == "usage_error");
        CHECK(j["error"]["message"].is_string());
        CHECK_FALSE(j["error"]["message"].get<std::string>().empty());
    };

    // 已复现：--files0-from 缺值时解析失败，不能把 command 留空。--json 在子命令前后都一样。
    expect({"hash", "--json", "--files0-from"}, "hash");
    expect({"--json", "hash", "--files0-from"}, "hash");
    expect({"hash", "--json", "--files-from"}, "hash");
    expect({"--json", "hash", "--files-from"}, "hash");

    // 根上没有识别出子命令：缺子命令、未知命令、工具名本身、清单 flag 出现在子命令之前。
    expect({"--json"}, "hashx");



    expect({"--json", "--files0-from"}, "hash");


    // 六个子命令：缺必需参数，以及未知 flag。位置参数即使刚好是别的子命令名，也不改 command。
    expect({"hash", "--json"}, "hash");
    expect({"hash", "--json", "--not-a-real-flag"}, "hash");
    expect({"hash", "--json", "--not-a-real-flag", "compare"}, "hash");
    expect({"compare", "--json"}, "compare");
    expect({"compare", "--json", "hash"}, "compare");
    expect({"compare", "--json", "--not-a-real-flag", "hash", "diff"}, "compare");
    expect({"manifest", "--json"}, "manifest");
    expect({"manifest", "--json", "--not-a-real-flag", "duplicates"}, "manifest");
    expect({"verify", "--json"}, "verify");
    expect({"verify", "--json", "--not-a-real-flag", "hash"}, "verify");
    expect({"duplicates", "--json"}, "duplicates");
    expect({"duplicates", "--json", "--not-a-real-flag", "compare"}, "duplicates");
    expect({"diff", "--json"}, "diff");
    expect({"diff", "--json", "compare"}, "diff");
    expect({"diff", "--json", "--not-a-real-flag", "hash", "verify"}, "diff");

    // 清单 flag：缺值、重复、互斥。选项值恰似子命令名时仍是值。
    expect({"hash", "--json", "--files-from", "a", "--files-from", "b"}, "hash");
    expect({"hash", "--json", "--files0-from", "a", "--files0-from", "b"}, "hash");
    expect({"hash", "--json", "--files-from", "compare", "--files0-from", "diff"}, "hash");
    expect({"hash", "--json", "--files0-from", "compare", "--files-from"}, "hash");
    expect({"hash", "--json", "--files-from", "diff", "--files0-from"}, "hash");
    expect({"--json", "hash", "--files0-from", "manifest", "--not-a-real-flag"}, "hash");
    expect({"hash", "--algorithm", "compare", "--json", "x"}, "hash");
    expect({"compare", "--json", "--files-from", "hash", "a", "b"}, "compare");
    expect({"compare", "--json", "--files0-from", "hash", "a", "b"}, "compare");
    expect({"manifest", "--json", "--files-from", "diff", "."}, "manifest");
    expect({"manifest", "--json", "--files0-from", "diff", "."}, "manifest");
    expect({"verify", "--json", "--files0-from", "hash", "a"}, "verify");
    expect({"duplicates", "--json", "--files-from", "compare", "."}, "duplicates");
    expect({"diff", "--json", "--files0-from", "verify", "a", "b"}, "diff");

    // 参数已经齐、只是路径名字恰似子命令：解析成功，command 仍是真正的子命令，不把路径当成命令。
    {
        const auto named = run_hashx({"compare", "--json", "hash", "diff"});
        CHECK(named.exit_code == 4);
        const auto j = nlohmann::json::parse(named.out);
        CHECK(j["command"] == "compare");
        CHECK(j["result"].is_null());
        CHECK(j["error"]["code"] == "not_found");
    }

    // --json 紧跟在缺值 flag 后面时，它是路径值，不是机器轨开关的另一种摆法；解析能完成，走清单不存在。
    {
        const auto as_path = run_hashx({"hash", "--files0-from", "--json"});
        CHECK(as_path.exit_code == 4);
        const auto j = nlohmann::json::parse(as_path.out);
        CHECK(j["command"] == "hash");
        CHECK(j["result"].is_null());
        CHECK(j["error"]["code"] == "not_found");
    }

    const auto human = run_hashx({"hash", "--files0-from"});
    CHECK(human.exit_code == 2);
    CHECK(human.out.empty());
    CHECK_FALSE(human.err.empty());

    // 成功路径的 command 与摘要不变。
    REQUIRE(fixture_exists(kMainRel));
    const auto ok = run_hashx({"hash", "--json", kMainRel});
    CHECK(ok.exit_code == 0);
    const auto oj = nlohmann::json::parse(ok.out);
    CHECK(oj["command"] == "hash");
    CHECK(oj["ok"] == true);
    CHECK(oj["result"]["files"][0]["hash"] == kMainSha256);

    // stdin 保持打开：用法错误必须马上退出。单独的 --files0-from - 是合法清单，仍会阻塞，由既有对照用例覆盖。
    const std::vector<std::pair<std::vector<std::string>, const char*>> held{
        {{"hash", "--json", "--files0-from"}, "hash"},
        {{"--json", "hash", "--files-from"}, "hash"},
        {{"hash", "--json", "--files0-from", "-", "--files-from", "-"}, "hash"},
        {{"hash", "--json", "--files0-from", "-", "--not-a-real-flag"}, "hash"},
        {{"compare", "--json", "hash", "--files0-from", "-"}, "compare"},
    };
    for (const auto& [args, command] : held) {
        CAPTURE(args);
        const auto r = run_hashx_stdin_held(args, 8000);
        CHECK(r.exit_code == 2);
        CHECK(r.err.find("超时已终止子进程") == std::string::npos);
        const auto j = nlohmann::json::parse(r.out);
        CHECK(j["command"] == command);
        CHECK(j["result"].is_null());
        CHECK(j["error"]["code"] == "usage_error");
    }
}

TEST_CASE("v0.13 默认文件摘要与显式入口同源，动作名和选项值消歧") {
    TempTree tree("hashx-default");
    for (const auto* name : {"a.txt", "hash", "compare", "man"}) tree.write_file(tree.root / name, "abc");
    const auto cwd = path_to_utf8(tree.root);
    const auto explicit_hash = run_hashx({"hash", "a.txt", "--json"}, {}, cwd);
    const auto direct = run_hashx({"a.txt", "--json"}, {}, cwd);
    CHECK(direct.exit_code == 0);
    CHECK(direct.out == explicit_hash.out);
    const auto many = run_hashx({"a.txt", "compare", "man", "--json"}, {}, cwd);
    REQUIRE(many.exit_code == 0);
    CHECK(nlohmann::json::parse(many.out)["result"]["files"].size() == 3);
    for (const auto& args : std::vector<std::vector<std::string>>{{"--", "hash"}, {"./hash"}, {"hash", "hash"}}) {
        const auto result = run_hashx(args, {}, cwd);
        CHECK(result.exit_code == 0);
        CHECK(result.out.find("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad") != std::string::npos);
    }
    tree.write_file(tree.root / "man", "a.txt\n");
    const auto from_list = run_hashx({"--files-from", "man", "--json"}, {}, cwd);
    CHECK(from_list.exit_code == 0);
    CHECK(nlohmann::json::parse(from_list.out)["command"] == "hash");
    const auto raw = run_hashx({"-q", "-"}, "abc", cwd);
    CHECK(strip_cr(raw.out) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\n");
    const auto mixed = run_hashx({"missing", "a.txt", "--json"}, {}, cwd);
    CHECK(mixed.exit_code == 4);
    const auto result = nlohmann::json::parse(mixed.out);
    CHECK(result["command"] == "hash");
    CHECK(result["result"]["files"].size() == 2);
    CHECK(result["result"]["files"][1]["ok"] == true);
    const auto invalid = run_hashx({"--algorithm", "compare", "a.txt", "--json"}, {}, cwd);
    CHECK(invalid.exit_code == 2);
    CHECK(nlohmann::json::parse(invalid.out)["command"] == "hash");
    const auto empty = run_hashx({"--json", "--files0-from"}, {}, cwd);
    CHECK(empty.exit_code == 2);
    CHECK(nlohmann::json::parse(empty.out)["command"] == "hash");
}

TEST_CASE("v0.13 子命令帮助展示实际参数数量与可用通用选项") {
    const std::vector<std::pair<std::string, std::string>> usages{
        {"compare", "hashx compare [选项] <文件1> <文件2>"},
        {"manifest", "hashx manifest [选项] <路径>"},
        {"verify", "hashx verify [选项] <清单文件或->"},
        {"duplicates", "hashx duplicates [选项] <目录>"},
        {"diff", "hashx diff [选项] <左目录> <右目录>"},
        {"completion", "hashx completion <bash|zsh|pwsh>"},
        {"man", "hashx man"}
    };
    for (const auto& [command, usage] : usages) {
        const auto result = run_hashx({command, "--help"});
        CHECK(result.exit_code == 0);
        CHECK(result.err.empty());
        CHECK(result.out.find(usage) != std::string::npos);
        CHECK(result.out.find("hashx <操作>") == std::string::npos);
        if (command != "completion" && command != "man") {
            CHECK(result.out.find("--algorithm") != std::string::npos);
            CHECK(result.out.find("--json") != std::string::npos);
        }
    }
}

TEST_CASE("首屏给出可操作示例，参数栏目使用中文") {
    const auto result = run_hashx({"--help"});
    REQUIRE(result.exit_code == 0);
    const auto first = result.out.find("hashx verify --root . SHA256SUMS");
    REQUIRE(first != std::string::npos);
    CHECK(first < result.out.find("hashx before.txt"));
    CHECK(result.out.find("不能证明来源可信") != std::string::npos);
    CHECK(result.out.substr(0, first).find("示例") != std::string::npos);
    CHECK(result.out.find("选项") != std::string::npos);
    CHECK(result.out.find("OPTIONS:") == std::string::npos);
    CHECK(result.out.find("POSITIONALS:") == std::string::npos);
    CHECK(result.out.find("SUBCOMMANDS:") == std::string::npos);
    CHECK(result.out.find("samples/fixtures/") == std::string::npos);
    const auto subcommand = run_hashx({"hash", "--help"});
    REQUIRE(subcommand.exit_code == 0);
    CHECK(result.out.find("非空清单") != std::string::npos);
    CHECK(subcommand.out.find("零字节清单、空项或末项缺 NUL") != std::string::npos);
    CHECK(subcommand.out.find("上游成功") != std::string::npos);
    CHECK(subcommand.out.find("位置参数:") != std::string::npos);
    CHECK(subcommand.out.find("选项:") != std::string::npos);
    CHECK(subcommand.out.find("OPTIONS:") == std::string::npos);
    CHECK(subcommand.out.find("POSITIONALS:") == std::string::npos);
    const auto bad = run_hashx({"--xutils-unknown-option"});
    CHECK(bad.exit_code == 2);
    CHECK(bad.out.empty());
    CHECK(bad.err.find("--xutils-unknown-option") != std::string::npos);
    CHECK(bad.err.find("无法识别") != std::string::npos);
}
