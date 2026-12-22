// pwsh 路径补全回归：临时 -NoProfile 会话里只解析拼回命令，不执行文件名。

#include "docs/completion.hpp"
#include "docs/man_page.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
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
#else
#include <sys/wait.h>
#include <unistd.h>
#endif

namespace {

struct CmdResult {
    int exit_code = -1;
    std::string out;
    std::string err;
};

std::string path_utf8(const std::filesystem::path& path) {
    const auto u8 = path.u8string();
    return std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
}

#ifdef _WIN32

std::wstring utf8_to_wide(std::string_view text) {
    if (text.empty()) {
        return {};
    }
    const int needed =
        MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring out(static_cast<std::size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), out.data(), needed);
    return out;
}

std::wstring quote_win(std::wstring_view arg) {
    std::wstring out = L"\"";
    std::size_t i = 0;
    while (i < arg.size()) {
        std::size_t slashes = 0;
        while (i < arg.size() && arg[i] == L'\\') {
            ++slashes;
            ++i;
        }
        if (i >= arg.size()) {
            out.append(slashes * 2, L'\\');
            break;
        }
        if (arg[i] == L'"') {
            out.append(slashes * 2 + 1, L'\\');
            out.push_back(L'"');
        } else {
            out.append(slashes, L'\\');
            out.push_back(arg[i]);
        }
        ++i;
    }
    out.push_back(L'"');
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

CmdResult run_pwsh(const std::filesystem::path& script, const std::filesystem::path& encx,
                   const std::filesystem::path& dir) {
    CmdResult result;
    std::wstring pwsh(32768, L'\0');
    const DWORD found = SearchPathW(nullptr, L"pwsh.exe", nullptr, static_cast<DWORD>(pwsh.size()), pwsh.data(), nullptr);
    if (found == 0 || found >= pwsh.size()) {
        result.exit_code = 127;
        result.err = "pwsh.exe not on PATH";
        return result;
    }
    pwsh.resize(found);

    const std::wstring cmdline = quote_win(pwsh) + L" -NoProfile -NonInteractive -File " +
                                 quote_win(utf8_to_wide(path_utf8(script))) + L" -Encx " +
                                 quote_win(utf8_to_wide(path_utf8(encx))) + L" -Dir " +
                                 quote_win(utf8_to_wide(path_utf8(dir)));

    SECURITY_ATTRIBUTES sa{};
    sa.nLength = sizeof(sa);
    sa.bInheritHandle = TRUE;
    HANDLE out_read = nullptr;
    HANDLE out_write = nullptr;
    HANDLE err_read = nullptr;
    HANDLE err_write = nullptr;
    if (!CreatePipe(&out_read, &out_write, &sa, 0) || !CreatePipe(&err_read, &err_write, &sa, 0)) {
        result.err = "CreatePipe failed";
        return result;
    }
    SetHandleInformation(out_read, HANDLE_FLAG_INHERIT, 0);
    SetHandleInformation(err_read, HANDLE_FLAG_INHERIT, 0);

    HANDLE in_read = nullptr;
    HANDLE in_write = nullptr;
    if (!CreatePipe(&in_read, &in_write, &sa, 0)) {
        CloseHandle(out_read);
        CloseHandle(out_write);
        CloseHandle(err_read);
        CloseHandle(err_write);
        result.err = "CreatePipe stdin failed";
        return result;
    }
    SetHandleInformation(in_write, HANDLE_FLAG_INHERIT, 0);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdOutput = out_write;
    si.hStdError = err_write;
    si.hStdInput = in_read;

    PROCESS_INFORMATION pi{};
    std::wstring mutable_cmd = cmdline;
    const std::wstring workdir = utf8_to_wide(path_utf8(dir));
    const BOOL ok = CreateProcessW(pwsh.c_str(), mutable_cmd.data(), nullptr, nullptr, TRUE, 0, nullptr, workdir.c_str(),
                                   &si, &pi);
    CloseHandle(out_write);
    CloseHandle(err_write);
    CloseHandle(in_read);
    CloseHandle(in_write);
    if (!ok) {
        CloseHandle(out_read);
        CloseHandle(err_read);
        result.exit_code = 127;
        result.err = "CreateProcessW pwsh failed";
        return result;
    }
    result.out = read_pipe(out_read);
    result.err = read_pipe(err_read);
    CloseHandle(out_read);
    CloseHandle(err_read);
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    result.exit_code = static_cast<int>(code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return result;
}

#else

CmdResult run_pwsh(const std::filesystem::path& script, const std::filesystem::path& encx,
                   const std::filesystem::path& dir) {
    CmdResult result;
    int out_pipe[2]{-1, -1};
    int err_pipe[2]{-1, -1};
    if (pipe(out_pipe) != 0 || pipe(err_pipe) != 0) {
        result.err = "pipe failed";
        return result;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        result.err = "fork failed";
        return result;
    }
    if (pid == 0) {
        dup2(out_pipe[1], STDOUT_FILENO);
        dup2(err_pipe[1], STDERR_FILENO);
        close(out_pipe[0]);
        close(out_pipe[1]);
        close(err_pipe[0]);
        close(err_pipe[1]);
        const std::string script_s = path_utf8(script);
        const std::string encx_s = path_utf8(encx);
        const std::string dir_s = path_utf8(dir);
        if (chdir(dir_s.c_str()) != 0) {
            _exit(127);
        }
        execlp("pwsh", "pwsh", "-NoProfile", "-NonInteractive", "-File", script_s.c_str(), "-Encx", encx_s.c_str(),
               "-Dir", dir_s.c_str(), static_cast<char*>(nullptr));
        _exit(127);
    }
    close(out_pipe[1]);
    close(err_pipe[1]);
    std::array<char, 4096> buf{};
    ssize_t n = 0;
    while ((n = read(out_pipe[0], buf.data(), buf.size())) > 0) {
        result.out.append(buf.data(), static_cast<std::size_t>(n));
    }
    while ((n = read(err_pipe[0], buf.data(), buf.size())) > 0) {
        result.err.append(buf.data(), static_cast<std::size_t>(n));
    }
    close(out_pipe[0]);
    close(err_pipe[0]);
    int status = 0;
    waitpid(pid, &status, 0);
    result.exit_code = WIFEXITED(status) ? WEXITSTATUS(status) : 1;
    return result;
}

#endif

}  // namespace

TEST_CASE("pwsh 路径补全按单个字面参数插入") {
    const std::string pwsh = std::string(encx::docs::completion_script("pwsh"));
    const std::string bash = std::string(encx::docs::completion_script("bash"));
    const std::string zsh = std::string(encx::docs::completion_script("zsh"));
    const std::string man = encx::docs::man_page();
    CHECK(pwsh.find("Quote-EncxLiteral") != std::string::npos);
    CHECK(pwsh.find("PathPrefix-Encx") != std::string::npos);
    CHECK(pwsh.find(R"([\s'])") == std::string::npos);
    CHECK(bash.find("Quote-EncxLiteral") == std::string::npos);
    CHECK(zsh.find("Quote-EncxLiteral") == std::string::npos);
    CHECK(bash.find("_encx_complete") != std::string::npos);
    CHECK(zsh.find("compdef _encx encx") != std::string::npos);
    CHECK(zsh.find("setopt extendedglob") != std::string::npos);
    CHECK(man.find("Quote-EncxLiteral") == std::string::npos);
    CHECK(man.find("encx 0.13.1") != std::string::npos);
    CHECK(man.find('\r') == std::string::npos);

    const std::filesystem::path script = std::filesystem::path(ENCX_REPO_ROOT) / "xutils-cpp" / "tests" / "encx" /
                                          "pwsh_path_completion.ps1";
    REQUIRE(std::filesystem::exists(script));
    const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
    const std::filesystem::path dir =
        std::filesystem::temp_directory_path() / ("encx-pwsh-quote-" + std::to_string(static_cast<long long>(stamp)));
    std::filesystem::create_directories(dir);
    struct Cleanup {
        std::filesystem::path path;
        ~Cleanup() {
            std::error_code ec;
            std::filesystem::remove_all(path, ec);
        }
    } cleanup{dir};

    const auto ran = run_pwsh(script, std::filesystem::path(ENCX_EXECUTABLE), dir);
    if (ran.exit_code == 127) {
        FAIL("pwsh 不在 PATH，PowerShell 补全回归门禁未齐\n" << ran.err);
    }
    INFO(ran.out);
    INFO(ran.err);
    CHECK(ran.exit_code == 0);
    CHECK(ran.out.find("OK 20") != std::string::npos);
}
