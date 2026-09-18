#pragma once

#include <string_view>

namespace ownx::cli {

inline constexpr std::string_view kHelpDescription =
    "ownx — 查询谁在监听指定 TCP 端口，或谁占用指定文件。只读，不杀进程、不释放句柄。";

inline constexpr std::string_view kExampleIdle = "ownx 1";

inline constexpr std::string_view kExampleJson = "ownx --json 1";

inline constexpr std::string_view kExamplePort = "ownx port 1";

inline constexpr std::string_view kExampleFile = "ownx file __ownx_no_such_file__";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  ownx 1
  ownx --json 1
  ownx port 1
  ownx file __ownx_no_such_file__

注意：
  只列出 TCP LISTEN（不含已建立连接）。同一端口号同时查询 IPv4 与 IPv6。
  ownx port <port> 是 ownx <port> 的别名，JSON command 仍为 ownx。
  ownx file 查询谁占用该文件；不存在退出 4，无人占用退出 1（no_holder）。
  与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口。
  人类轨默认一行 pid<TAB>name；-q 只印 pid；端口查询 -v 再附 bind 地址。

退出码：
  0 成功（至少一个监听者或占用者）
  1 一般性失败 / 结果为否（无人听 / 无人占用）
  2 用法错误
  3 输入无效（非法端口、非目标平台）
  4 资源不存在（文件路径不存在）
  5 权限不足（无法读取 TCP 表或文件占用信息）
  124 超时（预留）
)";

}  // namespace ownx::cli
