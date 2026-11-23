#include "file_input.hpp"
#include "exit_codes.hpp"
#include <array>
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

namespace hashx::core {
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
        if (gptr() < egptr()) return traits_type::to_int_type(*gptr());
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
};

FileInput::FileInput(const std::filesystem::path& path) : buffer_(std::make_unique<Buffer>()) {
#ifdef _WIN32
    buffer_->file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN | FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (buffer_->file == INVALID_HANDLE_VALUE) {
        const auto error = GetLastError();
        exit_code = error == ERROR_ACCESS_DENIED ? kExitPermission :
            (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND) ? kExitNotFound : kExitNo;
    } else {
        BY_HANDLE_FILE_INFORMATION info{};
        if (GetFileType(buffer_->file) != FILE_TYPE_DISK) exit_code = kExitInvalid;
        else if (!GetFileInformationByHandle(buffer_->file, &info)) exit_code = kExitNo;
        else if (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) exit_code = kExitInvalid;
    }
#else
    buffer_->file = ::open(path.c_str(), O_RDONLY | O_CLOEXEC | O_NONBLOCK);
    if (buffer_->file < 0) {
        exit_code = errno == EACCES || errno == EPERM ? kExitPermission :
            (errno == ENOENT || errno == ENOTDIR) ? kExitNotFound : kExitNo;
    } else {
        struct stat info{};
        if (::fstat(buffer_->file, &info) != 0) exit_code = kExitNo;
        else if (!S_ISREG(info.st_mode)) exit_code = kExitInvalid;
    }
#endif
    if (exit_code == kExitPermission) error_code = "permission_denied";
    else if (exit_code == kExitNotFound) error_code = "not_found";
    else if (exit_code == kExitInvalid) error_code = "invalid_input";
    else if (exit_code != 0) error_code = "io_error";
}
FileInput::~FileInput() = default;
std::istream& FileInput::stream() { return buffer_->input; }
}
