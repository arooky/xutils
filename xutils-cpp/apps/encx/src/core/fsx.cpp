#include "fsx.hpp"
#include "glob.hpp"

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

#include <algorithm>
#include <fstream>
#include <iostream>
#include <limits>
#include <system_error>

#ifndef _WIN32
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace encx::core {
namespace {

#ifdef _WIN32
std::wstring utf8_to_wide(std::string_view s) {
    if (s.empty()) {
        return {};
    }
    const int needed = MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), nullptr, 0);
    std::wstring out(static_cast<std::size_t>(needed), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.data(), static_cast<int>(s.size()), out.data(), needed);
    return out;
}
#endif

std::string from_u8(const std::u8string& s) {
    return std::string(reinterpret_cast<const char*>(s.data()), s.size());
}

ReadResult fail_read(std::string code, std::string message, int exit_code) {
    ReadResult r;
    r.error_code = std::move(code);
    r.error_message = std::move(message);
    r.exit_code = exit_code;
    return r;
}

#ifdef _WIN32
struct WinHandle {
    HANDLE handle = INVALID_HANDLE_VALUE;
    ~WinHandle() {
        if (handle != INVALID_HANDLE_VALUE) {
            CloseHandle(handle);
        }
    }
    WinHandle() = default;
    WinHandle(const WinHandle&) = delete;
    WinHandle& operator=(const WinHandle&) = delete;
};
#else
struct PosixFd {
    int fd = -1;
    ~PosixFd() {
        if (fd >= 0) {
            ::close(fd);
        }
    }
    PosixFd() = default;
    PosixFd(const PosixFd&) = delete;
    PosixFd& operator=(const PosixFd&) = delete;
};
#endif

}  // namespace

std::filesystem::path utf8_to_path(std::string_view utf8) {
#ifdef _WIN32
    return std::filesystem::path(utf8_to_wide(utf8));
#else
    return std::filesystem::path(std::string(utf8));
#endif
}

std::string path_to_utf8(const std::filesystem::path& path) {
    return from_u8(path.u8string());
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
        info.exit_code = kExitOk;
        return info;
    }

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
            info.exit_code = kExitOk;
            return info;
        }
    }

    info.kind = PathKind::RegularFile;
    info.exit_code = kExitOk;
    return info;
}

std::string generic_relative_utf8(const std::filesystem::path& path, const std::filesystem::path& root) {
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

std::string join_display(std::string_view root_arg, std::string_view rel) {
    std::string root(root_arg);
    while (!root.empty() && (root.back() == '/' || root.back() == '\\')) {
        root.pop_back();
    }
    if (rel.empty()) {
        return root;
    }
    return root + "/" + std::string(rel);
}

ListResult list_targets(std::string_view path_utf8, std::span<const std::string> exclude) {
    ListResult out;
    auto info = inspect_path(path_utf8);
    if (info.kind == PathKind::Empty || info.kind == PathKind::Missing || info.kind == PathKind::Permission) {
        out.failed_top = true;
        out.top_exit = info.exit_code;
        out.top_message = info.message;
        if (info.kind == PathKind::Empty) {
            out.top_code = "invalid_input";
        } else if (info.kind == PathKind::Permission) {
            out.top_code = "permission_denied";
        } else {
            out.top_code = "not_found";
        }
        return out;
    }

    if (info.kind == PathKind::RegularFile) {
        ListedFile f;
        f.display = std::string(path_utf8);
        f.open_utf8 = std::string(path_utf8);
        f.from_directory = false;
        out.files.push_back(std::move(f));
        return out;
    }

    const auto root_path = info.native;
    std::vector<std::filesystem::path> dirs;
    dirs.push_back(root_path);
    // 不用 skip_permission_denied。libstdc++ / MSVC 在打开目录得到拒绝且带上该选项时
    // 会清掉 error_code 并返回 end，顶层不可读目录会变成空 files 且退出码 0。
    while (!dirs.empty()) {
        const auto dir = std::move(dirs.back());
        dirs.pop_back();
        std::error_code it_ec;
        auto it = std::filesystem::directory_iterator(dir, it_ec);
        if (it_ec) {
            const auto rel = dir == root_path ? std::string{} : generic_relative_utf8(dir, root_path);
            const bool perm = it_ec == std::errc::permission_denied || it_ec == std::errc::operation_not_permitted;
            if (dir == root_path) {
                out.failed_top = true;
                out.top_exit = perm ? kExitPermission : kExitNo;
                out.top_code = perm ? "permission_denied" : "partial_failure";
                out.top_message = perm ? ("无法遍历：" + std::string(path_utf8)) : ("遍历失败：" + std::string(path_utf8));
                return out;
            }
            WalkFailure fail;
            fail.display = join_display(path_utf8, rel);
            fail.code = "partial_failure";
            fail.message = (perm ? "权限不足：" : "无法遍历：") + fail.display;
            fail.exit_code = kExitNo;
            out.failures.push_back(std::move(fail));
            out.walk_exit = std::max(out.walk_exit, kExitNo);
            continue;
        }
        const auto end = std::filesystem::directory_iterator();
        for (; it != end; it.increment(it_ec)) {
            if (it_ec) {
                it_ec.clear();
                continue;
            }
            const auto& p = it->path();
            const auto rel = generic_relative_utf8(p, root_path);
            if (path_excluded(rel, exclude)) {
                continue;
            }
            if (is_directory_link(p)) {
                out.skip_messages.push_back("跳过目录链接（不跟随）：" + rel);
                out.walk_exit = std::max(out.walk_exit, kExitNo);
                continue;
            }
            std::error_code st_ec;
            const auto entry_st = it->symlink_status(st_ec);
            if (st_ec == std::errc::permission_denied || st_ec == std::errc::operation_not_permitted) {
                WalkFailure fail;
                fail.display = join_display(path_utf8, rel);
                fail.code = "partial_failure";
                fail.message = "权限不足：" + fail.display;
                fail.exit_code = kExitNo;
                out.failures.push_back(std::move(fail));
                out.walk_exit = std::max(out.walk_exit, kExitNo);
                continue;
            }
            if (std::filesystem::is_directory(entry_st)) {
                dirs.push_back(p);
                continue;
            }
            if (!(std::filesystem::is_regular_file(entry_st) || std::filesystem::is_symlink(entry_st))) {
                continue;
            }
            ListedFile f;
            f.display = join_display(path_utf8, rel);
            f.open_utf8 = path_to_utf8(p);
            f.from_directory = true;
            out.files.push_back(std::move(f));
        }
    }
    return out;
}

ReadResult read_all_bytes(std::string_view open_utf8) {
    const auto path = utf8_to_path(open_utf8);
    const std::string shown(open_utf8);
#ifdef _WIN32
    WinHandle file;
    file.handle = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file.handle == INVALID_HANDLE_VALUE) {
        const DWORD err = GetLastError();
        if (err == ERROR_ACCESS_DENIED) {
            return fail_read("permission_denied", "权限不足：" + shown, kExitPermission);
        }
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file.handle, &size) || size.QuadPart < 0 ||
        static_cast<unsigned long long>(size.QuadPart) >
            static_cast<unsigned long long>(std::numeric_limits<std::size_t>::max())) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    ReadResult r;
    r.bytes.resize(static_cast<std::size_t>(size.QuadPart));
    std::size_t got = 0;
    while (got < r.bytes.size()) {
        const auto chunk = static_cast<DWORD>(std::min<std::size_t>(r.bytes.size() - got, static_cast<std::size_t>(1u << 20)));
        DWORD n = 0;
        if (!ReadFile(file.handle, reinterpret_cast<char*>(r.bytes.data()) + got, chunk, &n, nullptr) || n == 0) {
            return fail_read("io_error", "读取中途失败：" + shown, kExitNo);
        }
        got += n;
    }
    r.ok = true;
    r.size = r.bytes.size();
    return r;
#else
    // 显式 FIFO 的 open 会阻塞到对端打开。先 stat 并跟随链接：成功且既非普通文件也非目录
    //（FIFO、套接字、设备，以及指向它们的符号链接）时直接失败，不打开。stat 失败则保持下面的 open 路径。
    struct stat pre {};
    if (::stat(path.c_str(), &pre) == 0 && !S_ISREG(pre.st_mode) && !S_ISDIR(pre.st_mode)) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    PosixFd file;
    file.fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (file.fd < 0) {
        const int err = errno;
        if (err == EACCES || err == EPERM) {
            return fail_read("permission_denied", "权限不足：" + shown, kExitPermission);
        }
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    struct stat st {};
    if (::fstat(file.fd, &st) != 0 || st.st_size < 0) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    if (!S_ISREG(st.st_mode)) {
        // 目录能打开，但 read 会失败：这是读取中途的 I/O，不是打开拒绝。
        // FIFO / socket 可能阻塞，与原先 seek 失败一样直接记无法读取，不读。
        if (!S_ISDIR(st.st_mode)) {
            return fail_read("io_error", "无法读取：" + shown, kExitNo);
        }
        char probe = 0;
        for (;;) {
            const auto n = ::read(file.fd, &probe, 1);
            if (n < 0 && errno == EINTR) {
                continue;
            }
            return fail_read("io_error", "读取中途失败：" + shown, kExitNo);
        }
    }
    if (static_cast<unsigned long long>(st.st_size) >
        static_cast<unsigned long long>(std::numeric_limits<std::size_t>::max())) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    ReadResult r;
    r.bytes.resize(static_cast<std::size_t>(st.st_size));
    std::size_t got = 0;
    while (got < r.bytes.size()) {
        const auto n = ::read(file.fd, reinterpret_cast<char*>(r.bytes.data()) + got, r.bytes.size() - got);
        if (n < 0) {
            if (errno == EINTR) {
                continue;
            }
            return fail_read("io_error", "读取中途失败：" + shown, kExitNo);
        }
        if (n == 0) {
            return fail_read("io_error", "读取中途失败：" + shown, kExitNo);
        }
        got += static_cast<std::size_t>(n);
    }
    r.ok = true;
    r.size = r.bytes.size();
    return r;
#endif
}

ReadResult read_stdin_bytes() {
    ReadResult r;
#ifdef _WIN32
    _setmode(_fileno(stdin), _O_BINARY);
#endif
    std::vector<char> buf(64 * 1024);
    std::vector<std::byte> acc;
    while (std::cin) {
        std::cin.read(buf.data(), static_cast<std::streamsize>(buf.size()));
        const auto n = std::cin.gcount();
        if (n > 0) {
            const auto* p = reinterpret_cast<const std::byte*>(buf.data());
            acc.insert(acc.end(), p, p + n);
        }
    }
    r.ok = true;
    r.bytes = std::move(acc);
    r.size = r.bytes.size();
    return r;
}

bool atomic_write(std::string_view dest_utf8, std::span<const std::byte> bytes, std::string& err) {
    const auto dest = utf8_to_path(dest_utf8);
    auto tmp = dest;
    tmp += ".encx.tmp";
    {
        std::ofstream out(tmp, std::ios::binary | std::ios::trunc);
        if (!out) {
            err = "无法写入临时文件：" + path_to_utf8(tmp);
            return false;
        }
        if (!bytes.empty() &&
            !out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()))) {
            err = "写入失败：" + path_to_utf8(tmp);
            out.close();
            std::error_code ec;
            std::filesystem::remove(tmp, ec);
            return false;
        }
        // 小写入可能仍在缓冲中；close 的刷新失败也必须在替换目标前处理。
        out.close();
        if (!out) {
            err = "关闭临时文件失败：" + path_to_utf8(tmp);
            std::error_code ec;
            std::filesystem::remove(tmp, ec);
            return false;
        }
    }
#ifdef _WIN32
    if (!MoveFileExW(tmp.c_str(), dest.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        err = "无法替换目标文件：" + std::string(dest_utf8);
        std::error_code ec;
        std::filesystem::remove(tmp, ec);
        return false;
    }
#else
    std::error_code ec;
    std::filesystem::rename(tmp, dest, ec);
    if (ec) {
        // rename 失败必须保留原目标（含已有空目录）。不得先删除目标再重试。
        err = "无法替换目标文件：" + std::string(dest_utf8);
        std::error_code rm_ec;
        std::filesystem::remove(tmp, rm_ec);
        return false;
    }
#endif
    return true;
}

bool write_backup(std::string_view dest_utf8, std::span<const std::byte> original, std::string& err) {
    // 同目录 <文件名>.bak；已存在则覆盖。读写是 I/O。
    std::string bak(dest_utf8);
    bak += ".bak";
    return atomic_write(bak, original, err);
}

}  // namespace encx::core
