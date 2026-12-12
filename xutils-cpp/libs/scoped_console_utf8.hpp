#pragma once

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

namespace xutils {

// 控制台代码页属于整个控制台。只为实际连接的流切换，刷新完成后再恢复。
// 外部已改成其他代码页时不覆盖。进程被强制结束时无法保证析构。
class ScopedConsoleUtf8 final {
public:
    ScopedConsoleUtf8() noexcept {
#ifdef _WIN32
        if (is_console(STD_INPUT_HANDLE)) {
            const UINT cp = GetConsoleCP();
            if (cp && cp != CP_UTF8 && SetConsoleCP(CP_UTF8)) {
                input_ = cp;
            }
        }
        if (is_console(STD_OUTPUT_HANDLE) || is_console(STD_ERROR_HANDLE)) {
            const UINT cp = GetConsoleOutputCP();
            if (cp && cp != CP_UTF8 && SetConsoleOutputCP(CP_UTF8)) {
                output_ = cp;
            }
        }
#endif
    }

    ScopedConsoleUtf8(const ScopedConsoleUtf8&) = delete;
    ScopedConsoleUtf8& operator=(const ScopedConsoleUtf8&) = delete;

    ~ScopedConsoleUtf8() noexcept {
#ifdef _WIN32
        if (output_ && GetConsoleOutputCP() == CP_UTF8) {
            SetConsoleOutputCP(output_);
        }
        if (input_ && GetConsoleCP() == CP_UTF8) {
            SetConsoleCP(input_);
        }
#endif
    }

private:
#ifdef _WIN32
    static bool is_console(DWORD stream) noexcept {
        DWORD mode = 0;
        return GetConsoleMode(GetStdHandle(stream), &mode) != FALSE;
    }

    UINT input_ = 0;
    UINT output_ = 0;
#endif
};

}  // namespace xutils
