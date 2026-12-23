#include "snapshot.hpp"
#include "snapshot_probe.hpp"

#include <psapi.h>

#include <iterator>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace proctree::core {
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

std::optional<std::string> read_account(HANDLE proc) {
    HANDLE token = nullptr;
    if (!OpenProcessToken(proc, TOKEN_QUERY, &token)) return std::nullopt;
    DWORD needed = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &needed);
    std::vector<unsigned char> buf(needed);
    const bool ok = needed > 0 && GetTokenInformation(token, TokenUser, buf.data(), needed, &needed) != 0;
    CloseHandle(token);
    if (!ok) return std::nullopt;

    auto* tu = reinterpret_cast<TOKEN_USER*>(buf.data());
    wchar_t account[256];
    wchar_t domain[256];
    DWORD account_n = static_cast<DWORD>(std::size(account));
    DWORD domain_n = static_cast<DWORD>(std::size(domain));
    SID_NAME_USE use{};
    if (!LookupAccountSidW(nullptr, tu->User.Sid, account, &account_n, domain, &domain_n, &use)) {
        return std::nullopt;
    }
    auto acct = wide_to_utf8(account);
    auto dom = wide_to_utf8(domain);
    return dom.empty() ? std::move(acct) : dom + "\\" + acct;
}

void read_details(HANDLE proc, SnapshotFields fields, ProcessRecord& r, SnapshotProbe* probe) {
    if (fields.path) {
        wchar_t path[32768];
        DWORD n = static_cast<DWORD>(std::size(path));
        if (probe) ++probe->path;
        if (QueryFullProcessImageNameW(proc, 0, path, &n)) {
            r.exe_path = wide_to_utf8(std::wstring_view(path, n));
        }
    }
    if (fields.machine_details) {
        BOOL wow = FALSE;
        if (probe) ++probe->wow64;
        if (IsWow64Process(proc, &wow)) {
            r.wow64 = wow != FALSE;
        }
    }
    if (fields.memory) {
        PROCESS_MEMORY_COUNTERS pmc{};
        pmc.cb = sizeof(pmc);
        if (probe) ++probe->memory;
        if (GetProcessMemoryInfo(proc, &pmc, sizeof(pmc))) {
            r.memory = static_cast<std::uint64_t>(pmc.WorkingSetSize);
        }
    }
    if (fields.user) {
        if (probe) ++probe->account;
        r.user = read_account(proc);
    }
}

}  // namespace

Snapshot take_snapshot(SnapshotFields fields, SnapshotProbe* probe, bool defer_details) {
    Snapshot s;
    s.platform = "windows";
    if (defer_details) {
        FILETIME now{};
        GetSystemTimePreciseAsFileTime(&now);
        s.snapshot_time = (static_cast<std::uint64_t>(now.dwHighDateTime) << 32) | now.dwLowDateTime;
    }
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
        r.ppid = pe.th32ParentProcessID;
        r.name = wide_to_utf8(pe.szExeFile);
        r.thread_count = static_cast<int>(pe.cntThreads);

        // 会话查询不依赖 OpenProcess 权限，仍在枚举时独立尝试。
        if (fields.machine_details) {
            DWORD sid = 0;
            if (probe) ++probe->session;
            if (ProcessIdToSessionId(r.pid, &sid)) {
                r.session_id = static_cast<int>(sid);
            }
        }
        if (!defer_details && (fields.path || fields.memory || fields.user || fields.machine_details)) {
            if (probe) ++probe->open_process;
            const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, r.pid);
            if (proc != nullptr) {
                read_details(proc, fields, r, probe);
                CloseHandle(proc);
            }
        }
        if (probe) ++probe->accepted;
        s.processes.push_back(std::move(r));
    } while (probe && probe->next ? probe->next(snap, &pe) : Process32NextW(snap, &pe));

    // CloseHandle 可能改变最后错误码，必须先取得取项操作的结果。
    const DWORD error = GetLastError();
    CloseHandle(snap);
    if (error != ERROR_NO_MORE_FILES) {
        return enumeration_error(s.platform, error == ERROR_ACCESS_DENIED || error == ERROR_PRIVILEGE_NOT_HELD);
    }
    s.ok = true;
    return s;
}

void read_visible_details(const Snapshot& snap, SnapshotFields fields, ProcessRecord& r, SnapshotProbe* probe) {
    if (probe) ++probe->open_process;
    const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, r.pid);
    if (!proc) return;
    // Toolhelp 没有创建时间。拒绝把快照开始之后才创建的同 PID 进程挂到旧节点上。
    FILETIME created{}, exited{}, kernel{}, user{};
    DWORD code = 0;
    if (GetExitCodeProcess(proc, &code) && code == STILL_ACTIVE &&
        GetProcessTimes(proc, &created, &exited, &kernel, &user)) {
        const auto started = (static_cast<std::uint64_t>(created.dwHighDateTime) << 32) | created.dwLowDateTime;
        if (started <= snap.snapshot_time) {
            read_details(proc, fields, r, probe);
        }
    }
    CloseHandle(proc);
}

}  // namespace proctree::core
