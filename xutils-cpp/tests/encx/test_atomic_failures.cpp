// 本测试单独编译 fsx.cpp，仅在测试翻译单元替换系统调用，不进入产品。
#include "core/fsx.hpp"
#include "cli/execute.hpp"
#include <algorithm>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <limits>
#include <system_error>
#include <doctest/doctest.h>
#ifdef _WIN32
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#include <fcntl.h>
#include <io.h>
#else
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace {
enum class Fault { none, setup, write, flush, close, replace };
Fault fault = Fault::none;
int fault_hits = 0;
std::filesystem::path raced_backup;
void inject_competitor(const std::filesystem::path& path) {
    if (!raced_backup.empty() && path == raced_backup) {
        REQUIRE_FALSE(std::filesystem::exists(path));
        std::ofstream out(path, std::ios::binary);
        out << "OTHER";
        REQUIRE(out.good());
        raced_backup.clear();
    }
}
#ifdef _WIN32
HANDLE writing = INVALID_HANDLE_VALUE;
bool collide_once = false;
std::filesystem::path collision_path;
std::filesystem::path writing_path;
bool probe_guard = false;
int guard_probes = 0;
HANDLE WINAPI test_create(LPCWSTR p, DWORD a, DWORD s, LPSECURITY_ATTRIBUTES sec, DWORD d, DWORD f, HANDLE t) {
    if (d == CREATE_NEW && collide_once) {
        collide_once = false;
        collision_path = p;
        const auto owned_by_other = CreateFileW(p, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        REQUIRE(owned_by_other != INVALID_HANDLE_VALUE);
        DWORD actual = 0;
        REQUIRE(WriteFile(owned_by_other, "COLLISION", 9, &actual, nullptr));
        REQUIRE(CloseHandle(owned_by_other));
    }
    const auto h = CreateFileW(p, a, s, sec, d, f, t);
    if (d == CREATE_NEW && h != INVALID_HANDLE_VALUE) { writing = h; writing_path = p; }
    return h;
}

#ifdef _WIN32
TEST_CASE("随机候选的真实独占碰撞必须重试并保留碰撞文件") {
    const auto dest = std::filesystem::temp_directory_path() / ("encx-exclusive-" + std::to_string(GetCurrentProcessId()));
    const std::vector<std::byte> payload(3, std::byte{'X'});
    collide_once = true;
    probe_guard = true;
    guard_probes = 0;
    REQUIRE_FALSE(encx::core::atomic_write(encx::core::path_to_utf8(dest), payload).has_value());
    probe_guard = false;
    CHECK(guard_probes == 1);
    REQUIRE_FALSE(collision_path.empty());
    std::ifstream in(collision_path); std::string text; in >> text;
    CHECK(text == "COLLISION");
    in.close();
    std::filesystem::remove(collision_path);
    std::filesystem::remove(dest);
}
#endif
BOOL WINAPI test_write(HANDLE h, LPCVOID b, DWORD n, LPDWORD out, LPOVERLAPPED o) {
    if (h == writing && fault == Fault::write) { ++fault_hits; SetLastError(ERROR_DISK_FULL); return FALSE; }
    return WriteFile(h, b, n, out, o);
}
BOOL WINAPI test_flush(HANDLE h) {
    if (h == writing && fault == Fault::flush) { ++fault_hits; SetLastError(ERROR_WRITE_FAULT); return FALSE; }
    return FlushFileBuffers(h);
}
BOOL WINAPI test_duplicate(HANDLE a, HANDLE b, HANDLE c, LPHANDLE d, DWORD e, BOOL f, DWORD g) {
    if (fault == Fault::setup) { ++fault_hits; SetLastError(ERROR_NOT_ENOUGH_MEMORY); return FALSE; }
    return DuplicateHandle(a, b, c, d, e, f, g);
}
BOOL WINAPI test_close(HANDLE h) {
    const bool inject = h == writing && fault == Fault::close;
    const bool probe = h == writing && probe_guard;
    const auto result = CloseHandle(h);
    if (h == writing) writing = INVALID_HANDLE_VALUE;
    if (probe) {
        ++guard_probes;
        // 写句柄已关闭，守护句柄仍阻止外部写入和路径改名。
        const auto attacker = CreateFileW(writing_path.c_str(), GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                         nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        CHECK(attacker == INVALID_HANDLE_VALUE);
        if (attacker != INVALID_HANDLE_VALUE) CloseHandle(attacker);
        auto stolen = writing_path; stolen += ".stolen";
        CHECK_FALSE(MoveFileExW(writing_path.c_str(), stolen.c_str(), 0));
    }
    if (inject) { ++fault_hits; SetLastError(ERROR_WRITE_FAULT); return FALSE; }
    return result;
}
BOOL WINAPI test_move(HANDLE h, FILE_INFO_BY_HANDLE_CLASS type, LPVOID data, DWORD size) {
    if (type == FileRenameInfo && fault == Fault::replace) { ++fault_hits; SetLastError(ERROR_ACCESS_DENIED); return FALSE; }
    if (type == FileRenameInfo && !raced_backup.empty()) {
        const auto* info = static_cast<const FILE_RENAME_INFO*>(data);
        inject_competitor(std::wstring(info->FileName, info->FileNameLength / sizeof(wchar_t)));
    }
    return SetFileInformationByHandle(h, type, data, size);
}
#else
int writing = -1;
int test_openat(int fd, const char* p, int flags, mode_t mode) {
    if (fault == Fault::setup) { ++fault_hits; errno = EMFILE; return -1; }
    writing = ::openat(fd, p, flags, mode); return writing;
}
ssize_t test_write(int fd, const void* b, size_t n) {
    if (fd == writing && fault == Fault::write) { ++fault_hits; errno = ENOSPC; return -1; }
    return ::write(fd, b, n);
}
int test_flush(int fd) {
    if (fd == writing && fault == Fault::flush) { ++fault_hits; errno = EIO; return -1; }
    return ::fsync(fd);
}
int test_close(int fd) {
    const bool inject = fd == writing && fault == Fault::close;
    const auto result = ::close(fd);
    if (fd == writing) writing = -1;
    if (inject) { ++fault_hits; errno = EIO; return -1; }
    return result;
}
int test_rename(int fd, const char* a, int destfd, const char* b) {
    struct stat private_directory{};
    REQUIRE(::fstat(fd, &private_directory) == 0);
    CHECK((private_directory.st_mode & 0777) == 0700);
    if (fault == Fault::replace) { ++fault_hits; errno = EACCES; return -1; }
    return ::renameat(fd, a, destfd, b);
}
int test_link(int fd, const char* a, int destfd, const char* b, int flags) {
    if (fault == Fault::replace) { ++fault_hits; errno = EACCES; return -1; }
    inject_competitor(b);
    return ::linkat(fd, a, destfd, b, flags);
}
#endif
}
#ifdef _WIN32
#define CreateFileW test_create
#define WriteFile test_write
#define FlushFileBuffers test_flush
#define CloseHandle test_close
#define DuplicateHandle test_duplicate
#define SetFileInformationByHandle test_move
#else
#define openat test_openat
#define write test_write
#define fsync test_flush
#define close test_close
#define renameat test_rename
#define linkat test_link
#endif
#include "../../apps/encx/src/core/fsx.cpp"
#undef write
#undef close

TEST_CASE("写入刷新关闭替换各阶段失败均保全目标和旁侧文件") {
    auto dir = std::filesystem::temp_directory_path() / ("encx-faults-" + std::to_string(
#ifdef _WIN32
        GetCurrentProcessId()
#else
        getpid()
#endif
    ));
    REQUIRE(std::filesystem::create_directory(dir));
    struct Cleanup { std::filesystem::path path; ~Cleanup() { fault = Fault::none; std::filesystem::remove_all(path); } } cleanup{dir};
    const auto dest = dir / "target";
    const auto side = dir / "target.encx.tmp";
    for (const auto f : {Fault::setup, Fault::write, Fault::flush, Fault::close, Fault::replace}) {
        for (const bool backup : {false, true}) {
            const auto actual_dest = backup ? dir / "target.bak" : dest;
            { std::ofstream out(actual_dest); out << "ORIGINAL"; }
            { std::ofstream out(side); out << "UNRELATED"; }
            fault = f; fault_hits = 0;
            const std::vector<std::byte> payload(9, std::byte{'X'});
            const auto error = backup ? encx::core::write_backup(encx::core::path_to_utf8(dest), payload, 0600)
                                      : encx::core::atomic_write(encx::core::path_to_utf8(dest), payload);
            REQUIRE(error.has_value());
            CHECK(fault_hits == 1);
            CHECK(error->exit_code == 1);
            CHECK_FALSE(error->message.empty());
            fault = Fault::none;
            CHECK(encx::core::read_all_bytes(encx::core::path_to_utf8(actual_dest)).bytes.size() == 8);
            std::ifstream original(actual_dest); std::string text; original >> text; CHECK(text == "ORIGINAL");
            std::ifstream unrelated(side); unrelated >> text; CHECK(text == "UNRELATED");
            for (const auto& entry : std::filesystem::directory_iterator(dir))
                CHECK_FALSE(entry.path().filename().string().starts_with(".encx.tmp."));
        }
    }
}

TEST_CASE("备份提交前出现同名文件时只拒绝本项并保留已完成项") {
    const auto dir = std::filesystem::temp_directory_path() / ("encx-backup-race-" + std::to_string(
#ifdef _WIN32
        GetCurrentProcessId()
#else
        getpid()
#endif
    ));
    REQUIRE(std::filesystem::create_directory(dir));
    struct Cleanup {
        std::filesystem::path path;
        ~Cleanup() { raced_backup.clear(); std::filesystem::remove_all(path); }
    } cleanup{dir};
    const auto read = [](const std::filesystem::path& path) {
        std::ifstream in(path, std::ios::binary);
        return std::string(std::istreambuf_iterator<char>(in), {});
    };
    for (const bool newline : {true, false}) {
        const auto sub = dir / (newline ? "newline" : "convert");
        REQUIRE(std::filesystem::create_directory(sub));
        const auto first = sub / "first";
        const auto second = sub / "second";
        const auto backup = sub / "second.bak";
        for (const auto& path : {first, second}) { std::ofstream out(path, std::ios::binary); out << "A\n"; }
        const std::vector<std::string> paths{encx::core::path_to_utf8(first), encx::core::path_to_utf8(second)};
        raced_backup = backup;
        const auto report = newline
            ? encx::cli::exec_newline({}, paths, "auto", "crlf", false, true, {})
            : encx::cli::exec_convert({}, paths, "auto", "utf-8-bom", false, true, {});
        REQUIRE(raced_backup.empty());
        REQUIRE(report.files.size() == 2);
        CHECK(report.exit_code == 3);
        REQUIRE(report.error.has_value());
        CHECK(report.error->code == "partial_failure");
        CHECK(report.files[0].ok);
        CHECK(report.files[0].changed);
        CHECK_FALSE(report.files[1].ok);
        CHECK_FALSE(report.files[1].changed);
        REQUIRE(report.files[1].error.has_value());
        CHECK(report.files[1].error->code == "backup_conflict");
        CHECK(report.files[1].error->message.find("second.bak") != std::string::npos);
        CHECK(read(first) == (newline ? "A\r\n" : "\xef\xbb\xbf" "A\n"));
        CHECK(read(sub / "first.bak") == "A\n");
        CHECK(read(second) == "A\n");
        CHECK(read(backup) == "OTHER");
        CHECK(std::distance(std::filesystem::directory_iterator(sub), std::filesystem::directory_iterator{}) == 4);
    }
}
