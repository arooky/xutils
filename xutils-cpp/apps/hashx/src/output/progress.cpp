#include "progress.hpp"

#include <algorithm>
#include <cstdio>
#include <iomanip>
#include <sstream>
#include <utility>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <sys/ioctl.h>
#include <unistd.h>
#endif

namespace hashx::output {

bool stderr_is_tty() {
#ifdef _WIN32
    DWORD mode = 0;
    return GetConsoleMode(GetStdHandle(STD_ERROR_HANDLE), &mode) != 0;
#else
    return isatty(STDERR_FILENO) == 1;
#endif
}

std::size_t stderr_columns() {
#ifdef _WIN32
    CONSOLE_SCREEN_BUFFER_INFO info{};
    if (GetConsoleScreenBufferInfo(GetStdHandle(STD_ERROR_HANDLE), &info)) {
        return static_cast<std::size_t>(info.srWindow.Right - info.srWindow.Left + 1);
    }
#else
    winsize size{};
    if (ioctl(STDERR_FILENO, TIOCGWINSZ, &size) == 0 && size.ws_col > 0) {
        return size.ws_col;
    }
#endif
    return 80;
}

ProgressDisplay::ProgressDisplay(std::ostream& err, bool tty, std::size_t columns, Now now)
    : err_(err), tty_(tty), columns_(columns), now_(std::move(now)) {}

ProgressDisplay::~ProgressDisplay() { clear(); }

void ProgressDisplay::enable(bool requested, bool quiet) {
    enabled_ = requested && tty_ && !quiet;
}

void ProgressDisplay::update(const core::ProgressEvent& event) {
    if (!enabled_) {
        return;
    }
    const auto now = now_();
    if (last_ && now - *last_ < std::chrono::milliseconds(100)) {
        return;
    }
    last_ = now;
    std::ostringstream text;
    if (event.total_bytes) {
        const auto percent = *event.total_bytes == 0 ? 100.0L
            : std::min(100.0L, 100.0L * event.bytes / *event.total_bytes);
        text << '[' << event.completed_files << '/' << event.total_files << "] "
             << event.bytes << '/' << *event.total_bytes << "B ("
             << std::fixed << std::setprecision(1) << percent << "%) ";
        for (unsigned char c : event.path) {
            if (c < 0x20 || c == 0x7f) {
                text << '?';
            } else {
                text << static_cast<char>(c);
            }
        }
    } else {
        text << event.bytes << 'B';
    }
    auto line = text.str();
    const auto limit = columns_ > 1 ? columns_ - 1 : 0;
    if (line.size() > limit) {
        auto end = limit;
        while (end > 0 && (static_cast<unsigned char>(line[end]) & 0xc0) == 0x80) {
            --end;
        }
        line.resize(end);
    }
    err_ << '\r';
    if (drawn_ > 0) {
        err_ << std::string(drawn_, ' ') << '\r';
    }
    err_ << line;
    drawn_ = line.size();
    err_.flush();
}

void ProgressDisplay::clear() {
    if (drawn_ > 0) {
        err_ << '\r' << std::string(drawn_, ' ') << '\r';
        err_.flush();
        drawn_ = 0;
    }
}

}  // namespace hashx::output
