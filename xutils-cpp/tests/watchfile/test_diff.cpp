#include "core/content_diff.hpp"
#include "core/event.hpp"
#include "core/watch.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <fstream>
#include <string>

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
