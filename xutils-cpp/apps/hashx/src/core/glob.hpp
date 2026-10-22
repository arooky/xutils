#pragma once

#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

// 把 '\' 归一为 '/'，对齐 emptyx/recentx 的 path.Match 跨平台语义。
std::string norm_sep(std::string_view s);

struct PathMatch {
    bool matched = false;
    bool bad_pattern = false;
};

// Go path.Match：'*'/'?' 不跨 '/'；'\\' 为转义；全平台大小写敏感。
PathMatch path_match(std::string_view pattern, std::string_view name);

// 空模式或非法 glob 返回错误文案；合法返回空串。
std::string validate_exclude_pattern(std::string_view pattern);

// 相对顶层路径（或裸文件名）命中任一 pattern 则为 true。空相对路径（扫描根）永不排除。
bool path_excluded(std::string_view rel, std::span<const std::string> patterns);

}  // namespace hashx::core
