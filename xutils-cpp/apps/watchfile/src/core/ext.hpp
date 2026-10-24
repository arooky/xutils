#pragma once

#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace watchfile::core {

// 空或非法返回错误文案；合法返回空串。不打开监视。
std::string validate_ext_token(std::string_view token);

// 校验后去掉至多一个前导点，按正文精确、大小写敏感去重，保留首次顺序。
// 任一非法则 normalized 不变并返回错误文案。
std::string normalize_extensions(const std::vector<std::string>& raw, std::vector<std::string>& normalized);

// basename 最后后缀。无点、前导点文件名（.env）、尾点 → 无后缀。不读取文件类型。
std::optional<std::string_view> basename_last_suffix(std::string_view path);

// 白名单为空则放行。renamed 任一侧后缀命中即放行。全平台大小写敏感。
// overflow / watch_gone 不应调用。
bool event_ext_allowed(std::string_view path, const std::optional<std::string>& old_path,
                       const std::vector<std::string>& extensions);

}  // namespace watchfile::core
