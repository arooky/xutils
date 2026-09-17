#pragma once

#include "parse.hpp"

#include <cstdint>
#include <string>
#include <vector>

namespace ownx::core {

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ListenerRecord> listeners;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

// 读本机 TCP 监听表（I/O）。listeners 仅为该 port 的 LISTEN 行。
Snapshot take_snapshot(std::uint16_t port);

}  // namespace ownx::core
