#include "fsx.hpp"

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

#include <cstdio>
#include <system_error>

#ifndef _WIN32
#include <sys/stat.h>
#endif

namespace hashx::core {
namespace {

#ifdef _WIN32
std::wstring utf8_to_wide(std::string_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    std::wstring out(static_cast<size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed);
    return out;
}
#endif

std::string from_u8(const std::u8string& s) {
    return std::string(reinterpret_cast<const char*>(s.data()), s.size());
}

}  // namespace

// 拒绝 overlong、代理区与超出 U+10FFFF 的码点。
bool valid_utf8(std::string_view s) {
    std::size_t i = 0;
    while (i < s.size()) {
        const auto c = static_cast<unsigned char>(s[i]);
        if (c < 0x80) {
            ++i;
            continue;
        }
        std::size_t len = 0;
        char32_t cp = 0;
        char32_t min = 0;
        if ((c & 0xE0) == 0xC0) {
            len = 2;
            cp = c & 0x1F;
            min = 0x80;
        } else if ((c & 0xF0) == 0xE0) {
            len = 3;
            cp = c & 0x0F;
            min = 0x800;
        } else if ((c & 0xF8) == 0xF0) {
            len = 4;
            cp = c & 0x07;
            min = 0x10000;
        } else {
            return false;
        }
        if (len > s.size() - i) {
            return false;
        }
        for (std::size_t k = 1; k < len; ++k) {
            const auto b = static_cast<unsigned char>(s[i + k]);
            if ((b & 0xC0) != 0x80) {
                return false;
            }
            cp = (cp << 6) | (b & 0x3F);
        }
        if (cp < min || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) {
            return false;
        }
        i += len;
    }
    return true;
}

std::optional<std::uint64_t> regular_file_size(const std::filesystem::path& native) {
    std::error_code ec;
    const auto n = std::filesystem::file_size(native, ec);
    if (ec) {
        return std::nullopt;
    }
    return static_cast<std::uint64_t>(n);
}

std::filesystem::path utf8_to_path(std::string_view utf8) {
#ifdef _WIN32
    return std::filesystem::path(utf8_to_wide(utf8));
#else
    return std::filesystem::path(std::string(utf8));
#endif
}

bool is_directory_link(const std::filesystem::path& path) {
    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(path, ec);
    if (ec) {
        return false;
    }
#ifdef _WIN32
    const DWORD attr = GetFileAttributesW(path.c_str());
    if (attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_REPARSE_POINT) &&
        (attr & FILE_ATTRIBUTE_DIRECTORY)) {
        return true;
    }
#endif
    if (!std::filesystem::is_symlink(lst)) {
        return false;
    }
    const auto followed = std::filesystem::status(path, ec);
    if (ec) {
        // 悬空目录链接仍视为目录链接，避免当文件哈希
        return std::filesystem::is_directory(lst);
    }
    return std::filesystem::is_directory(followed);
}

std::optional<std::string> directory_id(const std::filesystem::path& path) {
#ifdef _WIN32
    const HANDLE h = CreateFileW(path.c_str(), 0,
                                 FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                                 FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        return std::nullopt;
    }
    BY_HANDLE_FILE_INFORMATION info{};
    const BOOL ok = GetFileInformationByHandle(h, &info);
    CloseHandle(h);
    if (!ok) {
        return std::nullopt;
    }
    char buf[80];
    const int n = std::snprintf(buf, sizeof(buf), "%lu:%lu:%lu",
                                static_cast<unsigned long>(info.dwVolumeSerialNumber),
                                static_cast<unsigned long>(info.nFileIndexHigh),
                                static_cast<unsigned long>(info.nFileIndexLow));
    if (n <= 0) {
        return std::nullopt;
    }
    return std::string(buf, static_cast<std::size_t>(n));
#else
    struct stat st {};
    if (::stat(path.c_str(), &st) != 0) {
        return std::nullopt;
    }
    return std::to_string(static_cast<unsigned long long>(st.st_dev)) + ":" +
           std::to_string(static_cast<unsigned long long>(st.st_ino));
#endif
}

PathInfo inspect_path(std::string_view utf8) {
    PathInfo info;
    if (utf8.empty()) {
        info.kind = PathKind::Empty;
        info.message = "路径为空";
        info.exit_code = kExitInvalid;
        return info;
    }
    info.native = utf8_to_path(utf8);
#ifdef _WIN32
    // 长路径：>260 时加 \\?\ 前缀（已有前缀则不动）
    const auto w = info.native.wstring();
    if (w.size() >= 260 && w.rfind(L"\\\\?\\", 0) != 0) {
        info.native = std::filesystem::path(L"\\\\?\\" + w);
    }
#endif

    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(info.native, ec);
    if (ec) {
        if (ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted) {
            info.kind = PathKind::Permission;
            info.message = "权限不足：" + std::string(utf8);
            info.exit_code = kExitPermission;
            return info;
        }
        info.kind = PathKind::Missing;
        info.message = "路径不存在：" + std::string(utf8);
        info.exit_code = kExitNotFound;
        return info;
    }
    if (!std::filesystem::exists(lst)) {
        info.kind = PathKind::Missing;
        info.message = "路径不存在：" + std::string(utf8);
        info.exit_code = kExitNotFound;
        return info;
    }

    if (is_directory_link(info.native) || std::filesystem::is_directory(lst)) {
        info.kind = PathKind::Directory;
        info.message = "是目录，请使用 hashx manifest：" + std::string(utf8);
        info.exit_code = kExitInvalid;
        return info;
    }

    // 即将当作文件打开的对象：直接路径用自身 status，符号链接用跟随目标。
    // 两者都必须再确认是普通文件。FIFO / socket / 字符设备 / 块设备打开可能阻塞。
    std::filesystem::file_status effective = lst;
    if (std::filesystem::is_symlink(lst)) {
        // 链接本身可 lstat。目标落在不可搜索目录时 stat 得到 EACCES，这是权限不足，不是不存在。
        std::error_code follow_ec;
        const auto followed = std::filesystem::status(info.native, follow_ec);
        if (follow_ec == std::errc::permission_denied || follow_ec == std::errc::operation_not_permitted) {
            info.kind = PathKind::Permission;
            info.message = "权限不足：" + std::string(utf8);
            info.exit_code = kExitPermission;
            return info;
        }
        if (follow_ec || !std::filesystem::exists(followed)) {
            info.kind = PathKind::Missing;
            info.message = "路径不存在：" + std::string(utf8);
            info.exit_code = kExitNotFound;
            return info;
        }
        if (std::filesystem::is_directory(followed)) {
            info.kind = PathKind::Directory;
            info.message = "是目录，请使用 hashx manifest：" + std::string(utf8);
            info.exit_code = kExitInvalid;
            return info;
        }
        effective = followed;
    }
    if (!std::filesystem::is_regular_file(effective)) {
        info.kind = PathKind::NotRegular;
        info.message = "不是普通文件：" + std::string(utf8);
        info.exit_code = kExitInvalid;
        return info;
    }

    info.kind = PathKind::RegularFile;
    info.exit_code = kExitOk;
    return info;
}

std::string generic_relative_utf8(const std::filesystem::path& path, const std::filesystem::path& root) {
    // 必须词法相对：std::filesystem::relative 在 MSVC 会 weakly_canonical，把 junction
    // 解析成目标路径，清单会写成 real-target/... 并重复收录。
    std::error_code ec;
    const auto abs_path = std::filesystem::absolute(path, ec);
    if (ec) {
        return from_u8(path.filename().generic_u8string());
    }
    const auto abs_root = std::filesystem::absolute(root, ec);
    if (ec) {
        return from_u8(path.filename().generic_u8string());
    }
    const auto rel = abs_path.lexically_relative(abs_root);
    auto s = from_u8(rel.generic_u8string());
    if (s.empty() || s == ".") {
        return from_u8(path.filename().generic_u8string());
    }
    while (s.starts_with("./")) {
        s.erase(0, 2);
    }
    return s;
}

bool is_json_manifest_relative_path(std::string_view utf8) {
    if (utf8.empty() || utf8.find('\0') != std::string_view::npos) {
        return false;
    }
    const auto path = utf8_to_path(utf8);
    // 盘符、UNC、根目录（/foo、\foo）以及盘符相对（C:foo）在 join 时都会离开 root。
    if (path.empty() || path.is_absolute() || path.has_root_name() || path.has_root_directory()) {
        return false;
    }
    for (const auto& part : path) {
        if (part == "..") {
            return false;
        }
    }
    return true;
}

}  // namespace hashx::core
