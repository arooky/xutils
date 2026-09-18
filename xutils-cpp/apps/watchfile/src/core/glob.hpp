#pragma once

#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace watchfile::core {

// 把 '\' 归一为 '/'，对齐 sizex/recentx 的 path.Match 跨平台语义。
std::string norm_sep(std::string_view s);

struct PathMatch {
    bool matched = false;
    bool bad_pattern = false;
};

// Go path.Match：'*'/'?' 不跨 '/'；'\\' 为转义；全平台大小写敏感。
PathMatch path_match(std::string_view pattern, std::string_view name);

// 空模式或非法 glob 返回错误文案；合法返回空串。
std::string validate_exclude_pattern(std::string_view pattern);

// 相对路径或裸文件名命中任一 pattern 则为 true。renamed 时 old_path 也参与。
bool event_excluded(std::string_view path, const std::optional<std::string>& old_path,
                    const std::vector<std::string>& patterns);

}  // namespace watchfile::core
