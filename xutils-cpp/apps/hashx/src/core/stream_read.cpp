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

    ~ExceptionMaskGuard() { in_.exceptions(old_); }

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

}  // namespace hashx::core
