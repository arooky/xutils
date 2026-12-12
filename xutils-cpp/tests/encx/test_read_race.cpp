// Linux 链接包装只在测试目标生效：在生产 open 调用前精确替换路径。
#include "core/fsx.hpp"
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <fstream>
#include <string>
#include <sys/stat.h>
#include <sys/wait.h>
#include <thread>
#include <unistd.h>
#include <signal.h>
#include <cstdarg>

static std::string target;
static bool swapped = false;
static void replace_before_open(const char* path) {
    if (!swapped && path == target) {
        swapped = true;
        if (::unlink(path) != 0 || ::mkfifo(path, 0600) != 0) _exit(90);
    }
}

// glibc 在强化构建中把含运行时标志的双参数 open 重写为 __open_2。
// 两个包装均实际调用对应原函数，保留原有的强化检查和文件描述符语义。
#if defined(__GLIBC__)
extern "C" int __real___open_2(const char*, int);
extern "C" int __wrap___open_2(const char* path, int flags) {
    replace_before_open(path);
    return __real___open_2(path, flags);
}
#endif

extern "C" int __real_open(const char*, int, ...);
extern "C" int __wrap_open(const char* path, int flags, ...) {
    mode_t mode = 0;
    if (flags & O_CREAT) {
        va_list args; va_start(args, flags); mode = static_cast<mode_t>(va_arg(args, int)); va_end(args);
    }
    replace_before_open(path);
    return __real_open(path, flags, mode);
}
int main() {
    char pattern[] = "/tmp/encx-read-race-XXXXXX";
    char* directory = ::mkdtemp(pattern);
    if (!directory) return 91;
    target = std::string(directory) + "/input";
    { std::ofstream file(target); file << "original"; }
    const pid_t child = ::fork();
    if (child == 0) {
        const auto result = encx::core::read_all_bytes(target);
        if (!swapped) _exit(93);
        _exit(!result.ok && result.error_code == "io_error" && result.exit_code == 1 ? 0 : 92);
    }
    int status = 0;
    bool done = false;
    if (child > 0) {
        for (int i = 0; i < 100; ++i) {
            if (::waitpid(child, &status, WNOHANG) == child) { done = true; break; }
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
        }
        if (!done) { ::kill(child, SIGKILL); ::waitpid(child, &status, 0); }
    }
    ::unlink(target.c_str());
    ::rmdir(directory);
    const bool passed = done && WIFEXITED(status) && WEXITSTATUS(status) == 0;
    if (done && WIFEXITED(status) && WEXITSTATUS(status) == 93)
        std::fputs("FAIL: no path replacement before the read call\n", stderr);
    std::puts(passed ? "PASS: regular-to-FIFO replacement rejected without blocking" : "FAIL: read blocked or failed to reject replaced FIFO");
    return passed ? 0 : 1;
}
