#include "ext.hpp"

namespace watchfile::core {
namespace {

bool is_ext_body_char(unsigned char c) {
    return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
}

std::string_view basename_view(std::string_view path) {
    const auto slash = path.find_last_of("/\\");
    if (slash == std::string_view::npos) {
        return path;
    }
    return path.substr(slash + 1);
}

bool suffix_listed(std::string_view path, const std::vector<std::string>& extensions) {
    const auto suffix = basename_last_suffix(path);
    if (!suffix) {
        return false;
    }
    for (const auto& ext : extensions) {
        if (*suffix == ext) {
            return true;
        }
    }
    return false;
}

}  // namespace

std::string validate_ext_token(std::string_view token) {
    if (token.empty()) {
        return "--ext 后缀不能为空";
    }
    std::string_view body = token;
    if (body.front() == '.') {
        body.remove_prefix(1);
    }
    if (body.empty()) {
        return "--ext 后缀无效";
    }
    for (const unsigned char c : body) {
        if (!is_ext_body_char(c)) {
            return "--ext 后缀无效";
        }
    }
    return {};
}

std::string normalize_extensions(const std::vector<std::string>& raw, std::vector<std::string>& normalized) {
    std::vector<std::string> out;
    out.reserve(raw.size());
    for (const auto& token : raw) {
        const auto err = validate_ext_token(token);
        if (!err.empty()) {
            return err;
        }
        std::string body = token;
        if (!body.empty() && body.front() == '.') {
            body.erase(body.begin());
        }
        bool seen = false;
        for (const auto& existing : out) {
            if (existing == body) {
                seen = true;
                break;
            }
        }
        if (!seen) {
            out.push_back(std::move(body));
        }
    }
    normalized = std::move(out);
    return {};
}

std::optional<std::string_view> basename_last_suffix(std::string_view path) {
    const auto base = basename_view(path);
    if (base.empty()) {
        return std::nullopt;
    }
    const auto dot = base.rfind('.');
    if (dot == std::string_view::npos || dot == 0 || dot + 1 == base.size()) {
        return std::nullopt;
    }
    return base.substr(dot + 1);
}

bool event_ext_allowed(std::string_view path, const std::optional<std::string>& old_path,
                       const std::vector<std::string>& extensions) {
    if (extensions.empty()) {
        return true;
    }
    if (suffix_listed(path, extensions)) {
        return true;
    }
    if (old_path && suffix_listed(*old_path, extensions)) {
        return true;
    }
    return false;
}

}  // namespace watchfile::core
