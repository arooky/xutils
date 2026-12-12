#include "snapshot.hpp"

#include "exit_codes.hpp"
#include "module_scan.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>
#include <tlhelp32.h>
#include <windows.h>
#include <psapi.h>
#include <RestartManager.h>
#include <winsvc.h>

#include <chrono>
#include <cstdint>
#include <cstring>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

namespace ownx::core {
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

std::wstring utf8_to_wide(std::string_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    if (needed <= 0) {
        return {};
    }
    std::wstring out(static_cast<std::size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed);
    return out;
}

std::wstring full_path_wide(const std::wstring& path) {
    const DWORD n = GetFullPathNameW(path.c_str(), 0, nullptr, nullptr);
    if (n == 0) {
        return path;
    }
    std::wstring out(n, L'\0');
    const DWORD copied = GetFullPathNameW(path.c_str(), n, out.data(), nullptr);
    if (copied == 0) {
        return path;
    }
    out.resize(copied);
    return out;
}

void file_fail(FileSnapshot& s, const char* code, const std::string& message, int exit_code) {
    s.ok = false;
    s.error_code = code;
    s.error_message = message;
    s.exit_code = exit_code;
}

std::unordered_map<std::uint32_t, std::string> process_names() {
    std::unordered_map<std::uint32_t, std::string> names;
    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) {
        return names;
    }
    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        CloseHandle(snap);
        return names;
    }
    do {
        names[pe.th32ProcessID] = wide_to_utf8(pe.szExeFile);
    } while (Process32NextW(snap, &pe));
    CloseHandle(snap);
    return names;
}

std::string ipv4_text(DWORD addr) {
    char buf[INET_ADDRSTRLEN]{};
    in_addr in{};
    in.s_addr = addr;
    if (InetNtopA(AF_INET, &in, buf, INET_ADDRSTRLEN) == nullptr) {
        return "0.0.0.0";
    }
    return buf;
}

std::string ipv6_text(const UCHAR* addr) {
    char buf[INET6_ADDRSTRLEN]{};
    in6_addr in{};
    std::memcpy(&in, addr, 16);
    if (InetNtopA(AF_INET6, &in, buf, INET6_ADDRSTRLEN) == nullptr) {
        return "::";
    }
    return buf;
}

bool fill_table(ULONG family, std::uint16_t port, const std::unordered_map<std::uint32_t, std::string>& names,
                std::vector<ListenerRecord>& out, std::string& err) {
    DWORD size = 0;
    DWORD ret = GetExtendedTcpTable(nullptr, &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
    if (ret != ERROR_INSUFFICIENT_BUFFER && ret != NO_ERROR) {
        err = "无法读取 TCP 监听表";
        return false;
    }
    std::vector<unsigned char> buf(size);
    for (;;) {
        ret = GetExtendedTcpTable(buf.data(), &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
        if (ret == NO_ERROR) {
            break;
        }
        if (ret == ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(size);
            continue;
        }
        err = "无法读取 TCP 监听表";
        return false;
    }

    if (family == AF_INET) {
        const auto* table = reinterpret_cast<const MIB_TCPTABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            const auto local_port = ntohs(static_cast<u_short>(row.dwLocalPort));
            if (local_port != port) {
                continue;
            }
            ListenerRecord rec;
            rec.pid = row.dwOwningPid;
            rec.family = "ipv4";
            rec.address = ipv4_text(row.dwLocalAddr);
            const auto it = names.find(rec.pid);
            if (it != names.end()) {
                rec.name = it->second;
            }
            out.push_back(std::move(rec));
        }
    } else {
        const auto* table = reinterpret_cast<const MIB_TCP6TABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            const auto local_port = ntohs(static_cast<u_short>(row.dwLocalPort));
            if (local_port != port) {
                continue;
            }
            ListenerRecord rec;
            rec.pid = row.dwOwningPid;
            rec.family = "ipv6";
            rec.address = ipv6_text(row.ucLocalAddr);
            const auto it = names.find(rec.pid);
            if (it != names.end()) {
                rec.name = it->second;
            }
            out.push_back(std::move(rec));
        }
    }
    return true;
}

bool fill_table_for_pid(ULONG family, std::uint32_t pid, std::vector<PidListenerRecord>& out, std::string& err) {
    DWORD size = 0;
    DWORD ret = GetExtendedTcpTable(nullptr, &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
    if (ret != ERROR_INSUFFICIENT_BUFFER && ret != NO_ERROR) {
        err = "无法读取 TCP 监听表";
        return false;
    }
    std::vector<unsigned char> buf(size);
    for (;;) {
        ret = GetExtendedTcpTable(buf.data(), &size, FALSE, family, TCP_TABLE_OWNER_PID_LISTENER, 0);
        if (ret == NO_ERROR) {
            break;
        }
        if (ret == ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(size);
            continue;
        }
        err = "无法读取 TCP 监听表";
        return false;
    }

    if (family == AF_INET) {
        const auto* table = reinterpret_cast<const MIB_TCPTABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            if (row.dwOwningPid != pid) {
                continue;
            }
            PidListenerRecord rec;
            rec.port = ntohs(static_cast<u_short>(row.dwLocalPort));
            rec.proto = "tcp";
            rec.family = "ipv4";
            rec.address = ipv4_text(row.dwLocalAddr);
            out.push_back(std::move(rec));
        }
    } else {
        const auto* table = reinterpret_cast<const MIB_TCP6TABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            if (row.dwOwningPid != pid) {
                continue;
            }
            PidListenerRecord rec;
            rec.port = ntohs(static_cast<u_short>(row.dwLocalPort));
            rec.proto = "tcp";
            rec.family = "ipv6";
            rec.address = ipv6_text(row.ucLocalAddr);
            out.push_back(std::move(rec));
        }
    }
    return true;
}

bool lookup_process(std::uint32_t pid, std::string& name, bool& snap_ok) {
    snap_ok = false;
    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) {
        return false;
    }
    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        CloseHandle(snap);
        return false;
    }
    snap_ok = true;
    do {
        if (pe.th32ProcessID == pid) {
            name = wide_to_utf8(pe.szExeFile);
            CloseHandle(snap);
            return true;
        }
    } while (Process32NextW(snap, &pe));
    CloseHandle(snap);
    return false;
}

enum class TableStatus { Ok, Denied, Unsupported, Io };

struct TableBytes {
    TableStatus status = TableStatus::Io;
    std::vector<unsigned char> bytes;
};

TableStatus classify_table_error(DWORD code, ULONG family) {
    if (code == ERROR_ACCESS_DENIED) {
        return TableStatus::Denied;
    }
    if (family == AF_INET6 && code == ERROR_NOT_SUPPORTED) {
        return TableStatus::Unsupported;
    }
    return TableStatus::Io;
}

TableBytes read_extended_tcp(ULONG family, TCP_TABLE_CLASS cls) {
    TableBytes out;
    DWORD size = 0;
    DWORD ret = GetExtendedTcpTable(nullptr, &size, FALSE, family, cls, 0);
    if (ret != ERROR_INSUFFICIENT_BUFFER && ret != NO_ERROR) {
        out.status = classify_table_error(ret, family);
        return out;
    }
    std::vector<unsigned char> buf(size == 0 ? 1 : size);
    for (;;) {
        ret = GetExtendedTcpTable(buf.data(), &size, FALSE, family, cls, 0);
        if (ret == NO_ERROR) {
            if (size > buf.size()) {
                buf.resize(size);
                continue;
            }
            buf.resize(size);
            out.status = TableStatus::Ok;
            out.bytes = std::move(buf);
            return out;
        }
        if (ret == ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(size == 0 ? 1 : size);
            continue;
        }
        out.status = classify_table_error(ret, family);
        return out;
    }
}

TableBytes read_extended_udp(ULONG family) {
    TableBytes out;
    DWORD size = 0;
    DWORD ret = GetExtendedUdpTable(nullptr, &size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
    if (ret != ERROR_INSUFFICIENT_BUFFER && ret != NO_ERROR) {
        out.status = classify_table_error(ret, family);
        return out;
    }
    std::vector<unsigned char> buf(size == 0 ? 1 : size);
    for (;;) {
        ret = GetExtendedUdpTable(buf.data(), &size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
        if (ret == NO_ERROR) {
            if (size > buf.size()) {
                buf.resize(size);
                continue;
            }
            buf.resize(size);
            out.status = TableStatus::Ok;
            out.bytes = std::move(buf);
            return out;
        }
        if (ret == ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(size == 0 ? 1 : size);
            continue;
        }
        out.status = classify_table_error(ret, family);
        return out;
    }
}

std::uint16_t owner_port(DWORD raw) {
    return ntohs(static_cast<u_short>(raw));
}

// 这份 Windows 的 GetExtendedTcpTable 把 LISTEN 的 dwState 报成 0，远端端口也是 0。
// 官方 MIB_TCP_STATE 里 LISTEN 仍是 2。只在这个形态上改回 2，其它状态原样交给状态表。
unsigned normalize_windows_tcp_state(DWORD raw_state, DWORD remote_port) {
    if (raw_state == 0 && owner_port(remote_port) == 0) {
        return 2;
    }
    return raw_state;
}

void append_tcp_rows(ULONG family, std::uint32_t pid, const std::vector<unsigned char>& bytes,
                     std::vector<SocketRecord>& out) {
    if (bytes.empty()) {
        return;
    }
    if (family == AF_INET) {
        const auto* table = reinterpret_cast<const MIB_TCPTABLE_OWNER_PID*>(bytes.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            if (row.dwOwningPid != pid) {
                continue;
            }
            SocketRecord rec;
            rec.proto = "tcp";
            rec.family = "ipv4";
            rec.local.address = ipv4_text(row.dwLocalAddr);
            rec.local.port = owner_port(row.dwLocalPort);
            const unsigned state = normalize_windows_tcp_state(row.dwState, row.dwRemotePort);
            rec.state = tcp_state_name(TcpStatePlatform::Windows, state);
            if (!tcp_state_is_listen(TcpStatePlatform::Windows, state)) {
                Endpoint remote;
                remote.address = ipv4_text(row.dwRemoteAddr);
                remote.port = owner_port(row.dwRemotePort);
                rec.remote = std::move(remote);
            }
            out.push_back(std::move(rec));
        }
        return;
    }
    const auto* table = reinterpret_cast<const MIB_TCP6TABLE_OWNER_PID*>(bytes.data());
    for (DWORD i = 0; i < table->dwNumEntries; ++i) {
        const auto& row = table->table[i];
        if (row.dwOwningPid != pid) {
            continue;
        }
        SocketRecord rec;
        rec.proto = "tcp";
        rec.family = "ipv6";
        rec.local.address = ipv6_text(row.ucLocalAddr);
        rec.local.port = owner_port(row.dwLocalPort);
        rec.local.scope_id = static_cast<std::uint32_t>(row.dwLocalScopeId);
        const unsigned state = normalize_windows_tcp_state(row.dwState, row.dwRemotePort);
        rec.state = tcp_state_name(TcpStatePlatform::Windows, state);
        if (!tcp_state_is_listen(TcpStatePlatform::Windows, state)) {
            Endpoint remote;
            remote.address = ipv6_text(row.ucRemoteAddr);
            remote.port = owner_port(row.dwRemotePort);
            remote.scope_id = static_cast<std::uint32_t>(row.dwRemoteScopeId);
            rec.remote = std::move(remote);
        }
        out.push_back(std::move(rec));
    }
}

void append_udp_rows(ULONG family, std::uint32_t pid, const std::vector<unsigned char>& bytes,
                     std::vector<SocketRecord>& out) {
    if (bytes.empty()) {
        return;
    }
    if (family == AF_INET) {
        const auto* table = reinterpret_cast<const MIB_UDPTABLE_OWNER_PID*>(bytes.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            if (row.dwOwningPid != pid) {
                continue;
            }
            SocketRecord rec;
            rec.proto = "udp";
            rec.family = "ipv4";
            rec.local.address = ipv4_text(row.dwLocalAddr);
            rec.local.port = owner_port(row.dwLocalPort);
            out.push_back(std::move(rec));
        }
        return;
    }
    const auto* table = reinterpret_cast<const MIB_UDP6TABLE_OWNER_PID*>(bytes.data());
    for (DWORD i = 0; i < table->dwNumEntries; ++i) {
        const auto& row = table->table[i];
        if (row.dwOwningPid != pid) {
            continue;
        }
        SocketRecord rec;
        rec.proto = "udp";
        rec.family = "ipv6";
        rec.local.address = ipv6_text(row.ucLocalAddr);
        rec.local.port = owner_port(row.dwLocalPort);
        rec.local.scope_id = static_cast<std::uint32_t>(row.dwLocalScopeId);
        out.push_back(std::move(rec));
    }
}

bool accept_table(SocketSnapshot& s, TableStatus status) {
    if (status == TableStatus::Ok || status == TableStatus::Unsupported) {
        return true;
    }
    s.sockets.clear();
    if (status == TableStatus::Denied) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取该进程的套接字信息";
        s.exit_code = kExitPermission;
        return false;
    }
    s.error_code = "io_error";
    s.error_message = "读取该进程的套接字信息失败";
    s.exit_code = kExitNo;
    return false;
}

}  // namespace

Snapshot take_snapshot(std::uint16_t port) {
    Snapshot s;
    s.platform = "windows";

    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        s.error_code = "permission_denied";
        s.error_message = "无法初始化 Winsock";
        s.exit_code = kExitPermission;
        return s;
    }

    const auto names = process_names();
    std::string err;
    if (!fill_table(AF_INET, port, names, s.listeners, err) ||
        !fill_table(AF_INET6, port, names, s.listeners, err)) {
        WSACleanup();
        s.error_code = "permission_denied";
        s.error_message = err.empty() ? "无法读取 TCP 监听表" : err;
        s.exit_code = kExitPermission;
        return s;
    }

    WSACleanup();
    sort_and_unique(s.listeners);
    s.ok = true;
    return s;
}

FileSnapshot take_file_snapshot(std::string_view path) {
    FileSnapshot s;
    s.platform = "windows";
    s.path = std::string(path);
    if (s.path.empty()) {
        file_fail(s, "usage_error", "缺少路径", kExitUsage);
        return s;
    }

    const std::wstring wpath = utf8_to_wide(s.path);
    const DWORD attr = GetFileAttributesW(wpath.c_str());
    if (attr == INVALID_FILE_ATTRIBUTES) {
        const DWORD err = GetLastError();
        if (err == ERROR_ACCESS_DENIED) {
            file_fail(s, "permission_denied", "没有权限读取该文件", kExitPermission);
            return s;
        }
        file_fail(s, "not_found", "找不到文件 " + s.path, kExitNotFound);
        return s;
    }

    const std::wstring full = full_path_wide(wpath);
    DWORD session = 0;
    WCHAR session_key[CCH_RM_SESSION_KEY + 1]{};
    DWORD rm = RmStartSession(&session, 0, session_key);
    if (rm != ERROR_SUCCESS) {
        file_fail(s, "permission_denied", "无法读取文件占用信息", kExitPermission);
        return s;
    }

    const wchar_t* files[] = {full.c_str()};
    rm = RmRegisterResources(session, 1, files, 0, nullptr, 0, nullptr);
    if (rm != ERROR_SUCCESS) {
        RmEndSession(session);
        if (rm == ERROR_ACCESS_DENIED) {
            file_fail(s, "permission_denied", "无法读取文件占用信息", kExitPermission);
        } else {
            file_fail(s, "permission_denied", "无法读取文件占用信息", kExitPermission);
        }
        return s;
    }

    UINT needed = 0;
    UINT count = 0;
    DWORD reboot = 0;
    rm = RmGetList(session, &needed, &count, nullptr, &reboot);
    std::vector<RM_PROCESS_INFO> infos;
    if (rm == ERROR_MORE_DATA) {
        count = needed;
        infos.resize(count);
        rm = RmGetList(session, &needed, &count, infos.data(), &reboot);
        if (rm == ERROR_MORE_DATA) {
            count = needed;
            infos.assign(count, RM_PROCESS_INFO{});
            rm = RmGetList(session, &needed, &count, infos.data(), &reboot);
        }
    }
    RmEndSession(session);
    if (rm != ERROR_SUCCESS) {
        file_fail(s, "permission_denied", "无法读取文件占用信息", kExitPermission);
        return s;
    }

    const auto names = process_names();
    s.holders.reserve(count);
    for (UINT i = 0; i < count; ++i) {
        HolderRecord h;
        h.pid = infos[i].Process.dwProcessId;
        const auto it = names.find(h.pid);
        if (it != names.end()) {
            h.name = it->second;
        }
        s.holders.push_back(std::move(h));
    }
    sort_and_unique_holders(s.holders);
    s.ok = true;
    return s;
}

bool names_equal_ci(std::string_view a, std::string_view b) {
    const std::wstring wa = utf8_to_wide(a);
    const std::wstring wb = utf8_to_wide(b);
    if (wa.size() != wb.size()) {
        return false;
    }
    return CompareStringOrdinal(wa.c_str(), static_cast<int>(wa.size()), wb.c_str(),
                                static_cast<int>(wb.size()), TRUE) == CSTR_EQUAL;
}

ModuleScan process_loaded_module(HANDLE proc, std::string_view want_base) {
    DWORD needed = 0;
    if (!EnumProcessModulesEx(proc, nullptr, 0, &needed, LIST_MODULES_ALL) && needed == 0) {
        return ModuleScan::Partial;
    }
    if (needed == 0) {
        needed = static_cast<DWORD>(256 * sizeof(HMODULE));
    }
    std::vector<HMODULE> mods(needed / sizeof(HMODULE) + 8);
    if (!EnumProcessModulesEx(proc, mods.data(), static_cast<DWORD>(mods.size() * sizeof(HMODULE)),
                              &needed, LIST_MODULES_ALL)) {
        if (needed == 0) {
            return ModuleScan::Partial;
        }
        mods.assign(needed / sizeof(HMODULE) + 8, nullptr);
        if (!EnumProcessModulesEx(proc, mods.data(), static_cast<DWORD>(mods.size() * sizeof(HMODULE)),
                                  &needed, LIST_MODULES_ALL)) {
            return ModuleScan::Partial;
        }
    }
    const auto count = needed / sizeof(HMODULE);
    wchar_t name[32768];
    bool partial = count > mods.size();
    for (DWORD i = 0; i < count && i < mods.size(); ++i) {
        const DWORD n = GetModuleBaseNameW(proc, mods[i], name, 32768);
        if (n == 0) {
            partial = true;
            continue;
        }
        if (names_equal_ci(wide_to_utf8(std::wstring_view(name, n)), want_base)) {
            return ModuleScan::Hit;
        }
    }
    return partial ? ModuleScan::Partial : ModuleScan::Miss;
}

// EnumProcessModulesEx 在个别挂起/调试中的进程上会无限阻塞。
// 单 PID 超时则跳过该进程，避免整次 dll 查询卡死（快照本就非原子）。
// 返回后 proc 归 worker：枚举返回后、发布完成状态前恰好 CloseHandle 一次。
// 调用方无论 Hit / Miss / Partial / Timeout 都不得再关。永久阻塞则不关闭，句柄保持有效。
ModuleScan process_loaded_module_bounded(HANDLE proc, std::string want_base) {
    return run_bounded_module_scan(
        [proc, want_base = std::move(want_base)] {
            return process_loaded_module(proc, want_base);
        },
        [proc] { CloseHandle(proc); }, kModuleScanBudget,
        [] { return std::chrono::steady_clock::now(); });
}

DllSnapshot take_dll_snapshot(std::string_view module_name, std::string_view basename) {
    DllSnapshot s;
    s.platform = "windows";
    s.module = std::string(module_name);

    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取进程模块信息";
        s.exit_code = kExitPermission;
        return s;
    }

    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    if (!Process32FirstW(snap, &pe)) {
        CloseHandle(snap);
        s.error_code = "permission_denied";
        s.error_message = "无法读取进程模块信息";
        s.exit_code = kExitPermission;
        return s;
    }

    do {
        const auto pid = pe.th32ProcessID;
        if (pid == 0 || pid == 4) {
            continue;
        }
        HANDLE proc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, FALSE, pid);
        if (proc == nullptr) {
            proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_VM_READ, FALSE, pid);
        }
        if (proc == nullptr) {
            const auto error = GetLastError();
            if (error != ERROR_INVALID_PARAMETER) {
                note_gap(s.gap, error == ERROR_ACCESS_DENIED ? Gap::Permission : Gap::PartialRead);
            }
            continue;
        }
        DWORD exit_code = 0;
        if (GetExitCodeProcess(proc, &exit_code) && exit_code != STILL_ACTIVE) {
            CloseHandle(proc);
            continue;
        }
        // 所有权已交给 worker。Hit / Miss / Partial / Timeout 都不再 CloseHandle。
        const auto scan = process_loaded_module_bounded(proc, std::string(basename));
        if (scan == ModuleScan::Timeout) note_gap(s.gap, Gap::Timeout);
        if (scan == ModuleScan::Partial) note_gap(s.gap, Gap::PartialRead);
        if (scan == ModuleScan::Hit) {
            HolderRecord h;
            h.pid = pid;
            h.name = wide_to_utf8(pe.szExeFile);
            s.holders.push_back(std::move(h));
        }
    } while (Process32NextW(snap, &pe));
    if (GetLastError() != ERROR_NO_MORE_FILES) note_gap(s.gap, Gap::PartialRead);
    CloseHandle(snap);

    sort_and_unique_holders(s.holders);
    s.ok = true;
    return s;
}

PidSnapshot take_pid_snapshot(std::uint32_t pid) {
    PidSnapshot s;
    s.platform = "windows";
    s.pid = pid;

    bool snap_ok = false;
    std::string name;
    const bool found = lookup_process(pid, name, snap_ok);
    if (!snap_ok) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取进程列表";
        s.exit_code = kExitPermission;
        return s;
    }
    if (!found) {
        s.error_code = "not_found";
        s.error_message = "找不到进程 " + std::to_string(pid);
        s.exit_code = kExitNotFound;
        return s;
    }
    s.name = std::move(name);

    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        s.error_code = "permission_denied";
        s.error_message = "无法初始化 Winsock";
        s.exit_code = kExitPermission;
        return s;
    }

    std::string err;
    if (!fill_table_for_pid(AF_INET, pid, s.listeners, err) ||
        !fill_table_for_pid(AF_INET6, pid, s.listeners, err)) {
        WSACleanup();
        s.error_code = "permission_denied";
        s.error_message = err.empty() ? "无法读取 TCP 监听表" : err;
        s.exit_code = kExitPermission;
        return s;
    }

    WSACleanup();
    sort_and_unique_pid_listeners(s.listeners);
    s.ok = true;
    return s;
}

ServiceSnapshot take_service_snapshot(std::string_view service_name) {
    ServiceSnapshot s;
    s.platform = "windows";
    s.service = std::string(service_name);

    const std::wstring wname = utf8_to_wide(s.service);
    const SC_HANDLE scm = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT);
    if (scm == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取服务信息";
        s.exit_code = kExitPermission;
        return s;
    }

    const SC_HANDLE svc = OpenServiceW(scm, wname.c_str(), SERVICE_QUERY_STATUS);
    if (svc == nullptr) {
        const DWORD err = GetLastError();
        CloseServiceHandle(scm);
        if (err == ERROR_SERVICE_DOES_NOT_EXIST) {
            s.error_code = "not_found";
            s.error_message = "找不到服务 " + s.service;
            s.exit_code = kExitNotFound;
            return s;
        }
        s.error_code = "permission_denied";
        s.error_message = "无法读取服务信息";
        s.exit_code = kExitPermission;
        return s;
    }

    SERVICE_STATUS_PROCESS ssp{};
    DWORD bytes = 0;
    const BOOL queried =
        QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, reinterpret_cast<LPBYTE>(&ssp),
                             sizeof(ssp), &bytes);
    CloseServiceHandle(svc);
    CloseServiceHandle(scm);
    if (!queried) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取服务信息";
        s.exit_code = kExitPermission;
        return s;
    }

    if (ssp.dwProcessId == 0) {
        s.error_code = "not_running";
        s.error_message = "服务 " + s.service + " 未运行";
        s.exit_code = kExitNo;
        return s;
    }

    s.pid = ssp.dwProcessId;
    bool snap_ok = false;
    std::string name;
    lookup_process(s.pid, name, snap_ok);
    s.name = std::move(name);
    s.ok = true;
    return s;
}

bool fill_udp_table(ULONG family, std::uint16_t port, const std::unordered_map<std::uint32_t, std::string>& names,
                    std::vector<UdpHolderRecord>& out, std::string& err) {
    DWORD size = 0;
    DWORD ret = GetExtendedUdpTable(nullptr, &size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
    if (ret != ERROR_INSUFFICIENT_BUFFER && ret != NO_ERROR) {
        err = "无法读取 UDP 占用表";
        return false;
    }
    std::vector<unsigned char> buf(size);
    for (;;) {
        ret = GetExtendedUdpTable(buf.data(), &size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
        if (ret == NO_ERROR) {
            break;
        }
        if (ret == ERROR_INSUFFICIENT_BUFFER) {
            buf.resize(size);
            continue;
        }
        err = "无法读取 UDP 占用表";
        return false;
    }

    if (family == AF_INET) {
        const auto* table = reinterpret_cast<const MIB_UDPTABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            const auto local_port = ntohs(static_cast<u_short>(row.dwLocalPort));
            if (local_port != port) {
                continue;
            }
            UdpHolderRecord rec;
            rec.pid = row.dwOwningPid;
            rec.proto = "udp";
            rec.family = "ipv4";
            rec.address = ipv4_text(row.dwLocalAddr);
            const auto it = names.find(rec.pid);
            if (it != names.end()) {
                rec.name = it->second;
            }
            out.push_back(std::move(rec));
        }
    } else {
        const auto* table = reinterpret_cast<const MIB_UDP6TABLE_OWNER_PID*>(buf.data());
        for (DWORD i = 0; i < table->dwNumEntries; ++i) {
            const auto& row = table->table[i];
            const auto local_port = ntohs(static_cast<u_short>(row.dwLocalPort));
            if (local_port != port) {
                continue;
            }
            UdpHolderRecord rec;
            rec.pid = row.dwOwningPid;
            rec.proto = "udp";
            rec.family = "ipv6";
            rec.address = ipv6_text(row.ucLocalAddr);
            const auto it = names.find(rec.pid);
            if (it != names.end()) {
                rec.name = it->second;
            }
            out.push_back(std::move(rec));
        }
    }
    return true;
}

UdpSnapshot take_udp_snapshot(std::uint16_t port) {
    UdpSnapshot s;
    s.platform = "windows";

    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        s.error_code = "permission_denied";
        s.error_message = "无法初始化 Winsock";
        s.exit_code = kExitPermission;
        return s;
    }

    const auto names = process_names();
    std::string err;
    if (!fill_udp_table(AF_INET, port, names, s.holders, err) ||
        !fill_udp_table(AF_INET6, port, names, s.holders, err)) {
        WSACleanup();
        s.error_code = "permission_denied";
        s.error_message = err.empty() ? "无法读取 UDP 占用表" : err;
        s.exit_code = kExitPermission;
        return s;
    }

    WSACleanup();
    sort_and_unique_udp_holders(s.holders);
    s.ok = true;
    return s;
}

SocketSnapshot take_socket_snapshot(std::uint32_t pid) {
    SocketSnapshot s;
    s.platform = "windows";
    s.pid = pid;

    bool snap_ok = false;
    std::string name;
    const bool found = lookup_process(pid, name, snap_ok);
    if (!snap_ok) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取该进程的套接字信息";
        s.exit_code = kExitPermission;
        return s;
    }
    if (!found) {
        s.error_code = "not_found";
        s.error_message = "找不到进程 " + std::to_string(pid);
        s.exit_code = kExitNotFound;
        return s;
    }
    s.name = std::move(name);

    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        s.error_code = "io_error";
        s.error_message = "读取该进程的套接字信息失败";
        s.exit_code = kExitNo;
        return s;
    }

    const TableBytes tcp4 = read_extended_tcp(AF_INET, TCP_TABLE_OWNER_PID_ALL);
    if (!accept_table(s, tcp4.status)) {
        WSACleanup();
        return s;
    }
    const TableBytes tcp6 = read_extended_tcp(AF_INET6, TCP_TABLE_OWNER_PID_ALL);
    if (!accept_table(s, tcp6.status)) {
        WSACleanup();
        return s;
    }
    const TableBytes udp4 = read_extended_udp(AF_INET);
    if (!accept_table(s, udp4.status)) {
        WSACleanup();
        return s;
    }
    const TableBytes udp6 = read_extended_udp(AF_INET6);
    if (!accept_table(s, udp6.status)) {
        WSACleanup();
        return s;
    }

    if (tcp4.status == TableStatus::Ok) {
        append_tcp_rows(AF_INET, pid, tcp4.bytes, s.sockets);
    }
    if (tcp6.status == TableStatus::Ok) {
        append_tcp_rows(AF_INET6, pid, tcp6.bytes, s.sockets);
    }
    if (udp4.status == TableStatus::Ok) {
        append_udp_rows(AF_INET, pid, udp4.bytes, s.sockets);
    }
    if (udp6.status == TableStatus::Ok) {
        append_udp_rows(AF_INET6, pid, udp6.bytes, s.sockets);
    }
    WSACleanup();
    sort_and_unique_sockets(s.sockets);
    s.ok = true;
    return s;
}

namespace {

struct WinHandle {
    HANDLE h = nullptr;
    explicit WinHandle(HANDLE handle) : h(handle) {}
    WinHandle(const WinHandle&) = delete;
    WinHandle& operator=(const WinHandle&) = delete;
    ~WinHandle() {
        if (h != nullptr && h != INVALID_HANDLE_VALUE) {
            CloseHandle(h);
        }
    }
};

// ProcessHandleInformation = 51。官方 SDK 的 PROCESSINFOCLASS 没有这一项。
// 布局对齐 phnt 的 PROCESS_HANDLE_TABLE_ENTRY_INFO / PROCESS_HANDLE_SNAPSHOT_INFORMATION。
struct ProcessHandleEntry {
    HANDLE HandleValue;
    ULONG_PTR HandleCount;
    ULONG_PTR PointerCount;
    ULONG GrantedAccess;
    ULONG ObjectTypeIndex;
    ULONG HandleAttributes;
    ULONG Reserved;
};

#if defined(_WIN64)
static_assert(sizeof(ProcessHandleEntry) == 40, "句柄表项布局必须与 phnt 的 x64 定义一致");
#else
static_assert(sizeof(ProcessHandleEntry) == 28, "句柄表项布局必须与 phnt 的 x86 定义一致");
#endif

struct UnicodeStringView {
    USHORT Length;
    USHORT MaximumLength;
    PWSTR Buffer;
};

using NtQueryInformationProcessFn = LONG(WINAPI*)(HANDLE, ULONG, PVOID, ULONG, PULONG);
using NtQueryObjectFn = LONG(WINAPI*)(HANDLE, ULONG, PVOID, ULONG, PULONG);

constexpr ULONG kProcessHandleInformation = 51;
constexpr ULONG kObjectTypeInformation = 2;
constexpr LONG kStatusInfoLengthMismatch = static_cast<LONG>(0xC0000004L);
constexpr LONG kStatusBufferTooSmall = static_cast<LONG>(0xC0000023L);
constexpr LONG kStatusBufferOverflow = static_cast<LONG>(0x80000005L);
constexpr LONG kStatusAccessDenied = static_cast<LONG>(0xC0000022L);

bool nt_needs_larger_buffer(LONG status) {
    return status == kStatusInfoLengthMismatch || status == kStatusBufferTooSmall ||
           status == kStatusBufferOverflow;
}

void fail_files(FilesSnapshot& s, const char* code, const std::string& message, int exit_code) {
    s.ok = false;
    s.files.clear();
    s.error_code = code;
    s.error_message = message;
    s.exit_code = exit_code;
}

bool type_name_is_file(const std::vector<unsigned char>& buf) {
    if (buf.size() < sizeof(UnicodeStringView)) {
        return false;
    }
    const auto* us = reinterpret_cast<const UnicodeStringView*>(buf.data());
    constexpr USHORT kFileBytes = 8;  // L"File"
    if (us->Length != kFileBytes || us->Buffer == nullptr) {
        return false;
    }
    const auto* start = buf.data();
    const auto* end = start + buf.size();
    const auto* name = reinterpret_cast<const unsigned char*>(us->Buffer);
    if (name < start || name + us->Length > end) {
        const auto offset = reinterpret_cast<std::uintptr_t>(us->Buffer);
        if (offset > buf.size() || offset + us->Length > buf.size()) {
            return false;
        }
        name = start + offset;
    }
    return std::memcmp(name, L"File", kFileBytes) == 0;
}

std::wstring dos_final_path(const std::wstring& raw) {
    constexpr std::wstring_view kUnc = L"\\\\?\\UNC\\";
    constexpr std::wstring_view kDos = L"\\\\?\\";
    if (raw.rfind(kUnc, 0) == 0) {
        return L"\\\\" + raw.substr(kUnc.size());
    }
    if (raw.rfind(kDos, 0) == 0) {
        return raw.substr(kDos.size());
    }
    return raw;
}

}  // namespace

FilesSnapshot take_files_snapshot(std::uint32_t pid) {
    FilesSnapshot s;
    s.platform = "windows";
    s.pid = pid;

    // ProcessHandleInformation 对 PROCESS_QUERY_LIMITED_INFORMATION 返回 STATUS_ACCESS_DENIED。
    // 必须带 PROCESS_QUERY_INFORMATION。PROCESS_DUP_HANDLE 用于随后的 DuplicateHandle。
    const HANDLE opened =
        OpenProcess(PROCESS_DUP_HANDLE | PROCESS_QUERY_INFORMATION, FALSE, pid);
    if (opened == nullptr) {
        const DWORD err = GetLastError();
        if (err == ERROR_ACCESS_DENIED || err == ERROR_PRIVILEGE_NOT_HELD) {
            fail_files(s, "permission_denied", "无法读取该进程打开的文件", kExitPermission);
            return s;
        }
        if (err == ERROR_INVALID_PARAMETER || err == ERROR_NOT_FOUND) {
            fail_files(s, "not_found", "找不到进程 " + std::to_string(pid), kExitNotFound);
            return s;
        }
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }
    WinHandle proc(opened);

    const auto names = process_names();
    const auto name_it = names.find(pid);
    if (name_it != names.end()) {
        s.name = name_it->second;
    }

    const HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    const auto nt_query_process = ntdll == nullptr
                                      ? nullptr
                                      : reinterpret_cast<NtQueryInformationProcessFn>(
                                            GetProcAddress(ntdll, "NtQueryInformationProcess"));
    const auto nt_query_object =
        ntdll == nullptr ? nullptr
                         : reinterpret_cast<NtQueryObjectFn>(GetProcAddress(ntdll, "NtQueryObject"));
    if (nt_query_process == nullptr || nt_query_object == nullptr) {
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }

    std::vector<unsigned char> buf(64 * 1024);
    LONG status = kStatusInfoLengthMismatch;
    for (int attempt = 0; attempt < 8; ++attempt) {
        ULONG returned = 0;
        status = nt_query_process(proc.h, kProcessHandleInformation, buf.data(),
                                  static_cast<ULONG>(buf.size()), &returned);
        if (status == 0) {
            break;
        }
        if (status == kStatusAccessDenied) {
            fail_files(s, "permission_denied", "无法读取该进程打开的文件", kExitPermission);
            return s;
        }
        if (!nt_needs_larger_buffer(status)) {
            fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
            return s;
        }
        const std::size_t next = returned > buf.size() ? static_cast<std::size_t>(returned) + 4096
                                                       : buf.size() * 2;
        if (next > buf.size() && next <= (32u << 20)) {
            buf.resize(next);
            continue;
        }
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }
    if (status != 0) {
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }

    if (buf.size() < sizeof(ULONG_PTR) * 2) {
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }
    const auto count = *reinterpret_cast<const ULONG_PTR*>(buf.data());
    const std::size_t need = sizeof(ULONG_PTR) * 2 + static_cast<std::size_t>(count) * sizeof(ProcessHandleEntry);
    if (count > 0 && need > buf.size()) {
        fail_files(s, "io_error", "读取该进程打开的文件失败", kExitNo);
        return s;
    }
    const auto* entries =
        reinterpret_cast<const ProcessHandleEntry*>(buf.data() + sizeof(ULONG_PTR) * 2);

    for (ULONG_PTR i = 0; i < count; ++i) {
        HANDLE duplicated = nullptr;
        if (!DuplicateHandle(proc.h, entries[i].HandleValue, GetCurrentProcess(), &duplicated, 0, FALSE,
                             DUPLICATE_SAME_ACCESS) ||
            duplicated == nullptr) {
            const auto error = GetLastError();
            if (error != ERROR_INVALID_HANDLE) {
                note_gap(s.gap, error == ERROR_ACCESS_DENIED ? Gap::Permission : Gap::PartialRead);
            }
            continue;
        }
        WinHandle local(duplicated);

        std::vector<unsigned char> type_buf(1024);
        ULONG type_returned = 0;
        LONG type_status = nt_query_object(local.h, kObjectTypeInformation, type_buf.data(),
                                           static_cast<ULONG>(type_buf.size()), &type_returned);
        if (nt_needs_larger_buffer(type_status) && type_returned > type_buf.size() && type_returned <= 65536) {
            type_buf.resize(type_returned);
            type_status = nt_query_object(local.h, kObjectTypeInformation, type_buf.data(),
                                          static_cast<ULONG>(type_buf.size()), &type_returned);
        }
        if (type_status != 0 || !type_name_is_file(type_buf)) {
            if (type_status != 0) note_gap(s.gap, Gap::PartialRead);
            continue;
        }

        const DWORD file_type = GetFileType(local.h);
        if ((file_type & ~static_cast<DWORD>(FILE_TYPE_REMOTE)) != FILE_TYPE_DISK) {
            continue;
        }

        std::string kind = "file";
        FILE_ATTRIBUTE_TAG_INFO tag{};
        if (GetFileInformationByHandleEx(local.h, FileAttributeTagInfo, &tag, sizeof(tag))) {
            if ((tag.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
                kind = "directory";
            }
        } else {
            BY_HANDLE_FILE_INFORMATION info{};
            if (GetFileInformationByHandle(local.h, &info) &&
                (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
                kind = "directory";
            }
        }

        const DWORD chars = GetFinalPathNameByHandleW(local.h, nullptr, 0, VOLUME_NAME_DOS);
        if (chars == 0) {
            note_gap(s.gap, Gap::PartialRead);
            continue;
        }
        std::wstring raw(static_cast<std::size_t>(chars), L'\0');
        const DWORD written =
            GetFinalPathNameByHandleW(local.h, raw.data(), chars, VOLUME_NAME_DOS);
        if (written == 0 || written >= chars) {
            note_gap(s.gap, Gap::PartialRead);
            continue;
        }
        raw.resize(written);

        const std::wstring normalized = dos_final_path(raw);
        const DWORD path_attrs = GetFileAttributesW(normalized.c_str());
        if (path_attrs != INVALID_FILE_ATTRIBUTES) {
            kind = (path_attrs & FILE_ATTRIBUTE_DIRECTORY) != 0 ? "directory" : "file";
        }

        OpenFileRecord rec;
        rec.path = wide_to_utf8(normalized);
        if (rec.path.empty()) {
            note_gap(s.gap, Gap::PartialRead);
            continue;
        }
        rec.kind = std::move(kind);
        const auto handle_value = static_cast<std::uint64_t>(reinterpret_cast<std::uintptr_t>(entries[i].HandleValue));
        rec.handle = format_file_handle(handle_value);
        rec.handle_value = handle_value;
        s.files.push_back(std::move(rec));
    }

    sort_open_files(s.files);
    s.ok = true;
    return s;
}


namespace {
std::wstring mapped_dos_path(const std::wstring& raw) {
    // 仅查询本机设备映射；未知设备、网络设备等保留可解释的原生路径。
    for (wchar_t drive = L'A'; drive <= L'Z'; ++drive) {
        const wchar_t name[] = {drive, L':', L'\0'};
        std::vector<wchar_t> target(32768);
        const DWORD count = QueryDosDeviceW(name, target.data(), static_cast<DWORD>(target.size()));
        if (count == 0) continue;
        for (const wchar_t* value = target.data(); *value != L'\0'; value += wcslen(value) + 1) {
            const std::wstring_view device(value);
            if (raw.size() >= device.size() &&
                CompareStringOrdinal(raw.data(), static_cast<int>(device.size()), device.data(),
                                     static_cast<int>(device.size()), TRUE) == CSTR_EQUAL &&
                (raw.size() == device.size() || raw[device.size()] == L'\\')) {
                return std::wstring(name) + raw.substr(device.size());
            }
        }
    }
    return raw;
}
}

MapsSnapshot take_maps_snapshot(std::uint32_t pid) {
    MapsSnapshot snapshot;
    snapshot.platform = "windows";
    snapshot.pid = pid;
    auto fail = [&](MapsStatus status) {
        snapshot.ok = false;
        snapshot.maps.clear();
        snapshot.error_code = status == MapsStatus::Denied ? "permission_denied" :
                              status == MapsStatus::Exited ? "not_found" : "io_error";
        snapshot.exit_code = status == MapsStatus::Denied ? kExitPermission :
                             status == MapsStatus::Exited ? kExitNotFound : kExitNo;
        snapshot.error_message = status == MapsStatus::Exited ? "找不到进程 " + std::to_string(pid) :
                                 status == MapsStatus::Denied ? "无法读取该进程的文件映射" :
                                 "读取该进程的文件映射失败";
        return snapshot;
    };
    WinHandle process(OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | SYNCHRONIZE, FALSE, pid));
    if (!process.h) {
        const auto error = GetLastError();
        return fail(error == ERROR_ACCESS_DENIED || error == ERROR_PRIVILEGE_NOT_HELD ? MapsStatus::Denied :
                    error == ERROR_INVALID_PARAMETER || error == ERROR_NOT_FOUND ? MapsStatus::Exited :
                    MapsStatus::IoError);
    }
    auto alive = [&]() {
        const auto wait = WaitForSingleObject(process.h, 0);
        return wait == WAIT_TIMEOUT ? MapsStatus::Ok :
               wait == WAIT_OBJECT_0 ? MapsStatus::Exited : MapsStatus::IoError;
    };
    auto state = alive();
    if (state != MapsStatus::Ok) return fail(state);
    std::wstring image(32768, L'\0');
    DWORD length = static_cast<DWORD>(image.size());
    if (!QueryFullProcessImageNameW(process.h, 0, image.data(), &length)) {
        const auto error = GetLastError();
        state = alive();
        return fail(state != MapsStatus::Ok ? state :
                    error == ERROR_ACCESS_DENIED ? MapsStatus::Denied : MapsStatus::IoError);
    }
    image.resize(length);
    snapshot.name = wide_to_utf8(image.substr(image.find_last_of(L"\\/") + 1));
    SYSTEM_INFO info{};
    GetNativeSystemInfo(&info);
    std::uint64_t limit = reinterpret_cast<std::uintptr_t>(info.lpMaximumApplicationAddress) + std::uint64_t{1};
    BOOL wow64 = FALSE;
    if (!IsWow64Process(process.h, &wow64)) return fail(MapsStatus::IoError);
    if (wow64) limit = 0x100000000ULL;
    MEMORY_BASIC_INFORMATION observed{};
    const auto scan = scan_mapping_regions(limit,
        [&](std::uint64_t address, MappingRegion& region) {
            const auto count = VirtualQueryEx(process.h, reinterpret_cast<LPCVOID>(static_cast<std::uintptr_t>(address)),
                                               &observed, sizeof(observed));
            if (count != sizeof(observed)) {
                const auto error = GetLastError();
                const auto live = alive();
                if (live == MapsStatus::Exited) return RegionStatus::Exited;
                if (live != MapsStatus::Ok) return RegionStatus::IoError;
                if (error == ERROR_ACCESS_DENIED) return RegionStatus::Denied;
                // ERROR_INVALID_PARAMETER 仅表示超过目标上限时正常结束，不能吞掉区间内的 API 错误。
                if (error == ERROR_INVALID_PARAMETER && address >= limit) return RegionStatus::End;
                return RegionStatus::IoError;
            }
            region.start = reinterpret_cast<std::uintptr_t>(observed.BaseAddress);
            region.size = observed.RegionSize;
            region.file_candidate = observed.State == MEM_COMMIT &&
                                    (observed.Type == MEM_MAPPED || observed.Type == MEM_IMAGE);
            return RegionStatus::Region;
        },
        [&](const MappingRegion& region, std::string& path) {
            std::vector<wchar_t> buffer(512);
            for (;;) {
                SetLastError(ERROR_SUCCESS);
                const auto count = GetMappedFileNameW(process.h,
                    reinterpret_cast<LPVOID>(static_cast<std::uintptr_t>(region.start)),
                    buffer.data(), static_cast<DWORD>(buffer.size()));
                if (count != 0 && count < buffer.size() - 1) {
                    path = wide_to_utf8(mapped_dos_path(std::wstring(buffer.data(), count)));
                    return path.empty() ? NameStatus::IoError : NameStatus::Named;
                }
                if (count != 0) {
                    if (buffer.size() >= 32768) return NameStatus::IoError;
                    buffer.resize(buffer.size() * 2);
                    continue;
                }
                const auto error = GetLastError();
                const auto live = alive();
                if (live == MapsStatus::Exited) return NameStatus::Exited;
                if (live != MapsStatus::Ok) return NameStatus::IoError;
                if (error == ERROR_ACCESS_DENIED) return NameStatus::Denied;
                MEMORY_BASIC_INFORMATION again{};
                const auto got = VirtualQueryEx(process.h,
                    reinterpret_cast<LPCVOID>(static_cast<std::uintptr_t>(region.start)), &again, sizeof(again));
                if (got != sizeof(again)) return GetLastError() == ERROR_ACCESS_DENIED ? NameStatus::Denied : NameStatus::IoError;
                if (again.State != MEM_COMMIT || again.Type != observed.Type ||
                    again.BaseAddress != observed.BaseAddress || again.AllocationBase != observed.AllocationBase ||
                    again.RegionSize != observed.RegionSize) return NameStatus::Vanished;
                // 页文件支持的 section 没有文件名；这不是枚举失败。其它错误严格失败。
                if (error == ERROR_FILE_INVALID) return NameStatus::Unnamed;
                return NameStatus::IoError;
            }
        });
    if (scan.status != MapsStatus::Ok) return fail(scan.status);
    state = alive();
    if (state != MapsStatus::Ok) return fail(state);
    snapshot.maps = scan.maps;
    snapshot.ok = true;
    return snapshot;
}

}  // namespace ownx::core
