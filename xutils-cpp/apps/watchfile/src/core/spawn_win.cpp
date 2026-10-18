#include "spawn.hpp"

#include "fsx.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

namespace watchfile::core {
namespace {

// CommandLineToArgvW：反斜杠只在紧挨引号时特殊。
// 引号前 n 个反斜杠写成 2n+1；我们补上的结束引号前 n 个写成 2n。
// 空参数、空格、制表符、引号才加引号。没有这些字符时反斜杠原样传递。
std::wstring quote_arg(std::wstring_view arg) {
    if (!arg.empty() && arg.find_first_of(L" \t\"") == std::wstring_view::npos) {
        return std::wstring(arg);
    }
    std::wstring q;
    q.push_back(L'"');
    std::size_t backslashes = 0;
    for (wchar_t c : arg) {
        if (c == L'\\') {
            ++backslashes;
            continue;
        }
        if (c == L'"') {
            q.append(backslashes * 2 + 1, L'\\');
            q.push_back(L'"');
            backslashes = 0;
            continue;
        }
        if (backslashes > 0) {
            q.append(backslashes, L'\\');
            backslashes = 0;
        }
        q.push_back(c);
    }
    if (backslashes > 0) {
        q.append(backslashes * 2, L'\\');
    }
    q.push_back(L'"');
    return q;
}

}  // namespace

std::string format_command(const std::vector<std::string>& argv) {
    std::string s;
    for (std::size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) {
            s.push_back(' ');
        }
        if (argv[i].find_first_of(" \t\"") != std::string::npos || argv[i].empty()) {
            s.push_back('"');
            s += argv[i];
            s.push_back('"');
        } else {
            s += argv[i];
        }
    }
    return s;
}

SpawnResult run_command(const std::vector<std::string>& argv) {
    SpawnResult r;
    if (argv.empty()) {
        r.not_found = true;
        r.error = "命令为空";
        return r;
    }
    std::wstring cmd;
    for (std::size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) {
            cmd.push_back(L' ');
        }
        cmd += quote_arg(utf8_to_wide(argv[i]));
    }
    std::wstring mutable_cmd = cmd;
    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(nullptr, mutable_cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
        const DWORD err = GetLastError();
        if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND) {
            r.not_found = true;
            r.error = "找不到命令：" + argv[0];
            return r;
        }
        r.error = "无法启动命令：" + argv[0];
        return r;
    }
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = 1;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    r.started = true;
    r.exit_code = static_cast<int>(code);
    return r;
}

}  // namespace watchfile::core
