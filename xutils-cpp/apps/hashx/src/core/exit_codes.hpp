#pragma once

namespace hashx::core {

// 对齐 docs/conventions.md §2；本骨架实际用到 0 与 2。
inline constexpr int kExitOk = 0;
inline constexpr int kExitNo = 1;
inline constexpr int kExitUsage = 2;
inline constexpr int kExitInvalid = 3;
inline constexpr int kExitNotFound = 4;
inline constexpr int kExitPermission = 5;
inline constexpr int kExitTimeout = 124;

}  // namespace hashx::core
