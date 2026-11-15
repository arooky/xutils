#pragma once

#include "core/progress.hpp"

#include <chrono>
#include <functional>
#include <ostream>
#include <string>

namespace hashx::output {

bool stderr_is_tty();
std::size_t stderr_columns();

class ProgressDisplay {
public:
    using Clock = std::chrono::steady_clock;
    using Now = std::function<Clock::time_point()>;
    ProgressDisplay(std::ostream& err, bool tty, std::size_t columns = 80,
                    Now now = [] { return Clock::now(); });
    ~ProgressDisplay();
    void enable(bool requested, bool quiet);
    void update(const core::ProgressEvent& event);
    void clear();

private:
    std::ostream& err_;
    bool tty_;
    bool enabled_ = false;
    std::size_t columns_;
    std::size_t drawn_ = 0;
    Now now_;
    std::optional<Clock::time_point> last_;
};

}  // namespace hashx::output
