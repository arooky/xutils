#include "spawn.hpp"

#include "fsx.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <array>
#include <cstddef>

namespace watchfile::core {
namespace {

// --json 下只传递标准输入和诊断流的副本。不能把父进程的结果管道或其他可继承句柄一起交给命令。
struct ChildStreams {
    std::array<HANDLE, 2> handles{};
    std::vector<std::byte> storage;
    LPPROC_THREAD_ATTRIBUTE_LIST attributes = nullptr;

    ~ChildStreams() {
        if (attributes) {
            DeleteProcThreadAttributeList(attributes);
        }
        for (HANDLE h : handles) {
            if (h && h != INVALID_HANDLE_VALUE) {
                CloseHandle(h);
            }
        }
    }

    static bool copy_stream(DWORD id, HANDLE& copy) {
        const HANDLE source = GetStdHandle(id);
        if (source && source != INVALID_HANDLE_VALUE) {
            const HANDLE self = GetCurrentProcess();
            return DuplicateHandle(self, source, self, &copy, 0, TRUE, DUPLICATE_SAME_ACCESS) != FALSE;
        }
        SECURITY_ATTRIBUTES security{sizeof(SECURITY_ATTRIBUTES), nullptr, TRUE};
        copy = CreateFileW(L"NUL", id == STD_INPUT_HANDLE ? GENERIC_READ : GENERIC_WRITE,
                           FILE_SHARE_READ | FILE_SHARE_WRITE, &security, OPEN_EXISTING, 0, nullptr);
        return copy != INVALID_HANDLE_VALUE;
    }

    bool prepare(STARTUPINFOEXW& info) {
        if (!copy_stream(STD_INPUT_HANDLE, handles[0]) || !copy_stream(STD_ERROR_HANDLE, handles[1])) {
            return false;
        }
        SIZE_T size = 0;
        InitializeProcThreadAttributeList(nullptr, 1, 0, &size);
        if (!size) {
            return false;
        }
        storage.resize(size);
        auto* list = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
        if (!InitializeProcThreadAttributeList(list, 1, 0, &size)) {
            return false;
        }
        attributes = list;
        if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles.data(),
                                       sizeof(HANDLE) * handles.size(), nullptr, nullptr)) {
            return false;
        }
        info.lpAttributeList = list;
        info.StartupInfo.cb = sizeof(info);
        info.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
        info.StartupInfo.hStdInput = handles[0];
        info.StartupInfo.hStdOutput = handles[1];
        info.StartupInfo.hStdError = handles[1];
        return true;
    }
};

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

SpawnResult run_command(const std::vector<std::string>& argv, SpawnOptions options) {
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
    STARTUPINFOEXW si{};
    si.StartupInfo.cb = sizeof(si.StartupInfo);
    ChildStreams streams;
    if (options.stdout_to_stderr && !streams.prepare(si)) {
        r.error = "无法重定向命令输出：" + argv[0];
        return r;
    }
    PROCESS_INFORMATION pi{};
    if (options.stopping()) {
        r.stopped = true;
        return r;
    }
    if (!CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, options.stdout_to_stderr ? TRUE : FALSE,
                        options.stdout_to_stderr ? EXTENDED_STARTUPINFO_PRESENT : 0,
                        nullptr, nullptr, &si.StartupInfo, &pi)) {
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
