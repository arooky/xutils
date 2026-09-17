#include "snapshot.hpp"

#include "exit_codes.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <tlhelp32.h>

#include <string>
#include <string_view>

namespace pidofx::core {
namespace {

std::string wide_to_utf8(std::wstring_view w) {
    if (w.empty()) {
        return {};
    }
    const int needed =
        WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    if (needed <= 0) {
        return {};
    }
    std::string out(static_cast<std::size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.data(), static_cast<int>(w.size()), out.data(), needed, nullptr, nullptr);
    return out;
}

}  // namespace

Snapshot take_snapshot() {
    Snapshot s;
    s.platform = "windows";
    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) {
        s.error_code = "permission_denied";
        s.error_message = "无法创建进程快照";
        s.exit_code = kExitPermission;
        return s;
    }

    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        CloseHandle(snap);
        s.error_code = "permission_denied";
        s.error_message = "无法枚举进程";
        s.exit_code = kExitPermission;
        return s;
    }

    do {
        ProcessRecord r;
        r.pid = pe.th32ProcessID;
        r.name = wide_to_utf8(pe.szExeFile);
        s.processes.push_back(std::move(r));
    } while (Process32NextW(snap, &pe));

    CloseHandle(snap);
    s.ok = true;
    return s;
}

}  // namespace pidofx::core
