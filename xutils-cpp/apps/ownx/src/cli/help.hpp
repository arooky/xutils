#pragma once

#include <string_view>

namespace ownx::cli {

inline constexpr std::string_view kHelpDescription =
    "ownx — 查询谁在监听指定 TCP 端口、谁占用指定 UDP 端口、谁占用指定文件、哪些进程加载了指定模块、某进程正在 LISTEN 的 TCP 端口、某进程的 TCP/UDP 端点、某进程打开的文件和目录、某进程的文件映射，或某服务对应的进程。只读，不杀进程、不释放句柄、不停服务。";

inline constexpr std::string_view kExampleIdle = "ownx 1";

inline constexpr std::string_view kExampleJson = "ownx --json 1";

inline constexpr std::string_view kExamplePort = "ownx port 1";

inline constexpr std::string_view kExampleFile = "ownx file __ownx_no_such_file__";

inline constexpr std::string_view kExampleDll = "ownx dll __ownx_no_such_dll__.dll";

inline constexpr std::string_view kExampleDllJson = "ownx --json dll __ownx_no_such_dll__.dll";

inline constexpr std::string_view kExamplePid = "ownx pid 0";

inline constexpr std::string_view kExamplePidJson = "ownx --json pid 0";

inline constexpr std::string_view kExampleService = "ownx service __ownx_no_such_service__";

inline constexpr std::string_view kExampleServiceJson = "ownx --json service __ownx_no_such_service__";

inline constexpr std::string_view kExampleUdp = "ownx udp 1";

inline constexpr std::string_view kExampleUdpJson = "ownx --json udp 1";

inline constexpr std::string_view kExampleSocket = "ownx socket 0";

inline constexpr std::string_view kExampleSocketJson = "ownx --json socket 0";

inline constexpr std::string_view kExampleFiles = "ownx files 0";

inline constexpr std::string_view kExampleFilesJson = "ownx --json files 0";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  ownx 1
  ownx --json 1
  ownx port 1
  ownx file __ownx_no_such_file__
  ownx dll __ownx_no_such_dll__.dll
  ownx --json dll __ownx_no_such_dll__.dll
  ownx pid 0
  ownx --json pid 0
  ownx service __ownx_no_such_service__
  ownx --json service __ownx_no_such_service__
  ownx udp 1
  ownx --json udp 1
  ownx socket 0
  ownx --json socket 0
  ownx files 0
  ownx --json files 0
  ownx maps $PID          # PowerShell 当前进程
  ownx --json maps $$     # Linux shell 当前进程

注意：
  ownx maps <pid> 独立枚举文件映射，包括映像；原 fd/handle 已关闭仍可查询。Windows x64/Linux x64；macOS unsupported_platform。
  默认每区域 path<TAB>start_address-end_address<TAB>mapped_bytes，end 为开区间；按地址数值排序，不去重、不合并。
  mapped_bytes 是虚拟地址范围大小，不是 RSS、实际驻留页、文件大小或磁盘占用。不是原子快照。
  maps 的 -q 每区域只印路径；-v/-vv 只向 stderr 增加诊断，quiet 优先。新路径输出安全转义控制字符。
  maps 无符合条件的映射退出 1（no_mapping，保留 maps=[] 与身份）；其它错误 result=null。
  maps 缺参/未知选项/多余参数退出 2；非法 PID 退出 3；不存在/已退出 4；权限不足 5；其它读取/解析失败 1（io_error）。
  Linux maps 保留路径尾部空格与 proc 的字面 \012；它与原文件名的字面序列有歧义，尾部 (deleted) 也可能本来属于文件名。
  匿名、堆栈、共享内存伪名、管道、套接字不列入 maps。不读取内存内容、不 dump、不解除映射。
  ownx <port> / ownx port / ownx pid 只列出 TCP LISTEN（不含已建立连接）。同一端口号同时查询 IPv4 与 IPv6。
  ownx socket <pid> 列出该进程可见的 TCP/UDP 端点与 TCP 状态。UDP 不提供远端和状态。
  默认一行 proto<TAB>local<TAB>remote<TAB>state；-q 只印 proto<TAB>local；-v 再附 family。null 显示为 -。
  ownx port <port> 是 ownx <port> 的别名，JSON command 仍为 ownx。
  ownx udp <port> 列出占用该 UDP 端口的进程；无人占用退出 1（no_holder，不得为 no_listener）。
  ownx udp 只读本机表，禁止 UDP connect 探测（那是 portcheck --udp）。
  ownx file 查询谁占用该文件；不存在退出 4，无人占用退出 1（no_holder）。
  ownx dll 查询哪些进程加载了该模块（按文件名匹配）；无人加载退出 1（no_holder）。
  ownx pid 列出该进程正在 LISTEN 的 TCP 端口；PID 不在快照退出 4，零监听退出 1（no_listener）。
  ownx socket 列出该进程可见的 TCP/UDP 端点。没有端点退出 1（no_socket，保留空模型）。进程不存在退出 4。
  ownx file <path> 是谁占用这个路径；ownx files <pid> 是这个进程打开了哪些文件和目录。
  ownx files 只列绝对路径的文件和目录。socket / pipe / anon_inode 不列出（套接字用 ownx socket）。
  没有可列出的文件退出 1（no_file，保留空模型，不得为 no_holder）。进程不存在退出 4。权限不足退出 5，不返回部分结果。
  默认一行 path<TAB>kind；-q 只印 path；-v 再附 fd 或 handle。Linux 已删除文件的 JSON 带 deleted=true。
  必要读取被拒绝退出 5；其它读取或解析失败退出 1（io_error）。不得把部分失败当成空结果。
  非法 PID（含 0）退出 3（invalid_input）。Windows 模块名大小写不敏感，Linux 敏感。
  ownx service 查出该服务的主进程（Windows SCM，或 Linux systemd 的 MainPID）。只读，不启停、不写 cgroup。
  服务不存在退出 4；存在但未运行或没有主进程 PID 退出 1（not_running）。成功时只输出这一条 pid 与 name。
  Linux 接受 foo 或 foo.service。其它单元后缀、含 / 或控制字符退出 3（invalid_input）。result.service 保留原文。
  未检测到 systemd、systemctl 不可执行或总线不可用退出 3（unsupported_platform）。D-Bus 拒绝访问退出 5。
  其它服务查询失败退出 1（io_error），不得当成未运行。macOS 仍为 unsupported_platform。
  与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口 / 某进程在听哪些端口 / 某服务对应哪个进程。
  人类轨默认一行 pid<TAB>name；pid 查询默认 port<TAB>tcp；socket 查询默认 proto<TAB>local<TAB>remote<TAB>state；files 查询默认 path<TAB>kind。
  -q 只印 pid、端口号、socket 的 proto<TAB>local，或 files 的 path；-v 再附 bind 地址、family、fd 或 handle。

退出码：
  0 成功（至少一个监听者、UDP 占用者、占用者、加载者，该 PID 至少一条 TCP LISTEN，至少一条 socket 记录，至少一条打开的文件或目录，或该服务有主进程 PID）
  1 一般性失败 / 结果为否（无人听 / 无人占用 UDP / 无人占用 / 无人加载 / 该 PID 零监听 / 该 PID 无可见端点 / 该 PID 没有可列出的文件 / 服务未运行 / 服务查询失败 / socket 或 files 读取失败）
  2 用法错误
  3 输入无效（非法端口、空模块名、非法 PID、空服务名、非法 systemd 单元名、非目标平台、未检测到 systemd）
  4 资源不存在（文件路径不存在，PID 不在进程快照，或服务不存在）
  5 权限不足（无法读取 TCP/UDP 表、文件占用、进程模块、进程快照、套接字信息、该进程打开的文件、SCM 或 systemd D-Bus）
  124 超时（预留）
)";

}  // namespace ownx::cli
