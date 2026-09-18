#include "core/parse.hpp"

#include <doctest/doctest.h>

using ownx::core::HolderRecord;
using ownx::core::ListenerRecord;
using ownx::core::parse_port;
using ownx::core::parse_proc_net_tcp_line;
using ownx::core::sort_and_unique;
using ownx::core::sort_and_unique_holders;

TEST_CASE("parse_port 合法端口") {
    const auto a = parse_port("80");
    CHECK(a.ok);
    CHECK(a.port == 80);
    const auto b = parse_port("65535");
    CHECK(b.ok);
    CHECK(b.port == 65535);
    const auto c = parse_port("1");
    CHECK(c.ok);
    CHECK(c.port == 1);
}

TEST_CASE("parse_port 非法端口") {
    CHECK_FALSE(parse_port("").ok);
    CHECK_FALSE(parse_port("0").ok);
    CHECK_FALSE(parse_port("65536").ok);
    CHECK_FALSE(parse_port("abc").ok);
    CHECK_FALSE(parse_port("80-90").ok);
    CHECK_FALSE(parse_port("+80").ok);
    CHECK_FALSE(parse_port(" 80").ok);
    CHECK_FALSE(parse_port("80 ").ok);
    CHECK(parse_port("0").error_code == "invalid_input");
}

TEST_CASE("parse_proc_net_tcp_line IPv4 LISTEN 80") {
    const auto row = parse_proc_net_tcp_line(
        "   0: 0100007F:0050 00000000:0000 0A 00000000:00000000 00:00000000 00000000     0        0 12345 1 0000000000000000 100 0 0 10 0",
        false);
    REQUIRE(row);
    CHECK(row->listen);
    CHECK(row->local_port == 80);
    CHECK(row->address == "127.0.0.1");
    CHECK(row->family == "ipv4");
    CHECK(row->inode == 12345);
}

TEST_CASE("parse_proc_net_tcp_line 非 LISTEN 丢弃标记") {
    const auto row = parse_proc_net_tcp_line(
        "   1: 0100007F:0050 0100007F:0016 01 00000000:00000000 00:00000000 00000000     0        0 99 1 0000000000000000 100 0 0 10 0",
        false);
    REQUIRE(row);
    CHECK_FALSE(row->listen);
    CHECK(row->local_port == 80);
}

TEST_CASE("parse_proc_net_tcp_line 表头与空行") {
    CHECK_FALSE(parse_proc_net_tcp_line(
        "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode",
        false));
    CHECK_FALSE(parse_proc_net_tcp_line("", false));
}

TEST_CASE("sort_and_unique 按 pid family address") {
    std::vector<ListenerRecord> rows{
        {30, "c", "127.0.0.1", "ipv4"},
        {10, "a", "::", "ipv6"},
        {10, "a", "0.0.0.0", "ipv4"},
        {10, "a", "0.0.0.0", "ipv4"},
    };
    sort_and_unique(rows);
    REQUIRE(rows.size() == 3);
    CHECK(rows[0].pid == 10);
    CHECK(rows[0].family == "ipv4");
    CHECK(rows[1].pid == 10);
    CHECK(rows[1].family == "ipv6");
    CHECK(rows[2].pid == 30);
}

TEST_CASE("sort_and_unique_holders 按 pid 去重") {
    std::vector<HolderRecord> rows{
        {30, "c"},
        {10, "b"},
        {10, "a"},
        {20, "d"},
    };
    sort_and_unique_holders(rows);
    REQUIRE(rows.size() == 3);
    CHECK(rows[0].pid == 10);
    CHECK(rows[0].name == "a");
    CHECK(rows[1].pid == 20);
    CHECK(rows[2].pid == 30);
}
