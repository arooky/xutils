#include "fsx.hpp"
#include "glob.hpp"
#include "path_list.hpp"

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <bcrypt.h>
#endif

#include <algorithm>
#include <array>
#include <cerrno>
#include <cstdio>
#include <fstream>
#include <iostream>
#include <limits>
#include <system_error>

#ifndef _WIN32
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

namespace {

template<class Read>
ReadResult read_list_blocks(std::vector<std::string>& paths, std::uint64_t size, Read read) {
    auto invalid = [](PathList::Error error) {
        return fail_read(error.code, error.message, kExitInvalid);
    };
    if (size > PathList::max_bytes) return invalid(PathList::too_large);
    PathList list;
    std::array<char, 64 * 1024> block;
    ReadResult result;
    for (;;) {
        const auto count = read(block.data(), block.size());
        if (count < 0 || (count == 0 && result.size < size)) {
            return fail_read("io_error", "读取路径清单中途失败", kExitNo);
        }
        if (count == 0) break;
        const auto n = static_cast<std::size_t>(count);
        if (auto error = list.append({block.data(), n})) return invalid(*error);
        result.size += n;
    }
    if (auto error = list.finish()) return invalid(*error);
    paths = std::move(list.paths);
    result.ok = true;
    return result;
}

// 普通业务文件仍按原大小完整读取。清单复用同一句柄的类型、大小与权限检查。
ReadResult read_file(std::string_view open_utf8, std::vector<std::string>* path_list) {
    const auto path = utf8_to_path(open_utf8);
    const std::string shown(open_utf8);
    auto not_regular = [&]() {
        return fail_read("invalid_path", "路径清单必须是普通文件，不能是链接：" + shown, kExitInvalid);
    };
#ifdef _WIN32
    WinHandle file;
    file.handle = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_EXISTING,
                              path_list ? FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS : FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file.handle == INVALID_HANDLE_VALUE) {
        const DWORD err = GetLastError();
        if (path_list && (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)) {
            return fail_read("not_found", "找不到路径清单：" + shown, kExitNotFound);
        }
        if (err == ERROR_ACCESS_DENIED) {
            return fail_read("permission_denied", "权限不足：" + shown, kExitPermission);
        }
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    if (path_list) {
        BY_HANDLE_FILE_INFORMATION info{};
        if (GetFileType(file.handle) != FILE_TYPE_DISK) return not_regular();
        if (!GetFileInformationByHandle(file.handle, &info)) {
            return fail_read("io_error", "无法检查路径清单：" + shown, kExitNo);
        }
        if (info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) return not_regular();
    }
    LARGE_INTEGER size{};
    if (!GetFileSizeEx(file.handle, &size) || size.QuadPart < 0 ||
        static_cast<unsigned long long>(size.QuadPart) >
            static_cast<unsigned long long>(std::numeric_limits<std::size_t>::max())) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    if (path_list) {
        return read_list_blocks(*path_list, static_cast<std::uint64_t>(size.QuadPart),
            [&](char* data, std::size_t amount) -> int {
                DWORD n = 0;
                if (!ReadFile(file.handle, data, static_cast<DWORD>(amount), &n, nullptr)) return -1;
                return static_cast<int>(n);
            });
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
    if (path_list && ::lstat(path.c_str(), &pre) == 0 && !S_ISREG(pre.st_mode)) return not_regular();
    if (!path_list && ::stat(path.c_str(), &pre) == 0 && !S_ISREG(pre.st_mode) && !S_ISDIR(pre.st_mode)) {
        return fail_read("io_error", "无法读取：" + shown, kExitNo);
    }
    PosixFd file;
    // 非阻塞打开消除 stat 与 open 之间被替换为 FIFO 的等待窗口；
    // 下方 fstat 校验并读取同一个句柄，普通文件读取不受 O_NONBLOCK 影响。
    file.fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NONBLOCK | (path_list ? O_NOFOLLOW : 0));
    if (file.fd < 0) {
        const int err = errno;
        if (path_list && (err == ENOENT || err == ENOTDIR)) {
            return fail_read("not_found", "找不到路径清单：" + shown, kExitNotFound);
        }
        if (path_list && err == ELOOP) return not_regular();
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
        if (path_list) return not_regular();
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
    if (path_list) {
        return read_list_blocks(*path_list, static_cast<std::uint64_t>(st.st_size),
            [&](char* data, std::size_t amount) {
                ssize_t n;
                do { n = ::read(file.fd, data, amount); } while (n < 0 && errno == EINTR);
                return n;
            });
    }
    ReadResult r;
    r.source_mode = st.st_mode & 0777;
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

}  // namespace

ReadResult read_all_bytes(std::string_view open_utf8) {
    return read_file(open_utf8, nullptr);
}

ReadResult read_path_list(std::string_view source, std::vector<std::string>& paths) {
    if (source != "-") return read_file(source, &paths);
#ifdef _WIN32
    if (_setmode(_fileno(stdin), _O_BINARY) == -1) {
        return fail_read("io_error", "无法以二进制模式读取标准输入", kExitNo);
    }
#endif
    // 短读立即交给解析器，管道超限时不必等待对端关闭。
    return read_list_blocks(paths, 0, [](char* data, std::size_t amount) {
        for (;;) {
#ifdef _WIN32
            const auto n = _read(_fileno(stdin), data, static_cast<unsigned>(amount));
#else
            const auto n = ::read(STDIN_FILENO, data, amount);
#endif
            if (n >= 0 || errno != EINTR) return n;
        }
    });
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

static std::optional<WriteError> atomic_write_impl(std::string_view dest_utf8, std::span<const std::byte> bytes,
                                                   std::optional<unsigned> backup_mode) {
    const auto dest = utf8_to_path(dest_utf8);
    auto parent = dest.parent_path();
    if (parent.empty()) parent = ".";
    std::filesystem::path tmp;
    // 只在系统确认独占创建成功之后取得清理权；碰撞文件（包括链接）完全不打开。
    // 不使用目标名称作前缀，避免合法长文件名因增加后缀而不可写。
#ifdef _WIN32
    WinHandle file;
    for (int attempt = 0; attempt < 128; ++attempt) {
        unsigned char random[16];
        if (BCryptGenRandom(nullptr, random, sizeof(random), BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0) break;
        std::wstring name = L".encx.tmp.";
        constexpr wchar_t hex[] = L"0123456789abcdef";
        for (const auto c : random) { name += hex[c >> 4]; name += hex[c & 15]; }
        tmp = parent / name;
        file.handle = CreateFileW(tmp.c_str(), GENERIC_WRITE | DELETE,
                                  0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file.handle != INVALID_HANDLE_VALUE) break;
        if (GetLastError() != ERROR_FILE_EXISTS && GetLastError() != ERROR_ALREADY_EXISTS) break;
    }
    if (file.handle == INVALID_HANDLE_VALUE) {
        return WriteError{"无法独占创建临时文件：" + std::string(dest_utf8)};
    }
    // 守护句柄继续固定本次创建的对象；关闭写句柄后也不再按临时路径重开。
    WinHandle guard;
    if (!DuplicateHandle(GetCurrentProcess(), file.handle, GetCurrentProcess(), &guard.handle,
                         0, FALSE, DUPLICATE_SAME_ACCESS)) {
        FILE_DISPOSITION_INFO disposition{TRUE};
        SetFileInformationByHandle(file.handle, FileDispositionInfo, &disposition, sizeof(disposition));
        return WriteError{"无法固定临时文件句柄：" + std::string(dest_utf8)};
    }
    auto cleanup = [&] {
        FILE_DISPOSITION_INFO disposition{TRUE};
        SetFileInformationByHandle(guard.handle, FileDispositionInfo, &disposition, sizeof(disposition));
    };
    bool written = true;
    std::size_t offset = 0;
    while (offset < bytes.size()) {
        const auto count = static_cast<DWORD>(std::min<std::size_t>(bytes.size() - offset, 1u << 20));
        DWORD actual = 0;
        if (!WriteFile(file.handle, bytes.data() + offset, count, &actual, nullptr) || actual == 0) {
            written = false; break;
        }
        offset += actual;
    }
    if (written && !FlushFileBuffers(file.handle)) written = false;
    const HANDLE closing = file.handle;
    file.handle = INVALID_HANDLE_VALUE;
    const bool closed = CloseHandle(closing) != 0;
    if (!written || !closed) {
        cleanup();
        return WriteError{(!written ? "写入或刷新临时文件失败：" : "关闭临时文件失败：") + std::string(dest_utf8)};
    }
    std::error_code absolute_error;
    const auto target = std::filesystem::absolute(dest, absolute_error).wstring();
    const auto name_bytes = target.size() * sizeof(wchar_t);
    std::vector<std::byte> rename_storage(sizeof(FILE_RENAME_INFO) + name_bytes);
    auto* rename_info = reinterpret_cast<FILE_RENAME_INFO*>(rename_storage.data());
    rename_info->ReplaceIfExists = backup_mode ? FALSE : TRUE;
    rename_info->RootDirectory = nullptr;
    rename_info->FileNameLength = static_cast<DWORD>(name_bytes);
    std::copy(target.begin(), target.end(), rename_info->FileName);
    if (absolute_error || !SetFileInformationByHandle(guard.handle, FileRenameInfo, rename_info,
                                                     static_cast<DWORD>(rename_storage.size()))) {
        const auto system_error = absolute_error ? static_cast<DWORD>(absolute_error.value()) : GetLastError();
        cleanup();
        if (backup_mode && (system_error == ERROR_ALREADY_EXISTS || system_error == ERROR_FILE_EXISTS)) {
            return WriteError{"备份路径冲突：" + std::string(dest_utf8) + " 已存在，未改写该原件。", kExitInvalid};
        }
        return WriteError{(backup_mode ? "无法创建备份：" : "无法替换目标文件：") + std::string(dest_utf8) +
                          "（系统错误 " + std::to_string(system_error) + "）"};
    }
#else
    auto pattern = (parent / ".encx.tmp.XXXXXX").string();
    // 私有目录阻止其它用户在关闭文件后替换 payload；提交和清理都通过固定的 dirfd。
    if (::mkdtemp(pattern.data()) == nullptr) {
        return WriteError{"无法独占创建临时目录：" + std::string(dest_utf8)};
    }
    tmp = pattern;
    PosixFd directory;
    directory.fd = ::open(tmp.c_str(), O_RDONLY | O_DIRECTORY | O_CLOEXEC | O_NOFOLLOW);
    if (directory.fd < 0) {
        ::rmdir(tmp.c_str());
        return WriteError{"无法打开临时目录：" + std::string(dest_utf8)};
    }
    bool owns_payload = false;
    auto cleanup = [&] {
        if (owns_payload) ::unlinkat(directory.fd, "payload", 0);
        ::rmdir(tmp.c_str());
    };
    PosixFd file;
    // 使用读取原件的同一 fd 取得权限。创建时受 umask 限制，不事后放宽。
    const mode_t create_mode = 0666 & backup_mode.value_or(0666);
    file.fd = ::openat(directory.fd, "payload", O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC | O_NOFOLLOW, create_mode);
    if (file.fd < 0) {
        cleanup();
        return WriteError{"无法独占创建临时文件：" + std::string(dest_utf8)};
    }
    owns_payload = true;
    struct stat original{};
    if (!backup_mode && ::stat(dest.c_str(), &original) == 0 && S_ISREG(original.st_mode) &&
        ::fchmod(file.fd, original.st_mode & 0777) != 0) {
        cleanup();
        return WriteError{"无法保留目标权限：" + std::string(dest_utf8)};
    }
    bool written = ::fcntl(file.fd, F_SETFD, FD_CLOEXEC) != -1;
    std::size_t offset = 0;
    while (written && offset < bytes.size()) {
        const auto count = std::min<std::size_t>(bytes.size() - offset, 1u << 20);
        const auto actual = ::write(file.fd, bytes.data() + offset, count);
        if (actual < 0 && errno == EINTR) continue;
        if (actual <= 0) { written = false; break; }
        offset += static_cast<std::size_t>(actual);
    }
    if (written && ::fsync(file.fd) != 0) written = false;
    const int closing = file.fd;
    file.fd = -1;
    // close 返回 EINTR 时也不重试：Linux 可能已释放 fd，重试可能关闭其它线程的新 fd。
    const bool closed = ::close(closing) == 0;
    if (!written || !closed) {
        cleanup();
        return WriteError{(!written ? "写入或刷新临时文件失败：" : "关闭临时文件失败：") + std::string(dest_utf8)};
    }
    if (backup_mode) {
        // linkat 只会新增目录项。即使预检后出现同名文件或断链，也不能替换它。
        const int error = ::linkat(directory.fd, "payload", AT_FDCWD, dest.c_str(), 0) == 0 ? 0 : errno;
        cleanup();
        if (error == EEXIST) {
            return WriteError{"备份路径冲突：" + std::string(dest_utf8) + " 已存在，未改写该原件。", kExitInvalid};
        }
        if (error != 0) {
            return WriteError{"无法创建备份：" + std::string(dest_utf8) + "（系统错误 " + std::to_string(error) + "）"};
        }
    } else {
        if (::renameat(directory.fd, "payload", AT_FDCWD, dest.c_str()) != 0) {
            // 不能先删除目标再重试。
            cleanup();
            return WriteError{"无法替换目标文件：" + std::string(dest_utf8)};
        }
        ::rmdir(tmp.c_str());
    }
#endif
    return std::nullopt;
}

std::optional<WriteError> atomic_write(std::string_view dest_utf8, std::span<const std::byte> bytes) {
    return atomic_write_impl(dest_utf8, bytes, std::nullopt);
}

std::optional<WriteError> write_backup(std::string_view dest_utf8, std::span<const std::byte> original,
                                       unsigned source_mode) {
    return atomic_write_impl(std::string(dest_utf8) + ".bak", original, source_mode);
}

}  // namespace encx::core
