#include "core/debounce.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>

using watchfile::core::EventKind;
using watchfile::core::PendingBatch;
using watchfile::core::TimedEvent;
using watchfile::core::coalesce;
using watchfile::core::make_batch;

TEST_CASE("debounce=0 每条单独一批") {
    const std::vector<TimedEvent> ev{
        {0, EventKind::Created, "a.txt", std::nullopt},
        {10, EventKind::Modified, "a.txt", std::nullopt},
        {20, EventKind::Deleted, "a.txt", std::nullopt},
    };
    const auto batches = coalesce(ev, std::chrono::milliseconds{0});
    REQUIRE(batches.size() == 3);
    CHECK(batches[0].kind == EventKind::Created);
    CHECK(batches[1].kind == EventKind::Modified);
    CHECK(batches[2].kind == EventKind::Deleted);
    CHECK(batches[0].count == 1);
}

TEST_CASE("debounce=300ms 相邻近事件并成一批") {
    const std::vector<TimedEvent> ev{
        {0, EventKind::Modified, "a.txt", std::nullopt},
        {50, EventKind::Modified, "a.txt", std::nullopt},
        {100, EventKind::Modified, "a.txt", std::nullopt},
    };
    const auto batches = coalesce(ev, std::chrono::milliseconds{300});
    REQUIRE(batches.size() == 1);
    CHECK(batches[0].kind == EventKind::Modified);
    CHECK(batches[0].count == 3);
    CHECK(batches[0].path == "a.txt");
}

TEST_CASE("debounce=300ms 间隔过大拆成两批") {
    const std::vector<TimedEvent> ev{
        {0, EventKind::Modified, "a.txt", std::nullopt},
        {400, EventKind::Modified, "a.txt", std::nullopt},
    };
    const auto batches = coalesce(ev, std::chrono::milliseconds{300});
    REQUIRE(batches.size() == 2);
}

TEST_CASE("混 kind 为 mixed") {
    const std::vector<TimedEvent> group{
        {0, EventKind::Created, "a.txt", std::nullopt},
        {10, EventKind::Modified, "a.txt", std::nullopt},
    };
    const auto b = make_batch(group);
    CHECK(b.kind == EventKind::Mixed);
    CHECK_FALSE(b.old_path);
    CHECK(b.path == "a.txt");
}

TEST_CASE("renamed 保留 old_path") {
    const std::vector<TimedEvent> group{
        {0, EventKind::Renamed, "b.txt", std::string{"a.txt"}},
    };
    const auto b = make_batch(group);
    CHECK(b.kind == EventKind::Renamed);
    REQUIRE(b.old_path);
    CHECK(*b.old_path == "a.txt");
    CHECK(b.path == "b.txt");
}

TEST_CASE("按到达顺序合并与逐批扫描等价，末条决定新旧路径和内容") {
    const std::array kinds{EventKind::Created, EventKind::Modified, EventKind::Deleted,
                           EventKind::Renamed, EventKind::Overflow};
    PendingBatch pending;
    for (auto first : kinds) {
        for (auto middle : kinds) {
            for (auto last : kinds) {
                for (auto tail : {"甲.txt", "乙.txt"}) {
                    const auto observed = std::make_shared<const std::string>("观察到的正文");
                    const auto latest = std::make_shared<const std::string>("最新正文");
                    const bool readable = last == EventKind::Modified || last == EventKind::Renamed;
                    const auto hash = readable ? std::optional<std::string>("最后一次") : std::nullopt;
                    const auto old = last == EventKind::Renamed ? std::optional<std::string>("旧.txt") : std::nullopt;
                    pending.append({1, first, "甲.txt", "起点", "首次", {observed, latest}});
                    pending.append({1, middle, "乙.txt", "中间", "第二次", {{}, {}, true}});
                    TimedEvent event{1, last, tail, old, hash, {}};
                    if (readable) {
                        event.diff = {observed, latest};
                    }
                    pending.append(event);
                    const auto b = pending.take();
                    const auto expected = first == middle && middle == last ? first : EventKind::Mixed;
                    CHECK(b.kind == expected);
                    CHECK(b.count == 3);
                    const bool overflowed = first == EventKind::Overflow || middle == EventKind::Overflow
                                            || last == EventKind::Overflow;
                    CHECK(b.overflowed == overflowed);
                    CHECK(b.path == tail);
                    CHECK(b.old_path == (expected == EventKind::Renamed ? old : std::nullopt));
                    CHECK(b.hash == hash);
                    CHECK(b.diff.before == event.diff.before);
                    CHECK(b.diff.after == event.diff.after);
                    CHECK_FALSE(b.diff.cache_limited);
                    REQUIRE(pending.empty());
                }
            }
        }
    }
}

TEST_CASE("无静默窗口时只保留批尾，重命名链保留最后一对") {
    PendingBatch pending;
    std::weak_ptr<const std::string> previous;
    for (int i = 0; i < 100000; ++i) {
        auto after = std::make_shared<const std::string>(std::to_string(i));
        pending.append({i, EventKind::Renamed, std::to_string(i + 1), std::to_string(i),
                        {}, {std::make_shared<const std::string>("before"), after}});
        REQUIRE(previous.expired());
        previous = after;
    }
    CHECK_FALSE(previous.expired());
    auto b = pending.take();
    CHECK(b.count == 100000);
    CHECK(b.kind == EventKind::Renamed);
    CHECK(b.old_path == "99999");
    CHECK(b.path == "100000");
    CHECK(*b.diff.after == "99999");
    CHECK(pending.empty());
}

TEST_CASE("窗口边界、删除重建、相同时间顺序和无旧快照状态") {
    const std::vector<TimedEvent> events{
        {0, EventKind::Deleted, "a", {}, {}, {}},
        {300, EventKind::Created, "a", {}, {}, {}},
        {601, EventKind::Modified, "b", {}, {}, {}},
        {601, EventKind::Modified, "a", {}, {}, {{}, {}, true}},
    };
    const auto batches = coalesce(events, std::chrono::milliseconds{300});
    REQUIRE(batches.size() == 2);
    CHECK(batches[0].count == 2);
    CHECK(batches[0].kind == EventKind::Mixed);
    CHECK(batches[1].count == 2);
    CHECK(batches[1].kind == EventKind::Modified);
    CHECK(batches[1].path == "a");
    CHECK(batches[1].diff.cache_limited);
}
