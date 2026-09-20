#include "core/content_hash.hpp"
#include "core/debounce.hpp"
#include "core/event.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <fstream>
#include <optional>
#include <string>

namespace {

std::filesystem::path make_temp_dir() {
    const auto base = std::filesystem::temp_directory_path() / "watchfile-v0.5-hash";
    std::error_code ec;
    std::filesystem::create_directories(base, ec);
    auto dir = base / ("t-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    std::filesystem::create_directories(dir, ec);
    return dir;
}

}  // namespace

using watchfile::core::EventKind;
using watchfile::core::HashFilter;
using watchfile::core::RawEvent;
using watchfile::core::TimedEvent;
using watchfile::core::make_batch;
using watchfile::core::sha256_file;

TEST_CASE("SHA-256 空文件 NIST") {
    const auto dir = make_temp_dir();
    const auto p = dir / "empty.bin";
    {
        std::ofstream f(p, std::ios::binary);
    }
    const auto hex = sha256_file(p);
    REQUIRE(hex);
    CHECK(*hex == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
}

TEST_CASE("SHA-256 abc NIST") {
    const auto dir = make_temp_dir();
    const auto p = dir / "abc.bin";
    {
        std::ofstream f(p, std::ios::binary);
        f << "abc";
    }
    const auto hex = sha256_file(p);
    REQUIRE(hex);
    CHECK(*hex == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
}

TEST_CASE("SHA-256 目录与缺失返回 nullopt") {
    const auto dir = make_temp_dir();
    CHECK_FALSE(sha256_file(dir));
    CHECK_FALSE(sha256_file(dir / "no-such-file"));
}

TEST_CASE("HashFilter 同内容第二次丢弃、改内容放行、deleted 清除") {
    const auto dir = make_temp_dir();
    const auto p = dir / "keep.txt";
    {
        std::ofstream f(p, std::ios::binary);
        f << "v1";
    }
    HashFilter filter;
    std::optional<std::string> hex;
    RawEvent e;
    e.kind = EventKind::Modified;
    e.path = "keep.txt";
    CHECK_FALSE(filter.should_drop(e, dir, hex));
    REQUIRE(hex);
    const auto first = *hex;
    CHECK(first.size() == 64);

    CHECK(filter.should_drop(e, dir, hex));
    CHECK(hex == first);

    {
        std::ofstream f(p, std::ios::binary | std::ios::trunc);
        f << "v2";
    }
    CHECK_FALSE(filter.should_drop(e, dir, hex));
    REQUIRE(hex);
    CHECK(*hex != first);

    e.kind = EventKind::Deleted;
    CHECK_FALSE(filter.should_drop(e, dir, hex));
    CHECK_FALSE(hex);

    e.kind = EventKind::Modified;
    {
        std::ofstream f(p, std::ios::binary | std::ios::trunc);
        f << "v2";
    }
    CHECK_FALSE(filter.should_drop(e, dir, hex));
}

TEST_CASE("make_batch 带上最后一条 hash") {
    const std::vector<TimedEvent> group{
        {0, EventKind::Modified, "a.txt", std::nullopt, std::string{"aa"}},
        {10, EventKind::Modified, "a.txt", std::nullopt, std::string{"bb"}},
    };
    const auto b = make_batch(group);
    REQUIRE(b.hash);
    CHECK(*b.hash == "bb");
}
