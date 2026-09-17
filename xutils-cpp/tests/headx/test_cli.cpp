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

#include <cstdio>
#include <sys/wait.h>
#include <unistd.h>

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

}  // namespace

TEST_CASE("headx -V 输出 headx 0.1.1") {
    const auto r = run_headx({"-V"});
    CHECK(r.exit_code == 0);
    CHECK(strip_cr(r.out).find("headx 0.1.1") != std::string::npos);
}

TEST_CASE("--help 含 §2.6 示例与退出码") {
    const auto r = run_headx({"--help"});
    CHECK(r.exit_code == 0);
    CHECK(r.out.find(std::string(headx::cli::kExampleText)) != std::string::npos);
    CHECK(r.out.find(std::string(headx::cli::kExampleJson)) != std::string::npos);
    CHECK(r.out.find("2 用法错误") != std::string::npos);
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
    CHECK(j["version"] == "0.1.1");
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
    CHECK(j["command"] == "headx");
    REQUIRE(j["result"]["files"].is_array());
    CHECK(j["result"]["files"][0]["kind"] == "text");
    CHECK(j["result"]["files"][0]["ok"] == true);
    CHECK(j["result"]["files"][0]["size"] == 25);
    CHECK(j["result"]["files"][0]["text"]["encoding"] == "utf-8");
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
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}
