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
using watchfile::core::kDiffEntryCharge;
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
    REQUIRE(*store.snapshots().at("notes.log") == "OLDLOG\n");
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
        const auto pair = store.capture(event, dir);
        REQUIRE(pair.before);
        REQUIRE(pair.after);
        const auto diff = unified_diff(*pair.before, *pair.after, event.path);
        CHECK(diff.text.find("-OLDLOG") != std::string::npos);
        CHECK(diff.text.find("+NEWLOG") != std::string::npos);
        CHECK_FALSE(store.snapshots().contains("notes.log"));
        CHECK(*store.snapshots().at("notes.txt") == "NEWLOG\n");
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

TEST_CASE("人读差异只转义标题路径，保留正文与机器输出") {
    const std::string path = "文\n\t\x1b[31m\u202e";
    const std::string body = "@@ -1,1 +1,1 @@\n-旧\t\\n\n+新\x1b[31m\n";
    const auto machine = unified_diff("旧\t\\n\n", "新\x1b[31m\n", path);
    CHECK(machine.text == "--- a/" + path + "\n+++ b/" + path + "\n" + body);
    const auto human = unified_diff("旧\t\\n\n", "新\x1b[31m\n", path, watchfile::core::DiffHeader::Human);
    CHECK(human.text == "--- a/文\\n\\t\\x1b[31m\\u202e\n+++ b/文\\n\\t\\x1b[31m\\u202e\n" + body);
    CHECK_FALSE(human.truncated);
#ifndef _WIN32
    const auto literal = unified_diff("a", "b", "文\\n", watchfile::core::DiffHeader::Human);
    CHECK(literal.text.starts_with("--- a/文\\\\n\n+++ b/文\\\\n\n"));
#endif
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
    CHECK(store.snapshots().count("keep.txt") == 1);

    RawEvent e;
    e.kind = EventKind::Modified;
    e.path = "keep.txt";
    write_bin(dir / "keep.txt", "line1\nCHANGED_LINE\nline3\n");
    const auto pair = store.capture(e, dir);
    REQUIRE(pair.before);
    REQUIRE(pair.after);
    CHECK(unified_diff(*pair.before, *pair.after, e.path).text.find("+CHANGED_LINE") != std::string::npos);

    RawEvent created;
    created.kind = EventKind::Created;
    created.path = "new.txt";
    write_bin(dir / "new.txt", "fresh\n");
    CHECK_FALSE(store.capture(created, dir).before);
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
    CHECK_FALSE(store.capture(e, dir).before);
    CHECK(store.snapshots().count("gone.txt") == 0);
}

TEST_CASE("递归缓存计入空文件和路径，启动保留能放下的最长前缀") {
    const auto dir = make_temp_dir();
    // 创建次序与按路径选取的次序相反，不能因 c 较小就跳过放不下的 b。
    write_bin(dir / "c", "");
    write_bin(dir / "b", "xxxx");
    write_bin(dir / "a", "");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    cfg.recursive = true;
    constexpr auto exact = 2 * (kDiffEntryCharge + 1) + 4;
    DiffStore store(exact);
    store.seed(cfg);
    REQUIRE(store.snapshots().size() == 2);
    CHECK(store.snapshots().contains("a"));
    CHECK(store.snapshots().contains("b"));
    CHECK(store.cached_bytes() == exact);
    DiffStore smaller(exact - 1);
    smaller.seed(cfg);
    REQUIRE(smaller.snapshots().size() == 1);
    CHECK(smaller.snapshots().contains("a"));
    CHECK(smaller.cached_bytes() == kDiffEntryCharge + 1);
    cfg.recursive = false;
    smaller.seed(cfg);
    CHECK(smaller.snapshots().size() == 3);
    CHECK(smaller.cached_bytes() == exact + kDiffEntryCharge + 1);
}

TEST_CASE("预算耗尽、回收与恢复比较均以事件发生时的正文为准") {
    const auto dir = make_temp_dir();
    write_bin(dir / "a", "old-a");
    write_bin(dir / "b", "old-b");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    cfg.recursive = true;
    constexpr auto limit = kDiffEntryCharge + 1 + 5;
    DiffStore store(limit);
    store.seed(cfg);
    CHECK(store.cached_bytes() == limit);
    REQUIRE(store.snapshots().contains("a"));
    const RawEvent b{EventKind::Modified, "b", {}};
    write_bin(dir / "b", "new-b");
    const auto missing = store.capture(b, dir);
    CHECK_FALSE(missing.before);
    CHECK_FALSE(missing.after);
    CHECK(missing.cache_limited);
    CHECK(store.cached_bytes() == limit);
    CHECK_FALSE(store.snapshots().contains("a"));
    const auto unchanged = store.capture(b, dir);
    REQUIRE(unchanged.before);
    REQUIRE(unchanged.after);
    CHECK_FALSE(unchanged.cache_limited);
    CHECK(unified_diff(*unchanged.before, *unchanged.after, "b").text.empty());
    write_bin(dir / "b", "next");
    const auto paired = store.capture(b, dir);
    REQUIRE(paired.before);
    REQUIRE(paired.after);
    CHECK(store.cached_bytes() == limit - 1);
    write_bin(dir / "b", std::string("b\0", 2));
    const auto binary = store.capture(b, dir);
    CHECK_FALSE(binary.before);
    CHECK_FALSE(binary.cache_limited);
    CHECK(store.cached_bytes() == 0);
    CHECK(*paired.before == "new-b");
    CHECK(*paired.after == "next");
    const auto evicted = store.capture({EventKind::Modified, "a", {}}, dir);
    CHECK(evicted.cache_limited);
    CHECK(store.cached_bytes() == limit);
    store.capture({EventKind::Deleted, "a", {}}, dir);
    CHECK(store.cached_bytes() == 0);
    write_bin(dir / "a", "fresh");
    const auto created = store.capture({EventKind::Created, "a", {}}, dir);
    CHECK_FALSE(created.before);
    CHECK_FALSE(created.cache_limited);
    CHECK(store.cached_bytes() == limit);
}

TEST_CASE("重命名覆盖同时退回两项额度，缺源时不用目标旧正文") {
    const auto dir = make_temp_dir();
    write_bin(dir / "src", "A");
    write_bin(dir / "target", "B");
    WatchConfig cfg;
    cfg.watch_dir = dir;
    cfg.recursive = true;
    DiffStore store;
    store.seed(cfg);
    CHECK(store.cached_bytes() == 2 * kDiffEntryCharge + 11);
    std::filesystem::remove(dir / "src");
    write_bin(dir / "target", "A2");
    const auto paired = store.capture({EventKind::Renamed, "target", "src"}, dir);
    REQUIRE(paired.before);
    REQUIRE(paired.after);
    CHECK(*paired.before == "A");
    CHECK(*paired.after == "A2");
    CHECK(store.cached_bytes() == kDiffEntryCharge + 8);
    const auto absent = store.capture({EventKind::Renamed, "target", "missing"}, dir);
    CHECK_FALSE(absent.before);
    CHECK_FALSE(absent.cache_limited);
    CHECK(store.cached_bytes() == kDiffEntryCharge + 8);
    std::filesystem::remove(dir / "target");
    store.capture({EventKind::Renamed, "gone", "target"}, dir);
    CHECK(store.cached_bytes() == 0);
}
