// 仅链接进检测构建的可执行文件。GCC 的组合运行库有时只向 stderr 写 UBSan 诊断。
#include <cstdio>
#include <cstdlib>
#include <unistd.h>

extern "C" void __ubsan_get_current_report_data(const char**, const char**, const char**,
                                                unsigned*, unsigned*, char**);

extern "C" void __ubsan_on_report() {
    const char* path = std::getenv("XUTILS_UBSAN_REPORT");
    if (!path) return;
    const char *kind, *message, *file;
    unsigned line, column;
    char* address;
    __ubsan_get_current_report_data(&kind, &message, &file, &line, &column, &address);
    if (auto* log = std::fopen(path, "a")) {
        std::fprintf(log, "pid=%ld %s:%u:%u [%s] %s\n", static_cast<long>(getpid()),
                     file, line, column, kind, message);
        std::fclose(log);
    }
}
