#include "core/content_diff.hpp"
#include "core/content_hash.hpp"
#include "core/event.hpp"
#include "core/watch.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <fstream>
#include <string>
#include <memory>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

namespace {

std::filesystem::path make_temp_dir() {
    const auto base = std::filesystem::temp_directory_path() / "watchfile-v0.6-diff";
    std::error_code ec;
    std::filesystem::create_directories(base, ec);
    auto dir = base / ("t-" + std::to_string(std::chrono::steady_clock::now().time_since_epoch().count()));
    std::filesystem::create_directories(dir, ec);
    return dir;
}

void write_bin(const std::filesystem::path& p, std::string_view s) {
    std::ofstream f(p, std::ios::binary | std::ios::trunc);
    f.write(s.data(), static_cast<std::streamsize>(s.size()));
}

}  // namespace

using watchfile::core::DiffStore;
using watchfile::core::EventKind;
using watchfile::core::RawEvent;
using watchfile::core::WatchConfig;
using watchfile::core::kDiffOutputLimit;
using watchfile::core::read_utf8_text;
using watchfile::core::unified_diff;

#ifdef _WIN32
TEST_CASE("Windows DELETE-sharing rename keeps startup diff and hash") {
    const auto dir = make_temp_dir();
    const auto old_path = dir / "notes.log";
    const auto new_path = dir / "notes.txt";
    write_bin(old_path, "OLDLOG\n");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    DiffStore store;
    store.seed(cfg);
    REQUIRE(store.last.at("notes.log") == "OLDLOG\n");
    write_bin(old_path, "NEWLOG\n");
    const auto expected_hash = watchfile::core::sha256_file(old_path);
    REQUIRE(expected_hash);
    const HANDLE handle = CreateFileW(old_path.c_str(), DELETE,
                                     FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                     nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(handle != INVALID_HANDLE_VALUE);
    const std::unique_ptr<void, decltype(&CloseHandle)> hold(handle, CloseHandle);
    std::error_code ec;
    std::filesystem::rename(old_path, new_path, ec);
    REQUIRE_FALSE(ec);
    SUBCASE("UTF-8 reading") {
        const auto text = read_utf8_text(new_path);
        REQUIRE(text);
        CHECK(*text == "NEWLOG\n");
    }
    SUBCASE("SHA-256 reading") {
        const auto hash = watchfile::core::sha256_file(new_path);
        REQUIRE(hash);
        CHECK(hash == expected_hash);
    }
    SUBCASE("rename migrates startup snapshot") {
        RawEvent event;
        event.kind = EventKind::Renamed;
        event.path = "notes.txt";
        event.old_path = "notes.log";
        const auto diff = store.capture(event, dir);
        REQUIRE(diff);
        CHECK(diff->text.find("-OLDLOG") != std::string::npos);
        CHECK(diff->text.find("+NEWLOG") != std::string::npos);
        CHECK_FALSE(store.last.contains("notes.log"));
        CHECK(store.last.at("notes.txt") == "NEWLOG\n");
    }
}

TEST_CASE("Windows exclusive handle still denies diff and hash reading") {
    const auto dir = make_temp_dir();
    const auto path = dir / "locked.txt";
    write_bin(path, "private\n");
    const HANDLE handle = CreateFileW(path.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING,
                                     FILE_ATTRIBUTE_NORMAL, nullptr);
    REQUIRE(handle != INVALID_HANDLE_VALUE);
    const std::unique_ptr<void, decltype(&CloseHandle)> hold(handle, CloseHandle);
    CHECK_FALSE(read_utf8_text(path));
    CHECK_FALSE(watchfile::core::sha256_file(path));
}
#endif

TEST_CASE("binary reading preserves UTF-8 CRLF and source limits") {
    const auto dir = make_temp_dir();
    const auto path = dir / "text.txt";
    const std::string text = "中文\r\nlast\n";
    write_bin(path, text);
    REQUIRE(read_utf8_text(path) == text);
    write_bin(path, std::string{"\xf0\x28\x8c\x28", 4});
    CHECK_FALSE(read_utf8_text(path));
    const std::string limit(watchfile::core::kDiffSourceLimit, 'a');
    write_bin(path, limit);
    REQUIRE(read_utf8_text(path) == limit);
    write_bin(path, limit + "a");
    CHECK_FALSE(read_utf8_text(path));
}

TEST_CASE("SHA-256 reading crosses the 64 KiB buffer boundary") {
    const auto dir = make_temp_dir();
    const auto path = dir / "blocks.bin";
    write_bin(path, std::string(65537, 'a'));
    const auto hash = watchfile::core::sha256_file(path);
    REQUIRE(hash);
    CHECK(*hash == "008ffc88d3c96a9f307524eb361e47c5222a887fc45fa0c1fb8d429c5c23b430");
}

TEST_CASE("unified_diff 单行替换含 --- +++ @@") {
    const auto d = unified_diff("line1\nold\nline3\n", "line1\nCHANGED_LINE\nline3\n", "keep.txt");
    CHECK_FALSE(d.truncated);
    CHECK(d.text.find("--- a/keep.txt") != std::string::npos);
    CHECK(d.text.find("+++ b/keep.txt") != std::string::npos);
    CHECK(d.text.find("@@") != std::string::npos);
    CHECK(d.text.find("-old") != std::string::npos);
    CHECK(d.text.find("+CHANGED_LINE") != std::string::npos);
    CHECK(d.text.find("diff --git") == std::string::npos);
}

TEST_CASE("unified_diff 相同文本为空且未截断") {
    const auto d = unified_diff("abc\n", "abc\n", "a.txt");
    CHECK(d.text.empty());
    CHECK_FALSE(d.truncated);
}

TEST_CASE("unified_diff 超 4096 字节截断且 truncated") {
    std::string old_t;
    std::string new_t;
    for (int i = 0; i < 400; ++i) {
        old_t += "old-line-" + std::to_string(i) + "-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\n";
        new_t += "new-line-" + std::to_string(i) + "-yyyyyyyyyyyyyyyyyyyyyyyyyyyyyyyy\n";
    }
    const auto d = unified_diff(old_t, new_t, "big.txt");
    CHECK(d.truncated);
    CHECK(d.text.size() <= kDiffOutputLimit);
    CHECK(d.text.find("--- a/big.txt") != std::string::npos);
}

TEST_CASE("unified_diff 截断落在 UTF-8 边界") {
    std::string old_t = "a\n";
    std::string new_t = "a\n";
    const std::string cjk = "中";
    while (new_t.size() < kDiffOutputLimit + 80) {
        new_t += cjk;
    }
    new_t += '\n';
    const auto d = unified_diff(old_t, new_t, "zh.txt");
    REQUIRE(d.truncated);
    REQUIRE(d.text.size() <= kDiffOutputLimit);
    std::size_t i = 0;
    while (i < d.text.size()) {
        const auto c = static_cast<unsigned char>(d.text[i]);
        std::size_t need = 1;
        if (c >= 0x80) {
            if ((c & 0xE0) == 0xC0) {
                need = 2;
            } else if ((c & 0xF0) == 0xE0) {
                need = 3;
            } else if ((c & 0xF8) == 0xF0) {
                need = 4;
            } else {
                FAIL("截断后出现非法 UTF-8 引导字节");
            }
        }
        REQUIRE(i + need <= d.text.size());
        i += need;
    }
}

TEST_CASE("read_utf8_text 合法正文、目录与 NUL 拒绝") {
    const auto dir = make_temp_dir();
    write_bin(dir / "ok.txt", "hello\n");
    const auto ok = read_utf8_text(dir / "ok.txt");
    REQUIRE(ok);
    CHECK(*ok == "hello\n");
    CHECK_FALSE(read_utf8_text(dir));
    write_bin(dir / "bin.dat", std::string("a\0b", 3));
    CHECK_FALSE(read_utf8_text(dir / "bin.dat"));
    CHECK_FALSE(read_utf8_text(dir / "missing.txt"));
}

TEST_CASE("DiffStore 启动 seed 后改内容才有 diff；新建无旧则省略") {
    const auto dir = make_temp_dir();
    write_bin(dir / "keep.txt", "line1\nold\nline3\n");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    DiffStore store;
    store.seed(cfg);
    CHECK(store.last.count("keep.txt") == 1);

    RawEvent e;
    e.kind = EventKind::Modified;
    e.path = "keep.txt";
    write_bin(dir / "keep.txt", "line1\nCHANGED_LINE\nline3\n");
    const auto d = store.capture(e, dir);
    REQUIRE(d);
    CHECK(d->text.find("+CHANGED_LINE") != std::string::npos);

    RawEvent created;
    created.kind = EventKind::Created;
    created.path = "new.txt";
    write_bin(dir / "new.txt", "fresh\n");
    CHECK_FALSE(store.capture(created, dir));
}

TEST_CASE("DiffStore deleted 省略并清除快照") {
    const auto dir = make_temp_dir();
    write_bin(dir / "gone.txt", "x\n");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    DiffStore store;
    store.seed(cfg);
    RawEvent e;
    e.kind = EventKind::Deleted;
    e.path = "gone.txt";
    CHECK_FALSE(store.capture(e, dir));
    CHECK(store.last.count("gone.txt") == 0);
}
