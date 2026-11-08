#pragma once

#include <cstdint>
#include <iosfwd>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace ownx::core {

struct ListenerRecord {
    std::uint32_t pid = 0;
    std::string name;
    std::string address;
    std::string family;
};

struct HolderRecord {
    std::uint32_t pid = 0;
    std::string name;
};

struct PidListenerRecord {
    std::uint16_t port = 0;
    std::string proto = "tcp";
    std::string address;
    std::string family;
};

struct UdpHolderRecord {
    std::uint32_t pid = 0;
    std::string name;
    std::string proto = "udp";
    std::string address;
    std::string family;
};

// 端点。scope_id 无值表示 JSON null：IPv4 恒为 null；Linux procfs 未提供时为 null。
struct Endpoint {
    std::string address;
    std::uint16_t port = 0;
    std::optional<std::uint32_t> scope_id;
};

// 一条可见的 TCP/UDP 记录。UDP 的 remote 与 state 保持无值。TCP LISTEN 的 remote 无值。
struct SocketRecord {
    std::string proto;
    std::string family;
    Endpoint local;
    std::optional<Endpoint> remote;
    std::optional<std::string> state;
};

enum class TcpStatePlatform { Windows, Linux };

struct ParsePortResult {
    bool ok = false;
    std::uint16_t port = 0;
    std::string error_code;
    std::string error_message;
};

struct ParsePidResult {
    bool ok = false;
    std::uint32_t pid = 0;
    std::string error_code;
    std::string error_message;
};

struct ParseModuleResult {
    bool ok = false;
    std::string original;
    std::string basename;
    std::string error_code;
    std::string error_message;
};

struct ParseServiceResult {
    bool ok = false;
    std::string name;
    std::string error_code;
    std::string error_message;
};

struct ProcTcpRow {
    std::uint16_t local_port = 0;
    std::string address;
    std::string family;
    unsigned long long inode = 0;
    bool listen = false;
    std::uint16_t remote_port = 0;
    std::string remote_address;
    unsigned state = 0;
};

enum class ProcTableOpen { Opened, Denied, NoEntry, Other };

struct ProcTableOpenInput {
    ProcTableOpen open = ProcTableOpen::Opened;
    bool ipv6 = false;
    bool process_exists = true;
    bool net_dir_exists = true;
};

enum class ProcTableDecision { Read, EmptyUnsupported, NotFound, Permission, IoError };

enum class FdObservation {
    Opened,
    DirDenied,
    DirGone,
    DirOther,
    EntryGone,
    EntryDenied,
    EntryOther,
    ReaddirError
};

struct FdObservationInput {
    FdObservation observation = FdObservation::Opened;
    bool process_exists = true;
};

enum class FdDecision { Continue, SkipEntry, NotFound, Permission, IoError };

struct ProcTableParseResult {
    bool ok = false;
    bool io_error = false;
    std::vector<ProcTcpRow> rows;
};

struct LoadedTable {
    ProcTableDecision decision = ProcTableDecision::IoError;
    std::vector<ProcTcpRow> rows;
};

ParsePortResult parse_port(std::string_view text);

// 纯十进制，范围 1–4294967295。0 / 非数字 / 溢出 → invalid_input。纯函数，无 I/O。
ParsePidResult parse_pid(std::string_view text);

// 取路径最后一段（同时认 / 与 \）。纯函数，无 I/O。
std::string_view module_basename(std::string_view path);

// 空串/仅空白/去掉路径后文件名为空 → 非法。匹配用 basename。
ParseModuleResult parse_module_name(std::string_view text);

// 空串/仅空白 → 非法。原样保留服务名。纯函数，无 I/O。
// Windows 只使用本函数；systemd 后缀规则见 normalize_systemd_unit。
ParseServiceResult parse_service_name(std::string_view text);

// Linux systemd 单元名。foo 与 foo.service 规范为同一个 service 单元。
// 其它单元后缀、'/'、空、控制字符 → invalid_input。original 是用户原文。纯函数，无 I/O。
struct SystemdUnitName {
    bool ok = false;
    std::string original;
    std::string unit;
    std::string error_code;
    std::string error_message;
};

SystemdUnitName normalize_systemd_unit(std::string_view text);

enum class SystemdShowKind { Success, NotFound, NotRunning, IoError };

// 解析 systemctl show 的 key=value 文本并映射。
// LoadState=not-found 优先于未运行。ActiveState 不是 active 或 MainPID=0 → NotRunning。
// 缺 LoadState/ActiveState/SubState/MainPID、空值、非 key=value、MainPID 非法 → IoError。
// SubState 必须出现，但不参与成功/未运行分支。纯函数，无 I/O。
struct SystemdShowResult {
    SystemdShowKind kind = SystemdShowKind::IoError;
    std::uint32_t pid = 0;
};

SystemdShowResult parse_systemctl_show(std::string_view text);

enum class SystemctlFailureKind { None, Unsupported, Permission };

// 只看 systemctl 的英文 stderr。总线不可用优先于其中的 Permission denied。纯函数，无 I/O。
SystemctlFailureKind classify_systemctl_stderr(std::string_view text);

// 解析 /proc/net/tcp 或 tcp6 的数据行（跳过表头）。纯函数，无 I/O。
// 同时解析远端与原始状态值；调用方按平台状态表解释，不得混用。
std::optional<ProcTcpRow> parse_proc_net_tcp_line(std::string_view line, bool ipv6);

// 按平台官方数值表映射大写状态名。未知值为 UNKNOWN_<十进制>。
std::string tcp_state_name(TcpStatePlatform platform, unsigned raw);
bool tcp_state_is_listen(TcpStatePlatform platform, unsigned raw);

// 由 proc 行生成可见记录。UDP 不填远端与状态；TCP LISTEN 不填远端。scope 保持 null。
SocketRecord socket_record_from_proc(const ProcTcpRow& row, bool udp);

// 目标进程当前网络命名空间里的表路径，不是调用方的 /proc/net。
std::string socket_table_path(std::uint32_t pid, std::string_view leaf);

// 打开失败的分类。IPv6 表缺失只在进程仍在且 net 目录仍在时视为该协议不支持。
ProcTableDecision decide_proc_table(const ProcTableOpenInput& in);

// 流读完且解析成功才保留行。中途失败或异常数据行丢弃已读行。
ProcTableParseResult parse_proc_net_table(std::istream& in, bool ipv6);
LoadedTable finish_table_read(ProcTableParseResult parsed, bool stream_bad);

// fd 观察分类。单个 fd 消失可跳过；目录消失、拒绝和 readdir 失败不得变成空结果。
FdDecision decide_fd_observation(const FdObservationInput& in);

// IPv6 带方括号；非零 scope 才附加 %scope。无端点时由调用方显示 '-'。
std::string format_socket_endpoint(const Endpoint& ep, bool ipv6);

// 按 pid 升序、family（ipv4 先于 ipv6）、address 字典序；同 pid+family+address 去重。
void sort_and_unique(std::vector<ListenerRecord>& listeners);

// 按 pid 升序、name 字典序；同 pid 去重。
void sort_and_unique_holders(std::vector<HolderRecord>& holders);

// 按 port 升序、family（ipv4 先于 ipv6）、address 字典序；同 port+family+address 去重。
void sort_and_unique_pid_listeners(std::vector<PidListenerRecord>& listeners);

// 按 pid 升序、family（ipv4 先于 ipv6）、address 字典序；同 pid+family+address 去重。
void sort_and_unique_udp_holders(std::vector<UdpHolderRecord>& holders);

// tcp 先于 udp，ipv4 先于 ipv6；端点按地址 Ordinal、数值端口、scope（null 在前）；再按 state（null 在前）。
// 按这些可见字段去重。条数是输出记录数，不是内核 socket 对象数。
void sort_and_unique_sockets(std::vector<SocketRecord>& sockets);

// 一条打开的文件或目录。fd 只在 Linux 有值，handle 只在 Windows 有值。
// deleted 为真时 JSON 才输出该字段。handle_value 只用于排序，不进入 JSON。
struct OpenFileRecord {
    std::string path;
    std::string kind;
    std::optional<std::uint32_t> fd;
    std::optional<std::string> handle;
    std::uint64_t handle_value = 0;
    bool deleted = false;
};

enum class ProcFdTargetKind { Skip, Keep };

// readlink 文本分类。纯函数，无 I/O。socket:/pipe:/anon_inode: 丢弃。
// 末尾 " (deleted)" 去掉并标记 deleted；剩下必须以 / 开头。
struct ProcFdTarget {
    ProcFdTargetKind kind = ProcFdTargetKind::Skip;
    std::string path;
    bool deleted = false;
};

ProcFdTarget classify_proc_fd_target(std::string_view target);

// 小写 0x 十六进制，不补前导零。0 显示为 0x0。
std::string format_file_handle(std::uint64_t value);

// 先 path 字节序，再 fd 或 handle 的数值。同一路径的多个 fd/handle 都保留。
void sort_open_files(std::vector<OpenFileRecord>& files);

}  // namespace ownx::core
