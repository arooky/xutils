#include "content_diff.hpp"

#include "content_hash.hpp"
#include "fsx.hpp"
#include "glob.hpp"

#include <algorithm>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <system_error>
#include <utility>
#include <vector>

namespace watchfile::core {
namespace {

bool valid_utf8_text(std::string_view s) {
    std::size_t i = 0;
    while (i < s.size()) {
        const auto c = static_cast<unsigned char>(s[i]);
        if (c == 0) {
            return false;
        }
        std::size_t need = 0;
        if (c <= 0x7F) {
            need = 1;
        } else if ((c & 0xE0) == 0xC0) {
            if (c < 0xC2) {
                return false;
            }
            need = 2;
        } else if ((c & 0xF0) == 0xE0) {
            need = 3;
        } else if ((c & 0xF8) == 0xF0) {
            if (c > 0xF4) {
                return false;
            }
            need = 4;
        } else {
            return false;
        }
        if (i + need > s.size()) {
            return false;
        }
        for (std::size_t k = 1; k < need; ++k) {
            const auto cc = static_cast<unsigned char>(s[i + k]);
            if ((cc & 0xC0) != 0x80) {
                return false;
            }
        }
        if (need == 3) {
            const auto c1 = static_cast<unsigned char>(s[i + 1]);
            if (c == 0xE0 && c1 < 0xA0) {
                return false;
            }
            if (c == 0xED && c1 >= 0xA0) {
                return false;
            }
        }
        if (need == 4) {
            const auto c1 = static_cast<unsigned char>(s[i + 1]);
            if (c == 0xF0 && c1 < 0x90) {
                return false;
            }
            if (c == 0xF4 && c1 > 0x8F) {
                return false;
            }
        }
        i += need;
    }
    return true;
}

std::string utf8_prefix(std::string_view s, std::size_t max_bytes) {
    if (s.size() <= max_bytes) {
        return std::string(s);
    }
    std::size_t i = max_bytes;
    while (i > 0 && (static_cast<unsigned char>(s[i]) & 0xC0) == 0x80) {
        --i;
    }
    return std::string(s.substr(0, i));
}

std::string slash_path(std::string_view path) {
    std::string out(path);
    for (char& c : out) {
        if (c == '\\') {
            c = '/';
        }
    }
    return out;
}

std::vector<std::string_view> split_lines(std::string_view s) {
    std::vector<std::string_view> out;
    std::size_t i = 0;
    while (i < s.size()) {
        const auto j = s.find('\n', i);
        if (j == std::string_view::npos) {
            auto line = s.substr(i);
            if (!line.empty() && line.back() == '\r') {
                line.remove_suffix(1);
            }
            out.push_back(line);
            break;
        }
        auto line = s.substr(i, j - i);
        if (!line.empty() && line.back() == '\r') {
            line.remove_suffix(1);
        }
        out.push_back(line);
        i = j + 1;
    }
    return out;
}

enum class Op : std::uint8_t { Keep, Del, Add };

struct LineOp {
    Op op = Op::Keep;
    std::string_view line;
};

std::vector<LineOp> whole_replace(const std::vector<std::string_view>& a,
                                  const std::vector<std::string_view>& b) {
    std::vector<LineOp> ops;
    ops.reserve(a.size() + b.size());
    for (const auto& line : a) {
        ops.push_back({Op::Del, line});
    }
    for (const auto& line : b) {
        ops.push_back({Op::Add, line});
    }
    return ops;
}

std::vector<LineOp> line_edits(const std::vector<std::string_view>& a, const std::vector<std::string_view>& b) {
    const int n = static_cast<int>(a.size());
    const int m = static_cast<int>(b.size());
    if (n == 0 && m == 0) {
        return {};
    }
    if (n > 2000 || m > 2000 || static_cast<long long>(n) * static_cast<long long>(m) > 2'000'000) {
        return whole_replace(a, b);
    }

    std::vector<std::vector<int>> dp(static_cast<std::size_t>(n + 1), std::vector<int>(static_cast<std::size_t>(m + 1), 0));
    for (int i = 1; i <= n; ++i) {
        for (int j = 1; j <= m; ++j) {
            if (a[static_cast<std::size_t>(i - 1)] == b[static_cast<std::size_t>(j - 1)]) {
                dp[static_cast<std::size_t>(i)][static_cast<std::size_t>(j)] =
                    dp[static_cast<std::size_t>(i - 1)][static_cast<std::size_t>(j - 1)] + 1;
            } else {
                dp[static_cast<std::size_t>(i)][static_cast<std::size_t>(j)] = std::max(
                    dp[static_cast<std::size_t>(i - 1)][static_cast<std::size_t>(j)],
                    dp[static_cast<std::size_t>(i)][static_cast<std::size_t>(j - 1)]);
            }
        }
    }

    std::vector<LineOp> ops;
    int i = n;
    int j = m;
    while (i > 0 && j > 0) {
        if (a[static_cast<std::size_t>(i - 1)] == b[static_cast<std::size_t>(j - 1)]) {
            ops.push_back({Op::Keep, a[static_cast<std::size_t>(i - 1)]});
            --i;
            --j;
        } else if (dp[static_cast<std::size_t>(i - 1)][static_cast<std::size_t>(j)] >
                   dp[static_cast<std::size_t>(i)][static_cast<std::size_t>(j - 1)]) {
            ops.push_back({Op::Del, a[static_cast<std::size_t>(i - 1)]});
            --i;
        } else {
            ops.push_back({Op::Add, b[static_cast<std::size_t>(j - 1)]});
            --j;
        }
    }
    while (i > 0) {
        ops.push_back({Op::Del, a[static_cast<std::size_t>(i - 1)]});
        --i;
    }
    while (j > 0) {
        ops.push_back({Op::Add, b[static_cast<std::size_t>(j - 1)]});
        --j;
    }
    std::reverse(ops.begin(), ops.end());
    return ops;
}

void append_line(std::string& out, char prefix, std::string_view line) {
    out.push_back(prefix);
    out.append(line.data(), line.size());
    out.push_back('\n');
}

std::string format_unified(const std::vector<LineOp>& ops, std::string_view path) {
    if (ops.empty()) {
        return {};
    }
    bool any_change = false;
    for (const auto& op : ops) {
        if (op.op != Op::Keep) {
            any_change = true;
            break;
        }
    }
    if (!any_change) {
        return {};
    }

    const auto rel = slash_path(path);
    std::string out;
    out += "--- a/";
    out += rel;
    out += "\n+++ b/";
    out += rel;
    out += '\n';

    constexpr int ctx = 3;
    const int n = static_cast<int>(ops.size());
    int i = 0;
    int old_line = 1;
    int new_line = 1;
    while (i < n) {
        while (i < n && ops[static_cast<std::size_t>(i)].op == Op::Keep) {
            ++old_line;
            ++new_line;
            ++i;
        }
        if (i >= n) {
            break;
        }
        const int start = i;
        int keep_before = 0;
        while (keep_before < ctx && start - keep_before - 1 >= 0 &&
               ops[static_cast<std::size_t>(start - keep_before - 1)].op == Op::Keep) {
            ++keep_before;
        }
        int end = i;
        int trailing_keep = 0;
        while (end < n) {
            if (ops[static_cast<std::size_t>(end)].op == Op::Keep) {
                ++trailing_keep;
                if (trailing_keep > ctx * 2) {
                    break;
                }
            } else {
                trailing_keep = 0;
            }
            ++end;
        }
        const int keep_after = std::min(trailing_keep, ctx);
        if (trailing_keep > ctx * 2) {
            end -= (trailing_keep - keep_after);
        }

        const int hunk_start = start - keep_before;
        const int hunk_end = end;
        int old_count = 0;
        int new_count = 0;
        for (int k = hunk_start; k < hunk_end; ++k) {
            switch (ops[static_cast<std::size_t>(k)].op) {
                case Op::Keep:
                    ++old_count;
                    ++new_count;
                    break;
                case Op::Del:
                    ++old_count;
                    break;
                case Op::Add:
                    ++new_count;
                    break;
            }
        }
        old_line -= keep_before;
        new_line -= keep_before;
        const int old_start = old_line;
        const int new_start = new_line;
        out += "@@ -";
        out += std::to_string(old_count == 0 ? std::max(0, old_start - 1) : old_start);
        out += ',';
        out += std::to_string(old_count);
        out += " +";
        out += std::to_string(new_count == 0 ? std::max(0, new_start - 1) : new_start);
        out += ',';
        out += std::to_string(new_count);
        out += " @@\n";
        for (int k = hunk_start; k < hunk_end; ++k) {
            const auto& op = ops[static_cast<std::size_t>(k)];
            if (op.op == Op::Keep) {
                append_line(out, ' ', op.line);
                ++old_line;
                ++new_line;
            } else if (op.op == Op::Del) {
                append_line(out, '-', op.line);
                ++old_line;
            } else {
                append_line(out, '+', op.line);
                ++new_line;
            }
        }
        i = hunk_end;
    }
    return out;
}

std::string rel_key(const std::filesystem::path& watch_dir, const std::filesystem::path& full) {
    std::error_code ec;
    const auto rel = std::filesystem::relative(full, watch_dir, ec);
    if (ec || rel.empty() || rel == ".") {
        return path_to_utf8(full.filename());
    }
    return path_to_utf8(rel);
}

std::size_t charge(const std::string& key, const TextSnapshot& text) {
    return kDiffEntryCharge + key.size() + text->size();
}

}  // namespace

std::optional<std::string> read_utf8_text(const std::filesystem::path& native) {
    std::error_code ec;
    if (!std::filesystem::is_regular_file(native, ec) || ec) {
        return std::nullopt;
    }
    const auto sz = std::filesystem::file_size(native, ec);
    if (ec || sz > kDiffSourceLimit) {
        return std::nullopt;
    }

#ifdef _WIN32
    auto in = open_shared_binary_read(native);
#else
    std::ifstream in(native, std::ios::binary);
#endif
    if (!in) {
        return std::nullopt;
    }
    std::string buf;
    buf.resize(static_cast<std::size_t>(sz));
    if (sz > 0) {
#ifdef _WIN32
        if (std::fread(buf.data(), 1, buf.size(), in.get()) != buf.size() || std::ferror(in.get())) {
            return std::nullopt;
        }
#else
        in.read(buf.data(), static_cast<std::streamsize>(sz));
        if (!in || in.gcount() != static_cast<std::streamsize>(sz)) {
            return std::nullopt;
        }
#endif
    }
    if (!valid_utf8_text(buf)) {
        return std::nullopt;
    }
    return buf;
}

DiffText unified_diff(std::string_view old_text, std::string_view new_text, std::string_view path) {
    DiffText out;
    if (old_text == new_text) {
        return out;
    }
    const auto a = split_lines(old_text);
    const auto b = split_lines(new_text);
    const auto ops = line_edits(a, b);
    auto text = format_unified(ops, path);
    if (text.size() > kDiffOutputLimit) {
        out.text = utf8_prefix(text, kDiffOutputLimit);
        out.truncated = true;
    } else {
        out.text = std::move(text);
    }
    return out;
}

TextSnapshot DiffStore::remove(const std::string& path) {
    auto node = last_.extract(path);
    if (node.empty()) {
        return {};
    }
    used_ -= charge(node.key(), node.mapped());
    return std::move(node.mapped());
}

void DiffStore::remember(std::string path, TextSnapshot text, std::string* seed_cutoff) {
    const auto bytes = charge(path, text);
    if (recursive_) {
        // 启动时只保留按键排序能放下的最长前缀。首次落选的键界定后续候选，
        // 避免遍历顺序影响结果，也不为整棵树另建路径列表。
        while (bytes > budget_ - used_) {
            limited_ = true;
            if (last_.empty() || (seed_cutoff && path > last_.rbegin()->first)) {
                if (seed_cutoff) {
                    *seed_cutoff = path;
                }
                return;
            }
            const auto tail = std::prev(last_.end());
            if (seed_cutoff) {
                *seed_cutoff = tail->first;
            }
            used_ -= charge(tail->first, tail->second);
            last_.erase(tail);
        }
    }
    used_ += bytes;
    last_.emplace(std::move(path), std::move(text));
}

void DiffStore::seed(const WatchConfig& cfg) {
    last_.clear();
    used_ = 0;
    recursive_ = cfg.recursive && !cfg.filter_utf8;
    limited_ = false;
    std::error_code ec;
    std::string cutoff;
    const auto seed_file = [&](const std::filesystem::path& full) {
        auto key = rel_key(cfg.watch_dir, full);
        if (cfg.poll_interval) {
            key = norm_sep(key);
        }
        if (!cutoff.empty() && key >= cutoff) {
            return;
        }
        if (auto text = read_utf8_text(full)) {
            remove(key);
            remember(std::move(key), std::make_shared<const std::string>(std::move(*text)), &cutoff);
        }
    };
    if (cfg.filter_utf8) {
        const auto full = event_full_path(cfg.watch_dir, *cfg.filter_utf8);
        seed_file(full);
        return;
    }
    if (!std::filesystem::is_directory(cfg.watch_dir, ec) || ec) {
        return;
    }
    if (cfg.recursive) {
        std::filesystem::recursive_directory_iterator it(
            cfg.watch_dir, std::filesystem::directory_options::skip_permission_denied, ec);
        const std::filesystem::recursive_directory_iterator end;
        for (; !ec && it != end; it.increment(ec)) {
            if (ec) {
                break;
            }
            std::error_code sec;
            if (it->is_symlink(sec) && it->is_directory(sec)) {
                it.disable_recursion_pending();
                continue;
            }
            if (it->is_regular_file(sec) && !sec) {
                seed_file(it->path());
            }
        }
        return;
    }
    std::filesystem::directory_iterator it(cfg.watch_dir, ec);
    const std::filesystem::directory_iterator end;
    for (; !ec && it != end; it.increment(ec)) {
        if (ec) {
            break;
        }
        std::error_code sec;
        if (it->is_regular_file(sec) && !sec) {
            seed_file(it->path());
        }
    }
}

DiffObservation DiffStore::capture(const RawEvent& e, const std::filesystem::path& watch_dir) {
    const bool renamed = e.kind == EventKind::Renamed && e.old_path;
    auto before = remove(renamed ? *e.old_path : e.path);
    if (e.kind == EventKind::Deleted) {
        return {};
    }
    if (renamed) {
        remove(e.path);  // 覆盖已有目标时也退回目标的额度，不能拿其正文代替旧名。
    }
    auto text = read_utf8_text(event_full_path(watch_dir, e.path));
    if (!text) {
        return {};
    }
    auto after = std::make_shared<const std::string>(std::move(*text));
    const bool missing = limited_ && !before && e.kind != EventKind::Created;
    remember(e.path, after);
    if (!before) {
        return {{}, {}, missing};
    }
    return {std::move(before), std::move(after), false};
}

}  // namespace watchfile::core
