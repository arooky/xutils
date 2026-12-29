#include "fsx.hpp"

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <cstdint>
#include <fcntl.h>
#include <io.h>
#endif

namespace watchfile::core {

bool valid_utf8_text(std::string_view s) {
    std::size_t i = 0;
    while (i < s.size()) {
        const auto c = static_cast<unsigned char>(s[i]);
        if (c == 0) {
            return false;
        }
        std::size_t need = 0;
        if (c <= 0x7F) {
            need = 1;
        } else if ((c & 0xE0) == 0xC0) {
            if (c < 0xC2) {
                return false;
            }
            need = 2;
        } else if ((c & 0xF0) == 0xE0) {
            need = 3;
        } else if ((c & 0xF8) == 0xF0) {
            if (c > 0xF4) {
                return false;
            }
            need = 4;
        } else {
            return false;
        }
        if (i + need > s.size()) {
            return false;
        }
        for (std::size_t k = 1; k < need; ++k) {
            const auto cc = static_cast<unsigned char>(s[i + k]);
            if ((cc & 0xC0) != 0x80) {
                return false;
            }
        }
        if (need == 3) {
            const auto c1 = static_cast<unsigned char>(s[i + 1]);
            if (c == 0xE0 && c1 < 0xA0) {
                return false;
            }
            if (c == 0xED && c1 >= 0xA0) {
                return false;
            }
        }
        if (need == 4) {
            const auto c1 = static_cast<unsigned char>(s[i + 1]);
            if (c == 0xF0 && c1 < 0x90) {
                return false;
            }
            if (c == 0xF4 && c1 > 0x8F) {
                return false;
            }
        }
        i += need;
    }
    return true;
}

#ifdef _WIN32
std::unique_ptr<std::FILE, decltype(&std::fclose)> open_shared_binary_read(const std::filesystem::path& path) {
    // rename 通知可早于 DELETE 句柄关闭；CRT ifstream 未共享删除，会误拒绝可读文件。
    const HANDLE handle = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                     nullptr, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (handle == INVALID_HANDLE_VALUE) {
        return {nullptr, std::fclose};
    }
    const int fd = _open_osfhandle(reinterpret_cast<std::intptr_t>(handle), _O_RDONLY | _O_BINARY);
    if (fd < 0) {
        CloseHandle(handle);
        return {nullptr, std::fclose};
    }
    std::FILE* file = _fdopen(fd, "rb");
    if (file == nullptr) {
        _close(fd);
    }
    return {file, std::fclose};
}

std::wstring utf8_to_wide(std::string_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    std::wstring out(static_cast<std::size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed);
    return out;
}

std::string wide_to_utf8(std::wstring_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = WideCharToMultiByte(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<std::size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed, nullptr, nullptr);
    return out;
}
#endif

std::filesystem::path utf8_to_path(std::string_view utf8) {
#ifdef _WIN32
    return std::filesystem::path(utf8_to_wide(utf8));
#else
    return std::filesystem::path(std::string(utf8));
#endif
}

std::string path_to_utf8(const std::filesystem::path& p) {
#ifdef _WIN32
    return wide_to_utf8(p.wstring());
#else
    return p.string();
#endif
}

}  // namespace watchfile::core
