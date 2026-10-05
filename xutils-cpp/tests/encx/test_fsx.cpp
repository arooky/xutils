#include "core/fsx.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <fstream>
#include <random>
#include <string>
#include <string_view>
#include <vector>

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
