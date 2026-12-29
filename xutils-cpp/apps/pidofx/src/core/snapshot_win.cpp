#include "exit_codes.hpp"
#include "started.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef _WIN32_DCOM
#define _WIN32_DCOM
#endif
#include "snapshot_reader.hpp"
#include <windows.h>
#include <objbase.h>
#include <oleauto.h>
#include <psapi.h>
#include <tlhelp32.h>
#include <wbemidl.h>

#include <iterator>
#include <optional>
#include <string>
#include <string_view>
#include <unordered_map>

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

std::string bstr_to_utf8(BSTR b) {
    if (b == nullptr) {
        return {};
    }
    return wide_to_utf8(std::wstring_view(b, SysStringLen(b)));
}

int wmi_error(HRESULT hr) {
    return hr == E_ACCESSDENIED || hr == static_cast<HRESULT>(WBEM_E_ACCESS_DENIED) ? kExitPermission : kExitNo;
}

// WMI 查询或遍历中断时丢弃整表，不让空表冒充没有匹配。
CommandLineTable query_wmi_command_lines() {
    CommandLineTable out;
    auto failed = [](HRESULT hr) { return CommandLineTable{{}, wmi_error(hr)}; };

    const HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    bool uninit = false;
    if (init == S_OK) {
        uninit = true;
    } else if (init == S_FALSE) {
        uninit = true;
    } else if (init != RPC_E_CHANGED_MODE) {
        return failed(init);
    }

    HRESULT hr = CoInitializeSecurity(nullptr, -1, nullptr, nullptr, RPC_C_AUTHN_LEVEL_DEFAULT,
                                      RPC_C_IMP_LEVEL_IMPERSONATE, nullptr, EOAC_NONE, nullptr);
    if (FAILED(hr) && hr != RPC_E_TOO_LATE) {
        if (uninit) {
            CoUninitialize();
        }
        return failed(hr);
    }

    IWbemLocator* locator = nullptr;
    hr = CoCreateInstance(CLSID_WbemLocator, nullptr, CLSCTX_INPROC_SERVER, IID_IWbemLocator,
                          reinterpret_cast<void**>(&locator));
    if (FAILED(hr) || locator == nullptr) {
        if (uninit) {
            CoUninitialize();
        }
        return failed(hr);
    }

    IWbemServices* services = nullptr;
    BSTR resource = SysAllocString(L"ROOT\\CIMV2");
    hr = locator->ConnectServer(resource, nullptr, nullptr, nullptr, 0, nullptr, nullptr, &services);
    SysFreeString(resource);
    if (FAILED(hr) || services == nullptr) {
        locator->Release();
        if (uninit) {
            CoUninitialize();
        }
        return failed(hr);
    }

    hr = CoSetProxyBlanket(services, RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE, nullptr, RPC_C_AUTHN_LEVEL_CALL,
                           RPC_C_IMP_LEVEL_IMPERSONATE, nullptr, EOAC_NONE);
    if (FAILED(hr)) {
        services->Release();
        locator->Release();
        if (uninit) {
            CoUninitialize();
        }
        return failed(hr);
    }

    IEnumWbemClassObject* enumerator = nullptr;
    BSTR lang = SysAllocString(L"WQL");
    BSTR query = SysAllocString(L"SELECT ProcessId, CommandLine FROM Win32_Process");
    hr = services->ExecQuery(lang, query, WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY, nullptr, &enumerator);
    SysFreeString(lang);
    SysFreeString(query);
    if (FAILED(hr) || enumerator == nullptr) {
        services->Release();
        locator->Release();
        if (uninit) {
            CoUninitialize();
        }
        return failed(hr);
    }

    for (;;) {
        IWbemClassObject* obj = nullptr;
        ULONG got = 0;
        const HRESULT next = enumerator->Next(WBEM_INFINITE, 1, &obj, &got);
        if (next == WBEM_S_FALSE && got == 0) break;
        if (next != S_OK || got == 0 || obj == nullptr) {
            if (obj) obj->Release();
            out = failed(next);
            break;
        }

        VARIANT pid_v;
        VariantInit(&pid_v);
        if (SUCCEEDED(obj->Get(L"ProcessId", 0, &pid_v, nullptr, nullptr))) {
            std::uint32_t pid = 0;
            bool have_pid = false;
            if (pid_v.vt == VT_I4) {
                pid = static_cast<std::uint32_t>(pid_v.lVal);
                have_pid = true;
            } else if (pid_v.vt == VT_UI4) {
                pid = pid_v.ulVal;
                have_pid = true;
            }
            if (have_pid) {
                VARIANT cmd_v;
                VariantInit(&cmd_v);
                if (SUCCEEDED(obj->Get(L"CommandLine", 0, &cmd_v, nullptr, nullptr)) && cmd_v.vt == VT_BSTR) {
                    out.lines[pid] = bstr_to_utf8(cmd_v.bstrVal);
                }
                VariantClear(&cmd_v);
            }
        }
        VariantClear(&pid_v);
        obj->Release();
    }

    enumerator->Release();
    services->Release();
    locator->Release();
    if (uninit) {
        CoUninitialize();
    }
    return out;
}

// 单 PID 读不到路径时返回空串，不把整次快照打成失败。
std::string query_exe_path(std::uint32_t pid) {
    const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (proc != nullptr) {
        wchar_t path[32768];
        DWORD n = static_cast<DWORD>(std::size(path));
        if (QueryFullProcessImageNameW(proc, 0, path, &n) != 0) {
            CloseHandle(proc);
            return wide_to_utf8(std::wstring_view(path, n));
        }
        CloseHandle(proc);
    }

    const HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
    if (snap == INVALID_HANDLE_VALUE) {
        return {};
    }
    MODULEENTRY32W me{};
    me.dwSize = sizeof(me);
    std::string out;
    if (Module32FirstW(snap, &me)) {
        out = wide_to_utf8(me.szExePath);
    }
    CloseHandle(snap);
    return out;
}

// 单 PID 读不到启动时刻时返回空串，不把整次快照打成失败。
std::string query_started_at(std::uint32_t pid) {
    const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (proc == nullptr) {
        return {};
    }
    FILETIME create{};
    FILETIME exit_t{};
    FILETIME kernel{};
    FILETIME user{};
    const BOOL ok = GetProcessTimes(proc, &create, &exit_t, &kernel, &user);
    CloseHandle(proc);
    if (ok == 0) {
        return {};
    }
    ULARGE_INTEGER u{};
    u.LowPart = create.dwLowDateTime;
    u.HighPart = create.dwHighDateTime;
    const auto unix = filetime_100ns_to_unix_sec(u.QuadPart);
    if (!unix) {
        return {};
    }
    return format_unix_utc_rfc3339(*unix);
}

// 单 PID 读不到 RSS 时返回 nullopt，不把整次快照打成失败。
std::optional<std::uint64_t> query_rss_bytes(std::uint32_t pid) {
    const HANDLE proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (proc == nullptr) {
        return std::nullopt;
    }
    PROCESS_MEMORY_COUNTERS pmc{};
    pmc.cb = sizeof(pmc);
    const BOOL ok = GetProcessMemoryInfo(proc, &pmc, sizeof(pmc));
    CloseHandle(proc);
    if (ok == 0) {
        return std::nullopt;
    }
    return static_cast<std::uint64_t>(pmc.WorkingSetSize);
}

}  // namespace

Snapshot take_snapshot(bool with_parent, const SnapshotReader* reader) {
    Snapshot s;
    s.platform = "windows";
    const auto self = GetCurrentProcessId();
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
        r.is_query_process = r.pid == self;
        if (with_parent) {
            r.ppid = pe.th32ParentProcessID;
            r.ppid_available = true;
        }
        r.name = wide_to_utf8(pe.szExeFile);
        s.processes.push_back(std::move(r));
    } while (reader && reader->next ? reader->next(snap, &pe) : Process32NextW(snap, &pe));

    const DWORD error = GetLastError();
    CloseHandle(snap);
    if (error != ERROR_NO_MORE_FILES) {
        return interrupted_snapshot(s.platform, error == ERROR_ACCESS_DENIED || error == ERROR_PRIVILEGE_NOT_HELD);
    }

    s.ok = true;
    return s;
}

CommandLineCoverage read_command_lines(std::vector<ProcessRecord>& rows, bool include_self,
                                       const SnapshotReader* reader) {
    CommandLineCoverage coverage;
    if (rows.empty()) return coverage;
    auto table = reader && reader->command_lines ? reader->command_lines() : query_wmi_command_lines();
    if (table.exit_code != kExitOk) {
        coverage.exit_code = table.exit_code;
        return coverage;
    }
    for (auto& row : rows) {
        if (row.is_query_process && !include_self) continue;
        auto it = table.lines.find(row.pid);
        if (it != table.lines.end()) {
            row.command_line = std::move(it->second);
            ++coverage.available;
        } else {
            ++coverage.unavailable;
        }
    }
    if (coverage.unavailable && !coverage.available) coverage.exit_code = kExitNo;
    return coverage;
}

void read_details(std::vector<ProcessRecord>& matches, DetailFields fields) {
    if (!fields.paths && !fields.started && !fields.memory) return;
    for (auto& r : matches) {
        if (fields.paths) {
            r.exe_path = query_exe_path(r.pid);
        }
        if (fields.started) {
            r.started_at = query_started_at(r.pid);
        }
        if (fields.memory) {
            r.rss_bytes = query_rss_bytes(r.pid);
        }
    }
}

}  // namespace pidofx::core
