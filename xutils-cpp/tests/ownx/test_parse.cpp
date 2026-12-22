#include "core/parse.hpp"
#include "core/socket_owners.hpp"

#include <doctest/doctest.h>

#include <sstream>
#include <string>
#include <vector>

using ownx::core::HolderRecord;
using ownx::core::ListenerRecord;
using ownx::core::module_basename;
using ownx::core::PidListenerRecord;
using ownx::core::classify_systemctl_stderr;
using ownx::core::normalize_systemd_unit;
using ownx::core::parse_module_name;
using ownx::core::parse_pid;
using ownx::core::parse_port;
using ownx::core::parse_proc_net_tcp_line;
using ownx::core::parse_service_name;
using ownx::core::parse_systemctl_show;
using ownx::core::classify_proc_fd_target;
using ownx::core::format_file_handle;
using ownx::core::sort_open_files;
using ownx::core::OpenFileRecord;
using ownx::core::ProcFdTargetKind;
using ownx::core::SystemctlFailureKind;
using ownx::core::SystemdShowKind;
using ownx::core::sort_and_unique;
using ownx::core::sort_and_unique_holders;
using ownx::core::sort_and_unique_pid_listeners;
using ownx::core::sort_and_unique_udp_holders;
using ownx::core::UdpHolderRecord;

TEST_CASE("端口无记录时不扫描进程，命中时仅收集候选套接字的所有持有者") {
    int scans = 0;
    const auto scan = [&](const auto& accept) {
        ++scans;
        accept(101, 42);
        accept(101, 42);  // 同进程有两个 fd。
        accept(999, 66);  // 其他端口。
        accept(101, 73);  // 另一进程共享套接字。
    };
    CHECK(ownx::core::socket_owners({}, scan).empty());
    CHECK(scans == 0);

    std::vector<ownx::core::ProcTcpRow> rows(3);
    rows[0].inode = 101;
    rows[1].inode = 101;
    rows[2].inode = 102;  // 没有可见持有者。
    const auto owners = ownx::core::socket_owners(rows, scan);
    CHECK(scans == 1);
    REQUIRE(owners.size() == 2);
    CHECK((owners.at(101) == std::vector<std::uint32_t>{42, 73}));
    CHECK(owners.at(102).empty());
    CHECK_FALSE(owners.contains(999));
}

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
    CHECK(parse_service_name("foo.socket").ok);
}

TEST_CASE("normalize_systemd_unit 归一化与拒绝") {
    const auto plain = normalize_systemd_unit("foo");
    CHECK(plain.ok);
    CHECK(plain.original == "foo");
    CHECK(plain.unit == "foo.service");

    const auto suffixed = normalize_systemd_unit("foo.service");
    CHECK(suffixed.ok);
    CHECK(suffixed.original == "foo.service");
    CHECK(suffixed.unit == "foo.service");

    const auto dotted = normalize_systemd_unit("foo.bar");
    CHECK(dotted.ok);
    CHECK(dotted.unit == "foo.bar.service");

    const auto instance = normalize_systemd_unit("getty@tty1");
    CHECK(instance.ok);
    CHECK(instance.unit == "getty@tty1.service");
    CHECK(normalize_systemd_unit("getty@tty1.service").unit == "getty@tty1.service");
    CHECK(normalize_systemd_unit("foo.socket.service").unit == "foo.socket.service");
    CHECK(normalize_systemd_unit("foo.SERVICE").unit == "foo.SERVICE.service");

    CHECK_FALSE(normalize_systemd_unit("").ok);
    CHECK(normalize_systemd_unit("").error_code == "invalid_input");
    CHECK_FALSE(normalize_systemd_unit("   ").ok);
    CHECK_FALSE(normalize_systemd_unit(".service").ok);
    for (const char* name : {"foo.socket", "foo.timer", "foo.mount", "foo.automount", "foo.swap", "foo.target",
                             "foo.path", "foo.slice", "foo.scope", "dev-sda.device"}) {
        const auto rejected = normalize_systemd_unit(name);
        CHECK_FALSE(rejected.ok);
        CHECK(rejected.error_code == "invalid_input");
        CHECK(rejected.original == name);
    }
    CHECK_FALSE(normalize_systemd_unit("a/b").ok);
    CHECK_FALSE(normalize_systemd_unit("a/b.service").ok);
    CHECK_FALSE(normalize_systemd_unit("foo\nbar").ok);
    std::string del = "a";
    del.push_back('\x7f');
    del.push_back('b');
    CHECK_FALSE(normalize_systemd_unit(del).ok);
    CHECK(normalize_systemd_unit("foo.socket").error_message.find("service") != std::string::npos);
}

TEST_CASE("parse_systemctl_show 映射") {
    const auto missing = parse_systemctl_show(
        "LoadState=not-found\r\nActiveState=inactive\r\nSubState=dead\r\nMainPID=0\r\n");
    CHECK(missing.kind == SystemdShowKind::NotFound);
    CHECK(missing.pid == 0);

    const auto inactive = parse_systemctl_show(
        "MainPID=0\nSubState=dead\nActiveState=inactive\nLoadState=loaded\n");
    CHECK(inactive.kind == SystemdShowKind::NotRunning);

    const auto zero = parse_systemctl_show(
        "LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=0\n");
    CHECK(zero.kind == SystemdShowKind::NotRunning);

    const auto running = parse_systemctl_show(
        "LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=4242\nId=ignored.service\n");
    CHECK(running.kind == SystemdShowKind::Success);
    CHECK(running.pid == 4242);

    const auto stopping = parse_systemctl_show(
        "LoadState=loaded\nActiveState=deactivating\nSubState=stop-sigterm\nMainPID=9\n");
    CHECK(stopping.kind == SystemdShowKind::NotRunning);

    CHECK(parse_systemctl_show("LoadState=loaded\nActiveState=active\nMainPID=4242\n").kind ==
          SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=abc\n").kind ==
          SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=\n").kind ==
          SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=4294967296\n").kind ==
          SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("LoadState=loaded\nActiveState=active\nSubState=running\nMainPID=-1\n").kind ==
          SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("not a property\nLoadState=loaded\nActiveState=active\nSubState=running\nMainPID=1\n")
              .kind == SystemdShowKind::IoError);
    CHECK(parse_systemctl_show("LoadState=\nActiveState=active\nSubState=running\nMainPID=1\n").kind ==
          SystemdShowKind::IoError);
}

TEST_CASE("classify_systemctl_stderr 总线优先于权限") {
    CHECK(classify_systemctl_stderr("Failed to connect to bus: Permission denied") ==
          SystemctlFailureKind::Unsupported);
    CHECK(classify_systemctl_stderr(
              "System has not been booted with systemd as init system (PID 1). Can't operate.") ==
          SystemctlFailureKind::Unsupported);
    CHECK(classify_systemctl_stderr("Failed to get properties: Access denied") == SystemctlFailureKind::Permission);
    CHECK(classify_systemctl_stderr("Failed to get properties: Interactive authentication required.") ==
          SystemctlFailureKind::Permission);
    CHECK(classify_systemctl_stderr("Failed to get properties: org.freedesktop.DBus.Error.AccessDenied") ==
          SystemctlFailureKind::Permission);
    CHECK(classify_systemctl_stderr("") == SystemctlFailureKind::None);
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

using ownx::core::decide_fd_observation;
using ownx::core::decide_proc_table;
using ownx::core::Endpoint;
using ownx::core::FdDecision;
using ownx::core::FdObservation;
using ownx::core::FdObservationInput;
using ownx::core::finish_table_read;
using ownx::core::format_socket_endpoint;
using ownx::core::parse_proc_net_table;
using ownx::core::ProcTableDecision;
using ownx::core::ProcTableOpen;
using ownx::core::ProcTableOpenInput;
using ownx::core::socket_record_from_proc;
using ownx::core::socket_table_path;
using ownx::core::SocketRecord;
using ownx::core::sort_and_unique_sockets;
using ownx::core::tcp_state_is_listen;
using ownx::core::tcp_state_name;
using ownx::core::TcpStatePlatform;

TEST_CASE("tcp 状态按平台官方表映射且不混用") {
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 1) == "CLOSED");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 2) == "LISTEN");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 3) == "SYN_SENT");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 4) == "SYN_RECV");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 5) == "ESTABLISHED");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 6) == "FIN_WAIT_1");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 7) == "FIN_WAIT_2");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 8) == "CLOSE_WAIT");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 9) == "CLOSING");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 10) == "LAST_ACK");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 11) == "TIME_WAIT");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 12) == "DELETE_TCB");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 0) == "UNKNOWN_0");
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 13) == "UNKNOWN_13");

    CHECK(tcp_state_name(TcpStatePlatform::Linux, 1) == "ESTABLISHED");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 2) == "SYN_SENT");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 3) == "SYN_RECV");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 4) == "FIN_WAIT_1");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 5) == "FIN_WAIT_2");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 6) == "TIME_WAIT");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 7) == "CLOSED");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 8) == "CLOSE_WAIT");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 9) == "LAST_ACK");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 10) == "LISTEN");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 11) == "CLOSING");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 12) == "NEW_SYN_RECV");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 0) == "UNKNOWN_0");
    CHECK(tcp_state_name(TcpStatePlatform::Linux, 13) == "UNKNOWN_13");

    CHECK(tcp_state_name(TcpStatePlatform::Windows, 4) != tcp_state_name(TcpStatePlatform::Linux, 4));
    CHECK(tcp_state_name(TcpStatePlatform::Windows, 12) != tcp_state_name(TcpStatePlatform::Linux, 12));
    CHECK(tcp_state_is_listen(TcpStatePlatform::Windows, 2));
    CHECK_FALSE(tcp_state_is_listen(TcpStatePlatform::Windows, 10));
    CHECK(tcp_state_is_listen(TcpStatePlatform::Linux, 10));
    CHECK_FALSE(tcp_state_is_listen(TcpStatePlatform::Linux, 2));
}

TEST_CASE("proc 行解析双栈远端与未知状态") {
    const auto established = parse_proc_net_tcp_line(
        "   1: 0100007F:1F90 0100007F:0050 01 00000000:00000000 00:00000000 00000000     0        0 42 1 0000000000000000 20 4 30 10 -1",
        false);
    REQUIRE(established);
    CHECK(established->local_port == 8080);
    CHECK(established->address == "127.0.0.1");
    CHECK(established->remote_port == 80);
    CHECK(established->remote_address == "127.0.0.1");
    CHECK(established->state == 1);
    CHECK_FALSE(established->listen);
    const auto tcp = socket_record_from_proc(*established, false);
    CHECK(tcp.proto == "tcp");
    CHECK(tcp.state == "ESTABLISHED");
    REQUIRE(tcp.remote);
    CHECK(tcp.remote->port == 80);
    CHECK_FALSE(tcp.local.scope_id);
    CHECK_FALSE(tcp.remote->scope_id);

    const auto listen = parse_proc_net_tcp_line(
        "   0: 00000000:0050 00000000:0000 0A 00000000:00000000 00:00000000 00000000     0        0 7 1 0000000000000000 100 0 0 10 0",
        false);
    REQUIRE(listen);
    const auto listen_rec = socket_record_from_proc(*listen, false);
    CHECK(listen_rec.state == "LISTEN");
    CHECK_FALSE(listen_rec.remote);

    const auto udp = socket_record_from_proc(*listen, true);
    CHECK(udp.proto == "udp");
    CHECK_FALSE(udp.remote);
    CHECK_FALSE(udp.state);

    const std::string zeros(32, '0');
    const std::string ones(32, '0');
    const auto v6 = parse_proc_net_tcp_line(
        "   2: " + zeros + ":0050 " + ones + ":0000 0C 00000000:00000000 00:00000000 00000000     0        0 9 1 0000000000000000 20 4 1 10 -1",
        true);
    REQUIRE(v6);
    CHECK(v6->family == "ipv6");
    CHECK(v6->local_port == 80);
    CHECK(v6->state == 12);
    const auto v6_rec = socket_record_from_proc(*v6, false);
    CHECK(v6_rec.state == "NEW_SYN_RECV");
    REQUIRE(v6_rec.remote);
    CHECK_FALSE(v6_rec.local.scope_id);

    const auto unknown = parse_proc_net_tcp_line(
        "   3: 0100007F:0009 0200007F:0010 0D 00000000:00000000 00:00000000 00000000     0        0 3 1 0000000000000000 20 4 1 10 -1",
        false);
    REQUIRE(unknown);
    CHECK(socket_record_from_proc(*unknown, false).state == "UNKNOWN_13");
    CHECK(unknown->local_port == 9);
    CHECK(unknown->remote_port == 16);
}

TEST_CASE("socket 记录按可见字段排序去重且端口按数值") {
    Endpoint local_null{"10.0.0.1", 80, std::nullopt};
    Endpoint local_scope0{"10.0.0.1", 80, std::optional<std::uint32_t>{0}};
    Endpoint local_scope1{"10.0.0.1", 80, std::optional<std::uint32_t>{1}};
    Endpoint local_port9{"10.0.0.1", 9, std::nullopt};
    Endpoint local_later{"2.0.0.1", 1, std::nullopt};
    Endpoint remote{"127.0.0.1", 443, std::nullopt};
    std::vector<SocketRecord> rows{
        {"udp", "ipv4", local_null, std::nullopt, std::nullopt},
        {"tcp", "ipv6", local_null, remote, std::string("ESTABLISHED")},
        {"tcp", "ipv4", local_scope1, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_scope0, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_null, remote, std::string("ESTABLISHED")},
        {"tcp", "ipv4", local_null, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_null, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_port9, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_later, std::nullopt, std::string("LISTEN")},
        {"tcp", "ipv4", local_null, std::nullopt, std::nullopt},
    };
    sort_and_unique_sockets(rows);
    REQUIRE(rows.size() == 9);
    CHECK(rows[0].local.address == "10.0.0.1");
    CHECK(rows[0].local.port == 9);
    CHECK(rows[1].local.port == 80);
    CHECK_FALSE(rows[1].state);
    CHECK_FALSE(rows[1].remote);
    CHECK_FALSE(rows[1].local.scope_id);
    CHECK(rows[2].state == "LISTEN");
    CHECK_FALSE(rows[2].remote);
    CHECK(rows[3].remote);
    CHECK(rows[3].remote->port == 443);
    CHECK(rows[3].state == "ESTABLISHED");
    CHECK(rows[4].local.scope_id == 0);
    CHECK(rows[5].local.scope_id == 1);
    CHECK(rows[6].local.address == "2.0.0.1");
    CHECK(rows[7].family == "ipv6");
    CHECK(rows[8].proto == "udp");
}

TEST_CASE("端点显示方括号与非零 scope") {
    CHECK(format_socket_endpoint(Endpoint{"127.0.0.1", 80, std::nullopt}, false) == "127.0.0.1:80");
    CHECK(format_socket_endpoint(Endpoint{"::1", 80, std::nullopt}, true) == "[::1]:80");
    CHECK(format_socket_endpoint(Endpoint{"fe80::1", 80, 0}, true) == "[fe80::1]:80");
    CHECK(format_socket_endpoint(Endpoint{"fe80::1", 443, 12}, true) == "[fe80::1%12]:443");
}

TEST_CASE("socket 表路径属于目标进程网络命名空间") {
    CHECK(socket_table_path(42, "tcp") == "/proc/42/net/tcp");
    CHECK(socket_table_path(42, "tcp6") == "/proc/42/net/tcp6");
    CHECK(socket_table_path(42, "udp") == "/proc/42/net/udp");
    CHECK(socket_table_path(42, "udp6") == "/proc/42/net/udp6");
    CHECK(socket_table_path(42, "tcp") != "/proc/net/tcp");
}

TEST_CASE("proc 表打开与读取失败分类") {
    ProcTableOpenInput gone;
    gone.open = ProcTableOpen::NoEntry;
    gone.process_exists = false;
    CHECK(decide_proc_table(gone) == ProcTableDecision::NotFound);

    ProcTableOpenInput denied;
    denied.open = ProcTableOpen::Denied;
    denied.process_exists = true;
    CHECK(decide_proc_table(denied) == ProcTableDecision::Permission);

    ProcTableOpenInput ipv6_missing;
    ipv6_missing.open = ProcTableOpen::NoEntry;
    ipv6_missing.ipv6 = true;
    ipv6_missing.process_exists = true;
    ipv6_missing.net_dir_exists = true;
    CHECK(decide_proc_table(ipv6_missing) == ProcTableDecision::EmptyUnsupported);

    ProcTableOpenInput ipv4_missing;
    ipv4_missing.open = ProcTableOpen::NoEntry;
    ipv4_missing.ipv6 = false;
    ipv4_missing.process_exists = true;
    ipv4_missing.net_dir_exists = true;
    CHECK(decide_proc_table(ipv4_missing) == ProcTableDecision::IoError);

    ProcTableOpenInput ipv6_without_net;
    ipv6_without_net.open = ProcTableOpen::NoEntry;
    ipv6_without_net.ipv6 = true;
    ipv6_without_net.process_exists = true;
    ipv6_without_net.net_dir_exists = false;
    CHECK(decide_proc_table(ipv6_without_net) == ProcTableDecision::IoError);

    std::stringstream good(
        "  sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode\n"
        "   0: 0100007F:0050 00000000:0000 0A 00000000:00000000 00:00000000 00000000     0        0 7 1 0000000000000000 100 0 0 10 0\n");
    const auto parsed = parse_proc_net_table(good, false);
    CHECK(parsed.ok);
    CHECK_FALSE(parsed.io_error);
    REQUIRE(parsed.rows.size() == 1);

    std::stringstream bad("   0: not-a-row\n");
    const auto bad_parsed = parse_proc_net_table(bad, false);
    CHECK(bad_parsed.io_error);
    CHECK(bad_parsed.rows.empty());

    ownx::core::ProcTableParseResult partial;
    partial.ok = true;
    partial.rows.push_back(parsed.rows.front());
    const auto dropped = finish_table_read(partial, true);
    CHECK(dropped.decision == ProcTableDecision::IoError);
    CHECK(dropped.rows.empty());
}

TEST_CASE("fd 观察分类跳过单个消失项") {
    FdObservationInput gone_entry;
    gone_entry.observation = FdObservation::EntryGone;
    CHECK(decide_fd_observation(gone_entry) == FdDecision::SkipEntry);

    FdObservationInput denied;
    denied.observation = FdObservation::DirDenied;
    CHECK(decide_fd_observation(denied) == FdDecision::Permission);

    FdObservationInput entry_denied;
    entry_denied.observation = FdObservation::EntryDenied;
    CHECK(decide_fd_observation(entry_denied) == FdDecision::Permission);

    FdObservationInput dir_gone;
    dir_gone.observation = FdObservation::DirGone;
    dir_gone.process_exists = false;
    CHECK(decide_fd_observation(dir_gone) == FdDecision::NotFound);

    FdObservationInput dir_gone_alive;
    dir_gone_alive.observation = FdObservation::DirGone;
    dir_gone_alive.process_exists = true;
    CHECK(decide_fd_observation(dir_gone_alive) == FdDecision::IoError);

    FdObservationInput readdir_fail;
    readdir_fail.observation = FdObservation::ReaddirError;
    readdir_fail.process_exists = true;
    CHECK(decide_fd_observation(readdir_fail) == FdDecision::IoError);
}

TEST_CASE("proc fd readlink 只保留绝对路径并去掉 deleted 后缀") {
    const auto file = classify_proc_fd_target("/tmp/ownx-files.txt");
    CHECK(file.kind == ProcFdTargetKind::Keep);
    CHECK(file.path == "/tmp/ownx-files.txt");
    CHECK_FALSE(file.deleted);

    const auto dir = classify_proc_fd_target("/tmp/ownx-files-dir");
    CHECK(dir.kind == ProcFdTargetKind::Keep);
    CHECK(dir.path == "/tmp/ownx-files-dir");

    const auto gone = classify_proc_fd_target("/tmp/gone.txt (deleted)");
    CHECK(gone.kind == ProcFdTargetKind::Keep);
    CHECK(gone.path == "/tmp/gone.txt");
    CHECK(gone.deleted);

    CHECK(classify_proc_fd_target("socket:[12345]").kind == ProcFdTargetKind::Skip);
    CHECK(classify_proc_fd_target("pipe:[678]").kind == ProcFdTargetKind::Skip);
    CHECK(classify_proc_fd_target("anon_inode:[eventfd]").kind == ProcFdTargetKind::Skip);
    CHECK(classify_proc_fd_target("socket:[1] (deleted)").kind == ProcFdTargetKind::Skip);
    CHECK(classify_proc_fd_target(" (deleted)").kind == ProcFdTargetKind::Skip);
    CHECK(classify_proc_fd_target("relative.txt").kind == ProcFdTargetKind::Skip);
}

TEST_CASE("打开的文件按 path 再按 fd 或 handle 数值排序且同路径不去重") {
    std::vector<OpenFileRecord> files(4);
    files[0].path = "/tmp/b";
    files[0].fd = 4;
    files[1].path = "/tmp/a";
    files[1].fd = 9;
    files[2].path = "/tmp/a";
    files[2].fd = 3;
    files[3].path = "/tmp/a";
    files[3].handle = "0x10";
    files[3].handle_value = 0x10;
    OpenFileRecord later;
    later.path = "/tmp/a";
    later.handle = "0x2";
    later.handle_value = 0x2;
    files.push_back(later);

    sort_open_files(files);
    REQUIRE(files.size() == 5);
    CHECK(files[0].path == "/tmp/a");
    CHECK(files[0].fd == 3);
    CHECK(files[1].path == "/tmp/a");
    CHECK(files[1].fd == 9);
    CHECK(files[2].path == "/tmp/a");
    CHECK(files[2].handle_value == 0x2);
    CHECK(files[3].path == "/tmp/a");
    CHECK(files[3].handle_value == 0x10);
    CHECK(files[4].path == "/tmp/b");
    CHECK(format_file_handle(0) == "0x0");
    CHECK(format_file_handle(0x1a4) == "0x1a4");
}
