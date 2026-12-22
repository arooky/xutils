#pragma once

#include "parse.hpp"

#include <algorithm>
#include <cstdint>
#include <unordered_map>
#include <vector>

namespace ownx::core {

using SocketOwners = std::unordered_map<unsigned long long, std::vector<std::uint32_t>>;

// TCP 和 UDP 只需要端口表命中行的 inode。没有候选时不访问任何进程的 fd。
// 命中但无法确认持有者时保留空向量，仍按原规则输出 PID 0。
template <typename Scan>
SocketOwners socket_owners(const std::vector<ProcTcpRow>& rows, Scan scan) {
    SocketOwners owners;
    if (rows.empty()) return owners;
    for (const auto& row : rows) owners.try_emplace(row.inode);
    scan([&](unsigned long long inode, std::uint32_t pid) {
        const auto it = owners.find(inode);
        if (it == owners.end()) return;
        auto& pids = it->second;
        if (std::find(pids.begin(), pids.end(), pid) == pids.end()) {
            pids.push_back(pid);
        }
    });
    return owners;
}

}  // namespace ownx::core
