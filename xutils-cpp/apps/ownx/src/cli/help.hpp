#pragma once

#include <string_view>

namespace ownx::cli {

inline constexpr std::string_view kHelpDescription = R"(查出本机哪个进程在监听 TCP 端口。只读，不会停止服务。
示例（假设服务监听 8080，请换成要查的端口）
  ownx 8080
  ownx --json 8080
默认显示 PID 和进程名。-v 看地址，--explain 按地址核对持有者和限制。未见监听返回 1，监听不保证连通。
TCP 查询的 -q 只列已确认的 PID，每个一次。无法归属的行显示“未确认”，JSON 中 pid 为 null。)";

inline constexpr std::string_view kHelpFooter = R"(ownx <port> 等同于 ownx port <port>，只查 TCP LISTEN。详情见 ownx <子命令> --help。
PowerShell 示例（创建本机临时 TCP 监听，查询后自动停止）
  $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
  $listener.Start()
  try {
    ownx $listener.LocalEndpoint.Port
    ownx --json pid $PID
    ownx --diagnostics --json port $listener.LocalEndpoint.Port
    ownx --explain --json port $listener.LocalEndpoint.Port
  } finally { $listener.Stop() }

Linux / POSIX shell 示例（当前进程用 $$，PowerShell 用 $PID）
  ownx maps $$
  ownx --json maps $$

--explain 包含 --diagnostics，说明写入标准错误或 JSON 的 diagnostics.evidence。
生成补全脚本（仅打印，不安装）
  ownx --completion bash
  ownx --completion zsh
  ownx --completion pwsh
退出码：0 成功；1 结果为否或一般失败；2 用法错误；3 输入无效/平台不支持；
        4 资源不存在；5 权限不足；124 超时（预留）。
)";

inline constexpr std::string_view kPortHelp = R"(
只查 TCP LISTEN，不含已建立连接；同一端口同时查询 IPv4/IPv6。
ownx port <port> 是 ownx <port> 的别名，JSON command 仍为 ownx。
默认逐条显示 PID 和进程名，-v 附绑定地址。-q 按首次出现顺序列出已确认的 PID，每个一次。
--explain 在标准错误按地址列出已确认的 PID 和未归属记录数。JSON 见 diagnostics.evidence.bindings。
监听记录不能证明独占或本次绑定失败的原因。请核对报错中的地址、地址族和端口。
部分监听无法归属时显示“未确认”，JSON 中 pid 为 null。全部无法归属返回 5，未见监听返回 1。
示例（先按根帮助在 PowerShell 中启动 $listener，查询后 Stop）：
  ownx $listener.LocalEndpoint.Port
  ownx --json port $listener.LocalEndpoint.Port
)";

inline constexpr std::string_view kUdpHelp = R"(
只读本机 UDP 占用表，不发起连接；连通性探测请用 portcheck --udp。
默认 pid<TAB>name；-q 只印 PID；-v 附 bind 地址。无人占用：1/no_holder。
示例（PowerShell：自建临时 UDP 端点）：
  $udp = [System.Net.Sockets.UdpClient]::new(0)
  try {
    ownx udp $udp.Client.LocalEndPoint.Port
    ownx --json udp $udp.Client.LocalEndPoint.Port
  } finally { $udp.Dispose() }
)";

inline constexpr std::string_view kFileHelp = R"(
file <path> 查关联进程，files <pid> 查打开的文件和目录，maps <pid> 查文件映射。
--explain 说明依据。Windows 只列 Restart Manager 可见的关联进程。
打开或映射不等于持锁。改写或删除失败时，请核对原操作的系统错误。
默认 pid<TAB>name；-q 只印 PID。路径不存在返回 4，未发现持有者返回 1（no_holder）。
Linux 只检查可见的文件描述符。读取受限时仍列出已确认的持有者，
JSON 附加 visibility="limited"。未发现持有者不能排除其他占用。
示例（PowerShell：自建临时文件，保持打开后查询）：
  $path = [System.IO.Path]::GetTempFileName()
  $stream = [System.IO.File]::Open($path, 'Open', 'ReadWrite', 'ReadWrite')
  try {
    ownx file $path
    ownx --json file $path
  } finally { $stream.Dispose(); Remove-Item -LiteralPath $path }
示例（POSIX shell / Linux：只清理本例创建的文件）：
  path=$(mktemp); exec 9<>"$path"
  ownx file "$path"
  ownx --json file "$path"
  exec 9>&-; rm -- "$path"
)";

inline constexpr std::string_view kDllHelp = R"(
按模块文件名匹配加载进程；Windows 大小写不敏感，Linux 敏感。
默认 pid<TAB>name；-q 只印 PID。无人加载：1/no_holder。
示例（ownx 查询自身映像，无须修改其它进程）：
  ownx dll ownx.exe       # Windows
  ownx --json dll ownx    # Linux
)";

inline constexpr std::string_view kPidHelp = R"(
只列此 PID 正在 LISTEN 的 TCP 端口；全部端点请用 socket。
默认 port<TAB>tcp；-q 只印端口；-v 附地址。零监听：1/no_listener；进程不存在：4/not_found。
PID 必须为 1–4294967295 的十进制整数；非法 PID（含 0）：3/invalid_input。
示例（先按根帮助在 PowerShell 当前进程启动 $listener，查询后 Stop）：
  ownx pid $PID
  ownx --json pid $PID
)";

inline constexpr std::string_view kSocketHelp = R"(
列出进程可见 TCP/UDP 端点与 TCP 状态；UDP 没有远端和状态。
默认 proto<TAB>local<TAB>remote<TAB>state，null 显示为 -；-q 印 proto<TAB>local；-v 附 family。
没有端点：1/no_socket（保留空模型）；进程不存在：4/not_found；非法 PID：3/invalid_input。
示例（先按根帮助在 PowerShell 当前进程启动 $listener，查询后 Stop）：
  ownx socket $PID
  ownx --json socket $PID
)";

inline constexpr std::string_view kFilesHelp = R"(
files <pid> 列进程打开的文件和目录；file <path> 找此路径的持有者。
只列绝对路径，不列 socket/pipe/anon_inode；套接字用 socket，文件映射用 maps。
默认 path<TAB>kind；-q 印路径；-v 附 Linux fd 或 Windows handle。
没有文件：1/no_file（保留空模型）；进程不存在：4/not_found；权限不足：5，不返回部分结果。
Linux 已删除文件的 JSON 带 deleted=true；非法 PID（含 0）：3/invalid_input。
示例（PowerShell：自建临时文件并保持打开）：
  $path = [System.IO.Path]::GetTempFileName()
  $stream = [System.IO.File]::Open($path, 'Open', 'ReadWrite', 'ReadWrite')
  try {
    ownx files $PID
    ownx --json files $PID
  } finally { $stream.Dispose(); Remove-Item -LiteralPath $path }
示例（POSIX shell / Linux：只清理本例创建的文件）：
  path=$(mktemp); exec 9<>"$path"
  ownx files $$
  ownx --json files $$
  exec 9>&-; rm -- "$path"
)";

inline constexpr std::string_view kMapsHelp = R"(
独立枚举文件映射（含映像），原 fd/handle 已关闭仍可见。Windows x64/Linux x64；macOS unsupported_platform。
默认 path<TAB>start_address-end_address<TAB>mapped_bytes；end 为开区间，按地址数值排序，不去重、不合并。
mapped_bytes 是虚拟地址范围大小，不是 RSS、实际驻留页、文件大小或磁盘占用；不是原子快照。
-q 每区域只印路径；-v/-vv 只向 stderr 增加诊断，quiet 优先。路径安全转义控制字符。
无映射：1/no_mapping（保留 maps=[] 与身份）；其它错误 result=null。
缺参/未知选项/多余参数：2；非法 PID：3；不存在/已退出：4；权限不足：5；其它读取/解析失败：1/io_error。
Linux 保留路径尾部空格与 proc 的字面 \012；与原文件名的字面序列有歧义，尾部 (deleted) 也可能属于文件名。
匿名、堆栈、共享内存伪名、管道、套接字不列入。不读取内存内容、不 dump、不解除映射。
示例（当前进程映像；两种 shell 的 PID 写法不可互换）：
  ownx maps $PID          # PowerShell
  ownx --json maps $$     # POSIX shell / Linux
)";

inline constexpr std::string_view kServiceHelp = R"(
Windows SCM 或 Linux systemd MainPID；成功只输出一条 pid<TAB>name，-q 只印 PID。
只读，不启停、不写 cgroup、不展开 cgroup。服务不存在：4/not_found；未运行或无主进程：1/not_running。
Linux 接受 foo/foo.service；其它后缀、含 / 或控制字符：3/invalid_input；result.service 保留原文。
未检测到 systemd、systemctl 不可执行或总线不可用：3/unsupported_platform；D-Bus 拒绝访问：5。
其它查询失败：1/io_error，不伪装成未运行；macOS unsupported_platform。
示例（前提：指定服务已运行且当前用户可读；不会启动服务）：
  ownx service EventLog       # Windows
  ownx --json service ssh     # Linux systemd，若本机 SSH 服务名为 ssh
)";

}  // namespace ownx::cli
