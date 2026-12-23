#pragma once

#include "encoding.hpp"

#include <cstddef>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace encx::core {

// 只缓存已拆出的路径和最多一条跨块记录。调用者须在 finish 成功后才能使用路径。
class PathList {
public:
    struct Error {
        const char* code;
        const char* message;
    };
    static constexpr std::size_t max_bytes = 16 * 1024 * 1024;
    static constexpr Error too_large{"invalid_path", "路径清单含 NUL 超过 16 MiB，请按完整记录拆批"};

    std::vector<std::string> paths;

    std::optional<Error> append(std::string_view block) {
        // 先检查限额内已经完整的记录，避免管道分块改变更早的错误。
        const bool overflow = block.size() > max_bytes - total_;
        if (overflow) block = block.substr(0, max_bytes - total_);
        total_ += block.size();
        while (!block.empty()) {
            if (paths.size() == 100000) {
                return Error{"invalid_path", "路径清单超过 100000 项，请按完整记录拆批"};
            }
            const auto end = block.find('\0');
            const auto part = block.substr(0, end);
            if (part.size() > 96 * 1024 - pending_.size()) {
                return Error{"invalid_path", "路径清单单项超过 96 KiB（不含 NUL）"};
            }
            if (end == std::string_view::npos) {
                pending_.append(part);
                break;
            }
            // 短记录直接从读块复制到最终路径。跨块时合并后再校验 UTF-8。
            if (!pending_.empty()) pending_.append(part);
            const std::string_view path = pending_.empty() ? part : std::string_view(pending_);
            if (!valid(path)) return bad_encoding;
            if (path.empty()) has_empty_ = true;
            paths.emplace_back(path);
            pending_.clear();
            block.remove_prefix(end + 1);
        }
        if (overflow) return too_large;
        return std::nullopt;
    }

    std::optional<Error> finish() const {
        if (!valid(pending_)) return bad_encoding;
        if (has_empty_ || !pending_.empty()) return malformed;
        return std::nullopt;
    }

private:
    static constexpr Error malformed{"invalid_path", "路径清单含空项或缺少末尾 NUL"};
    static constexpr Error bad_encoding{"invalid_encoding", "路径清单不是有效的 UTF-8"};

    static bool valid(std::string_view path) {
        return is_valid_utf8(std::as_bytes(std::span(path.data(), path.size())));
    }

    std::size_t total_ = 0;
    std::string pending_;
    bool has_empty_ = false;  // 保留整单编码错误先于空项的原有分类。
};

}  // namespace encx::core
