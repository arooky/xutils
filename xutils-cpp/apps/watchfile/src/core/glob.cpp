#include "glob.hpp"

#include <cstdint>
#include <utility>

namespace watchfile::core {
namespace {

struct Rune {
    char32_t cp = 0;
    int size = 0;
};

Rune decode_rune(std::string_view s, std::size_t i) {
    if (i >= s.size()) {
        return {0, 0};
    }
    const auto c = static_cast<unsigned char>(s[i]);
    if (c < 0x80) {
        return {static_cast<char32_t>(c), 1};
    }
    if ((c & 0xE0) == 0xC0 && i + 1 < s.size()) {
        const auto c1 = static_cast<unsigned char>(s[i + 1]);
        if ((c1 & 0xC0) == 0x80) {
            return {static_cast<char32_t>(((c & 0x1F) << 6) | (c1 & 0x3F)), 2};
        }
    }
    if ((c & 0xF0) == 0xE0 && i + 2 < s.size()) {
        const auto c1 = static_cast<unsigned char>(s[i + 1]);
        const auto c2 = static_cast<unsigned char>(s[i + 2]);
        if ((c1 & 0xC0) == 0x80 && (c2 & 0xC0) == 0x80) {
            return {static_cast<char32_t>(((c & 0x0F) << 12) | ((c1 & 0x3F) << 6) | (c2 & 0x3F)), 3};
        }
    }
    if ((c & 0xF8) == 0xF0 && i + 3 < s.size()) {
        const auto c1 = static_cast<unsigned char>(s[i + 1]);
        const auto c2 = static_cast<unsigned char>(s[i + 2]);
        const auto c3 = static_cast<unsigned char>(s[i + 3]);
        if ((c1 & 0xC0) == 0x80 && (c2 & 0xC0) == 0x80 && (c3 & 0xC0) == 0x80) {
            return {static_cast<char32_t>(((c & 0x07) << 18) | ((c1 & 0x3F) << 12) | ((c2 & 0x3F) << 6) | (c3 & 0x3F)),
                    4};
        }
    }
    return {0xFFFD, 1};
}

struct ScanChunk {
    bool star = false;
    std::string_view chunk;
    std::string_view rest;
};

ScanChunk scan_chunk(std::string_view pattern) {
    bool star = false;
    while (!pattern.empty() && pattern.front() == '*') {
        pattern.remove_prefix(1);
        star = true;
    }
    bool inrange = false;
    std::size_t i = 0;
    for (; i < pattern.size(); ++i) {
        switch (pattern[i]) {
            case '\\':
                if (i + 1 < pattern.size()) {
                    ++i;
                }
                break;
            case '[':
                inrange = true;
                break;
            case ']':
                inrange = false;
                break;
            case '*':
                if (!inrange) {
                    return {star, pattern.substr(0, i), pattern.substr(i)};
                }
                break;
            default:
                break;
        }
    }
    return {star, pattern.substr(0, i), pattern.substr(i)};
}

struct Esc {
    char32_t cp = 0;
    std::string_view rest;
    bool bad = false;
};

Esc get_esc(std::string_view chunk) {
    if (chunk.empty() || chunk.front() == '-' || chunk.front() == ']') {
        return {0, chunk, true};
    }
    if (chunk.front() == '\\') {
        chunk.remove_prefix(1);
        if (chunk.empty()) {
            return {0, chunk, true};
        }
    }
    const auto r = decode_rune(chunk, 0);
    if (r.size <= 0 || (r.cp == 0xFFFD && r.size == 1)) {
        return {0, chunk, true};
    }
    chunk.remove_prefix(static_cast<std::size_t>(r.size));
    if (chunk.empty()) {
        return {0, chunk, true};
    }
    return {r.cp, chunk, false};
}

struct ChunkMatch {
    std::string_view rest;
    bool ok = false;
    bool bad = false;
};

ChunkMatch match_chunk(std::string_view chunk, std::string_view s) {
    bool failed = false;
    while (!chunk.empty()) {
        if (!failed && s.empty()) {
            failed = true;
        }
        switch (chunk.front()) {
            case '[': {
                char32_t r = 0;
                if (!failed) {
                    const auto d = decode_rune(s, 0);
                    r = d.cp;
                    s.remove_prefix(static_cast<std::size_t>(d.size));
                }
                chunk.remove_prefix(1);
                bool negated = false;
                if (!chunk.empty() && chunk.front() == '^') {
                    negated = true;
                    chunk.remove_prefix(1);
                }
                bool match = false;
                int nrange = 0;
                for (;;) {
                    if (!chunk.empty() && chunk.front() == ']' && nrange > 0) {
                        chunk.remove_prefix(1);
                        break;
                    }
                    const auto lo = get_esc(chunk);
                    if (lo.bad) {
                        return {{}, false, true};
                    }
                    chunk = lo.rest;
                    char32_t hi = lo.cp;
                    if (!chunk.empty() && chunk.front() == '-') {
                        const auto hi_esc = get_esc(chunk.substr(1));
                        if (hi_esc.bad) {
                            return {{}, false, true};
                        }
                        hi = hi_esc.cp;
                        chunk = hi_esc.rest;
                    }
                    if (lo.cp <= r && r <= hi) {
                        match = true;
                    }
                    ++nrange;
                }
                if (match == negated) {
                    failed = true;
                }
                break;
            }
            case '?':
                if (!failed) {
                    if (s.front() == '/') {
                        failed = true;
                    } else {
                        const auto d = decode_rune(s, 0);
                        s.remove_prefix(static_cast<std::size_t>(d.size));
                    }
                }
                chunk.remove_prefix(1);
                break;
            case '\\':
                chunk.remove_prefix(1);
                if (chunk.empty()) {
                    return {{}, false, true};
                }
                [[fallthrough]];
            default:
                if (!failed) {
                    if (chunk.front() != s.front()) {
                        failed = true;
                    }
                    s.remove_prefix(1);
                }
                chunk.remove_prefix(1);
                break;
        }
    }
    if (failed) {
        return {{}, false, false};
    }
    return {s, true, false};
}

std::string_view basename_slash(std::string_view p) {
    const auto pos = p.find_last_of('/');
    if (pos == std::string_view::npos) {
        return p;
    }
    return p.substr(pos + 1);
}

bool matches_one(std::string_view pattern, std::string_view rel) {
    const auto m = path_match(pattern, rel);
    if (m.bad_pattern) {
        return false;
    }
    if (m.matched) {
        return true;
    }
    const auto name = basename_slash(rel);
    if (name == rel) {
        return false;
    }
    const auto n = path_match(pattern, name);
    return !n.bad_pattern && n.matched;
}

}  // namespace

std::string norm_sep(std::string_view s) {
    std::string out(s);
    for (char& c : out) {
        if (c == '\\') {
            c = '/';
        }
    }
    return out;
}

PathMatch path_match(std::string_view pattern, std::string_view name) {
    PathMatch out;
    for (;;) {
        if (pattern.empty()) {
            out.matched = name.empty();
            return out;
        }
        const auto sc = scan_chunk(pattern);
        pattern = sc.rest;
        if (sc.star && sc.chunk.empty()) {
            out.matched = name.find('/') == std::string_view::npos;
            return out;
        }
        const auto cm = match_chunk(sc.chunk, name);
        if (cm.bad) {
            out.bad_pattern = true;
            return out;
        }
        if (cm.ok && (cm.rest.empty() || !pattern.empty())) {
            name = cm.rest;
            continue;
        }
        if (sc.star) {
            bool found = false;
            for (std::size_t i = 0; i < name.size() && name[i] != '/'; ++i) {
                const auto star_cm = match_chunk(sc.chunk, name.substr(i + 1));
                if (star_cm.bad) {
                    out.bad_pattern = true;
                    return out;
                }
                if (star_cm.ok) {
                    if (pattern.empty() && !star_cm.rest.empty()) {
                        continue;
                    }
                    name = star_cm.rest;
                    found = true;
                    break;
                }
            }
            if (found) {
                continue;
            }
        }
        while (!pattern.empty()) {
            const auto rest = scan_chunk(pattern);
            pattern = rest.rest;
            const auto chk = match_chunk(rest.chunk, "");
            if (chk.bad) {
                out.bad_pattern = true;
                return out;
            }
        }
        out.matched = false;
        return out;
    }
}

std::string validate_exclude_pattern(std::string_view pattern) {
    if (pattern.empty()) {
        return "--exclude 模式不能为空";
    }
    const auto m = path_match(norm_sep(pattern), "");
    if (m.bad_pattern) {
        return "--exclude 模式语法无效";
    }
    return {};
}

bool event_excluded(std::string_view path, const std::optional<std::string>& old_path,
                    const std::vector<std::string>& patterns) {
    if (patterns.empty()) {
        return false;
    }
    const auto rel = norm_sep(path);
    for (const auto& p : patterns) {
        if (matches_one(norm_sep(p), rel)) {
            return true;
        }
    }
    if (old_path && !old_path->empty()) {
        const auto old_rel = norm_sep(*old_path);
        for (const auto& p : patterns) {
            if (matches_one(norm_sep(p), old_rel)) {
                return true;
            }
        }
    }
    return false;
}

}  // namespace watchfile::core
