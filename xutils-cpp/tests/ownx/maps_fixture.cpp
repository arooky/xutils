#include <nlohmann/json.hpp>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>

#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <sddl.h>
#elif defined(__linux__)
#include <fcntl.h>
#include <sys/mman.h>
#include <sys/prctl.h>
#include <unistd.h>
#endif

#if defined(_WIN32) || defined(__linux__)
int main() {
    namespace fs = std::filesystem;
#ifdef _WIN32
    const auto pid = GetCurrentProcessId();
#else
    const auto pid = getpid();
#endif
    const auto root = fs::temp_directory_path() / ("ownx-maps-fixture-" + std::to_string(pid));
    fs::create_directory(root);
    const auto path = root / fs::path(u8"中文 maps #.tmp");
    { std::ofstream out(path, std::ios::binary); out << std::string(16384, 'm'); }
    void* first = nullptr;
    void* second = nullptr;
    void* anonymous = nullptr;
    void* unnamed = nullptr;
    void* deleted = nullptr;
    fs::path deleted_path;
#ifdef _WIN32
    const auto file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE |
                                  FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (file == INVALID_HANDLE_VALUE) return 10;
    const auto section = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, 0, nullptr);
    CloseHandle(file); // 就绪之前原文件和 section 句柄均已关闭。
    if (!section) return 11;
    first = MapViewOfFile(section, FILE_MAP_READ, 0, 0, 8192);
    second = MapViewOfFile(section, FILE_MAP_READ, 0, 0, 8192);
    CloseHandle(section);
    anonymous = VirtualAlloc(nullptr, 8192, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
    const auto pagefile = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, 8192, nullptr);
    unnamed = MapViewOfFile(pagefile, FILE_MAP_READ, 0, 0, 8192);
    CloseHandle(pagefile);
#else
    const auto file = open(path.c_str(), O_RDWR);
    if (file < 0) return 10;
    first = mmap(nullptr, 8192, PROT_READ, MAP_PRIVATE, file, 0);
    // 用不同保护，避免 Linux 合并同文件的两个相邻区域。
    second = mmap(nullptr, 8192, PROT_READ | PROT_WRITE, MAP_PRIVATE, file, 0);
    close(file);
    anonymous = mmap(nullptr, 8192, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    deleted_path = root / fs::path(u8"已删除 tab\t换行\n尾空格  ");
    { std::ofstream out(deleted_path); out << std::string(8192, 'd'); }
    const auto gone = open(deleted_path.c_str(), O_RDONLY);
    deleted = mmap(nullptr, 8192, PROT_READ, MAP_PRIVATE, gone, 0);
    close(gone);
    unlink(deleted_path.c_str());
    if (first == MAP_FAILED || second == MAP_FAILED || anonymous == MAP_FAILED || deleted == MAP_FAILED) return 11;
#endif
    if (!first || !second || !anonymous) return 12;
    auto path_utf8 = [](const fs::path& p) {
        const auto text = p.u8string(); return std::string(text.begin(), text.end());
    };
    std::cout << nlohmann::json{{"pid", pid}, {"path", path_utf8(path)},
        {"first", reinterpret_cast<std::uintptr_t>(first)}, {"second", reinterpret_cast<std::uintptr_t>(second)},
        {"anonymous", reinterpret_cast<std::uintptr_t>(anonymous)},
        {"unnamed", reinterpret_cast<std::uintptr_t>(unnamed)},
        {"deleted", reinterpret_cast<std::uintptr_t>(deleted)}, {"deleted_path", path_utf8(deleted_path)},
        {"handles_closed", true}}.dump() << std::endl;
    std::string command;
    while (std::getline(std::cin, command)) {
        if (command == "quit") break;
        bool ok = false;
        if (command == "unmap") {
#ifdef _WIN32
            ok = UnmapViewOfFile(first) != 0;
#else
            ok = munmap(first, 8192) == 0;
#endif
            first = nullptr;
        } else if (command == "allow") {
#ifdef _WIN32
            SECURITY_DESCRIPTOR sd{};
            ok = InitializeSecurityDescriptor(&sd, SECURITY_DESCRIPTOR_REVISION) &&
                 SetSecurityDescriptorDacl(&sd, TRUE, nullptr, FALSE) &&
                 SetKernelObjectSecurity(GetCurrentProcess(), DACL_SECURITY_INFORMATION, &sd);
#else
            ok = prctl(PR_SET_DUMPABLE, 1) == 0;
#endif
        } else if (command == "deny") {
#ifdef _WIN32
            PSECURITY_DESCRIPTOR sd = nullptr;
            if (ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:P(D;;0x0410;;;WD)", SDDL_REVISION_1, &sd, nullptr)) {
                ok = SetKernelObjectSecurity(GetCurrentProcess(), DACL_SECURITY_INFORMATION, sd) != 0;
                LocalFree(sd);
            }
#else
            ok = prctl(PR_SET_DUMPABLE, 0) == 0;
#endif
        }
        std::cout << (ok ? "ok" : "failed") << std::endl;
    }
#ifdef _WIN32
    if (first) UnmapViewOfFile(first);
    UnmapViewOfFile(second);
    if (unnamed) UnmapViewOfFile(unnamed);
    VirtualFree(anonymous, 0, MEM_RELEASE);
#else
    if (first) munmap(first, 8192);
    munmap(second, 8192);
    munmap(anonymous, 8192);
    munmap(deleted, 8192);
#endif
    fs::remove(path);
    fs::remove(root); // 仅移除本夹具的已知文件及空目录，不递归删除。
    return 0;
}

#else
int main() { return 3; } // macOS 仅编译占位，不虚称支持。
#endif
