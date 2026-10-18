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

#include <system_error>

namespace headx::core {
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

}  // namespace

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
        return std::filesystem::is_directory(lst);
    }
    return std::filesystem::is_directory(followed);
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
        info.message = "是目录，headx 不递归：" + std::string(utf8);
        info.exit_code = kExitInvalid;
        return info;
    }

    // 即将打开的对象：直接路径用自身 status，符号链接用跟随目标。
    // 两者都必须是普通文件。FIFO / socket / 字符设备 / 块设备打开可能阻塞。
    std::filesystem::file_status effective = lst;
    if (std::filesystem::is_symlink(lst)) {
        const auto followed = std::filesystem::status(info.native, ec);
        if (ec || !std::filesystem::exists(followed)) {
            info.kind = PathKind::Missing;
            info.message = "路径不存在：" + std::string(utf8);
            info.exit_code = kExitNotFound;
            return info;
        }
        if (std::filesystem::is_directory(followed)) {
            info.kind = PathKind::Directory;
            info.message = "是目录，headx 不递归：" + std::string(utf8);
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

}  // namespace headx::core
