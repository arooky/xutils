#include "snapshot.hpp"

#include "exit_codes.hpp"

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

#include <atomic>
#include <chrono>
#include <cstring>
#include <memory>
#include <string>
#include <string_view>
#include <thread>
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

enum class ModuleScan { Hit, Miss, Timeout };

bool process_loaded_module(HANDLE proc, std::string_view want_base) {
    DWORD needed = 0;
    if (!EnumProcessModulesEx(proc, nullptr, 0, &needed, LIST_MODULES_ALL) && needed == 0) {
        return false;
    }
    if (needed == 0) {
        needed = static_cast<DWORD>(256 * sizeof(HMODULE));
    }
    std::vector<HMODULE> mods(needed / sizeof(HMODULE) + 8);
    if (!EnumProcessModulesEx(proc, mods.data(), static_cast<DWORD>(mods.size() * sizeof(HMODULE)),
                              &needed, LIST_MODULES_ALL)) {
        if (needed == 0) {
            return false;
        }
        mods.assign(needed / sizeof(HMODULE) + 8, nullptr);
        if (!EnumProcessModulesEx(proc, mods.data(), static_cast<DWORD>(mods.size() * sizeof(HMODULE)),
                                  &needed, LIST_MODULES_ALL)) {
            return false;
        }
    }
    const auto count = needed / sizeof(HMODULE);
    wchar_t name[32768];
    for (DWORD i = 0; i < count && i < mods.size(); ++i) {
        const DWORD n = GetModuleBaseNameW(proc, mods[i], name, 32768);
        if (n == 0) {
            continue;
        }
        if (names_equal_ci(wide_to_utf8(std::wstring_view(name, n)), want_base)) {
            return true;
        }
    }
    return false;
}

// EnumProcessModulesEx 在个别挂起/调试中的进程上会无限阻塞。
// 单 PID 超时则跳过该进程，避免整次 dll 查询卡死（快照本就非原子）。
ModuleScan process_loaded_module_bounded(HANDLE proc, std::string want_base) {
    auto done = std::make_shared<std::atomic<bool>>(false);
    auto hit = std::make_shared<std::atomic<bool>>(false);
    std::thread worker([proc, want_base, done, hit] {
        hit->store(process_loaded_module(proc, want_base), std::memory_order_release);
        done->store(true, std::memory_order_release);
    });
    const auto deadline =
        std::chrono::steady_clock::now() + std::chrono::milliseconds(200);
    while (!done->load(std::memory_order_acquire)) {
        if (std::chrono::steady_clock::now() >= deadline) {
            worker.detach();
            return ModuleScan::Timeout;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(5));
    }
    worker.join();
    return hit->load(std::memory_order_acquire) ? ModuleScan::Hit : ModuleScan::Miss;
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
            continue;
        }
        DWORD exit_code = 0;
        if (GetExitCodeProcess(proc, &exit_code) && exit_code != STILL_ACTIVE) {
            CloseHandle(proc);
            continue;
        }
        const auto scan = process_loaded_module_bounded(proc, std::string(basename));
        if (scan != ModuleScan::Timeout) {
            CloseHandle(proc);
        }
        if (scan == ModuleScan::Hit) {
            HolderRecord h;
            h.pid = pid;
            h.name = wide_to_utf8(pe.szExeFile);
            s.holders.push_back(std::move(h));
        }
    } while (Process32NextW(snap, &pe));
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

}  // namespace ownx::core
