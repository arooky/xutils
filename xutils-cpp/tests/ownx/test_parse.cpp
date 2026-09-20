#include "core/parse.hpp"

#include <doctest/doctest.h>

#include <string>
#include <vector>

using ownx::core::HolderRecord;
using ownx::core::ListenerRecord;
using ownx::core::module_basename;
using ownx::core::PidListenerRecord;
using ownx::core::parse_module_name;
using ownx::core::parse_pid;
using ownx::core::parse_port;
using ownx::core::parse_proc_net_tcp_line;
using ownx::core::parse_service_name;
using ownx::core::sort_and_unique;
using ownx::core::sort_and_unique_holders;
using ownx::core::sort_and_unique_pid_listeners;
using ownx::core::sort_and_unique_udp_holders;
using ownx::core::UdpHolderRecord;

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

TEST_CASE("module_basename 取最后一段") {
    CHECK(std::string(module_basename("ntdll.dll")) == "ntdll.dll");
    CHECK(std::string(module_basename("C:\\Windows\\System32\\ntdll.dll")) == "ntdll.dll");
    CHECK(std::string(module_basename("/lib/x86_64-linux-gnu/libc.so.6")) == "libc.so.6");
    CHECK(std::string(module_basename("foo\\bar/baz.dll")) == "baz.dll");
}

TEST_CASE("parse_module_name 合法与空名") {
    const auto a = parse_module_name("ntdll.dll");
    CHECK(a.ok);
    CHECK(a.basename == "ntdll.dll");
    const auto b = parse_module_name("C:\\Windows\\System32\\ntdll.dll");
    CHECK(b.ok);
    CHECK(b.basename == "ntdll.dll");
    CHECK(b.original == "C:\\Windows\\System32\\ntdll.dll");
    CHECK_FALSE(parse_module_name("").ok);
    CHECK_FALSE(parse_module_name("   ").ok);
    CHECK_FALSE(parse_module_name("/").ok);
    CHECK_FALSE(parse_module_name("\\").ok);
    CHECK(parse_module_name("").error_code == "invalid_input");
}

TEST_CASE("parse_pid 合法 PID") {
    const auto a = parse_pid("1");
    CHECK(a.ok);
    CHECK(a.pid == 1);
    const auto b = parse_pid("6240");
    CHECK(b.ok);
    CHECK(b.pid == 6240);
    const auto c = parse_pid("4294967295");
    CHECK(c.ok);
    CHECK(c.pid == 4294967295u);
}

TEST_CASE("parse_pid 非法 PID") {
    CHECK_FALSE(parse_pid("").ok);
    CHECK_FALSE(parse_pid("0").ok);
    CHECK_FALSE(parse_pid("4294967296").ok);
    CHECK_FALSE(parse_pid("abc").ok);
    CHECK_FALSE(parse_pid("+1").ok);
    CHECK_FALSE(parse_pid("-1").ok);
    CHECK_FALSE(parse_pid(" 1").ok);
    CHECK_FALSE(parse_pid("1 ").ok);
    CHECK(parse_pid("0").error_code == "invalid_input");
    CHECK(parse_pid("abc").error_code == "invalid_input");
}

TEST_CASE("parse_service_name 合法与空名") {
    const auto a = parse_service_name("EventLog");
    CHECK(a.ok);
    CHECK(a.name == "EventLog");
    const auto b = parse_service_name("RpcSs");
    CHECK(b.ok);
    CHECK(b.name == "RpcSs");
    CHECK_FALSE(parse_service_name("").ok);
    CHECK_FALSE(parse_service_name("   ").ok);
    CHECK(parse_service_name("").error_code == "invalid_input");
    CHECK(parse_service_name("   ").error_code == "invalid_input");
}

TEST_CASE("parse_proc_net_tcp_line UDP 行 st=07 非 LISTEN 仍解析端口") {
    const auto row = parse_proc_net_tcp_line(
        "  46: 0100007F:14E9 00000000:0000 07 00000000:00000000 00:00000000 00000000  1000        0 211123 2 0000000000000000 0",
        false);
    REQUIRE(row);
    CHECK_FALSE(row->listen);
    CHECK(row->local_port == 5353);
    CHECK(row->address == "127.0.0.1");
    CHECK(row->family == "ipv4");
    CHECK(row->inode == 211123);
}

TEST_CASE("sort_and_unique_udp_holders 按 pid family address") {
    std::vector<UdpHolderRecord> rows{
        {30, "c", "udp", "127.0.0.1", "ipv4"},
        {10, "a", "udp", "::", "ipv6"},
        {10, "a", "udp", "0.0.0.0", "ipv4"},
        {10, "a", "udp", "0.0.0.0", "ipv4"},
    };
    sort_and_unique_udp_holders(rows);
    REQUIRE(rows.size() == 3);
    CHECK(rows[0].pid == 10);
    CHECK(rows[0].family == "ipv4");
    CHECK(rows[0].proto == "udp");
    CHECK(rows[1].pid == 10);
    CHECK(rows[1].family == "ipv6");
    CHECK(rows[2].pid == 30);
}

TEST_CASE("sort_and_unique_pid_listeners 按 port family address") {
    std::vector<PidListenerRecord> rows{
        {80, "tcp", "127.0.0.1", "ipv4"},
        {22, "tcp", "::", "ipv6"},
        {22, "tcp", "0.0.0.0", "ipv4"},
        {22, "tcp", "0.0.0.0", "ipv4"},
    };
    sort_and_unique_pid_listeners(rows);
    REQUIRE(rows.size() == 3);
    CHECK(rows[0].port == 22);
    CHECK(rows[0].family == "ipv4");
    CHECK(rows[0].proto == "tcp");
    CHECK(rows[1].port == 22);
    CHECK(rows[1].family == "ipv6");
    CHECK(rows[2].port == 80);
}
