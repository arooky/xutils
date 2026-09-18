#include "show.hpp"

#include <unordered_set>

namespace proctree::core {
namespace {

std::string_view trim(std::string_view s) {
    while (!s.empty() && (s.front() == ' ' || s.front() == '\t')) {
        s.remove_prefix(1);
    }
    while (!s.empty() && (s.back() == ' ' || s.back() == '\t')) {
        s.remove_suffix(1);
    }
    return s;
}

}  // namespace

ParseShowResult parse_show(std::string_view spec) {
    ParseShowResult r;
    if (trim(spec).empty()) {
        r.error = "--show 至少需要一个列名";
        return r;
    }

    std::unordered_set<std::string> seen;
    std::size_t start = 0;
    while (start <= spec.size()) {
        const auto comma = spec.find(',', start);
        const auto token_raw =
            spec.substr(start, comma == std::string_view::npos ? spec.size() - start : comma - start);
        const auto token = trim(token_raw);
        if (token.empty()) {
            r.error = "--show 列名不能为空";
            r.columns.clear();
            return r;
        }
        ShowColumn col{};
        if (token == "path") {
            col = ShowColumn::Path;
        } else if (token == "memory") {
            col = ShowColumn::Memory;
        } else if (token == "user") {
            col = ShowColumn::User;
        } else {
            r.error = "非法 --show 列名：" + std::string(token);
            r.columns.clear();
            return r;
        }
        if (seen.insert(std::string(token)).second) {
            r.columns.push_back(col);
        }
        if (comma == std::string_view::npos) {
            break;
        }
        start = comma + 1;
    }

    if (r.columns.empty()) {
        r.error = "--show 至少需要一个列名";
        return r;
    }
    r.ok = true;
    return r;
}

}  // namespace proctree::core
