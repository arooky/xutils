#include "match.hpp"

#include <algorithm>
#include <string>
#include <unordered_set>

namespace pidofx::core {
namespace {

std::string ascii_lower(std::string_view s) {
    std::string o(s);
    for (char& c : o) {
        if (c >= 'A' && c <= 'Z') {
            c = static_cast<char>(c - 'A' + 'a');
        }
    }
    return o;
}

std::string_view strip_exe_suffix(std::string_view s) {
    if (s.size() >= 4) {
        const auto tail = s.substr(s.size() - 4);
        if (ascii_lower(tail) == ".exe") {
            return s.substr(0, s.size() - 4);
        }
    }
    return s;
}

}  // namespace

bool name_matches(std::string_view process_name, std::string_view query, bool windows_names) {
    if (windows_names) {
        return ascii_lower(strip_exe_suffix(process_name)) == ascii_lower(strip_exe_suffix(query));
    }
    return process_name == query;
}

std::vector<ProcessRecord> select_matches(const std::vector<ProcessRecord>& records,
                                          const std::vector<std::string>& queries, bool windows_names) {
    std::vector<ProcessRecord> out;
    std::unordered_set<std::uint32_t> seen;
    for (const auto& rec : records) {
        for (const auto& q : queries) {
            if (name_matches(rec.name, q, windows_names)) {
                if (seen.insert(rec.pid).second) {
                    out.push_back(rec);
                }
                break;
            }
        }
    }
    std::sort(out.begin(), out.end(), [](const ProcessRecord& a, const ProcessRecord& b) { return a.pid < b.pid; });
    return out;
}

}  // namespace pidofx::core
