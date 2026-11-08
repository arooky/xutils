#include "parse.hpp"

#include <algorithm>
#include <charconv>
#include <cstdio>
#include <istream>
#include <string>
#include <vector>

namespace ownx::core {
namespace {

bool is_all_digits(std::string_view s) {
    if (s.empty()) {
        return false;
    }
    for (char c : s) {
        if (c < '0' || c > '9') {
            return false;
        }
    }
    return true;
}

std::vector<std::string_view> split_ws(std::string_view line) {
    std::vector<std::string_view> out;
    std::size_t i = 0;
    while (i < line.size()) {
        while (i < line.size() && (line[i] == ' ' || line[i] == '\t' || line[i] == '\r')) {
            ++i;
        }
        if (i >= line.size()) {
            break;
        }
        const std::size_t start = i;
        while (i < line.size() && line[i] != ' ' && line[i] != '\t' && line[i] != '\r') {
            ++i;
        }
        out.emplace_back(line.substr(start, i - start));
    }
    return out;
}

bool parse_hex_u32(std::string_view s, unsigned int& out) {
    if (s.empty()) {
        return false;
    }
    const auto conv = std::from_chars(s.data(), s.data() + s.size(), out, 16);
    return conv.ec == std::errc{} && conv.ptr == s.data() + s.size();
}

bool parse_dec_u64(std::string_view s, unsigned long long& out) {
    if (s.empty()) {
        return false;
    }
    const auto conv = std::from_chars(s.data(), s.data() + s.size(), out, 10);
    return conv.ec == std::errc{} && conv.ptr == s.data() + s.size();
}

std::string ipv4_from_le_hex(unsigned int raw) {
    char buf[32];
    std::snprintf(buf, sizeof(buf), "%u.%u.%u.%u", raw & 0xffu, (raw >> 8) & 0xffu, (raw >> 16) & 0xffu,
                  (raw >> 24) & 0xffu);
    return buf;
}

std::string ipv6_from_hex32(std::string_view hex32) {
    if (hex32.size() != 32) {
        return {};
    }
    unsigned char bytes[16]{};
    for (int word = 0; word < 4; ++word) {
        unsigned int raw = 0;
        if (!parse_hex_u32(hex32.substr(static_cast<std::size_t>(word) * 8, 8), raw)) {
            return {};
        }
        bytes[word * 4 + 0] = static_cast<unsigned char>(raw & 0xffu);
        bytes[word * 4 + 1] = static_cast<unsigned char>((raw >> 8) & 0xffu);
        bytes[word * 4 + 2] = static_cast<unsigned char>((raw >> 16) & 0xffu);
        bytes[word * 4 + 3] = static_cast<unsigned char>((raw >> 24) & 0xffu);
    }
    char buf[64];
    std::snprintf(buf, sizeof(buf),
                  "%02x%02x:%02x%02x:%02x%02x:%02x%02x:%02x%02x:%02x%02x:%02x%02x:%02x%02x", bytes[0],
                  bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7], bytes[8], bytes[9],
                  bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15]);
    return buf;
}

bool is_blank(std::string_view s) {
    if (s.empty()) {
        return true;
    }
    for (char c : s) {
        if (c != ' ' && c != '\t' && c != '\r' && c != '\n') {
            return false;
        }
    }
    return true;
}

}  // namespace

std::string_view module_basename(std::string_view path) {
    const auto pos = path.find_last_of("/\\");
    if (pos == std::string_view::npos) {
        return path;
    }
    return path.substr(pos + 1);
}

ParseModuleResult parse_module_name(std::string_view text) {
    ParseModuleResult r;
    r.original = std::string(text);
    if (is_blank(text)) {
        r.error_code = "invalid_input";
        r.error_message = "模块名不能为空";
        return r;
    }
    const auto base = module_basename(text);
    if (is_blank(base)) {
        r.error_code = "invalid_input";
        r.error_message = "模块名不能为空";
        return r;
    }
    r.ok = true;
    r.basename = std::string(base);
    return r;
}

ParseServiceResult parse_service_name(std::string_view text) {
    ParseServiceResult r;
    if (is_blank(text)) {
        r.error_code = "invalid_input";
        r.error_message = "服务名不能为空";
        return r;
    }
    r.ok = true;
    r.name = std::string(text);
    return r;
}

namespace {

bool has_control_char(std::string_view text) {
    for (char ch : text) {
        const auto c = static_cast<unsigned char>(ch);
        if (c < 0x20 || c == 0x7F) {
            return true;
        }
    }
    return false;
}

bool is_other_unit_type(std::string_view type) {
    static constexpr std::string_view kTypes[] = {
        "socket", "device", "mount", "automount", "swap", "target", "path", "timer", "slice", "scope",
    };
    for (const auto item : kTypes) {
        if (type == item) {
            return true;
        }
    }
    return false;
}

SystemdUnitName reject_unit(std::string original, std::string message) {
    SystemdUnitName r;
    r.original = std::move(original);
    r.error_code = "invalid_input";
    r.error_message = std::move(message);
    return r;
}

bool parse_decimal_u32(std::string_view text, std::uint32_t& out) {
    if (!is_all_digits(text)) {
        return false;
    }
    const auto conv = std::from_chars(text.data(), text.data() + text.size(), out, 10);
    return conv.ec == std::errc{} && conv.ptr == text.data() + text.size();
}

}  // namespace

SystemdUnitName normalize_systemd_unit(std::string_view text) {
    SystemdUnitName r;
    r.original = std::string(text);
    if (is_blank(text)) {
        return reject_unit(r.original, "服务名不能为空");
    }
    if (text.find('/') != std::string_view::npos) {
        return reject_unit(r.original, "服务名不能包含 /");
    }
    if (has_control_char(text)) {
        return reject_unit(r.original, "服务名不能包含控制字符");
    }

    const auto dot = text.rfind('.');
    if (dot == std::string_view::npos) {
        r.ok = true;
        r.unit = r.original + ".service";
        return r;
    }
    const auto type = text.substr(dot + 1);
    if (type == "service") {
        if (dot == 0) {
            return reject_unit(r.original, "服务名不能为空");
        }
        r.ok = true;
        r.unit = r.original;
        return r;
    }
    if (is_other_unit_type(type)) {
        return reject_unit(r.original, "服务名必须是 service 单元");
    }
    r.ok = true;
    r.unit = r.original + ".service";
    return r;
}

SystemdShowResult parse_systemctl_show(std::string_view text) {
    SystemdShowResult result;
    bool has_load = false;
    bool has_active = false;
    bool has_sub = false;
    bool has_pid = false;
    std::string load;
    std::string active;
    std::string sub;
    std::uint32_t pid = 0;

    std::size_t i = 0;
    while (i < text.size()) {
        auto end = text.find('\n', i);
        if (end == std::string_view::npos) {
            end = text.size();
        }
        auto line = text.substr(i, end - i);
        i = end < text.size() ? end + 1 : text.size();
        if (!line.empty() && line.back() == '\r') {
            line.remove_suffix(1);
        }
        if (line.empty()) {
            continue;
        }
        const auto eq = line.find('=');
        if (eq == std::string_view::npos || eq == 0) {
            return result;
        }
        const auto key = line.substr(0, eq);
        const auto value = line.substr(eq + 1);
        if (key == "LoadState") {
            has_load = true;
            load = std::string(value);
        } else if (key == "ActiveState") {
            has_active = true;
            active = std::string(value);
        } else if (key == "SubState") {
            has_sub = true;
            sub = std::string(value);
        } else if (key == "MainPID") {
            if (!parse_decimal_u32(value, pid)) {
                return result;
            }
            has_pid = true;
        }
    }

    if (!has_load || !has_active || !has_sub || !has_pid || load.empty() || active.empty() || sub.empty()) {
        return result;
    }
    if (load == "not-found") {
        result.kind = SystemdShowKind::NotFound;
        return result;
    }
    if (active != "active" || pid == 0) {
        result.kind = SystemdShowKind::NotRunning;
        return result;
    }
    result.kind = SystemdShowKind::Success;
    result.pid = pid;
    return result;
}

SystemctlFailureKind classify_systemctl_stderr(std::string_view text) {
    if (text.find("Failed to connect to bus") != std::string_view::npos ||
        text.find("not been booted with systemd") != std::string_view::npos) {
        return SystemctlFailureKind::Unsupported;
    }
    if (text.find("Access denied") != std::string_view::npos ||
        text.find("Permission denied") != std::string_view::npos ||
        text.find("AccessDenied") != std::string_view::npos ||
        text.find("Interactive authentication required") != std::string_view::npos ||
        text.find("Authentication required") != std::string_view::npos) {
        return SystemctlFailureKind::Permission;
    }
    return SystemctlFailureKind::None;
}

ParsePidResult parse_pid(std::string_view text) {
    ParsePidResult r;
    if (!is_all_digits(text)) {
        r.error_code = "invalid_input";
        r.error_message = "PID 必须是 1–4294967295 的十进制整数";
        return r;
    }
    std::uint32_t value = 0;
    const auto conv = std::from_chars(text.data(), text.data() + text.size(), value, 10);
    if (conv.ec != std::errc{} || conv.ptr != text.data() + text.size()) {
        r.error_code = "invalid_input";
        r.error_message = "PID 必须是 1–4294967295 的十进制整数";
        return r;
    }
    if (value < 1) {
        r.error_code = "invalid_input";
        r.error_message = "PID 必须是 1–4294967295 的十进制整数";
        return r;
    }
    r.ok = true;
    r.pid = value;
    return r;
}

ParsePortResult parse_port(std::string_view text) {
    ParsePortResult r;
    if (!is_all_digits(text)) {
        r.error_code = "invalid_input";
        r.error_message = "端口必须是 1–65535 的十进制整数";
        return r;
    }
    unsigned int value = 0;
    const auto conv = std::from_chars(text.data(), text.data() + text.size(), value, 10);
    if (conv.ec != std::errc{} || conv.ptr != text.data() + text.size()) {
        r.error_code = "invalid_input";
        r.error_message = "端口必须是 1–65535 的十进制整数";
        return r;
    }
    if (value < 1 || value > 65535) {
        r.error_code = "invalid_input";
        r.error_message = "端口必须是 1–65535 的十进制整数";
        return r;
    }
    r.ok = true;
    r.port = static_cast<std::uint16_t>(value);
    return r;
}

std::optional<ProcTcpRow> parse_proc_net_tcp_line(std::string_view line, bool ipv6) {
    if (line.find("local_address") != std::string_view::npos) {
        return std::nullopt;
    }
    const auto tokens = split_ws(line);
    // sl local rem st tx:rx tr:tm retrnsmt uid timeout inode ...
    if (tokens.size() < 10) {
        return std::nullopt;
    }

    const auto local = tokens[1];
    const auto colon = local.rfind(':');
    if (colon == std::string_view::npos || colon == 0 || colon + 1 >= local.size()) {
        return std::nullopt;
    }
    const auto addr_hex = local.substr(0, colon);
    const auto port_hex = local.substr(colon + 1);

    unsigned int port_raw = 0;
    if (!parse_hex_u32(port_hex, port_raw) || port_raw > 65535) {
        return std::nullopt;
    }
    unsigned int state_raw = 0;
    if (!parse_hex_u32(tokens[3], state_raw)) {
        return std::nullopt;
    }
    unsigned long long inode = 0;
    if (!parse_dec_u64(tokens[9], inode)) {
        return std::nullopt;
    }

    const auto remote = tokens[2];
    const auto remote_colon = remote.rfind(':');
    if (remote_colon == std::string_view::npos || remote_colon == 0 || remote_colon + 1 >= remote.size()) {
        return std::nullopt;
    }
    const auto remote_addr_hex = remote.substr(0, remote_colon);
    const auto remote_port_hex = remote.substr(remote_colon + 1);
    unsigned int remote_port_raw = 0;
    if (!parse_hex_u32(remote_port_hex, remote_port_raw) || remote_port_raw > 65535) {
        return std::nullopt;
    }

    ProcTcpRow row;
    row.local_port = static_cast<std::uint16_t>(port_raw);
    row.remote_port = static_cast<std::uint16_t>(remote_port_raw);
    row.inode = inode;
    row.state = state_raw;
    row.listen = (state_raw == 0x0A);
    if (ipv6) {
        if (addr_hex.size() != 32) {
            return std::nullopt;
        }
        if (remote_addr_hex.size() != 32) {
            return std::nullopt;
        }
        row.family = "ipv6";
        row.address = ipv6_from_hex32(addr_hex);
        row.remote_address = ipv6_from_hex32(remote_addr_hex);
        if (row.address.empty() || row.remote_address.empty()) {
            return std::nullopt;
        }
    } else {
        if (addr_hex.size() != 8 || remote_addr_hex.size() != 8) {
            return std::nullopt;
        }
        unsigned int ip_raw = 0;
        unsigned int remote_ip_raw = 0;
        if (!parse_hex_u32(addr_hex, ip_raw) || !parse_hex_u32(remote_addr_hex, remote_ip_raw)) {
            return std::nullopt;
        }
        row.family = "ipv4";
        row.address = ipv4_from_le_hex(ip_raw);
        row.remote_address = ipv4_from_le_hex(remote_ip_raw);
    }
    return row;
}

namespace {

int cmp_scope(const std::optional<std::uint32_t>& a, const std::optional<std::uint32_t>& b) {
    if (!a && !b) {
        return 0;
    }
    if (!a) {
        return -1;
    }
    if (!b) {
        return 1;
    }
    if (*a < *b) {
        return -1;
    }
    if (*a > *b) {
        return 1;
    }
    return 0;
}

int cmp_endpoint(const Endpoint& a, const Endpoint& b) {
    if (a.address != b.address) {
        return a.address < b.address ? -1 : 1;
    }
    if (a.port != b.port) {
        return a.port < b.port ? -1 : 1;
    }
    return cmp_scope(a.scope_id, b.scope_id);
}

int cmp_optional_endpoint(const std::optional<Endpoint>& a, const std::optional<Endpoint>& b) {
    if (!a && !b) {
        return 0;
    }
    if (!a) {
        return -1;
    }
    if (!b) {
        return 1;
    }
    return cmp_endpoint(*a, *b);
}

int cmp_state(const std::optional<std::string>& a, const std::optional<std::string>& b) {
    if (!a && !b) {
        return 0;
    }
    if (!a) {
        return -1;
    }
    if (!b) {
        return 1;
    }
    if (*a == *b) {
        return 0;
    }
    return *a < *b ? -1 : 1;
}

int proto_rank(const std::string& proto) {
    if (proto == "tcp") {
        return 0;
    }
    if (proto == "udp") {
        return 1;
    }
    return 2;
}

int family_rank(const std::string& family) {
    if (family == "ipv4") {
        return 0;
    }
    if (family == "ipv6") {
        return 1;
    }
    return 2;
}

bool socket_less(const SocketRecord& a, const SocketRecord& b) {
    const int pr = proto_rank(a.proto) - proto_rank(b.proto);
    if (pr != 0) {
        return pr < 0;
    }
    if (a.proto != b.proto) {
        return a.proto < b.proto;
    }
    const int fr = family_rank(a.family) - family_rank(b.family);
    if (fr != 0) {
        return fr < 0;
    }
    if (a.family != b.family) {
        return a.family < b.family;
    }
    if (const int c = cmp_endpoint(a.local, b.local); c != 0) {
        return c < 0;
    }
    if (const int c = cmp_optional_endpoint(a.remote, b.remote); c != 0) {
        return c < 0;
    }
    return cmp_state(a.state, b.state) < 0;
}

bool socket_same(const SocketRecord& a, const SocketRecord& b) {
    return !socket_less(a, b) && !socket_less(b, a);
}

bool line_blank(std::string_view line) {
    return line.find_first_not_of(" \t\r") == std::string_view::npos;
}

}  // namespace

std::string tcp_state_name(TcpStatePlatform platform, unsigned raw) {
    if (platform == TcpStatePlatform::Windows) {
        switch (raw) {
        case 1:
            return "CLOSED";
        case 2:
            return "LISTEN";
        case 3:
            return "SYN_SENT";
        case 4:
            return "SYN_RECV";
        case 5:
            return "ESTABLISHED";
        case 6:
            return "FIN_WAIT_1";
        case 7:
            return "FIN_WAIT_2";
        case 8:
            return "CLOSE_WAIT";
        case 9:
            return "CLOSING";
        case 10:
            return "LAST_ACK";
        case 11:
            return "TIME_WAIT";
        case 12:
            return "DELETE_TCB";
        default:
            return "UNKNOWN_" + std::to_string(raw);
        }
    }
    switch (raw) {
    case 1:
        return "ESTABLISHED";
    case 2:
        return "SYN_SENT";
    case 3:
        return "SYN_RECV";
    case 4:
        return "FIN_WAIT_1";
    case 5:
        return "FIN_WAIT_2";
    case 6:
        return "TIME_WAIT";
    case 7:
        return "CLOSED";
    case 8:
        return "CLOSE_WAIT";
    case 9:
        return "LAST_ACK";
    case 10:
        return "LISTEN";
    case 11:
        return "CLOSING";
    case 12:
        return "NEW_SYN_RECV";
    default:
        return "UNKNOWN_" + std::to_string(raw);
    }
}

bool tcp_state_is_listen(TcpStatePlatform platform, unsigned raw) {
    return tcp_state_name(platform, raw) == "LISTEN";
}

SocketRecord socket_record_from_proc(const ProcTcpRow& row, bool udp) {
    SocketRecord rec;
    rec.proto = udp ? "udp" : "tcp";
    rec.family = row.family;
    rec.local.address = row.address;
    rec.local.port = row.local_port;
    if (udp) {
        return rec;
    }
    rec.state = tcp_state_name(TcpStatePlatform::Linux, row.state);
    if (tcp_state_is_listen(TcpStatePlatform::Linux, row.state)) {
        return rec;
    }
    Endpoint remote;
    remote.address = row.remote_address;
    remote.port = row.remote_port;
    rec.remote = std::move(remote);
    return rec;
}

std::string socket_table_path(std::uint32_t pid, std::string_view leaf) {
    return "/proc/" + std::to_string(pid) + "/net/" + std::string(leaf);
}

ProcTableDecision decide_proc_table(const ProcTableOpenInput& in) {
    if (in.open == ProcTableOpen::Opened) {
        return ProcTableDecision::Read;
    }
    if (!in.process_exists) {
        return ProcTableDecision::NotFound;
    }
    if (in.open == ProcTableOpen::Denied) {
        return ProcTableDecision::Permission;
    }
    if (in.open == ProcTableOpen::NoEntry && in.ipv6 && in.net_dir_exists) {
        return ProcTableDecision::EmptyUnsupported;
    }
    return ProcTableDecision::IoError;
}

ProcTableParseResult parse_proc_net_table(std::istream& in, bool ipv6) {
    ProcTableParseResult result;
    std::string line;
    while (std::getline(in, line)) {
        if (line_blank(line) || line.find("local_address") != std::string::npos) {
            continue;
        }
        auto parsed = parse_proc_net_tcp_line(line, ipv6);
        if (!parsed) {
            result.io_error = true;
            result.rows.clear();
            return result;
        }
        result.rows.push_back(std::move(*parsed));
    }
    if (in.bad()) {
        result.io_error = true;
        result.rows.clear();
        return result;
    }
    result.ok = true;
    return result;
}

LoadedTable finish_table_read(ProcTableParseResult parsed, bool stream_bad) {
    LoadedTable loaded;
    if (stream_bad || parsed.io_error || !parsed.ok) {
        loaded.decision = ProcTableDecision::IoError;
        return loaded;
    }
    loaded.decision = ProcTableDecision::Read;
    loaded.rows = std::move(parsed.rows);
    return loaded;
}

FdDecision decide_fd_observation(const FdObservationInput& in) {
    switch (in.observation) {
    case FdObservation::Opened:
        return FdDecision::Continue;
    case FdObservation::EntryGone:
        return FdDecision::SkipEntry;
    case FdObservation::DirDenied:
    case FdObservation::EntryDenied:
        return FdDecision::Permission;
    case FdObservation::DirGone:
    case FdObservation::DirOther:
    case FdObservation::ReaddirError:
    case FdObservation::EntryOther:
        if (!in.process_exists && (in.observation == FdObservation::DirGone ||
                                   in.observation == FdObservation::DirOther ||
                                   in.observation == FdObservation::ReaddirError)) {
            return FdDecision::NotFound;
        }
        return FdDecision::IoError;
    }
    return FdDecision::IoError;
}

std::string format_socket_endpoint(const Endpoint& ep, bool ipv6) {
    const std::string port = std::to_string(ep.port);
    if (!ipv6) {
        return ep.address + ":" + port;
    }
    std::string body = ep.address;
    if (ep.scope_id && *ep.scope_id != 0) {
        body.push_back('%');
        body += std::to_string(*ep.scope_id);
    }
    return "[" + body + "]:" + port;
}

void sort_and_unique(std::vector<ListenerRecord>& listeners) {
    std::sort(listeners.begin(), listeners.end(), [](const ListenerRecord& a, const ListenerRecord& b) {
        if (a.pid != b.pid) {
            return a.pid < b.pid;
        }
        if (a.family != b.family) {
            return a.family < b.family;
        }
        return a.address < b.address;
    });
    listeners.erase(std::unique(listeners.begin(), listeners.end(),
                                [](const ListenerRecord& a, const ListenerRecord& b) {
                                    return a.pid == b.pid && a.family == b.family && a.address == b.address;
                                }),
                    listeners.end());
}

void sort_and_unique_holders(std::vector<HolderRecord>& holders) {
    std::sort(holders.begin(), holders.end(), [](const HolderRecord& a, const HolderRecord& b) {
        if (a.pid != b.pid) {
            return a.pid < b.pid;
        }
        return a.name < b.name;
    });
    holders.erase(std::unique(holders.begin(), holders.end(),
                              [](const HolderRecord& a, const HolderRecord& b) { return a.pid == b.pid; }),
                  holders.end());
}

void sort_and_unique_pid_listeners(std::vector<PidListenerRecord>& listeners) {
    std::sort(listeners.begin(), listeners.end(), [](const PidListenerRecord& a, const PidListenerRecord& b) {
        if (a.port != b.port) {
            return a.port < b.port;
        }
        if (a.family != b.family) {
            return a.family < b.family;
        }
        return a.address < b.address;
    });
    listeners.erase(std::unique(listeners.begin(), listeners.end(),
                                [](const PidListenerRecord& a, const PidListenerRecord& b) {
                                    return a.port == b.port && a.family == b.family && a.address == b.address;
                                }),
                    listeners.end());
}

void sort_and_unique_udp_holders(std::vector<UdpHolderRecord>& holders) {
    std::sort(holders.begin(), holders.end(), [](const UdpHolderRecord& a, const UdpHolderRecord& b) {
        if (a.pid != b.pid) {
            return a.pid < b.pid;
        }
        if (a.family != b.family) {
            return a.family < b.family;
        }
        return a.address < b.address;
    });
    holders.erase(std::unique(holders.begin(), holders.end(),
                              [](const UdpHolderRecord& a, const UdpHolderRecord& b) {
                                  return a.pid == b.pid && a.family == b.family && a.address == b.address;
                              }),
                  holders.end());
}

void sort_and_unique_sockets(std::vector<SocketRecord>& sockets) {
    std::sort(sockets.begin(), sockets.end(), socket_less);
    sockets.erase(std::unique(sockets.begin(), sockets.end(), socket_same), sockets.end());
}

namespace {

bool starts_with(std::string_view text, std::string_view prefix) {
    return text.size() >= prefix.size() && text.substr(0, prefix.size()) == prefix;
}

}  // namespace

ProcFdTarget classify_proc_fd_target(std::string_view target) {
    ProcFdTarget out;
    if (starts_with(target, "socket:") || starts_with(target, "pipe:") ||
        starts_with(target, "anon_inode:")) {
        return out;
    }
    constexpr std::string_view kDeleted = " (deleted)";
    std::string_view path = target;
    if (path.size() >= kDeleted.size() && path.substr(path.size() - kDeleted.size()) == kDeleted) {
        path.remove_suffix(kDeleted.size());
        out.deleted = true;
    }
    if (path.empty() || path.front() != '/') {
        out.deleted = false;
        return out;
    }
    out.kind = ProcFdTargetKind::Keep;
    out.path.assign(path);
    return out;
}

std::string format_file_handle(std::uint64_t value) {
    char buf[32];
    std::snprintf(buf, sizeof(buf), "0x%llx", static_cast<unsigned long long>(value));
    return buf;
}

void sort_open_files(std::vector<OpenFileRecord>& files) {
    std::stable_sort(files.begin(), files.end(), [](const OpenFileRecord& a, const OpenFileRecord& b) {
        if (a.path != b.path) {
            return a.path < b.path;
        }
        if (a.fd && b.fd && *a.fd != *b.fd) {
            return *a.fd < *b.fd;
        }
        if (a.handle && b.handle && a.handle_value != b.handle_value) {
            return a.handle_value < b.handle_value;
        }
        return false;
    });
}

}  // namespace ownx::core
