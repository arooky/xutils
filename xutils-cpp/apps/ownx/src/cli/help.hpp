#pragma once

#include <string_view>

namespace ownx::cli {

inline constexpr std::string_view kHelpDescription =
    "ownx — 查询谁在监听指定 TCP 端口。只读，不杀进程、不释放句柄。";

inline constexpr std::string_view kExampleIdle = "ownx 1";

inline constexpr std::string_view kExampleJson = "ownx --json 1";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  ownx 1
  ownx --json 1

注意：
  只列出 TCP LISTEN（不含已建立连接）。同一端口号同时查询 IPv4 与 IPv6。
  与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口。
  人类轨默认一行 pid<TAB>name；-q 只印 pid；-v 再附 bind 地址。

退出码：
  0 成功（至少一个监听者）
  1 一般性失败 / 结果为否（无人听）
  2 用法错误
  3 输入无效（非法端口、非目标平台）
  5 权限不足（无法读取 TCP 表）
  124 超时（预留）
)";

}  // namespace ownx::cli
