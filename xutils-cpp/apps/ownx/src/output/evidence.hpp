#pragma once

#include "model.hpp"

#include <map>
#include <set>
#include <string_view>
#include <utility>

namespace ownx::output {

struct Basis {
    const char* source;
    const char* method;
    const char* limitation;
};

inline Basis attribution_basis(QueryKind kind, bool windows) {
    switch (kind) {
        case QueryKind::Port:
        case QueryKind::Udp:
        case QueryKind::Pid:
        case QueryKind::Socket:
            if (windows) {
                return {"ip_helper", "按 Windows 本机端点表中的 PID 关联进程",
                        "端点记录不能证明网络连通、端口独占或本次绑定失败的原因"};
            }
            return {"proc_net_fd", "将端点表中的套接字 inode 与可见进程的文件描述符匹配",
                    "受网络命名空间和可见描述符限制，不能证明连通、独占或本次绑定失败的原因"};
        case QueryKind::File:
            if (windows) {
                return {"restart_manager", "按 Restart Manager 列出的关联进程判断",
                        "关联进程不一定持锁，不能断定改写或删除失败的原因。请核对原操作的系统错误"};
            }
            return {"proc_fd", "按设备号和 inode 匹配可见进程的文件描述符",
                    "只剩映射时可能查不到。打开不等于持锁，不能断定改写或删除失败的原因。请核对原操作的系统错误"};
        case QueryKind::Dll:
            return {windows ? "process_modules" : "proc_exe_maps",
                    windows ? "按进程模块列表中的文件名匹配" : "按进程映像或文件映射的文件名匹配",
                    "同名文件的路径可能不同，无法证明模块代码正在执行"};
        case QueryKind::Files:
            return {windows ? "disk_handles" : "proc_fd",
                    windows ? "按目标进程磁盘句柄的最终路径列出文件和目录" : "按目标进程文件描述符的绝对路径列出文件和目录",
                    "打开不等于持锁。关闭句柄后仍可能有文件映射，可用 maps 核对"};
        case QueryKind::Maps:
            return {windows ? "virtual_query" : "proc_maps", "按目标进程的文件映射区域逐段计数",
                    "虚拟地址范围不能说明常驻内存量，也不能证明仍有打开的句柄或文件锁"};
        case QueryKind::Service:
            return {windows ? "scm" : "systemd", windows ? "依据 Windows 服务控制管理器报告的进程号" : "依据 systemd 报告的 MainPID",
                    "仅查询服务主进程，不能据此列出全部子进程或确认独占"};
    }
    return {nullptr, "", "查询类型未知"};
}

struct BindingOwners {
    std::set<std::uint32_t> confirmed_pids;
    std::size_t unresolved = 0;
};

// 一次端口查询只有一个端口号。按地址族、地址分组，不对系统给出的地址做二次解析。
struct EvidenceCounts {
    std::size_t matches = 0;
    std::set<std::uint32_t> confirmed_pids;
    std::size_t unresolved = 0;
    std::map<std::pair<std::string, std::string>, BindingOwners> bindings;
};

inline EvidenceCounts count_evidence(const QueryResult& r) {
    EvidenceCounts counts;
    const auto holders = [&](const auto& rows) {
        counts.matches = rows.size() + r.unattributed_records;
        counts.unresolved = r.unattributed_records;
        for (const auto& row : rows) {
            if (row.pid == 0) ++counts.unresolved;
            else counts.confirmed_pids.insert(row.pid);
        }
    };
    switch (r.kind) {
        case QueryKind::Port:
            holders(r.listeners);
            for (const auto& row : r.listeners) {
                auto& binding = counts.bindings[{row.family, row.address}];
                if (row.pid == 0) ++binding.unresolved;
                else binding.confirmed_pids.insert(row.pid);
            }
            break;
        case QueryKind::Udp: holders(r.udp_holders); break;
        case QueryKind::File:
        case QueryKind::Dll: holders(r.holders); break;
        case QueryKind::Pid: counts.matches = r.pid_listeners.size(); break;
        case QueryKind::Socket: counts.matches = r.sockets.size(); break;
        case QueryKind::Files: counts.matches = r.files.size(); break;
        case QueryKind::Maps: counts.matches = r.maps.size(); break;
        case QueryKind::Service: counts.matches = r.exit_code == 0 ? 1 : 0; break;
    }
    if (counts.matches && r.pid) counts.confirmed_pids.insert(r.pid);
    return counts;
}

inline const char* evidence_reason(std::string_view reason) {
    if (reason == "partial_read") return "部分信息未读全";
    if (reason == "permission_denied") return "读取权限不足";
    if (reason == "module_timeout") return "部分进程的模块枚举超时";
    if (reason == "owner_unknown") return "资源记录中有无法关联到非零 PID 的条目";
    if (reason == "invalid_input") return "输入无效，无法取得可用记录";
    if (reason == "not_found") return "未找到查询目标";
    if (reason == "unsupported_platform") return "当前平台或服务管理接口不可用";
    if (reason == "io_error") return "查询所需的信息读取失败";
    return "结论仅覆盖本次可见记录";
}

struct Evidence {
    Basis basis;
    std::optional<EvidenceCounts> counts;
    std::string explanation;
};

inline Evidence explain_query(const QueryResult& report, std::string_view reason, bool has_records) {
    const bool windows = report.platform == "windows";
    if (!has_records || (!windows && report.platform != "linux")) {
        return {{nullptr, "", "无可用统计，不能据此排除资源占用"}, std::nullopt, evidence_reason(reason)};
    }
    const auto basis = attribution_basis(report.kind, windows);
    return {basis, count_evidence(report), std::string(basis.method) + "。" + evidence_reason(reason)};
}

}  // namespace ownx::output
