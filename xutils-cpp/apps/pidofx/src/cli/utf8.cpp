#pragma once

#include "options.hpp"

#ifdef _WIN32

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <shellapi.h>

#include <vector>

namespace pidofx::cli {

std::vector<std::string> utf8_command_line() {
    int argc = 0;
    LPWSTR* wargv = CommandLineToArgvW(GetCommandLineW(), &argc);
    std::vector<std::string> args;
    if (wargv == nullptr) {
        return args;
    }
    args.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        const int needed = WideCharToMultiByte(CP_UTF8, 0, wargv[i], -1, nullptr, 0, nullptr, nullptr);
        if (needed <= 1) {
            args.emplace_back();
            continue;
        }
        std::string utf8(static_cast<std::size_t>(needed - 1), '\0');
        WideCharToMultiByte(CP_UTF8, 0, wargv[i], -1, utf8.data(), needed, nullptr, nullptr);
        args.push_back(std::move(utf8));
    }
    LocalFree(wargv);
    return args;
}

}  // namespace pidofx::cli

#endif
