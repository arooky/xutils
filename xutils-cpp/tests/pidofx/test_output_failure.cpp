#include "cli/run.hpp"
#include "cli/options.hpp"
#include <doctest/doctest.h>
#include <iostream>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>
#ifdef _WIN32
#include <windows.h>
#else
#include <unistd.h>
#endif

namespace {
std::vector<std::string> test_arguments;

// 默认 ostream 不抛异常时，失败、短写、异常以及仅刷新失败都须由调用方识别。
class FailingBuffer final : public std::streambuf {
public:
    explicit FailingBuffer(std::string mode) : mode_(std::move(mode)) {}
protected:
    std::streamsize xsputn(const char* text, std::streamsize size) override {
        if (mode_ == "flush") { bytes.append(text, static_cast<std::size_t>(size)); return size; }
        if (mode_ == "throw") throw std::runtime_error("受控输出失败");
        const auto count = mode_ == "short" && size > 1 ? size - 1 : 0;
        bytes.append(text, static_cast<std::size_t>(count));
        return count;
    }
    int_type overflow(int_type value) override {
        if (mode_ == "flush") {
            if (!traits_type::eq_int_type(value, traits_type::eof())) bytes.push_back(traits_type::to_char_type(value));
            return traits_type::not_eof(value);
        }
        if (mode_ == "throw") throw std::runtime_error("受控输出失败");
        return traits_type::eof();
    }
    int sync() override { return mode_ == "flush" ? -1 : 0; }
private:
    std::string bytes;
    std::string mode_;
};

struct Streams {
    std::streambuf* out = std::cout.rdbuf();
    std::streambuf* err = std::cerr.rdbuf();
    std::ios::iostate out_state = std::cout.rdstate();
    std::ios::iostate err_state = std::cerr.rdstate();
    ~Streams() {
        std::cout.rdbuf(out); std::cout.clear(out_state);
        std::cerr.rdbuf(err); std::cerr.clear(err_state);
    }
};

int invoke(std::vector<std::string> arguments) {
    test_arguments = std::move(arguments);
    std::vector<char*> pointers;
    for (auto& arg : test_arguments) pointers.push_back(arg.data());
    return pidofx::cli::run(static_cast<int>(pointers.size()), pointers.data());
}
} // namespace

#ifdef _WIN32
// 只替换测试进程的命令行输入；生产可执行文件仍使用真实 CommandLineToArgvW。
namespace pidofx::cli {
std::vector<std::string> utf8_command_line() { return test_arguments; }
}
#endif

TEST_CASE("成功查询及帮助版本的输出失败不得返回0") {
    std::string self = "pidofx_tests";
    for (const std::string mode : {"zero", "short", "throw", "flush"}) {
        for (const std::vector<std::string> args : {
                 std::vector<std::string>{"pidofx", self},
                 {"pidofx", "--json", self}, {"pidofx", "-q", self},
                 {"pidofx", "-vv", self}, {"pidofx", "--help"}, {"pidofx", "--version"}}) {
            CAPTURE(mode);
            FailingBuffer bad(mode);
            std::ostringstream diagnostic;
            int result = -1;
            {
                Streams restore;
                std::cout.rdbuf(&bad);
                std::cerr.rdbuf(diagnostic.rdbuf());
                result = invoke(args);
            }
            CHECK(result == 1);
            CHECK(diagnostic.str().find("无法写入标准输出") != std::string::npos);
            // 输出首错只走 stderr，不发布第二份 JSON envelope。
            CHECK(diagnostic.str().find("\"tool\"") == std::string::npos);
        }
    }
}

TEST_CASE("详细诊断流失败不得误报成功且原业务错误码保留") {
    {
        FailingBuffer bad("zero");
        std::ostringstream output;
        int result = -1;
        {
            Streams restore;
            std::cout.rdbuf(output.rdbuf());
            std::cerr.rdbuf(&bad);
            result = invoke({"pidofx", "-vv", "pidofx_tests"});
        }
        CHECK(result == 1);
        CHECK_FALSE(output.str().empty());
    }
    for (const auto& args : {std::vector<std::string>{"pidofx", "--json", "--unknown"},
                             {"pidofx", "--json", ""}}) {
        FailingBuffer bad("zero");
        std::ostringstream diagnostic;
        int result = -1;
        {
            Streams restore;
            std::cout.rdbuf(&bad);
            std::cerr.rdbuf(diagnostic.rdbuf());
            result = invoke(args);
        }
        CHECK(result == (args.back().empty() ? 3 : 2));
    }
}

TEST_CASE("健康流仍保留成功查询和帮助版本的0") {
    for (const auto& args : {std::vector<std::string>{"pidofx", "--json", "pidofx_tests"},
                             {"pidofx", "--help"}, {"pidofx", "--version"}}) {
        std::ostringstream output, diagnostic;
        int result = -1;
        {
            Streams restore;
            std::cout.rdbuf(output.rdbuf());
            std::cerr.rdbuf(diagnostic.rdbuf());
            result = invoke(args);
        }
        CHECK(result == 0);
        CHECK_FALSE(output.str().empty());
        CHECK(diagnostic.str().empty());
    }
}
