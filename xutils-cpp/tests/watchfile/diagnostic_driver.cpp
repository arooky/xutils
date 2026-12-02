#include "cli/run.hpp"
#include "core/diagnostics.hpp"
#include <chrono>
#include <cstdio>

namespace {
void trace(const char* phase, std::int64_t code, std::int64_t count) {
    const auto stamp = std::chrono::duration_cast<std::chrono::microseconds>(
        std::chrono::steady_clock::now().time_since_epoch()).count();
    std::fprintf(stderr, "watchfile-test: %s code=%lld count=%lld us=%lld\n", phase,
                 static_cast<long long>(code), static_cast<long long>(count), static_cast<long long>(stamp));
    std::fflush(stderr);
}
}
int main(int argc, char** argv) {
    watchfile::core::diagnostic_observer.store(trace);
    return watchfile::cli::run(argc, argv);
}
