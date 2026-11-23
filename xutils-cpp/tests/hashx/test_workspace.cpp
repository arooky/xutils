#include "core/disk_rows.hpp"
#include "core/disk_groups.hpp"
#include "output/envelope.hpp"
#include "cli/run.hpp"
#include "core/fsx.hpp"
#include <sqlite3.h>
#include <nlohmann/json.hpp>
#include <doctest/doctest.h>
#include <algorithm>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <sstream>
#include <vector>
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <aclapi.h>
#else
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace {
// 仅测试进程使用的SQLite VFS：真实临时文件保持原VFS，写入返回真实库定义的SQLITE_FULL。
struct FullFile { sqlite3_file file; sqlite3_file* native; };
sqlite3_vfs* native_vfs = nullptr;
int opened = 0, closed = 0, full_hits = 0, private_files = 0;
sqlite3_file* native(sqlite3_file* file) { return reinterpret_cast<FullFile*>(file)->native; }
int full_close(sqlite3_file* file) {
    auto* actual = native(file); const int code = actual->pMethods->xClose(actual); sqlite3_free(actual); ++closed; return code;
}
int full_read(sqlite3_file* f, void* p, int n, sqlite3_int64 o) { return native(f)->pMethods->xRead(native(f), p, n, o); }
int full_write(sqlite3_file* f, const void* p, int n, sqlite3_int64 o) {
    if (o >= 1024 * 1024) { ++full_hits; return SQLITE_FULL; }
    return native(f)->pMethods->xWrite(native(f), p, n, o);
}
int full_truncate(sqlite3_file* f, sqlite3_int64 n) { return native(f)->pMethods->xTruncate(native(f), n); }
int full_sync(sqlite3_file* f, int flags) { return native(f)->pMethods->xSync(native(f), flags); }
int full_size(sqlite3_file* f, sqlite3_int64* n) { return native(f)->pMethods->xFileSize(native(f), n); }
int full_lock(sqlite3_file* f, int n) { return native(f)->pMethods->xLock(native(f), n); }
int full_unlock(sqlite3_file* f, int n) { return native(f)->pMethods->xUnlock(native(f), n); }
int full_reserved(sqlite3_file* f, int* n) { return native(f)->pMethods->xCheckReservedLock(native(f), n); }
int full_control(sqlite3_file* f, int n, void* p) { return native(f)->pMethods->xFileControl(native(f), n, p); }
int full_sector(sqlite3_file* f) { return native(f)->pMethods->xSectorSize(native(f)); }
int full_device(sqlite3_file* f) { return native(f)->pMethods->xDeviceCharacteristics(native(f)); }
const sqlite3_io_methods full_methods{1, full_close, full_read, full_write, full_truncate, full_sync, full_size,
                                     full_lock, full_unlock, full_reserved, full_control, full_sector, full_device,
                                     nullptr, nullptr, nullptr, nullptr, nullptr, nullptr};
int full_open(sqlite3_vfs*, const char* name, sqlite3_file* file, int flags, int* out) {
    auto* wrapper = reinterpret_cast<FullFile*>(file);
    wrapper->native = static_cast<sqlite3_file*>(sqlite3_malloc(native_vfs->szOsFile));
    if (!wrapper->native) return SQLITE_NOMEM;
    std::memset(wrapper->native, 0, static_cast<std::size_t>(native_vfs->szOsFile));
    const int result = native_vfs->xOpen(native_vfs, name, wrapper->native, flags, out);
    if (result != SQLITE_OK) {
        if (wrapper->native->pMethods) wrapper->native->pMethods->xClose(wrapper->native);
        sqlite3_free(wrapper->native); wrapper->file.pMethods = nullptr; return result;
    }
    ++opened;
    if ((flags & SQLITE_OPEN_DELETEONCLOSE) != 0) ++private_files;
    wrapper->file.pMethods = &full_methods;
    return SQLITE_OK;
}
struct FullVfs {
    sqlite3_vfs vfs{};
    FullVfs() {
        native_vfs = sqlite3_vfs_find(nullptr); vfs = *native_vfs;
        vfs.zName = "hashx-workspace-full-test"; vfs.szOsFile = sizeof(FullFile); vfs.xOpen = full_open;
        opened = closed = full_hits = private_files = 0;
        if (sqlite3_vfs_register(&vfs, 1) != SQLITE_OK) throw std::runtime_error("无法注册测试VFS");
    }
    ~FullVfs() { sqlite3_vfs_unregister(&vfs); sqlite3_vfs_register(native_vfs, 1); }
};
}

TEST_CASE("workspace SQLite参数化键、稳定顺序和实际落盘") {
    hashx::core::DiskRows<std::string> rows;
    const std::vector<std::string> values{"z", "a", "');DROP TABLE rows;--", "中文", "a"};
    for (const auto& value : values) rows.push_back(value);
    CHECK(rows.contains("');DROP TABLE rows;--"));
    CHECK_FALSE(rows.contains("not present"));
    CHECK(rows == values);
    rows.sort_by_path();
    auto expected = values;
    std::sort(expected.begin(), expected.end(), [](const auto& a, const auto& b) {
        return std::lexicographical_compare(a.begin(), a.end(), b.begin(), b.end(),
                                            [](unsigned char x, unsigned char y) { return x < y; });
    });
    CHECK(rows == expected);
    hashx::core::DiskStore database;
    const std::string payload(1024, 'x');
    for (int i = 0; i < 20000; ++i) database.append(std::to_string(i), payload);
    const auto info = database.storage_info();
    CHECK(info.temp_store == 1);
    CHECK(info.cache_limit_kib == 4096);
    CHECK(info.cache_bytes < 5 * 1024 * 1024);
    CHECK(info.disk_bytes > 16 * 1024 * 1024);
    CHECK(database.get(19999) == payload);
    database.append("');DROP TABLE rows;--", payload);
    CHECK(database.contains("');DROP TABLE rows;--"));
    CHECK(database.get(0) == payload);
    const auto directory = hashx::core::utf8_to_path(info.directory);
#ifdef _WIN32
    PACL acl = nullptr;
    PSECURITY_DESCRIPTOR security = nullptr;
    REQUIRE(GetNamedSecurityInfoW(directory.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION,
                                  nullptr, nullptr, &acl, nullptr, &security) == ERROR_SUCCESS);
    SECURITY_DESCRIPTOR_CONTROL control{}; DWORD revision = 0;
    REQUIRE(GetSecurityDescriptorControl(security, &control, &revision));
    CHECK((control & SE_DACL_PROTECTED) != 0);
    REQUIRE(acl != nullptr);
    CHECK(acl->AceCount == 2);
    for (DWORD i = 0; i < acl->AceCount; ++i) {
        void* raw = nullptr; REQUIRE(GetAce(acl, i, &raw));
        const auto* ace = static_cast<ACCESS_ALLOWED_ACE*>(raw);
        CHECK(ace->Header.AceType == ACCESS_ALLOWED_ACE_TYPE);
        CHECK_FALSE(IsWellKnownSid(const_cast<DWORD*>(&ace->SidStart), WinWorldSid));
        CHECK_FALSE(IsWellKnownSid(const_cast<DWORD*>(&ace->SidStart), WinAuthenticatedUserSid));
        CHECK_FALSE(IsWellKnownSid(const_cast<DWORD*>(&ace->SidStart), WinBuiltinUsersSid));
    }
    LocalFree(security);
#else
    struct stat mode{};
    REQUIRE(::stat(directory.c_str(), &mode) == 0);
    CHECK((mode.st_mode & 0777) == 0700);
    CHECK(mode.st_uid == ::geteuid());
    bool found_file = false;
    for (const auto& fd : std::filesystem::directory_iterator("/proc/self/fd")) {
        std::error_code ec;
        const auto target = std::filesystem::read_symlink(fd.path(), ec);
        if (ec || target.string().find(info.directory) != 0) continue;
        struct stat file{};
        if (::stat(fd.path().c_str(), &file) != 0 || !S_ISREG(file.st_mode) || file.st_size < 16 * 1024 * 1024) continue;
        found_file = true;
        CHECK((file.st_mode & 0777) == 0600);
        CHECK(file.st_uid == ::geteuid());
    }
    CHECK(found_file);
#endif
}

TEST_CASE("分页分组保持SQL字面键、组内顺序和大型重复组") {
    hashx::core::GroupedPaths groups;
    const std::string key = "');DROP TABLE rows;--";
    for (int i = 19999; i >= 0; --i) {
        std::ostringstream path; path << std::setw(5) << std::setfill('0') << i;
        groups.append(key, path.str());
    }
    groups.append("single", "alone");
    groups.append("z", "b"); groups.append("z", "a");
    REQUIRE(groups.size() == 2);
    auto group = groups.begin();
    CHECK(group->hash == key);
    REQUIRE(group->paths.size() == 20000);
    std::size_t expected = 0;
    for (const auto& path : group->paths) CHECK(std::stoul(path) == expected++);
    CHECK(expected == 20000);
    ++group; CHECK(group->hash == "z");
    CHECK(group->paths[0] == "a"); CHECK(group->paths[1] == "b");
    ++group; CHECK(group == groups.end());
}

TEST_CASE("SAX与既有JSON清单校验语义一致，未知字段不建立DOM") {
    const std::vector<std::string> inputs{
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":[{"path":"a","size":3,"hash":"abc"}]}})",
        R"({"tool":"bad","tool":"hashx","command":"manifest","result":false,"result":{"schema":"hashx/manifest/v1","files":[{"path":"a","hash":"old"}],"files":[{"path":false,"path":"b","hash":{},"hash":"new"}]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":[{"path":"../escape"}]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":[null]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":[{"path":"a","size":-1}]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":1,"files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":false}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","ignored":[{"nested":[1,2,3]}],"files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1"}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1"}} trailing)"
    };
    for (const auto& text : inputs) {
        CAPTURE(text);
        const auto legacy = hashx::output::parse_manifest_envelope(text);
        std::istringstream stream(text);
        const auto parsed = hashx::output::parse_manifest_stream(stream);
        CHECK(parsed.ok == legacy.ok);
        CHECK(parsed.error_code == legacy.error_code);
        if (!parsed.ok) continue;
        CHECK(parsed.report.algorithm == legacy.report.algorithm);
        CHECK(parsed.report.root == legacy.report.root);
        CHECK(parsed.report.files.size() == legacy.report.files.size());
        for (std::size_t i = 0; i < parsed.report.files.size(); ++i) {
            CHECK(parsed.report.files[i].path == legacy.report.files[i].path);
            CHECK(parsed.report.files[i].size == legacy.report.files[i].size);
            CHECK(parsed.report.files[i].hash == legacy.report.files[i].hash);
        }
    }
}

TEST_CASE("workspace-full 磁盘满返回I/O错误、没有部分stdout且异常关闭临时文件") {
    const auto root = std::filesystem::temp_directory_path() /
        ("hashx-full-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    REQUIRE(std::filesystem::create_directory(root));
    struct Cleanup { std::filesystem::path path; ~Cleanup() { std::filesystem::remove_all(path); } } cleanup{root};
    const auto source = root / "paths";
    { std::ofstream list(source, std::ios::binary);
      for (int i = 0; i < 50000; ++i) list << std::string(250, 'p') << '\n'; }
    FullVfs vfs;
    std::ostringstream out, err;
    const auto path = source.u8string();
    const auto status = hashx::cli::run_arguments({"hashx", "--json", "--files-from",
        std::string(reinterpret_cast<const char*>(path.data()), path.size())}, out, err, false, 80,
        [] { return hashx::output::ProgressDisplay::Clock::now(); });
    CHECK(status == 1);
    const auto result = nlohmann::json::parse(out.str());
    CHECK(result["command"] == "hash");
    CHECK(result["result"].is_null());
    CHECK(result["error"]["code"] == "io_error");
    CHECK(full_hits > 0);
    CHECK(private_files > 0);
    CHECK(opened == closed);
    CHECK(err.str().empty());
}
