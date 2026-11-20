#pragma once

#ifndef HASHX_VERSION
#error "HASHX_VERSION must be provided by apps/hashx/CMakeLists.txt"
#endif

namespace hashx {

inline constexpr const char* kToolName = "hashx";
inline constexpr const char* kToolVersion = HASHX_VERSION;

}  // namespace hashx
