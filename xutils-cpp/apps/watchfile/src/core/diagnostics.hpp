#pragma once
#include <atomic>
#include <cstdint>

namespace watchfile::core {
// 产品默认无观察者；测试 driver 链接同一 core/execute，不增加公开参数或环境开关。
using DiagnosticObserver = void (*)(const char*, std::int64_t, std::int64_t);
inline std::atomic<DiagnosticObserver> diagnostic_observer{nullptr};
inline void observe(const char* phase, std::int64_t code = 0, std::int64_t count = 0) {
    if (const auto observer = diagnostic_observer.load()) {
        observer(phase, code, count);
    }
}
}
