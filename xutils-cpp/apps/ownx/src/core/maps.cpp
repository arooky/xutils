#include "maps.hpp"

#include <algorithm>
#include <array>
#include <charconv>

namespace ownx::core {
namespace {
bool number(std::string_view token, int base, std::uint64_t& value) {
    if (token.empty()) return false;
    const auto [end, error] = std::from_chars(token.data(), token.data() + token.size(), value, base);
    return error == std::errc{} && end == token.data() + token.size();
}
}

bool parse_mapping_line(std::string_view line, MappingRecord& record, bool& keep) {
    keep = false;
    record = {};
    std::array<std::string_view, 5> fields;
    std::size_t pos = 0;
    for (auto& field : fields) {
        while (pos < line.size() && (line[pos] == ' ' || line[pos] == '\t')) ++pos;
        const auto begin = pos;
        while (pos < line.size() && line[pos] != ' ' && line[pos] != '\t') ++pos;
        if (begin == pos) return false;
        field = line.substr(begin, pos - begin);
    }
    const auto dash = fields[0].find('-');
    std::uint64_t ignored = 0;
    if (dash == std::string_view::npos || !number(fields[0].substr(0, dash), 16, record.start) ||
        !number(fields[0].substr(dash + 1), 16, record.end) || record.start >= record.end ||
        !number(fields[2], 16, ignored) || !number(fields[4], 10, ignored)) return false;
    const auto colon = fields[3].find(':');
    if (colon == std::string_view::npos || !number(fields[3].substr(0, colon), 16, ignored) ||
        !number(fields[3].substr(colon + 1), 16, ignored)) return false;
    const auto perms = fields[1];
    if (perms.size() != 4 || (perms[0] != 'r' && perms[0] != '-') ||
        (perms[1] != 'w' && perms[1] != '-') || (perms[2] != 'x' && perms[2] != '-') ||
        (perms[3] != 'p' && perms[3] != 's')) return false;
    while (pos < line.size() && (line[pos] == ' ' || line[pos] == '\t')) ++pos;
    if (pos == line.size() || line[pos] != '/') return true;
    auto path = line.substr(pos);
    constexpr std::string_view deleted = " (deleted)";
    if (path.ends_with(deleted)) {
        record.deleted = true;
        path.remove_suffix(deleted.size());
    }
    record.path = path;
    keep = true;
    return true;
}

MapsData read_mapping_stream(std::istream& input) {
    MapsData result;
    std::string line;
    while (std::getline(input, line)) {
        MappingRecord record;
        bool keep = false;
        if (!parse_mapping_line(line, record, keep)) {
            result.status = MapsStatus::IoError;
            result.maps.clear();
            return result;
        }
        if (keep) result.maps.push_back(std::move(record));
    }
    if (input.bad() || !input.eof()) {
        result.status = MapsStatus::IoError;
        result.maps.clear();
        return result;
    }
    sort_mappings(result.maps);
    return result;
}

void sort_mappings(std::vector<MappingRecord>& maps) {
    std::stable_sort(maps.begin(), maps.end(), [](const auto& a, const auto& b) { return a.start < b.start; });
}

std::string mapping_address(std::uint64_t value) {
    std::array<char, 16> buf{};
    const auto [end, error] = std::to_chars(buf.data(), buf.data() + buf.size(), value, 16);
    (void)error;
    return "0x" + std::string(buf.data(), end);
}

std::string escape_mapping_text(std::string_view text) {
    std::string out;
    constexpr char hex[] = "0123456789abcdef";
    for (std::size_t i = 0; i < text.size(); ++i) {
        const auto c = static_cast<unsigned char>(text[i]);
        if (c == '\\') out += "\\\\";
        else if (c < 0x20 || c == 0x7f) {
            out += "\\x"; out += hex[c >> 4]; out += hex[c & 15];
        } else if (c == 0xc2 && i + 1 < text.size() &&
                   static_cast<unsigned char>(text[i + 1]) >= 0x80 &&
                   static_cast<unsigned char>(text[i + 1]) <= 0x9f) {
            const auto next = static_cast<unsigned char>(text[++i]);
            out += "\\u00"; out += hex[next >> 4]; out += hex[next & 15];
        } else if (c == 0xe2 && i + 2 < text.size() &&
                   static_cast<unsigned char>(text[i + 1]) == 0x80 &&
                   (static_cast<unsigned char>(text[i + 2]) == 0xa8 ||
                    static_cast<unsigned char>(text[i + 2]) == 0xa9)) {
            out += static_cast<unsigned char>(text[i + 2]) == 0xa8 ? "\\u2028" : "\\u2029";
            i += 2;
        } else out += static_cast<char>(c);
    }
    return out;
}
}  // namespace ownx::core
