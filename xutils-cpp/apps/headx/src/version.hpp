#pragma once

#ifndef HEADX_VERSION
#error "HEADX_VERSION 必须由 headx 的 CMake 配置提供"
#endif

namespace headx {

inline constexpr const char* kToolName = "headx";
inline constexpr const char* kToolVersion = HEADX_VERSION;

}  // namespace headx
