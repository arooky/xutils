#include "disk_rows.hpp"
#include <sqlite3.h>
#include <filesystem>
#include <openssl/rand.h>
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <sddl.h>
#else
#include <cstdlib>
#include <unistd.h>
#endif

namespace hashx::core {
namespace {
void require(int status, sqlite3* db) {
    if (status != SQLITE_OK && status != SQLITE_DONE && status != SQLITE_ROW)
        throw WorkspaceError(std::string("临时工作区读写失败：") + sqlite3_errmsg(db));
}
struct Statement {
    sqlite3_stmt* value = nullptr;
    ~Statement() { sqlite3_finalize(value); }
};
struct PrivateDirectory;
PrivateDirectory* active_directory = nullptr;
struct PrivateDirectory {
    std::filesystem::path path;
    char* previous = nullptr;
    char* configured = nullptr;
    PrivateDirectory() {
        struct FailureCleanup {
            PrivateDirectory& directory;
            bool complete = false;
            ~FailureCleanup() {
                if (!complete && !directory.path.empty()) {
                    std::error_code ec; std::filesystem::remove(directory.path, ec);
                }
            }
        } cleanup{*this};
        std::error_code directory_error;
        const auto parent = std::filesystem::temp_directory_path(directory_error);
        if (directory_error) throw WorkspaceError("临时目录不存在或不可访问");
#ifdef _WIN32
        HANDLE token = nullptr;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) throw WorkspaceError("无法查询临时目录所有者");
        DWORD needed = 0; GetTokenInformation(token, TokenUser, nullptr, 0, &needed);
        std::vector<unsigned char> data(needed);
        const auto got_user = GetTokenInformation(token, TokenUser, data.data(), needed, &needed);
        CloseHandle(token);
        if (!got_user) throw WorkspaceError("无法查询临时目录所有者");
        LPWSTR sid = nullptr;
        if (!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(data.data())->User.Sid, &sid)) throw WorkspaceError("无法检查临时目录所有者");
        const std::wstring descriptor = L"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;" + std::wstring(sid) + L")";
        LocalFree(sid);
        PSECURITY_DESCRIPTOR security = nullptr;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(descriptor.c_str(), SDDL_REVISION_1, &security, nullptr))
            throw WorkspaceError("无法建立私有临时目录权限");
        SECURITY_ATTRIBUTES attributes{sizeof(SECURITY_ATTRIBUTES), security, FALSE};
        for (int i = 0; i < 128; ++i) {
            unsigned char random[16];
            if (RAND_bytes(random, sizeof(random)) != 1) break;
            std::wstring name = L"hashx-work-";
            constexpr wchar_t hex[] = L"0123456789abcdef";
            for (auto byte : random) { name += hex[byte >> 4]; name += hex[byte & 15]; }
            auto candidate = parent / name;
            if (CreateDirectoryW(candidate.c_str(), &attributes)) { path = std::move(candidate); break; }
            if (GetLastError() != ERROR_ALREADY_EXISTS) break;
        }
        LocalFree(security);
        if (path.empty()) throw WorkspaceError("无法独占建立私有临时目录");
#else
        auto pattern = (parent / "hashx-work-XXXXXX").string();
        if (!::mkdtemp(pattern.data())) throw WorkspaceError("无法独占建立私有临时目录");
        try { path = pattern; } catch (...) { ::rmdir(pattern.c_str()); throw; }
#endif
        const auto bytes = path.u8string();
        const std::string utf8(reinterpret_cast<const char*>(bytes.data()), bytes.size());
        configured = sqlite3_mprintf("%s", utf8.c_str());
        if (!configured) { std::error_code ec; std::filesystem::remove(path, ec); throw WorkspaceError("无法准备临时目录"); }
        // 单进程初始化发生于首次连接前；不改用户或系统环境，也不在连接活跃时修改。
        previous = sqlite3_temp_directory; sqlite3_temp_directory = configured;
        active_directory = this;
        cleanup.complete = true;
    }
    ~PrivateDirectory() {
        active_directory = nullptr;
        sqlite3_temp_directory = previous; sqlite3_free(configured);
        std::error_code ec; std::filesystem::remove(path, ec); // 仅删除空根；未知内容保留。
    }
};
PrivateDirectory& private_directory() { static PrivateDirectory directory; return directory; }
}
bool is_private_workspace(const std::filesystem::path& path) {
    if (!active_directory) return false;
    std::error_code error;
    return std::filesystem::equivalent(path, active_directory->path, error) && !error;
}
struct DiskStore::Impl {
    sqlite3* db = nullptr;
    Statement insert, get, contains;
    ~Impl() {
        // 析构顺序必须先释放语句，再关闭匿名临时数据库。
        sqlite3_finalize(insert.value); insert.value = nullptr;
        sqlite3_finalize(get.value); get.value = nullptr;
        sqlite3_finalize(contains.value); contains.value = nullptr;
        if (db) sqlite3_close_v2(db);
    }
};
DiskStore::DiskStore() : impl_(std::make_unique<Impl>()) {
    (void)private_directory();
    const int opened = sqlite3_open_v2("", &impl_->db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_PRIVATECACHE, nullptr);
    require(opened, impl_->db);
    // 仅可丢弃的私有工作区，不承诺崩溃持久性；审计与业务数据配置不受影响。
    require(sqlite3_exec(impl_->db, "PRAGMA temp_store=FILE; PRAGMA cache_size=-4096; PRAGMA mmap_size=0;"
        "PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF;"
        "CREATE TABLE rows(id INTEGER PRIMARY KEY, key TEXT COLLATE BINARY, payload BLOB, ord TEXT COLLATE BINARY);"
        "CREATE INDEX rows_key ON rows(key); CREATE INDEX rows_order ON rows(key,ord); BEGIN;", nullptr, nullptr, nullptr), impl_->db);
    require(sqlite3_prepare_v2(impl_->db, "INSERT INTO rows(key,payload,ord) VALUES(?1,?2,?3)", -1, &impl_->insert.value, nullptr), impl_->db);
    require(sqlite3_prepare_v2(impl_->db, "SELECT payload FROM rows WHERE id=?1", -1, &impl_->get.value, nullptr), impl_->db);
    require(sqlite3_prepare_v2(impl_->db, "SELECT 1 FROM rows WHERE key=?1 LIMIT 1", -1, &impl_->contains.value, nullptr), impl_->db);
}
DiskStore::~DiskStore() = default;
void DiskStore::append(std::string_view key, std::string_view payload, std::string_view order) {
    auto* statement = impl_->insert.value;
    sqlite3_reset(statement); sqlite3_clear_bindings(statement);
    require(sqlite3_bind_text64(statement, 1, key.data(), key.size(), SQLITE_TRANSIENT, SQLITE_UTF8), impl_->db);
    require(sqlite3_bind_blob64(statement, 2, payload.data(), payload.size(), SQLITE_TRANSIENT), impl_->db);
    require(sqlite3_bind_text64(statement, 3, order.empty() ? "" : order.data(), order.size(), SQLITE_TRANSIENT, SQLITE_UTF8), impl_->db);
    require(sqlite3_step(statement), impl_->db);
}
std::string DiskStore::get(std::uint64_t index) const {
    auto* statement = impl_->get.value;
    sqlite3_reset(statement); sqlite3_clear_bindings(statement);
    require(sqlite3_bind_int64(statement, 1, static_cast<sqlite3_int64>(index + 1)), impl_->db);
    if (sqlite3_step(statement) != SQLITE_ROW) throw WorkspaceError("临时工作区记录缺失");
    const auto* data = static_cast<const char*>(sqlite3_column_blob(statement, 0));
    const auto count = sqlite3_column_bytes(statement, 0);
    if (count == 0) return {};
    return std::string(data, static_cast<std::size_t>(count));
}
bool DiskStore::contains(std::string_view key) const {
    auto* statement = impl_->contains.value;
    sqlite3_reset(statement); sqlite3_clear_bindings(statement);
    require(sqlite3_bind_text64(statement, 1, key.data(), key.size(), SQLITE_TRANSIENT, SQLITE_UTF8), impl_->db);
    const auto status = sqlite3_step(statement); require(status, impl_->db); return status == SQLITE_ROW;
}
DiskStore::StorageInfo DiskStore::storage_info() const {
    StorageInfo info;
    int unused = 0;
    require(sqlite3_db_status(impl_->db, SQLITE_DBSTATUS_CACHE_USED, &info.cache_bytes, &unused, 0), impl_->db);
    const auto pragma = [&](const char* text) {
        Statement statement;
        require(sqlite3_prepare_v2(impl_->db, text, -1, &statement.value, nullptr), impl_->db);
        require(sqlite3_step(statement.value), impl_->db);
        return sqlite3_column_int(statement.value, 0);
    };
    info.temp_store = pragma("PRAGMA temp_store");
    info.cache_limit_kib = -pragma("PRAGMA cache_size");
    const auto directory = private_directory().path.u8string();
    info.directory.assign(reinterpret_cast<const char*>(directory.data()), directory.size());
    sqlite3_file* file = nullptr;
    require(sqlite3_file_control(impl_->db, "main", SQLITE_FCNTL_FILE_POINTER, &file), impl_->db);
    if (file && file->pMethods) {
        sqlite3_int64 size = 0;
        require(file->pMethods->xFileSize(file, &size), impl_->db);
        info.disk_bytes = static_cast<std::uint64_t>(size);
    }
    return info;
}
std::shared_ptr<DiskStore::Cursor> DiskStore::cursor(bool sorted) const {
    Statement statement;
    require(sqlite3_prepare_v2(impl_->db, sorted ? "SELECT payload FROM rows ORDER BY key,id" : "SELECT payload FROM rows ORDER BY id",
                               -1, &statement.value, nullptr), impl_->db);
    std::unique_ptr<Cursor> owned(new Cursor(statement.value)); statement.value = nullptr;
    return std::shared_ptr<Cursor>(std::move(owned));
}
std::shared_ptr<DiskStore::Cursor> DiskStore::cursor_key(std::string_view key) const {
    Statement statement;
    require(sqlite3_prepare_v2(impl_->db, "SELECT payload FROM rows WHERE key=?1 ORDER BY ord,id", -1, &statement.value, nullptr), impl_->db);
    require(sqlite3_bind_text64(statement.value, 1, key.data(), key.size(), SQLITE_TRANSIENT, SQLITE_UTF8), impl_->db);
    std::unique_ptr<Cursor> owned(new Cursor(statement.value)); statement.value = nullptr;
    return std::shared_ptr<Cursor>(std::move(owned));
}
std::shared_ptr<DiskStore::GroupCursor> DiskStore::groups(std::uint64_t minimum) const {
    Statement statement;
    require(sqlite3_prepare_v2(impl_->db, "SELECT key,count(*) FROM rows GROUP BY key HAVING count(*)>=?1 ORDER BY key",
                               -1, &statement.value, nullptr), impl_->db);
    require(sqlite3_bind_int64(statement.value, 1, static_cast<sqlite3_int64>(minimum)), impl_->db);
    std::unique_ptr<GroupCursor> owned(new GroupCursor(statement.value)); statement.value = nullptr;
    return std::shared_ptr<GroupCursor>(std::move(owned));
}
std::uint64_t DiskStore::group_count(std::uint64_t minimum) const {
    Statement statement;
    require(sqlite3_prepare_v2(impl_->db, "SELECT count(*) FROM (SELECT key FROM rows GROUP BY key HAVING count(*)>=?1)",
                               -1, &statement.value, nullptr), impl_->db);
    require(sqlite3_bind_int64(statement.value, 1, static_cast<sqlite3_int64>(minimum)), impl_->db);
    require(sqlite3_step(statement.value), impl_->db);
    return static_cast<std::uint64_t>(sqlite3_column_int64(statement.value, 0));
}
DiskStore::GroupCursor::GroupCursor(void* statement) : statement_(statement) {}
DiskStore::GroupCursor::~GroupCursor() { sqlite3_finalize(static_cast<sqlite3_stmt*>(statement_)); }
bool DiskStore::GroupCursor::next(std::string& key, std::uint64_t& count) {
    auto* statement = static_cast<sqlite3_stmt*>(statement_);
    const auto status = sqlite3_step(statement);
    if (status == SQLITE_DONE) return false;
    require(status, sqlite3_db_handle(statement));
    key.assign(reinterpret_cast<const char*>(sqlite3_column_text(statement, 0)), static_cast<std::size_t>(sqlite3_column_bytes(statement, 0)));
    count = static_cast<std::uint64_t>(sqlite3_column_int64(statement, 1));
    return true;
}
DiskStore::Cursor::Cursor(void* statement) : statement_(statement) {}
DiskStore::Cursor::~Cursor() { sqlite3_finalize(static_cast<sqlite3_stmt*>(statement_)); }
bool DiskStore::Cursor::next(std::string& payload) {
    auto* statement = static_cast<sqlite3_stmt*>(statement_);
    const auto status = sqlite3_step(statement);
    if (status == SQLITE_DONE) return false;
    require(status, sqlite3_db_handle(statement));
    const auto bytes = sqlite3_column_bytes(statement, 0);
    if (bytes == 0) payload.clear();
    else payload.assign(static_cast<const char*>(sqlite3_column_blob(statement, 0)), static_cast<std::size_t>(bytes));
    return true;
}
}
