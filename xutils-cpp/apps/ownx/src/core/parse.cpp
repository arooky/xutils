#include "parse.hpp"

#include <algorithm>
#include <charconv>
#include <cstdio>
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

    ProcTcpRow row;
    row.local_port = static_cast<std::uint16_t>(port_raw);
    row.inode = inode;
    row.listen = (state_raw == 0x0A);
    if (ipv6) {
        if (addr_hex.size() != 32) {
            return std::nullopt;
        }
        row.family = "ipv6";
        row.address = ipv6_from_hex32(addr_hex);
        if (row.address.empty()) {
            return std::nullopt;
        }
    } else {
        if (addr_hex.size() != 8) {
            return std::nullopt;
        }
        unsigned int ip_raw = 0;
        if (!parse_hex_u32(addr_hex, ip_raw)) {
            return std::nullopt;
        }
        row.family = "ipv4";
        row.address = ipv4_from_le_hex(ip_raw);
    }
    return row;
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

}  // namespace ownx::core
