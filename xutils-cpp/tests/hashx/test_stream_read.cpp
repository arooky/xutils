#include "core/stream_read.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstring>
#include <ios>
#include <sstream>
#include <stdexcept>
#include <string>

namespace {

class FailAfterPrefix : public std::streambuf {
public:
    explicit FailAfterPrefix(std::string prefix) : prefix_(std::move(prefix)) {}

protected:
    std::streamsize xsgetn(char* s, std::streamsize n) override {
        if (phase_ == 0) {
            phase_ = 1;
            const auto count = std::min<std::streamsize>(n, static_cast<std::streamsize>(prefix_.size()));
            if (count > 0) {
                std::memcpy(s, prefix_.data(), static_cast<std::size_t>(count));
            }
            if (count < n) {
                throw std::ios_base::failure("模拟读取中途失败");
            }
            return count;
        }
        throw std::ios_base::failure("模拟读取中途失败");
    }

private:
    std::string prefix_;
    int phase_ = 0;
};

const char* kLegalEmpty =
    R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","algorithm":"sha256","root":".","files":[]}})";

}  // namespace

TEST_CASE("完整读到 EOF 保留字节") {
    std::istringstream in(kLegalEmpty);
    const auto read = hashx::core::read_stream_fully(in);
    CHECK(read.ok);
    CHECK(read.bytes == kLegalEmpty);
}

TEST_CASE("空流是成功的空字节") {
    std::istringstream in;
    const auto read = hashx::core::read_stream_fully(in);
    CHECK(read.ok);
    CHECK(read.bytes.empty());
}

TEST_CASE("读到一半失败时丢弃已能解析的前缀") {
    const auto parsed = hashx::output::parse_manifest_envelope(kLegalEmpty);
    REQUIRE(parsed.ok);
    FailAfterPrefix buf(kLegalEmpty);
    std::istream in(&buf);
    const auto read = hashx::core::read_stream_fully(in);
    CHECK_FALSE(read.ok);
    CHECK(read.bytes.empty());
}

TEST_CASE("security-stream-mask 异常掩码开启时完整读取仍返回结果，不在恢复掩码时终止进程") {
    std::istringstream in("complete");
    const auto mask = std::ios::failbit | std::ios::badbit;
    in.exceptions(mask);
    const auto result = hashx::core::read_stream_fully(in);
    CHECK(result.ok);
    CHECK(result.bytes == "complete");
    CHECK(in.exceptions() == mask);
    CHECK(in.eof());
}

TEST_CASE("security-stream-mask 读取失败恢复异常掩码且丢弃前缀") {
    FailAfterPrefix buf(kLegalEmpty);
    std::istream in(&buf);
    const auto mask = std::ios::failbit | std::ios::badbit;
    in.exceptions(mask);
    const auto result = hashx::core::read_stream_fully(in);
    CHECK_FALSE(result.ok);
    CHECK(result.bytes.empty());
    CHECK(in.exceptions() == mask);
    CHECK(in.bad());
}
