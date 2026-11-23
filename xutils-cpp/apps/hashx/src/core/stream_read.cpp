#include "stream_read.hpp"

#include <array>
#include <exception>
#include <ios>
#include <iostream>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace hashx::core {
namespace {

class ExceptionMaskGuard {
public:
    explicit ExceptionMaskGuard(std::istream& in) : in_(in), old_(in.exceptions()) {
        in_.exceptions(std::ios_base::goodbit);
    }

    ~ExceptionMaskGuard() noexcept {
        // exceptions 会先恢复掩码，再因现存 eof/fail 状态抛出；保留状态和掩码，不能在析构时终止进程。
        try { in_.exceptions(old_); } catch (const std::ios_base::failure&) { }
    }

    ExceptionMaskGuard(const ExceptionMaskGuard&) = delete;
    ExceptionMaskGuard& operator=(const ExceptionMaskGuard&) = delete;

private:
    std::istream& in_;
    std::ios_base::iostate old_;
};

}  // namespace

StreamRead read_stream_fully(std::istream& in) {
    ExceptionMaskGuard guard(in);
    StreamRead failed;
    try {
        std::string acc;
        std::array<char, 8192> buf{};
        while (true) {
            in.read(buf.data(), static_cast<std::streamsize>(buf.size()));
            const auto n = in.gcount();
            if (n > 0) {
                acc.append(buf.data(), static_cast<std::size_t>(n));
            }
            if (in.bad()) {
                return failed;
            }
            if (in.eof()) {
                StreamRead ok;
                ok.ok = true;
                ok.bytes = std::move(acc);
                return ok;
            }
            if (in.fail() || n == 0) {
                return failed;
            }
        }
    } catch (const std::ios_base::failure&) {
        return failed;
    } catch (const std::exception&) {
        return failed;
    }
}

StreamRead read_stdin_fully() {
#ifdef _WIN32
    if (_setmode(_fileno(stdin), _O_BINARY) == -1) {
        return {};
    }
#endif
    return read_stream_fully(std::cin);
}

bool read_stream_records(std::istream& in, char delimiter,
                         const std::function<bool(std::string_view, bool)>& consume) {
    ExceptionMaskGuard guard(in);
    try {
        std::array<char, 8192> buffer{};
        std::string record;
        bool consuming = true;
        for (;;) {
            in.read(buffer.data(), static_cast<std::streamsize>(buffer.size()));
            if (in.bad()) return false;
            const auto count = in.gcount();
            if (consuming) for (std::streamsize i = 0; i < count; ++i) {
                if (buffer[static_cast<std::size_t>(i)] == delimiter) {
                    consuming = consume(record, true); record.clear();
                    if (!consuming) break;
                } else record += buffer[static_cast<std::size_t>(i)];
            }
            if (in.eof()) {
                if (consuming && !record.empty()) consume(record, false);
                return true;
            }
            if (in.fail() || count == 0) return false;
        }
    } catch (const std::ios_base::failure&) { return false; }
}

bool read_stdin_records(char delimiter, const std::function<bool(std::string_view, bool)>& consume) {
#ifdef _WIN32
    if (_setmode(_fileno(stdin), _O_BINARY) == -1) return false;
#endif
    return read_stream_records(std::cin, delimiter, consume);
}

}  // namespace hashx::core
