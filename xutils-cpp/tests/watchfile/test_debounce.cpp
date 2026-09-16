#include "core/debounce.hpp"

#include <doctest/doctest.h>

using watchfile::core::EventKind;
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
