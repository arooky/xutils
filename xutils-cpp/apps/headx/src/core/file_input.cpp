#include "file_input.hpp"
#include "exit_codes.hpp"
#include <array>
#include <chrono>
#include <format>
#include <limits>
#include <utility>
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace headx::core {
struct FileInput::Buffer final : std::streambuf {
#ifdef _WIN32
    HANDLE file = INVALID_HANDLE_VALUE;
#else
    int file = -1;
#endif
    std::array<char, 64 * 1024> bytes{};
    std::istream input{this};
    ~Buffer() {
#ifdef _WIN32
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
#else
        if (file >= 0) ::close(file);
#endif
    }
    int_type underflow() override {
        if (gptr() && gptr() < egptr()) return traits_type::to_int_type(*gptr());
        std::size_t count = 0;
#ifdef _WIN32
        DWORD actual = 0;
        if (!ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &actual, nullptr))
            throw std::ios_base::failure("读取文件句柄失败");
        count = actual;
#else
        ssize_t actual = 0;
        do { actual = ::read(file, bytes.data(), bytes.size()); } while (actual < 0 && errno == EINTR);
        if (actual < 0) throw std::ios_base::failure("读取文件句柄失败");
        count = static_cast<std::size_t>(actual);
#endif
        if (count == 0) return traits_type::eof();
        setg(bytes.data(), bytes.data(), bytes.data() + count);
        return traits_type::to_int_type(*gptr());
    }
    pos_type seekoff(off_type offset, std::ios_base::seekdir direction, std::ios_base::openmode mode) override {
        if (!(mode & std::ios_base::in) || (mode & std::ios_base::out)) return pos_type(off_type(-1));
        // 系统句柄已预读，当前位置必须扣除尚未消费的缓冲字节。
        if (direction == std::ios_base::cur && gptr()) {
            const auto unread = static_cast<off_type>(egptr() - gptr());
            if (offset < std::numeric_limits<off_type>::min() + unread) return pos_type(off_type(-1));
            offset -= unread;
        }
#ifdef _WIN32
        DWORD origin;
        if (direction == std::ios_base::beg) origin = FILE_BEGIN;
        else if (direction == std::ios_base::cur) origin = FILE_CURRENT;
        else if (direction == std::ios_base::end) origin = FILE_END;
        else return pos_type(off_type(-1));
        LARGE_INTEGER distance{}, position{}; distance.QuadPart = offset;
        if (!SetFilePointerEx(file, distance, &position, origin)) return pos_type(off_type(-1));
        setg(nullptr, nullptr, nullptr);
        return pos_type(position.QuadPart);
#else
        int origin;
        if (direction == std::ios_base::beg) origin = SEEK_SET;
        else if (direction == std::ios_base::cur) origin = SEEK_CUR;
        else if (direction == std::ios_base::end) origin = SEEK_END;
        else return pos_type(off_type(-1));
        if (!std::in_range<off_t>(offset)) return pos_type(off_type(-1));
        const auto position = ::lseek(file, static_cast<off_t>(offset), origin);
        if (position < 0) return pos_type(off_type(-1));
        setg(nullptr, nullptr, nullptr);
        return pos_type(position);
#endif
    }
    pos_type seekpos(pos_type position, std::ios_base::openmode mode) override {
        return seekoff(static_cast<off_type>(position), std::ios_base::beg, mode);
    }
};

FileInput::FileInput(const std::filesystem::path& path, bool path_list) : buffer_(std::make_unique<Buffer>()) {
    std::optional<std::chrono::sys_seconds> modified_time;
#ifdef _WIN32
    buffer_->file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | (path_list ? FILE_FLAG_OPEN_REPARSE_POINT : 0), nullptr);
    if (buffer_->file == INVALID_HANDLE_VALUE) {
        const auto error = GetLastError();
        exit_code = error == ERROR_ACCESS_DENIED ? kExitPermission :
            (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND) ? kExitNotFound : kExitNo;
    } else {
        BY_HANDLE_FILE_INFORMATION info{};
        if (GetFileType(buffer_->file) != FILE_TYPE_DISK) exit_code = kExitInvalid;
        else if (!GetFileInformationByHandle(buffer_->file, &info)) exit_code = kExitNo;
        else if (path_list && (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) exit_code = kExitInvalid;
        else if (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) { exit_code = kExitInvalid; error_code = "is_directory"; }
        else {
            size = (static_cast<std::uint64_t>(info.nFileSizeHigh) << 32) | info.nFileSizeLow;
            const auto ticks = (static_cast<std::uint64_t>(info.ftLastWriteTime.dwHighDateTime) << 32) | info.ftLastWriteTime.dwLowDateTime;
            // FILETIME从1601年计100ns，先转秒再相减，避免无符号/有符号转换回绕。
            modified_time = std::chrono::sys_seconds(std::chrono::seconds(static_cast<std::int64_t>(ticks / 10000000) - 11644473600LL));
        }
    }
#else
    if (path_list) {
        struct stat before{};
        if (::lstat(path.c_str(), &before) == 0 && !S_ISREG(before.st_mode)) {
            exit_code = kExitInvalid;
            error_code = "invalid_path";
            return;
        }
    }
    buffer_->file = ::open(path.c_str(), O_RDONLY | O_NONBLOCK | O_CLOEXEC | (path_list ? O_NOFOLLOW : 0));
    if (buffer_->file < 0) {
        exit_code = errno == EACCES || errno == EPERM ? kExitPermission :
            (errno == ENOENT || errno == ENOTDIR) ? kExitNotFound :
            (path_list && errno == ELOOP) ? kExitInvalid : kExitNo;
    } else {
        struct stat info{};
        if (::fstat(buffer_->file, &info) != 0) exit_code = kExitNo;
        else if (S_ISDIR(info.st_mode)) { exit_code = kExitInvalid; error_code = "is_directory"; }
        else if (!S_ISREG(info.st_mode)) exit_code = kExitInvalid;
        else if (info.st_size < 0) exit_code = kExitNo;
        else {
            size = static_cast<std::uint64_t>(info.st_size);
            modified_time = std::chrono::sys_seconds(std::chrono::seconds(info.st_mtime));
        }
    }
#endif
    if (exit_code == kExitPermission) error_code = "permission_denied";
    else if (exit_code == kExitNotFound) error_code = "not_found";
    else if (exit_code == kExitInvalid && error_code.empty()) error_code = "invalid_input";
    else if (exit_code != 0 && error_code.empty()) error_code = "io_error";
    if (modified_time) modified = std::format("{:%Y-%m-%dT%H:%M:%S}Z", *modified_time);
}
FileInput::~FileInput() = default;
std::istream& FileInput::stream() { return buffer_->input; }
}
