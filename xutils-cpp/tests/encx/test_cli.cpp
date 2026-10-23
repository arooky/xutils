#include "cli/help.hpp"
#include "docs/completion.hpp"
#include "docs/man_page.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <chrono>
#include <filesystem>
#include <fstream>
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
#else
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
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

CmdResult run_encx(const std::vector<std::string>& args, std::string_view stdin_data = {}) {
    CmdResult r;
    const std::filesystem::path exe{ENCX_EXECUTABLE};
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
    const std::wstring workdir = utf8_to_wide(ENCX_REPO_ROOT);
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

#include <cstdio>
#include <sys/wait.h>
#include <unistd.h>

CmdResult run_encx(const std::vector<std::string>& args, std::string_view stdin_data = {}) {
    CmdResult r;
    const std::string exe = ENCX_EXECUTABLE;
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
        if (chdir(ENCX_REPO_ROOT) != 0) {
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

std::filesystem::path path_from_utf8(std::string_view s) {
    return std::filesystem::path(std::u8string(reinterpret_cast<const char8_t*>(s.data()), s.size()));
}

std::filesystem::path repo_path(std::string_view rel) {
    return path_from_utf8(ENCX_REPO_ROOT) / path_from_utf8(rel);
}

bool fixture_exists(std::string_view rel) {
    std::error_code ec;
    return std::filesystem::exists(repo_path(rel), ec);
}

std::vector<std::byte> read_file_bytes(const std::filesystem::path& p) {
    std::ifstream in(p, std::ios::binary);
    in.seekg(0, std::ios::end);
    const auto n = in.tellg();
    in.seekg(0, std::ios::beg);
    std::vector<std::byte> b(static_cast<std::size_t>(n));
    if (n > 0) {
        in.read(reinterpret_cast<char*>(b.data()), n);
    }
    return b;
}

constexpr const char* kMainRel = "samples/fixtures/tree/src/main.cpp";

#ifndef _WIN32
struct UnixPermTree {
    std::filesystem::path root;
    std::vector<std::filesystem::path> denied;

    explicit UnixPermTree(const char* prefix) {
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        root = std::filesystem::temp_directory_path() /
               (std::string(prefix) + "-" + std::to_string(static_cast<long long>(::getpid())) + "-" +
                std::to_string(static_cast<long long>(stamp)));
        std::filesystem::create_directories(root);
    }

    UnixPermTree(const UnixPermTree&) = delete;
    UnixPermTree& operator=(const UnixPermTree&) = delete;

    void deny(const std::filesystem::path& path) {
        REQUIRE(::chmod(path.c_str(), 0) == 0);
        denied.push_back(path);
    }

    void restore() {
        for (auto it = denied.rbegin(); it != denied.rend(); ++it) {
            ::chmod(it->c_str(), 0700);
        }
        denied.clear();
    }

    ~UnixPermTree() {
        restore();
        std::error_code ec;
        std::filesystem::remove_all(root, ec);
    }
};

void write_text(const std::filesystem::path& path, std::string_view body) {
    std::filesystem::create_directories(path.parent_path());
    std::ofstream out(path, std::ios::binary | std::ios::trunc);
    REQUIRE(out);
    out.write(body.data(), static_cast<std::streamsize>(body.size()));
}

bool open_denied(const std::filesystem::path& path) {
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd >= 0) {
        ::close(fd);
        return false;
    }
    return errno == EACCES || errno == EPERM;
}

bool listing_denied(const std::filesystem::path& path) {
    std::error_code ec;
    std::filesystem::directory_iterator probe(path, ec);
    return static_cast<bool>(ec);
}

bool require_unprivileged() {
    if (::geteuid() == 0) {
        WARN("特权用户无法用 mode 000 构造无权限场景，SKIP");
        return false;
    }
    return true;
}
#endif

}  // namespace

TEST_CASE("encx -V 输出 encx 0.9.1") {
    const auto r = run_encx({"-V"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("encx 0.9.1") != std::string::npos);
}

TEST_CASE("--help 含 §2.9 示例与退出码") {
    const auto r = run_encx({"--help"});
    CHECK(r.exit_code == 0);
    CHECK(r.out.find(std::string(encx::cli::kExampleInspect)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleNewline)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleConvert)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleFind)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleFindJson)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleInspectControls)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleFindExclude)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleInspectStdin)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleConvertStdinDry)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleConvertGb18030)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleConvertBackupDry)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleFindNotGbk)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleCompletionBash)) != std::string::npos);
    CHECK(r.out.find(std::string(encx::cli::kExampleMan)) != std::string::npos);
    CHECK(r.out.find("2 用法错误") != std::string::npos);
}

TEST_CASE("零路径 inspect → 退出码 2") {
    const auto r = run_encx({"inspect"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("未知 flag → 退出码 2") {
    const auto r = run_encx({"inspect", "--not-a-real-flag"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("convert 遇 - 在写盘前退出 2") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v011-dash.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("hello\n", 6);
    }
    const auto before = read_file_bytes(tmp);
    const auto r = run_encx({"convert", tmp.string(), "-", "--to", "utf-8-bom", "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(read_file_bytes(tmp) == before);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("newline 单独 - --json 不吐转换体") {
    const auto r = run_encx({"newline", "-", "--to", "lf", "--json"}, "a\r\nb\r\n");
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["command"] == "newline");
    CHECK(j["result"]["dry_run"] == false);
    CHECK(j["result"]["files"][0]["path"] == "-");
    CHECK(j["result"]["files"][0]["changed"] == true);
    CHECK(j["result"]["files"][0]["newline_from"] == "crlf");
    CHECK(j["result"]["files"][0]["newline_to"] == "lf");
    CHECK(r.out.find("a\nb") == std::string::npos);
}

TEST_CASE("convert 缺 --to → 退出码 2") {
    const auto r = run_encx({"convert", kMainRel});
    CHECK(r.exit_code == 2);
}

TEST_CASE("§2.7 示例 1：inspect main.cpp") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", kMainRel});
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("Encoding:") != std::string::npos);
    CHECK(out.find("UTF-8") != std::string::npos);
    CHECK(out.find("LF") != std::string::npos);
}

TEST_CASE("§2.7 示例 2：newline --dry-run 不改夹具") {
    REQUIRE(fixture_exists(kMainRel));
    const auto before = read_file_bytes(repo_path(kMainRel));
    const auto r = run_encx({"newline", kMainRel, "--to", "crlf", "--dry-run"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("would rewrite newlines") != std::string::npos);
    CHECK(read_file_bytes(repo_path(kMainRel)) == before);
}

TEST_CASE("§2.7 示例 3：convert --dry-run --json") {
    REQUIRE(fixture_exists(kMainRel));
    const auto before = read_file_bytes(repo_path(kMainRel));
    const auto r = run_encx({"convert", kMainRel, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run", "--json"});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["tool"] == "encx");
    CHECK(j["version"] == "0.9.1");
    CHECK(j["command"] == "convert");
    CHECK(j["ok"] == true);
    CHECK(j["result"]["dry_run"] == true);
    CHECK(j["result"]["files"][0]["changed"] == true);
    CHECK(j["result"]["files"][0]["encoding_from"] == "utf-8");
    CHECK(j["result"]["files"][0]["encoding_to"] == "utf-8-bom");
    CHECK(read_file_bytes(repo_path(kMainRel)) == before);
}

TEST_CASE("-q inspect 一行三列") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "-q", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("utf-8 lf") != std::string::npos);
}

TEST_CASE("--expect-encoding utf-8 成功") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", kMainRel, "--expect-encoding", "utf-8"});
    CHECK(r.exit_code == 0);
}

TEST_CASE("utf-8-bom 文件 expect utf-8 → 1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v01-bom.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char bom[] = {0xef, 0xbb, 0xbf, 'a', '\n'};
        out.write(reinterpret_cast<const char*>(bom), sizeof(bom));
    }
    const auto r = run_encx({"inspect", tmp.string(), "--expect-encoding", "utf-8"});
    CHECK(r.exit_code == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("不存在 → 退出码 4") {
    const auto r = run_encx({"inspect", "samples/fixtures/no-such-encx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("convert 实写 utf-8 → utf-8-bom 再 inspect") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v01-convert.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("hi\n", 3);
    }
    const auto r = run_encx({"convert", tmp.string(), "--from", "utf-8", "--to", "utf-8-bom"});
    CHECK(r.exit_code == 0);
    const auto insp = run_encx({"inspect", "--json", tmp.string()});
    CHECK(insp.exit_code == 0);
    const auto j = nlohmann::json::parse(insp.out);
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8-bom");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("newline 实写 LF→CRLF") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v01-nl.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("a\nb\n", 4);
    }
    const auto r = run_encx({"newline", tmp.string(), "--to", "crlf"});
    CHECK(r.exit_code == 0);
    const auto bytes = read_file_bytes(tmp);
    REQUIRE(bytes.size() == 6);
    CHECK(bytes[1] == std::byte{'\r'});
    CHECK(bytes[2] == std::byte{'\n'});
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("binary 单文件 convert → 3") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v01.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char blob[] = {0x00, 0x01, 0xff, 0x00};
        out.write(reinterpret_cast<const char*>(blob), sizeof(blob));
    }
    const auto r = run_encx({"convert", tmp.string(), "--to", "utf-8"});
    CHECK(r.exit_code == 3);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("Windows 正斜杠与反斜杠 encoding 相同") {
#ifdef _WIN32
    REQUIRE(fixture_exists(kMainRel));
    const auto fwd = run_encx({"inspect", "--json", "samples/fixtures/tree/src/main.cpp"});
    const auto bwd = run_encx({"inspect", "--json", "samples\\fixtures\\tree\\src\\main.cpp"});
    CHECK(fwd.exit_code == 0);
    CHECK(bwd.exit_code == 0);
    CHECK(nlohmann::json::parse(fwd.out)["result"]["files"][0]["encoding"] ==
          nlohmann::json::parse(bwd.out)["result"]["files"][0]["encoding"]);
#else
    CHECK(true);
#endif
}

TEST_CASE("inspect --json envelope") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "--json", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["tool"] == "encx");
    CHECK(j["command"] == "inspect");
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8");
    CHECK(j["result"]["files"][0]["newline"] == "lf");
    CHECK(j["result"]["files"][0]["size"] == 25);
    CHECK(j["result"]["files"][0]["valid_utf8"] == true);
    CHECK_FALSE(j["result"]["files"][0].contains("has_control_characters"));
    CHECK_FALSE(j["result"]["files"][0].contains("control_character_count"));
}

TEST_CASE("无子命令 → 退出码 2") {
    const auto r = run_encx({});
    CHECK(r.exit_code == 2);
}

TEST_CASE("§2.8 示例 4：find 夹具树全是 utf-8") {
    REQUIRE(fixture_exists("samples/fixtures/tree"));
    const auto r = run_encx({"find", "samples/fixtures/tree"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("§2.8 示例 5：find --json --not utf-8 单文件") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"find", "--json", "--not", "utf-8", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["tool"] == "encx");
    CHECK(j["version"] == "0.9.1");
    CHECK(j["command"] == "find");
    CHECK(j["ok"] == true);
    CHECK(j["result"]["not"] == "utf-8");
    CHECK(j["result"]["match_count"] == 0);
    CHECK(j["result"]["files"].is_array());
    CHECK(j["result"]["files"].empty());
}

TEST_CASE("find 零路径 → 退出码 2") {
    const auto r = run_encx({"find"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("find 单独 - 喂 utf-8 → 退出 0") {
    const auto r = run_encx({"find", "-", "--json"}, "hello\n");
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == true);
    CHECK(j["result"]["match_count"] == 0);
    CHECK(j["result"]["files"].empty());
}

TEST_CASE("find --not utf8 别名") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"find", "--not", "utf8", kMainRel, "--json"});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(r.out);
    CHECK(j["result"]["not"] == "utf-8");
}

TEST_CASE("find 不存在 → 退出码 4") {
    const auto r = run_encx({"find", "samples/fixtures/no-such-encx-file"});
    CHECK(r.exit_code == 4);
}

TEST_CASE("find 列出 utf-8-bom 并退出 1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v02-bom.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char bom[] = {0xef, 0xbb, 0xbf, 'a', '\n'};
        out.write(reinterpret_cast<const char*>(bom), sizeof(bom));
    }
    const auto r = run_encx({"find", "--json", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "not_utf8");
    CHECK(j["error"]["message"] == "发现 1 个非 utf-8 文件");
    CHECK(j["result"]["not"] == "utf-8");
    CHECK(j["result"]["match_count"] == 1);
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8-bom");
    CHECK(j["result"]["files"][0]["ok"] == true);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find -q 只打印路径") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v02-quiet.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char bom[] = {0xef, 0xbb, 0xbf, 'b', '\n'};
        out.write(reinterpret_cast<const char*>(bom), sizeof(bom));
    }
    const auto r = run_encx({"-q", "find", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto out = strip_cr(r.out);
    CHECK(out.find(tmp.string()) != std::string::npos);
    CHECK(out.find("utf-8-bom") == std::string::npos);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find 空文件不列出") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v02-empty.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
    }
    const auto r = run_encx({"find", "--json", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["match_count"] == 0);
    CHECK(j["result"]["files"].empty());
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find 列出 binary") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v02.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char blob[] = {0x00, 0x01, 0xff, 0x00};
        out.write(reinterpret_cast<const char*>(blob), sizeof(blob));
    }
    const auto r = run_encx({"find", "--json", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["match_count"] == 1);
    CHECK(j["result"]["files"][0]["binary"] == true);
    CHECK(j["result"]["files"][0]["encoding"].is_null());
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find 递归目录混合编码") {
    const auto dir = std::filesystem::temp_directory_path() / "encx-v02-tree";
    std::error_code ec;
    std::filesystem::remove_all(dir, ec);
    std::filesystem::create_directories(dir / "sub");
    {
        std::ofstream utf8(dir / "ok.txt", std::ios::binary);
        utf8.write("hi\n", 3);
        std::ofstream bom(dir / "sub" / "bom.txt", std::ios::binary);
        const unsigned char raw[] = {0xef, 0xbb, 0xbf, 'x'};
        bom.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"find", dir.string()});
    CHECK(r.exit_code == 1);
    const auto out = strip_cr(r.out);
    CHECK(out.find("bom.txt") != std::string::npos);
    CHECK(out.find("ok.txt") == std::string::npos);
    std::filesystem::remove_all(dir, ec);
}

TEST_CASE("Windows find 正斜杠与反斜杠") {
#ifdef _WIN32
    REQUIRE(fixture_exists(kMainRel));
    const auto fwd = run_encx({"find", "--json", "samples/fixtures/tree/src/main.cpp"});
    const auto bwd = run_encx({"find", "--json", "samples\\fixtures\\tree\\src\\main.cpp"});
    CHECK(fwd.exit_code == 0);
    CHECK(bwd.exit_code == 0);
    CHECK(nlohmann::json::parse(fwd.out)["result"]["match_count"] == 0);
    CHECK(nlohmann::json::parse(bwd.out)["result"]["match_count"] == 0);
#else
    CHECK(true);
#endif
}

TEST_CASE("find 列出 gbk") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v02-gbk.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char gbk[] = {0xd6, 0xd0};
        out.write(reinterpret_cast<const char*>(gbk), sizeof(gbk));
    }
    const auto r = run_encx({"find", "--json", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["encoding"] == "gbk");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find 顶层无权限 → 退出码 5") {
#ifdef _WIN32
    WARN("Windows 无法稳定构造无权限文件，SKIP");
#else
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-explicit-find");
    const auto file = tree.root / "denied.txt";
    write_text(file, "x\n");
    tree.deny(file);
    REQUIRE(open_denied(file));
    const auto r = run_encx({"find", "--json", file.string()});
    REQUIRE(r.exit_code == 5);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "permission_denied");
    CHECK(j["result"]["files"][0]["ok"] == false);
    CHECK(j["result"]["files"][0]["error"]["code"] == "permission_denied");
    const auto human = run_encx({"find", file.string()});
    CHECK(human.exit_code == 5);
    CHECK(human.err.find("权限不足") != std::string::npos);
#endif
}

TEST_CASE("§2.8 示例 6：inspect --control-characters 夹具 count=0") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "--control-characters", kMainRel});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("Control chars:") != std::string::npos);
    CHECK(strip_cr(r.out).find("Control chars: 0") != std::string::npos);
}

TEST_CASE("inspect --control-characters --json 夹具无控制字符") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "--json", "--control-characters", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["version"] == "0.9.1");
    CHECK(j["result"]["files"][0]["has_control_characters"] == false);
    CHECK(j["result"]["files"][0]["control_character_count"] == 0);
}

TEST_CASE("-q inspect --control-characters 仍三列") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "-q", "--control-characters", kMainRel});
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("utf-8 lf") != std::string::npos);
    CHECK(out.find("Control chars") == std::string::npos);
}

TEST_CASE("inspect --control-characters ESC 仍为 utf-8 count=1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v03-esc.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const char raw[] = {'a', '\x1b', 'b', '\n'};
        out.write(raw, sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", "--control-characters", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8");
    CHECK(j["result"]["files"][0]["has_control_characters"] == true);
    CHECK(j["result"]["files"][0]["control_character_count"] == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("inspect --control-characters NUL+ESC 为 binary count>=2") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v03-nul-esc.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char raw[] = {'h', 'i', 0x00, 0x1b, 'z'};
        out.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", "--control-characters", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["binary"] == true);
    CHECK(j["result"]["files"][0]["encoding"].is_null());
    CHECK(j["result"]["files"][0]["has_control_characters"] == true);
    CHECK(j["result"]["files"][0]["control_character_count"] >= 2);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("inspect --control-characters TAB/LF/CR 不计") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v03-tab.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const char raw[] = {'a', '\t', 'b', '\r', '\n'};
        out.write(raw, sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", "--control-characters", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["control_character_count"] == 0);
    CHECK(j["result"]["files"][0]["has_control_characters"] == false);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("inspect --control-characters UTF-8 C1 U+0080 计 1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v03-c1.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char raw[] = {0xc2, 0x80, 'a', '\n'};
        out.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", "--control-characters", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8");
    CHECK(j["result"]["files"][0]["control_character_count"] == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("inspect --control-characters DEL 计 1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v03-del.txt";
    {
        std::ofstream out(tmp, std::ios::binary);
        const char raw[] = {'a', '\x7f', '\n'};
        out.write(raw, sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", "--control-characters", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["control_character_count"] == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find --control-characters → 退出码 2") {
    const auto r = run_encx({"find", "--control-characters", kMainRel});
    CHECK(r.exit_code == 2);
}

TEST_CASE("§2.9 示例 7：find --exclude *.bin 夹具树") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"find", "--exclude", "*.bin", "samples/fixtures/tree"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).empty());
}

TEST_CASE("未指定 --exclude 时 JSON 无 exclude 键") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "--json", kMainRel});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK_FALSE(j["result"].contains("exclude"));
}

TEST_CASE("空 --exclude 退出 3 invalid_exclude") {
    const auto r = run_encx({"find", "--json", "--exclude", "", kMainRel});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "invalid_exclude");
}

TEST_CASE("非法 glob --exclude 退出 3") {
    const auto r = run_encx({"inspect", "--json", "--exclude", "[", kMainRel});
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "invalid_exclude");
    CHECK(j["result"].is_null());
}

TEST_CASE("--exclude 缺值退出 2") {
    const auto r = run_encx({"find", "--exclude"});
    CHECK(r.exit_code == 2);
}

TEST_CASE("find --exclude *.bin 跳过非 utf-8 扩展名") {
    const auto root = std::filesystem::temp_directory_path() / "encx-v04-exclude-bin";
    std::error_code ec;
    std::filesystem::remove_all(root, ec);
    std::filesystem::create_directories(root / "nested");
    {
        std::ofstream keep(root / "keep.txt", std::ios::binary);
        keep << "hello\n";
        std::ofstream noise(root / "noise.bin", std::ios::binary);
        const char raw[] = {'h', 'i', '\0'};
        noise.write(raw, 3);
        std::ofstream nested(root / "nested" / "deep.bin", std::ios::binary);
        nested.write(raw, 3);
    }
    const auto hit = run_encx({"find", "--json", root.string()});
    CHECK(hit.exit_code == 1);
    const auto hitj = nlohmann::json::parse(strip_cr(hit.out));
    CHECK(hitj["result"]["match_count"] == 2);

    const auto skip = run_encx({"find", "--json", "--exclude", "*.bin", root.string()});
    CHECK(skip.exit_code == 0);
    const auto skipj = nlohmann::json::parse(strip_cr(skip.out));
    CHECK(skipj["result"]["match_count"] == 0);
    CHECK(skipj["result"]["files"].empty());
    CHECK(skipj["result"]["exclude"] == nlohmann::json::array({"*.bin"}));

    const auto cs = run_encx({"find", "--exclude", "*.BIN", root.string()});
    CHECK(cs.exit_code == 1);

    std::filesystem::remove_all(root, ec);
}

TEST_CASE("扫描根自身不参与 glob") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v04-root.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const char raw[] = {'h', 'i', '\0'};
        out.write(raw, 3);
    }
    const auto r = run_encx({"find", "--json", "--exclude", "*.bin", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["match_count"] == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("命中目录不下钻") {
    const auto root = std::filesystem::temp_directory_path() / "encx-v04-skipdir";
    std::error_code ec;
    std::filesystem::remove_all(root, ec);
    std::filesystem::create_directories(root / "build");
    {
        std::ofstream keep(root / "keep.txt", std::ios::binary);
        keep << "ok\n";
        std::ofstream hidden(root / "build" / "secret.bin", std::ios::binary);
        const char raw[] = {'h', 'i', '\0'};
        hidden.write(raw, 3);
    }
    const auto r = run_encx({"find", "--json", "--exclude", "build", root.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["match_count"] == 0);
    std::filesystem::remove_all(root, ec);
}

TEST_CASE("convert --dry-run --exclude 不列出被跳过文件") {
    const auto root = std::filesystem::temp_directory_path() / "encx-v04-convert-ex";
    std::error_code ec;
    std::filesystem::remove_all(root, ec);
    std::filesystem::create_directories(root);
    {
        std::ofstream keep(root / "keep.txt", std::ios::binary);
        keep << "hello\n";
        std::ofstream skip(root / "skip.tmp", std::ios::binary);
        skip << "world\n";
    }
    const auto r = run_encx(
        {"convert", "--json", "--dry-run", "--from", "utf-8", "--to", "utf-8-bom", "--exclude", "*.tmp", root.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    REQUIRE(j["result"]["files"].size() == 1);
    CHECK(j["result"]["files"][0]["path"].get<std::string>().find("keep.txt") != std::string::npos);
    CHECK(j["result"]["exclude"] == nlohmann::json::array({"*.tmp"}));
    std::filesystem::remove_all(root, ec);
}

TEST_CASE("inspect --exclude 多模式 OR") {
    const auto root = std::filesystem::temp_directory_path() / "encx-v04-or";
    std::error_code ec;
    std::filesystem::remove_all(root, ec);
    std::filesystem::create_directories(root);
    {
        std::ofstream a(root / "a.txt", std::ios::binary);
        a << "a\n";
        std::ofstream b(root / "b.tmp", std::ios::binary);
        b << "b\n";
        std::ofstream c(root / "c.bin", std::ios::binary);
        c << "c\n";
    }
    const auto r =
        run_encx({"inspect", "--json", "--exclude", "*.tmp", "--exclude", "*.bin", root.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    REQUIRE(j["result"]["files"].size() == 1);
    CHECK(j["result"]["files"][0]["path"].get<std::string>().find("a.txt") != std::string::npos);
    std::filesystem::remove_all(root, ec);
}

TEST_CASE("§2.9 示例 8：inspect - 喂 utf-8") {
    const auto r = run_encx({"inspect", "-"}, "hello\n");
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("File:") != std::string::npos);
    CHECK(out.find("-") != std::string::npos);
    CHECK(out.find("UTF-8") != std::string::npos);
    CHECK(out.find("LF") != std::string::npos);
}

TEST_CASE("inspect - --json path 为 -") {
    const auto r = run_encx({"inspect", "--json", "-"}, "hello\n");
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["version"] == "0.9.1");
    CHECK(j["result"]["files"][0]["path"] == "-");
    CHECK(j["result"]["files"][0]["encoding"] == "utf-8");
    CHECK(j["result"]["files"][0]["newline"] == "lf");
}

TEST_CASE("- 与真实路径混用 → 退出码 2") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", kMainRel, "-", "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

TEST_CASE("多个 - → 退出码 2") {
    const auto r = run_encx({"find", "-", "-", "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("§2.9 示例 9：convert - --dry-run 不吐转换体") {
    const auto r = run_encx({"convert", "-", "--to", "utf-8-bom", "--dry-run"}, "hello\n");
    CHECK(r.exit_code == 0);
    const auto out = strip_cr(r.out);
    CHECK(out.find("would convert -") != std::string::npos);
    CHECK(out.find("utf-8 -> utf-8-bom") != std::string::npos);
    CHECK(r.out.find('\xef') == std::string::npos);
}

TEST_CASE("convert - 人类轨 stdout 为转码字节") {
    const auto r = run_encx({"convert", "-", "--to", "utf-8-bom"}, "hello\n");
    CHECK(r.exit_code == 0);
    REQUIRE(r.out.size() >= 9);
    CHECK(static_cast<unsigned char>(r.out[0]) == 0xef);
    CHECK(static_cast<unsigned char>(r.out[1]) == 0xbb);
    CHECK(static_cast<unsigned char>(r.out[2]) == 0xbf);
    CHECK(r.out.substr(3) == "hello\n");
    CHECK(r.out.find("converted") == std::string::npos);
}

TEST_CASE("convert - utf-16le 不写 BOM") {
    const auto r = run_encx({"convert", "-", "--from", "utf-8", "--to", "utf-16le"}, "a");
    CHECK(r.exit_code == 0);
    REQUIRE(r.out.size() == 2);
    CHECK(static_cast<unsigned char>(r.out[0]) == 'a');
    CHECK(static_cast<unsigned char>(r.out[1]) == 0);
}

TEST_CASE("newline - 人类轨 stdout 为 CRLF") {
    const auto r = run_encx({"newline", "-", "--to", "crlf"}, "a\nb\n");
    CHECK(r.exit_code == 0);
    CHECK(r.out == "a\r\nb\r\n");
}

TEST_CASE("find - 喂 utf-8-bom 列出并退出 1") {
    const std::string bom = "\xef\xbb\xbfhello\n";
    const auto r = run_encx({"find", "-"}, bom);
    CHECK(r.exit_code == 1);
    CHECK(strip_cr(r.out).find("- utf-8-bom") != std::string::npos);
}

TEST_CASE("convert - binary → 退出码 3 不吐转换体") {
    const std::string bin("hi\0", 3);
    const auto r = run_encx({"convert", "-", "--to", "utf-8", "--json"}, bin);
    CHECK(r.exit_code == 3);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "binary_file");
    CHECK(j["result"]["files"][0]["path"] == "-");
}

TEST_CASE("§2.9 示例 10：convert --to gb18030 --dry-run 不改夹具") {
    REQUIRE(fixture_exists(kMainRel));
    const auto before = read_file_bytes(repo_path(kMainRel));
    const auto r = run_encx({"convert", kMainRel, "--from", "utf-8", "--to", "gb18030", "--dry-run"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("gb18030") != std::string::npos);
    CHECK(read_file_bytes(repo_path(kMainRel)) == before);
}

TEST_CASE("inspect 四字节 GB18030") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v06-gb18030.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char raw[] = {0x81, 0x30, 0x81, 0x30};
        out.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"inspect", "--json", tmp.string()});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["version"] == "0.9.1");
    CHECK(j["result"]["files"][0]["encoding"] == "gb18030");
    CHECK(j["result"]["files"][0]["binary"] == false);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("find 列出 gb18030 并退出 1") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v06-find-gb18030.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char raw[] = {0x81, 0x30, 0x81, 0x30};
        out.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"find", "--json", tmp.string()});
    CHECK(r.exit_code == 1);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["encoding"] == "gb18030");
    CHECK(j["result"]["match_count"] == 1);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("§2.9 示例 12：find --not gbk 夹具纯 ASCII") {
    REQUIRE(fixture_exists(kMainRel));
    const auto src = repo_path(kMainRel);
    const auto before = read_file_bytes(src);
    const auto r = run_encx({"find", "--not", "gbk", kMainRel});
    CHECK(r.exit_code == 1);
    CHECK(strip_cr(r.out) == std::string(kMainRel) + " utf-8\n");
    CHECK(read_file_bytes(src) == before);
}

TEST_CASE("v0.8 find --not 白名单严格比较") {
    const auto dir = std::filesystem::temp_directory_path() / "encx-v08-not";
    std::error_code ec;
    std::filesystem::remove_all(dir, ec);
    std::filesystem::create_directories(dir);

    auto write_bytes = [&](const char* name, const unsigned char* data, std::size_t n) {
        std::ofstream out(dir / name, std::ios::binary);
        out.write(reinterpret_cast<const char*>(data), static_cast<std::streamsize>(n));
    };
    const unsigned char ascii[] = {'h', 'i', '\n'};
    const unsigned char bom[] = {0xef, 0xbb, 0xbf, 'a', '\n'};
    const unsigned char le[] = {0x61, 0x00, 0x0a, 0x00};
    const unsigned char be[] = {0x00, 0x61, 0x00, 0x0a};
    const unsigned char gbk[] = {0xd6, 0xd0};
    const unsigned char gb18030[] = {0x81, 0x30, 0x81, 0x30};
    const unsigned char bin[] = {0x00, 0x01, 0xff};
    write_bytes("ascii.txt", ascii, sizeof(ascii));
    write_bytes("bom.txt", bom, sizeof(bom));
    write_bytes("le.txt", le, sizeof(le));
    write_bytes("be.txt", be, sizeof(be));
    write_bytes("gbk.txt", gbk, sizeof(gbk));
    write_bytes("gb18030.txt", gb18030, sizeof(gb18030));
    write_bytes("bin.txt", bin, sizeof(bin));
    {
        std::ofstream out(dir / "empty.txt", std::ios::binary);
    }

    auto run_not = [&](const std::string& enc, const char* file) {
        return run_encx({"find", "--json", "--not", enc, (dir / file).string()});
    };
    auto expect_miss = [&](const std::string& enc, const char* file, const char* canonical) {
        const auto r = run_not(enc, file);
        CHECK(r.exit_code == 0);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["version"] == "0.9.1");
        CHECK(j["ok"] == true);
        CHECK(j["result"]["not"] == canonical);
        CHECK(j["result"]["match_count"] == 0);
        CHECK(j["result"]["files"].empty());
        CHECK(j["error"].is_null());
    };
    auto expect_hit = [&](const std::string& enc, const char* file, const char* canonical, const char* encoding) {
        const auto before = read_file_bytes(dir / file);
        const auto r = run_not(enc, file);
        CHECK(r.exit_code == 1);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["ok"] == false);
        CHECK(j["error"]["code"] == "not_utf8");
        CHECK(j["error"]["message"] == std::string("发现 1 个非 ") + canonical + " 文件");
        CHECK(j["result"]["not"] == canonical);
        CHECK(j["result"]["match_count"] == 1);
        CHECK(j["result"]["files"].size() == 1);
        CHECK(j["result"]["files"][0]["ok"] == true);
        CHECK(j["result"]["files"][0]["encoding"] == encoding);
        CHECK(read_file_bytes(dir / file) == before);
    };

    expect_miss("utf-8", "ascii.txt", "utf-8");
    expect_miss("utf-8-bom", "bom.txt", "utf-8-bom");
    expect_miss("utf-16le", "le.txt", "utf-16le");
    expect_miss("utf-16be", "be.txt", "utf-16be");
    expect_miss("gbk", "gbk.txt", "gbk");
    expect_miss("gb18030", "gb18030.txt", "gb18030");

    expect_hit("gb18030", "gbk.txt", "gb18030", "gbk");
    expect_hit("gbk", "gb18030.txt", "gbk", "gb18030");
    expect_hit("utf-8-bom", "ascii.txt", "utf-8-bom", "utf-8");
    expect_hit("utf-8", "bom.txt", "utf-8", "utf-8-bom");
    expect_hit("utf-16be", "le.txt", "utf-16be", "utf-16le");
    expect_hit("utf-16le", "be.txt", "utf-16le", "utf-16be");

    expect_miss("utf8", "ascii.txt", "utf-8");
    expect_miss("utf8-bom", "bom.txt", "utf-8-bom");
    expect_miss("utf-16-le", "le.txt", "utf-16le");
    expect_miss("UTF-16-BE", "be.txt", "utf-16be");
    expect_hit("gb-18030", "gbk.txt", "gb18030", "gbk");
    expect_hit("gbk", "ascii.txt", "gbk", "utf-8");
    expect_hit("gbk", "empty.txt", "gbk", "utf-8");
    expect_miss("utf-8", "empty.txt", "utf-8");

    {
        const auto r = run_not("gbk", "bin.txt");
        CHECK(r.exit_code == 1);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["result"]["not"] == "gbk");
        CHECK(j["result"]["files"][0]["encoding"].is_null());
        CHECK(j["result"]["files"][0]["binary"] == true);
        CHECK(j["error"]["code"] == "not_utf8");
    }
    {
        const auto missing = (dir / "no-such.txt").string();
        const auto r = run_encx({"find", "--json", "--not", "latin-1", missing});
        CHECK(r.exit_code == 2);
        const auto j = nlohmann::json::parse(strip_cr(r.out));
        CHECK(j["error"]["code"] == "usage_error");
        CHECK(j["result"].is_null());
        CHECK_FALSE(std::filesystem::exists(dir / "no-such.txt", ec));
    }
    {
        const auto before = read_file_bytes(dir / "ascii.txt");
        const auto r = run_encx({"find", "--not", "shift-jis", (dir / "ascii.txt").string()});
        CHECK(r.exit_code == 2);
        CHECK(read_file_bytes(dir / "ascii.txt") == before);
    }
    {
        const auto r = run_encx({"find", "--json", "--not", "auto", (dir / "ascii.txt").string()});
        CHECK(r.exit_code == 2);
        CHECK(nlohmann::json::parse(strip_cr(r.out))["error"]["code"] == "usage_error");
    }
    {
        const auto r = run_encx({"find", "--not", "gbk", (dir / "no-such.txt").string()});
        CHECK(r.exit_code == 4);
    }

    std::filesystem::remove_all(dir, ec);
}

TEST_CASE("convert --to latin-1 → 退出码 2") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"convert", kMainRel, "--to", "latin-1", "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("convert --from/--to gb18030 别名合法") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v06-convert-gb18030.bin";
    {
        std::ofstream out(tmp, std::ios::binary);
        const unsigned char raw[] = {0x81, 0x30, 0x81, 0x30};
        out.write(reinterpret_cast<const char*>(raw), sizeof(raw));
    }
    const auto r = run_encx({"convert", tmp.string(), "--from", "GB-18030", "--to", "utf-8", "--dry-run", "--json"});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["result"]["files"][0]["encoding_from"] == "gb18030");
    CHECK(j["result"]["files"][0]["encoding_to"] == "utf-8");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("§2.9 示例 11：convert --backup --dry-run 不改夹具且无 .bak") {
    REQUIRE(fixture_exists(kMainRel));
    const auto src = repo_path(kMainRel);
    const auto bak = std::filesystem::path(src.string() + ".bak");
    const auto before = read_file_bytes(src);
    std::error_code ec;
    const bool bak_existed = std::filesystem::exists(bak, ec);
    const auto r = run_encx(
        {"convert", kMainRel, "--from", "utf-8", "--to", "utf-8-bom", "--backup", "--dry-run"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("would convert") != std::string::npos);
    CHECK(read_file_bytes(src) == before);
    if (!bak_existed) {
        CHECK(!std::filesystem::exists(bak, ec));
    }
}

TEST_CASE("convert --backup 实写：.bak 字节与原文相同") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-backup.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("hi\n", 3);
    }
    const auto original = read_file_bytes(tmp);
    const auto r = run_encx({"convert", tmp.string(), "--from", "utf-8", "--to", "utf-8-bom", "--backup", "--json"});
    CHECK(r.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["version"] == "0.9.1");
    CHECK(j["ok"] == true);
    CHECK(j["result"]["files"][0]["changed"] == true);
    CHECK(!j["result"].contains("backup"));
    CHECK(!j["result"]["files"][0].contains("backup"));
    CHECK(read_file_bytes(bak) == original);
    const auto after = read_file_bytes(tmp);
    REQUIRE(after.size() == 6);
    CHECK(after[0] == std::byte{0xef});
    CHECK(after[1] == std::byte{0xbb});
    CHECK(after[2] == std::byte{0xbf});
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
    std::filesystem::remove(bak, ec);
}

TEST_CASE("convert --backup --dry-run 临时文件无 .bak") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-backup-dry.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("hi\n", 3);
    }
    std::error_code ec;
    std::filesystem::remove(bak, ec);
    const auto before = read_file_bytes(tmp);
    const auto r = run_encx({"convert", tmp.string(), "--to", "utf-8-bom", "--backup", "--dry-run"});
    CHECK(r.exit_code == 0);
    CHECK(read_file_bytes(tmp) == before);
    CHECK(!std::filesystem::exists(bak, ec));
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("convert --backup changed=false 不写 .bak") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-backup-unchanged.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("hi\n", 3);
    }
    std::error_code ec;
    std::filesystem::remove(bak, ec);
    const auto r = run_encx({"convert", tmp.string(), "--from", "utf-8", "--to", "utf-8", "--backup"});
    CHECK(r.exit_code == 0);
    CHECK(!std::filesystem::exists(bak, ec));
    std::filesystem::remove(tmp, ec);
}

TEST_CASE("convert --backup 覆盖已有 .bak") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-backup-overwrite.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("orig\n", 5);
    }
    {
        std::ofstream out(bak, std::ios::binary);
        out.write("STALE", 5);
    }
    const auto original = read_file_bytes(tmp);
    const auto r = run_encx({"convert", tmp.string(), "--to", "utf-8-bom", "--backup"});
    CHECK(r.exit_code == 0);
    CHECK(read_file_bytes(bak) == original);
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
    std::filesystem::remove(bak, ec);
}

TEST_CASE("newline --backup 实写：.bak 为原文 LF") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-nl-backup.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("a\nb\n", 4);
    }
    const auto original = read_file_bytes(tmp);
    const auto r = run_encx({"newline", tmp.string(), "--to", "crlf", "--backup"});
    CHECK(r.exit_code == 0);
    CHECK(read_file_bytes(bak) == original);
    const auto after = read_file_bytes(tmp);
    REQUIRE(after.size() == 6);
    CHECK(after[1] == std::byte{'\r'});
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
    std::filesystem::remove(bak, ec);
}

TEST_CASE("convert - --backup → 退出码 2") {
    const auto r = run_encx({"convert", "-", "--to", "utf-8-bom", "--backup", "--json"}, "hello\n");
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["result"].is_null());
}

TEST_CASE("newline - --backup → 退出码 2") {
    const auto r = run_encx({"newline", "-", "--to", "crlf", "--backup", "--json"}, "a\n");
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("inspect --backup → 退出码 2") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"inspect", "--backup", kMainRel, "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("find --backup → 退出码 2") {
    REQUIRE(fixture_exists(kMainRel));
    const auto r = run_encx({"find", "--backup", kMainRel, "--json"});
    CHECK(r.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(r.out));
    CHECK(j["error"]["code"] == "usage_error");
}

TEST_CASE("convert --backup utf-16le 写回无 BOM") {
    const auto tmp = std::filesystem::temp_directory_path() / "encx-v07-utf16-backup.txt";
    const auto bak = std::filesystem::path(tmp.string() + ".bak");
    {
        std::ofstream out(tmp, std::ios::binary);
        out.write("a", 1);
    }
    const auto original = read_file_bytes(tmp);
    const auto r = run_encx({"convert", tmp.string(), "--from", "utf-8", "--to", "utf-16le", "--backup"});
    CHECK(r.exit_code == 0);
    CHECK(read_file_bytes(bak) == original);
    const auto after = read_file_bytes(tmp);
    REQUIRE(after.size() == 2);
    CHECK(after[0] == std::byte{'a'});
    CHECK(after[1] == std::byte{0});
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
    std::filesystem::remove(bak, ec);
}

#ifndef _WIN32

namespace {

bool path_has(const nlohmann::json& file, std::string_view token) {
    return file["path"].get<std::string>().find(token) != std::string::npos;
}

void expect_top_permission(const std::vector<std::string>& args) {
    std::vector<std::string> json_args = args;
    json_args.insert(json_args.begin() + 1, "--json");
    const auto jrun = run_encx(json_args);
    REQUIRE(jrun.exit_code == 5);
    const auto j = nlohmann::json::parse(strip_cr(jrun.out));
    CHECK(j["version"] == "0.9.1");
    CHECK(j["ok"] == false);
    CHECK(j["error"]["code"] == "permission_denied");
    REQUIRE(j["result"]["files"].is_array());
    REQUIRE_FALSE(j["result"]["files"].empty());
    CHECK(j["result"]["files"][0]["ok"] == false);
    CHECK(j["result"]["files"][0]["error"]["code"] == "permission_denied");
    const auto human = run_encx(args);
    CHECK(human.exit_code == 5);
    CHECK((human.err.find("权限不足") != std::string::npos || human.err.find("无法遍历") != std::string::npos));
    CHECK(human.out.find("hidden") == std::string::npos);
}

}  // namespace

TEST_CASE("不可读扫描根是顶层 permission_denied") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-root");
    const auto hidden = tree.root / "hidden.txt";
    write_text(hidden, "secret\n");
    const auto before = read_file_bytes(hidden);
    tree.deny(tree.root);
    REQUIRE(listing_denied(tree.root));
    const auto root = tree.root.string();
    expect_top_permission({"inspect", root});
    expect_top_permission({"find", root});
    expect_top_permission({"convert", root, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run"});
    expect_top_permission({"newline", root, "--to", "crlf", "--dry-run"});
    tree.restore();
    CHECK(read_file_bytes(hidden) == before);
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(hidden.string() + ".bak")));
}

TEST_CASE("不可读显式文件在四条命令上都是顶层 permission_denied") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-file");
    const auto file = tree.root / "denied.txt";
    write_text(file, "no\n");
    const auto before = read_file_bytes(file);
    tree.deny(file);
    REQUIRE(open_denied(file));
    const auto path = file.string();
    expect_top_permission({"inspect", path});
    expect_top_permission({"find", path});
    expect_top_permission({"convert", path, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run"});
    expect_top_permission({"newline", path, "--to", "crlf", "--dry-run"});
    tree.restore();
    CHECK(read_file_bytes(file) == before);
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(file.string() + ".bak")));
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(file.string() + ".encx.tmp")));
}

TEST_CASE("深层不可读目录可见且可读兄弟继续") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-deep-dir");
    const auto ok = tree.root / "ok.txt";
    write_text(ok, "hi\n");
    const auto hidden = tree.root / "secret" / "hidden.txt";
    write_text(hidden, "hidden\n");
    const auto ok_before = read_file_bytes(ok);
    const auto hidden_before = read_file_bytes(hidden);
    tree.deny(tree.root / "secret");
    REQUIRE(listing_denied(tree.root / "secret"));
    std::error_code parent_ec;
    std::filesystem::directory_iterator parent(tree.root, parent_ec);
    REQUIRE_FALSE(parent_ec);
    REQUIRE(parent != std::filesystem::directory_iterator{});
    const auto root = tree.root.string();

    const auto insp = run_encx({"inspect", "--json", root});
    REQUIRE(insp.exit_code == 1);
    const auto ij = nlohmann::json::parse(strip_cr(insp.out));
    CHECK(ij["error"]["code"] == "partial_failure");
    bool saw_ok = false;
    bool saw_secret = false;
    bool saw_hidden = false;
    for (const auto& f : ij["result"]["files"]) {
        if (path_has(f, "ok.txt")) {
            saw_ok = true;
            CHECK(f["ok"] == true);
            CHECK(f["encoding"] == "utf-8");
        }
        if (path_has(f, "hidden.txt")) {
            saw_hidden = true;
        }
        if (path_has(f, "secret") && f["ok"] == false) {
            saw_secret = true;
            CHECK(f["error"]["code"] == "partial_failure");
            CHECK(f["error"]["message"].get<std::string>().find("权限不足") != std::string::npos);
        }
    }
    CHECK(saw_ok);
    CHECK(saw_secret);
    CHECK_FALSE(saw_hidden);
    const auto human = run_encx({"inspect", root});
    CHECK(human.exit_code == 1);
    CHECK(human.out.find("ok.txt") != std::string::npos);
    CHECK(human.err.find("权限不足") != std::string::npos);
    CHECK(human.out.find("hidden.txt") == std::string::npos);

    const auto found = run_encx({"find", "--json", root});
    REQUIRE(found.exit_code == 1);
    const auto fj = nlohmann::json::parse(strip_cr(found.out));
    CHECK(fj["error"]["code"] == "partial_failure");
    CHECK(fj["result"]["match_count"] == 0);
    bool find_secret = false;
    for (const auto& f : fj["result"]["files"]) {
        CHECK_FALSE(path_has(f, "ok.txt"));
        CHECK_FALSE(path_has(f, "hidden.txt"));
        if (path_has(f, "secret")) {
            find_secret = true;
            CHECK(f["error"]["code"] == "partial_failure");
        }
    }
    CHECK(find_secret);

    const auto conv = run_encx({"convert", "--json", root, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run"});
    REQUIRE(conv.exit_code == 1);
    const auto cj = nlohmann::json::parse(strip_cr(conv.out));
    CHECK(cj["result"]["dry_run"] == true);
    CHECK(cj["error"]["code"] == "partial_failure");
    bool conv_ok = false;
    for (const auto& f : cj["result"]["files"]) {
        if (path_has(f, "ok.txt")) {
            conv_ok = true;
            CHECK(f["ok"] == true);
            CHECK(f["changed"] == true);
        }
        if (path_has(f, "hidden.txt")) {
            CHECK(false);
        }
    }
    CHECK(conv_ok);
    const auto conv_human = run_encx({"convert", root, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run"});
    CHECK(conv_human.exit_code == 1);
    CHECK(conv_human.out.find("would convert") != std::string::npos);
    CHECK(conv_human.err.find("权限不足") != std::string::npos);

    const auto nl = run_encx({"newline", "--json", root, "--to", "crlf", "--dry-run"});
    REQUIRE(nl.exit_code == 1);
    const auto nj = nlohmann::json::parse(strip_cr(nl.out));
    CHECK(nj["result"]["dry_run"] == true);
    bool nl_ok = false;
    for (const auto& f : nj["result"]["files"]) {
        if (path_has(f, "ok.txt")) {
            nl_ok = true;
            CHECK(f["ok"] == true);
            CHECK(f["changed"] == true);
        }
    }
    CHECK(nl_ok);
    tree.restore();
    CHECK(read_file_bytes(ok) == ok_before);
    CHECK(read_file_bytes(hidden) == hidden_before);
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(ok.string() + ".bak")));
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(ok.string() + ".encx.tmp")));
}

TEST_CASE("深层不可读文件可见且可读兄弟继续") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-deep-file");
    const auto ok = tree.root / "ok.txt";
    const auto denied = tree.root / "denied.txt";
    write_text(ok, "hi\n");
    write_text(denied, "no\n");
    const auto ok_before = read_file_bytes(ok);
    const auto denied_before = read_file_bytes(denied);
    tree.deny(denied);
    REQUIRE(open_denied(denied));
    const auto root = tree.root.string();

    const auto insp = run_encx({"inspect", "--json", root});
    REQUIRE(insp.exit_code == 1);
    const auto ij = nlohmann::json::parse(strip_cr(insp.out));
    CHECK(ij["error"]["code"] == "partial_failure");
    bool saw_ok = false;
    bool saw_denied = false;
    for (const auto& f : ij["result"]["files"]) {
        if (path_has(f, "ok.txt")) {
            saw_ok = true;
            CHECK(f["ok"] == true);
            CHECK(f["encoding"] == "utf-8");
        }
        if (path_has(f, "denied.txt")) {
            saw_denied = true;
            CHECK(f["ok"] == false);
            CHECK(f["error"]["code"] == "partial_failure");
            CHECK(f["error"]["message"].get<std::string>().find("权限不足") != std::string::npos);
        }
    }
    CHECK(saw_ok);
    CHECK(saw_denied);
    const auto human = run_encx({"inspect", root});
    CHECK(human.exit_code == 1);
    CHECK(human.out.find("ok.txt") != std::string::npos);
    CHECK(human.err.find("权限不足") != std::string::npos);
    CHECK(human.err.find("denied.txt") != std::string::npos);

    const auto found = run_encx({"find", "--json", root});
    REQUIRE(found.exit_code == 1);
    const auto fj = nlohmann::json::parse(strip_cr(found.out));
    CHECK(fj["result"]["match_count"] == 0);
    bool find_denied = false;
    for (const auto& f : fj["result"]["files"]) {
        CHECK_FALSE(path_has(f, "ok.txt"));
        if (path_has(f, "denied.txt")) {
            find_denied = true;
            CHECK(f["error"]["code"] == "partial_failure");
        }
    }
    CHECK(find_denied);

    const auto conv = run_encx({"convert", "--json", root, "--from", "utf-8", "--to", "utf-8-bom", "--dry-run"});
    REQUIRE(conv.exit_code == 1);
    const auto cj = nlohmann::json::parse(strip_cr(conv.out));
    bool conv_ok = false;
    bool conv_denied = false;
    for (const auto& f : cj["result"]["files"]) {
        if (path_has(f, "ok.txt")) {
            conv_ok = true;
            CHECK(f["changed"] == true);
            CHECK(f["encoding_to"] == "utf-8-bom");
        }
        if (path_has(f, "denied.txt")) {
            conv_denied = true;
            CHECK(f["ok"] == false);
            CHECK(f["error"]["code"] == "partial_failure");
        }
    }
    CHECK(conv_ok);
    CHECK(conv_denied);

    const auto nl = run_encx({"newline", root, "--to", "crlf", "--dry-run"});
    CHECK(nl.exit_code == 1);
    CHECK(nl.out.find("would rewrite newlines") != std::string::npos);
    CHECK(nl.out.find("ok.txt") != std::string::npos);
    CHECK(nl.err.find("权限不足") != std::string::npos);

    tree.restore();
    CHECK(read_file_bytes(ok) == ok_before);
    CHECK(read_file_bytes(denied) == denied_before);
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(ok.string() + ".bak")));
    CHECK_FALSE(std::filesystem::exists(std::filesystem::path(denied.string() + ".encx.tmp")));
}

TEST_CASE("exclude 命中的不可读文件不打开也不改变其它结果") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermTree tree("encx-v072-exclude");
    write_text(tree.root / "ok.txt", "hi\n");
    write_text(tree.root / "b.txt", "yo\n");
    const auto skipped = tree.root / "skip.bin";
    write_text(skipped, "bin");
    tree.deny(skipped);
    REQUIRE(open_denied(skipped));
    const auto root = tree.root.string();
    const auto insp = run_encx({"inspect", "--json", "--exclude", "*.bin", root});
    REQUIRE(insp.exit_code == 0);
    const auto j = nlohmann::json::parse(strip_cr(insp.out));
    CHECK(j["ok"] == true);
    CHECK(j["error"].is_null());
    int n = 0;
    for (const auto& f : j["result"]["files"]) {
        CHECK(f["ok"] == true);
        CHECK_FALSE(path_has(f, "skip.bin"));
        ++n;
    }
    CHECK(n == 2);
    const auto found = run_encx({"find", "--exclude", "*.bin", root});
    CHECK(found.exit_code == 0);
    CHECK(strip_cr(found.out).empty());
}

#endif

namespace {

bool artifact_bytes(const std::string& s) {
    if (s.empty() || s.back() != '\n') {
        return false;
    }
    if (s.find('\r') != std::string::npos) {
        return false;
    }
    if (s.size() >= 3 && static_cast<unsigned char>(s[0]) == 0xEF && static_cast<unsigned char>(s[1]) == 0xBB &&
        static_cast<unsigned char>(s[2]) == 0xBF) {
        return false;
    }
    return true;
}

void expect_artifact_usage(const std::vector<std::string>& args) {
    const auto r = run_encx(args);
    std::string shown;
    for (const auto& a : args) {
        shown += a;
        shown.push_back(' ');
    }
    INFO(shown);
    CHECK(r.exit_code == 2);
    CHECK(r.out.empty());
    CHECK_FALSE(r.err.empty());
}

bool has_text(const std::string& s, std::string_view needle) {
    return s.find(needle) != std::string::npos;
}

}  // namespace

TEST_CASE("示例 13：completion bash 原始字节") {
    const auto r = run_encx({"completion", "bash"});
    CHECK(r.exit_code == 0);
    CHECK(r.err.empty());
    CHECK(artifact_bytes(r.out));
    CHECK(r.out == encx::docs::completion_script("bash"));
    CHECK(has_text(r.out, "_encx_complete"));
    CHECK(has_text(r.out, "complete -F _encx_complete encx"));
}

TEST_CASE("示例 14：man 原始字节与版本") {
    const auto ver = run_encx({"-V"});
    std::string version = ver.out;
    while (!version.empty() && (version.back() == '\n' || version.back() == '\r')) {
        version.pop_back();
    }
    const auto r = run_encx({"man"});
    CHECK(r.exit_code == 0);
    CHECK(r.err.empty());
    CHECK(artifact_bytes(r.out));
    CHECK(r.out == encx::docs::man_page());
    CHECK(has_text(r.out, ".TH ENCX 1 \"2026-10-22\" \""));
    CHECK(has_text(r.out, version));
    CHECK(version == "encx 0.9.1");
}

TEST_CASE("completion zsh 与 pwsh 原始字节") {
    const auto zsh = run_encx({"completion", "zsh"});
    const auto pwsh = run_encx({"completion", "pwsh"});
    CHECK(zsh.exit_code == 0);
    CHECK(pwsh.exit_code == 0);
    CHECK(artifact_bytes(zsh.out));
    CHECK(artifact_bytes(pwsh.out));
    CHECK(zsh.out == encx::docs::completion_script("zsh"));
    CHECK(pwsh.out == encx::docs::completion_script("pwsh"));
    CHECK(has_text(zsh.out, "compdef _encx encx"));
    CHECK(has_text(pwsh.out, "Register-ArgumentCompleter -Native -CommandName encx"));
    CHECK(zsh.out != pwsh.out);
}

TEST_CASE("工件 -q -v --no-color 不改变字节") {
    const auto plain = run_encx({"completion", "bash"});
    const auto quiet = run_encx({"-q", "completion", "bash"});
    const auto verbose = run_encx({"completion", "bash", "-vv"});
    const auto nocolor = run_encx({"--no-color", "completion", "bash", "--quiet"});
    CHECK(plain.exit_code == 0);
    CHECK(quiet.out == plain.out);
    CHECK(verbose.out == plain.out);
    CHECK(nocolor.out == plain.out);
    const auto man = run_encx({"man"});
    const auto man_q = run_encx({"man", "-q", "-v", "--no-color"});
    CHECK(man_q.exit_code == 0);
    CHECK(man_q.out == man.out);
    CHECK(artifact_bytes(man.out));
}

TEST_CASE("completion/man 的 help 与 version 仍是帮助和版本") {
    const auto help = run_encx({"completion", "--help"});
    CHECK(help.exit_code == 0);
    CHECK(has_text(help.out, "退出码"));
    CHECK(has_text(help.out, std::string(encx::cli::kExampleCompletionBash)));
    CHECK_FALSE(has_text(help.out, "_encx_complete"));
    const auto man_help = run_encx({"man", "-h"});
    CHECK(man_help.exit_code == 0);
    CHECK(has_text(man_help.out, std::string(encx::cli::kExampleMan)));
    CHECK_FALSE(has_text(man_help.out, ".TH ENCX"));
    const auto ver = run_encx({"completion", "bash", "-V"});
    CHECK(ver.exit_code == 0);
    CHECK(has_text(strip_cr(ver.out), "encx 0.9.1"));
    CHECK_FALSE(has_text(ver.out, "_encx_complete"));
    const auto man_ver = run_encx({"man", "--version"});
    CHECK(man_ver.exit_code == 0);
    CHECK(has_text(strip_cr(man_ver.out), "encx 0.9.1"));
    CHECK_FALSE(has_text(man_ver.out, ".TH ENCX"));
}

TEST_CASE("工件非法、缺失、多余参数与数据选项") {
    const std::vector<std::vector<std::string>> cases = {
        {"completion"},
        {"completion", "fish"},
        {"completion", "powershell"},
        {"completion", "cmd"},
        {"completion", "Bash"},
        {"completion", "bash", "zsh"},
        {"completion", "bash", "extra"},
        {"man", "extra"},
        {"man", "bash"},
        {"man", "completion"},
        {"completion", "bash", "--dry-run"},
        {"completion", "bash", "--backup"},
        {"completion", "bash", "--from", "auto"},
        {"completion", "bash", "--to", "utf-8"},
        {"completion", "--exclude", "*.bin", "bash"},
        {"completion", "bash", "--not", "utf-8"},
        {"completion", "bash", "--expect-encoding", "utf-8"},
        {"completion", "bash", "--expect-newline", "lf"},
        {"completion", "bash", "--control-characters"},
        {"man", "--dry-run"},
        {"man", "--backup"},
        {"man", "--from", "auto"},
        {"man", "--to", "lf"},
        {"man", "--not", "utf-8"},
        {"man", "--exclude", "*.bin"},
        {"man", "--control-characters"},
        {"man", "--expect-encoding", "utf-8"},
        {"man", "--expect-newline", "lf"},
    };
    for (const auto& args : cases) {
        expect_artifact_usage(args);
    }
}

TEST_CASE("工件 --json 不同位置都不输出 envelope") {
    const std::vector<std::vector<std::string>> cases = {
        {"--json", "completion", "bash"},
        {"completion", "--json", "bash"},
        {"completion", "bash", "--json"},
        {"--json", "completion"},
        {"completion", "--json"},
        {"--json", "man"},
        {"man", "--json"},
        {"--json", "man", "extra"},
        {"completion", "--json", "--dry-run"},
        {"man", "--json", "--backup"},
        {"--json", "completion", "bash", "--from", "utf-8"},
    };
    for (const auto& args : cases) {
        expect_artifact_usage(args);
        const auto r = run_encx(args);
        CHECK(r.out.find('{') == std::string::npos);
    }
}

TEST_CASE("inspect 的路径 man/completion 不是工件命令") {
    const auto human_man = run_encx({"inspect", "man"});
    CHECK(human_man.exit_code == 4);
    CHECK_FALSE(has_text(human_man.out, ".TH ENCX"));
    CHECK_FALSE(has_text(human_man.out, "_encx_complete"));
    const auto human_completion = run_encx({"inspect", "completion"});
    CHECK(human_completion.exit_code == 4);
    CHECK_FALSE(has_text(human_completion.out, "Register-ArgumentCompleter"));
    const auto json_man = run_encx({"inspect", "--json", "man"});
    CHECK(json_man.exit_code == 4);
    const auto j = nlohmann::json::parse(strip_cr(json_man.out));
    CHECK(j["command"] == "inspect");
    CHECK(j["tool"] == "encx");
    CHECK_FALSE(has_text(json_man.out, ".TH ENCX"));
    const auto json_completion = run_encx({"--json", "inspect", "completion"});
    CHECK(json_completion.exit_code == 4);
    const auto jc = nlohmann::json::parse(strip_cr(json_completion.out));
    CHECK(jc["command"] == "inspect");
    CHECK_FALSE(has_text(json_completion.out, "_encx_complete"));
    const auto find_man = run_encx({"find", "man"});
    CHECK(find_man.exit_code == 4);
    CHECK_FALSE(has_text(find_man.out, ".TH ENCX"));
}

TEST_CASE("数据命令 JSON 错误 envelope 保持原样") {
    const auto missing = run_encx({"--json", "inspect"});
    CHECK(missing.exit_code == 2);
    const auto j = nlohmann::json::parse(strip_cr(missing.out));
    CHECK(j["command"] == "inspect");
    CHECK(j["ok"] == false);
    CHECK(j["result"].is_null());
    CHECK(j["error"]["code"] == "usage_error");
    CHECK(j["version"] == "0.9.1");
    const auto bad_flag = run_encx({"inspect", "--backup", "--json", kMainRel});
    CHECK(bad_flag.exit_code == 2);
    const auto b = nlohmann::json::parse(strip_cr(bad_flag.out));
    CHECK(b["command"] == "encx");
    CHECK(b["ok"] == false);
    CHECK(b["error"]["code"] == "usage_error");
    CHECK(b["result"].is_null());
}

TEST_CASE("补全与 man 模板覆盖命令面") {
    const auto bash = encx::docs::completion_script("bash");
    const auto zsh = encx::docs::completion_script("zsh");
    const auto pwsh = encx::docs::completion_script("pwsh");
    const auto man = encx::docs::man_page();
    const char* subs[] = {"inspect", "find", "convert", "newline", "completion", "man"};
    const char* flags[] = {"--json",     "--quiet",
                           "-q",         "--verbose",
                           "-v",         "--no-color",
                           "--help",     "-h",
                           "--version",  "-V",
                           "--expect-encoding",
                           "--expect-newline",
                           "--control-characters",
                           "--not",      "--exclude",
                           "--from",     "--to",
                           "--dry-run",  "--backup"};
    const char* enums[] = {"auto",     "utf-8",      "utf8",       "utf-8-bom", "utf8-bom", "utf-16le",
                           "utf-16-le", "utf16le",    "utf-16be",   "utf-16-be", "utf16be",  "gbk",
                           "gb18030",   "gb-18030",   "lf",         "crlf",      "cr",       "none",
                           "bash",      "zsh",        "pwsh"};
    for (const char* s : subs) {
        CHECK(has_text(bash, s));
        CHECK(has_text(zsh, s));
        CHECK(has_text(pwsh, s));
        CHECK(has_text(man, s));
    }
    for (const char* f : flags) {
        CHECK(has_text(bash, f));
        CHECK(has_text(zsh, f));
        CHECK(has_text(pwsh, f));
    }
    for (const char* e : enums) {
        CHECK(has_text(bash, e));
        CHECK(has_text(zsh, e));
        CHECK(has_text(pwsh, e));
        CHECK(has_text(man, e));
    }
    const char* man_flags[] = {"\\-\\-json",
                               "\\-\\-quiet",
                               "\\-q",
                               "\\-\\-verbose",
                               "\\-v",
                               "\\-\\-no\\-color",
                               "\\-\\-help",
                               "\\-h",
                               "\\-\\-version",
                               "\\-V",
                               "\\-\\-expect\\-encoding",
                               "\\-\\-expect\\-newline",
                               "\\-\\-control\\-characters",
                               "\\-\\-not",
                               "\\-\\-exclude",
                               "\\-\\-from",
                               "\\-\\-to",
                               "\\-\\-dry\\-run",
                               "\\-\\-backup"};
    for (const char* f : man_flags) {
        CHECK(has_text(man, f));
    }
    CHECK(has_text(man, ".B 0"));
    CHECK(has_text(man, ".B 1"));
    CHECK(has_text(man, ".B 2"));
    CHECK(has_text(man, ".B 3"));
    CHECK(has_text(man, ".B 4"));
    CHECK(has_text(man, ".B 5"));
    CHECK(has_text(man, ".B 124"));
    CHECK(has_text(bash, "marker from=auto+encoding"));
    CHECK(has_text(bash, "marker newline-to=lf crlf cr"));
    CHECK(has_text(zsh, "marker newline-to=lf crlf cr"));
    CHECK(has_text(pwsh, "marker expect-newline=lf crlf cr none"));
    std::string plain;
    for (std::size_t i = 0; i < man.size(); ++i) {
        if (man[i] == '\\' && i + 1 < man.size() && man[i + 1] == '-') {
            ++i;
            continue;
        }
        plain.push_back(man[i]);
    }
    CHECK(plain.find("--") == std::string::npos);
}
