#pragma once

#ifndef ENCX_VERSION
#error "ENCX_VERSION 必须由 CMake 构建版本注入"
#endif

namespace encx {

inline constexpr const char* kToolName = "encx";
inline constexpr const char* kToolVersion = ENCX_VERSION;

}  // namespace encx
