#include "core/fsx.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <fstream>
#include <random>
#include <string>
#include <string_view>
#include <vector>

#ifndef _WIN32
#include <cerrno>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace {

std::vector<std::byte> bytes_of(std::string_view s) {
    std::vector<std::byte> b(s.size());
    for (std::size_t i = 0; i < s.size(); ++i) {
        b[i] = static_cast<std::byte>(static_cast<unsigned char>(s[i]));
    }
    return b;
}

std::vector<std::byte> read_file_bytes(const std::filesystem::path& path) {
    std::ifstream in(path, std::ios::binary);
    in.seekg(0, std::ios::end);
    const auto n = in.tellg();
    in.seekg(0, std::ios::beg);
    std::vector<std::byte> b(n > 0 ? static_cast<std::size_t>(n) : 0);
    if (n > 0) {
        in.read(reinterpret_cast<char*>(b.data()), n);
    }
    return b;
}

bool tree_has_encx_tmp(const std::filesystem::path& root) {
    for (const auto& ent : std::filesystem::directory_iterator(root)) {
        const auto name = ent.path().filename().u8string();
        const std::string utf8(reinterpret_cast<const char*>(name.data()), name.size());
        if (utf8.find(".encx.tmp") != std::string::npos) {
            return true;
        }
    }
    return false;
}

// 只清理本用例创建的临时目录。读写是 I/O。
struct OwnedTempDir {
    std::filesystem::path path;

    OwnedTempDir() {
        std::mt19937_64 rng{std::random_device{}()};
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        path = std::filesystem::temp_directory_path() /
               ("encx-v071-atomic-" + std::to_string(stamp) + "-" + std::to_string(rng()));
        std::filesystem::create_directories(path);
    }

    ~OwnedTempDir() {
        std::error_code ec;
        std::filesystem::remove_all(path, ec);
    }
};

}  // namespace

TEST_CASE("atomic_write 替换已有普通文件且 .encx.tmp 不残留") {
    OwnedTempDir dir;
    const auto dest = dir.path / "target.txt";
    {
        std::ofstream out(dest, std::ios::binary);
        REQUIRE(out);
        out.write("old", 3);
    }
    std::string err;
    const auto payload = bytes_of("new-bytes");
    CHECK(encx::core::atomic_write(encx::core::path_to_utf8(dest), payload, err));
    CHECK(err.empty());
    CHECK(std::filesystem::is_regular_file(dest));
    CHECK(read_file_bytes(dest) == payload);
    CHECK_FALSE(tree_has_encx_tmp(dir.path));
}

TEST_CASE("atomic_write 以已有空目录为目标必须失败并保留目录") {
    OwnedTempDir dir;
    const auto dest = dir.path / "target-dir";
    std::filesystem::create_directory(dest);
    REQUIRE(std::filesystem::is_directory(dest));
    REQUIRE(std::filesystem::is_empty(dest));

    std::string err;
    const auto payload = bytes_of("must-not-land");
    CHECK_FALSE(encx::core::atomic_write(encx::core::path_to_utf8(dest), payload, err));
    CHECK(err.find("无法替换目标文件") != std::string::npos);
    CHECK(std::filesystem::is_directory(dest));
    CHECK(std::filesystem::is_empty(dest));
    CHECK_FALSE(std::filesystem::is_regular_file(dest));
    CHECK_FALSE(tree_has_encx_tmp(dir.path));
}

TEST_CASE("read_all_bytes 读到普通文件的全部字节") {
    OwnedTempDir dir;
    const auto dest = dir.path / "plain.txt";
    const auto payload = bytes_of("hi\n");
    {
        std::ofstream out(dest, std::ios::binary);
        REQUIRE(out);
        out.write(reinterpret_cast<const char*>(payload.data()), static_cast<std::streamsize>(payload.size()));
    }
    const auto got = encx::core::read_all_bytes(encx::core::path_to_utf8(dest));
    CHECK(got.ok);
    CHECK(got.exit_code == 0);
    CHECK(got.bytes == payload);
    CHECK(got.size == payload.size());
}

#ifndef _WIN32

namespace {

struct UnixPermDir {
    std::filesystem::path root;
    std::vector<std::filesystem::path> denied;

    explicit UnixPermDir(const char* prefix) {
        const auto stamp = std::chrono::steady_clock::now().time_since_epoch().count();
        root = std::filesystem::temp_directory_path() /
               (std::string(prefix) + "-" + std::to_string(static_cast<long long>(::getpid())) + "-" +
                std::to_string(static_cast<long long>(stamp)));
        std::filesystem::create_directories(root);
    }

    UnixPermDir(const UnixPermDir&) = delete;
    UnixPermDir& operator=(const UnixPermDir&) = delete;

    void deny(const std::filesystem::path& path) {
        REQUIRE(::chmod(path.c_str(), 0) == 0);
        denied.push_back(path);
    }

    ~UnixPermDir() {
        for (auto it = denied.rbegin(); it != denied.rend(); ++it) {
            ::chmod(it->c_str(), 0700);
        }
        std::error_code ec;
        std::filesystem::remove_all(root, ec);
    }
};

bool require_unprivileged() {
    if (::geteuid() == 0) {
        WARN("特权用户无法用 mode 000 构造无权限场景，SKIP");
        return false;
    }
    return true;
}

}  // namespace

TEST_CASE("read_all_bytes 区分打开拒绝和读取中途失败") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermDir dir("encx-v072-read");
    const auto file = dir.root / "denied.txt";
    {
        std::ofstream out(file, std::ios::binary);
        REQUIRE(out);
        out.write("no\n", 3);
    }
    dir.deny(file);
    const int fd = ::open(file.c_str(), O_RDONLY | O_CLOEXEC);
    const int open_err = errno;
    if (fd >= 0) {
        ::close(fd);
    }
    REQUIRE(fd < 0);
    REQUIRE((open_err == EACCES || open_err == EPERM));

    const auto denied = encx::core::read_all_bytes(encx::core::path_to_utf8(file));
    CHECK_FALSE(denied.ok);
    CHECK(denied.exit_code == encx::core::kExitPermission);
    CHECK(denied.error_code == "permission_denied");
    CHECK(denied.error_message.find("权限不足") != std::string::npos);
    CHECK(denied.bytes.empty());

    const auto mid = encx::core::read_all_bytes(encx::core::path_to_utf8(dir.root));
    CHECK_FALSE(mid.ok);
    CHECK(mid.exit_code == encx::core::kExitNo);
    CHECK(mid.error_code == "io_error");
    CHECK(mid.error_message.find("读取中途失败") != std::string::npos);
    CHECK(mid.error_code != "permission_denied");
}

TEST_CASE("list_targets 顶层不可读目录不是空成功") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermDir dir("encx-v072-list-root");
    const auto hidden = dir.root / "hidden.txt";
    {
        std::ofstream out(hidden, std::ios::binary);
        REQUIRE(out);
        out.write("x\n", 2);
    }
    dir.deny(dir.root);
    std::error_code ec;
    std::filesystem::directory_iterator probe(dir.root, ec);
    REQUIRE(ec);
    const auto listed = encx::core::list_targets(encx::core::path_to_utf8(dir.root));
    CHECK(listed.failed_top);
    CHECK(listed.files.empty());
    CHECK(listed.top_exit == encx::core::kExitPermission);
    CHECK(listed.top_code == "permission_denied");
}

TEST_CASE("list_targets 深层不可读目录记 partial_failure 并保留兄弟") {
    if (!require_unprivileged()) {
        return;
    }
    UnixPermDir dir("encx-v072-list-deep");
    const auto ok = dir.root / "ok.txt";
    {
        std::ofstream out(ok, std::ios::binary);
        REQUIRE(out);
        out.write("hi\n", 3);
    }
    const auto secret = dir.root / "secret";
    std::filesystem::create_directory(secret);
    {
        std::ofstream out(secret / "hidden.txt", std::ios::binary);
        REQUIRE(out);
        out.write("h\n", 2);
    }
    dir.deny(secret);
    const auto listed = encx::core::list_targets(encx::core::path_to_utf8(dir.root));
    CHECK_FALSE(listed.failed_top);
    CHECK(listed.walk_exit == encx::core::kExitNo);
    bool saw_ok = false;
    bool saw_hidden = false;
    for (const auto& f : listed.files) {
        if (f.display.find("ok.txt") != std::string::npos) {
            saw_ok = true;
            CHECK(f.from_directory);
        }
        if (f.display.find("hidden.txt") != std::string::npos) {
            saw_hidden = true;
        }
    }
    CHECK(saw_ok);
    CHECK_FALSE(saw_hidden);
    REQUIRE_FALSE(listed.failures.empty());
    bool saw_secret = false;
    for (const auto& fail : listed.failures) {
        if (fail.display.find("secret") != std::string::npos) {
            saw_secret = true;
            CHECK(fail.code == "partial_failure");
            CHECK(fail.exit_code == encx::core::kExitNo);
            CHECK(fail.message.find("权限不足") != std::string::npos);
        }
    }
    CHECK(saw_secret);
}

#endif
