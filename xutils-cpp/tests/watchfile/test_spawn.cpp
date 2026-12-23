#include "core/fsx.hpp"
#include "core/spawn.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <vector>

#ifndef _WIN32
#include <csignal>
#endif
#if defined(__linux__)
#include <sys/stat.h>
#endif

namespace {

std::string hex_decode(const std::string& hex) {
    if (hex.size() % 2 != 0) {
        return {};
    }
    std::string out;
    out.reserve(hex.size() / 2);
    auto nibble = [](char c) -> int {
        if (c >= '0' && c <= '9') {
            return c - '0';
        }
        if (c >= 'a' && c <= 'f') {
            return c - 'a' + 10;
        }
        return -1;
    };
    for (std::size_t i = 0; i < hex.size(); i += 2) {
        const int hi = nibble(hex[i]);
        const int lo = nibble(hex[i + 1]);
        if (hi < 0 || lo < 0) {
            return {};
        }
        out.push_back(static_cast<char>((hi << 4) | lo));
    }
    return out;
}

std::vector<std::string> read_dump(const std::filesystem::path& file) {
    std::ifstream in(file, std::ios::binary);
    std::vector<std::string> args;
    if (!in) {
        return args;
    }
    std::string count_line;
    if (!std::getline(in, count_line)) {
        return args;
    }
    if (!count_line.empty() && count_line.back() == '\r') {
        count_line.pop_back();
    }
    const int count = std::stoi(count_line);
    args.reserve(static_cast<std::size_t>(count));
    for (int i = 0; i < count; ++i) {
        std::string hex;
        if (!std::getline(in, hex)) {
            args.clear();
            return args;
        }
        if (!hex.empty() && hex.back() == '\r') {
            hex.pop_back();
        }
        args.push_back(hex_decode(hex));
    }
    return args;
}

struct TempDir {
    std::filesystem::path path;
    explicit TempDir(std::filesystem::path p) : path(std::move(p)) {
        std::error_code ec;
        std::filesystem::remove_all(path, ec);
        std::filesystem::create_directories(path, ec);
    }
    ~TempDir() {
        std::error_code ec;
        std::filesystem::remove_all(path, ec);
    }
};

#if !defined(_WIN32)
volatile sig_atomic_t g_usr1_hits = 0;

void on_usr1(int) {
    g_usr1_hits = g_usr1_hits + 1;
}

struct Usr1Guard {
    struct sigaction previous {};
    Usr1Guard() {
        g_usr1_hits = 0;
        struct sigaction next {};
        next.sa_handler = on_usr1;
        sigemptyset(&next.sa_mask);
        next.sa_flags = 0;
        sigaction(SIGUSR1, &next, &previous);
    }
    ~Usr1Guard() { sigaction(SIGUSR1, &previous, nullptr); }
};
#endif

}  // namespace

#if defined(_WIN32) || defined(__linux__)

TEST_CASE("真实子进程 argv 回显：空参数、空格、引号与反斜杠逐字一致") {
    const std::string echo = WATCHFILE_ARGV_ECHO;
    TempDir dir{std::filesystem::temp_directory_path() / "watchfile-v062-argv"};
    const auto out = dir.path / "argv.txt";
    const std::string out_s = watchfile::core::path_to_utf8(out);
    const std::vector<std::string> args = {
        echo,       "dump", out_s, "",        " ",
        "a b",      "a\tb", "a\"b", "\"",     "\\",
        "\\\\",     "a\\b\\c", "foo\\", "foo\\\\", "C:\\Program Files\\",
        "a b\\\\",  " \\",  "a\\\"b c", "a\\\\\"b", "\\\\\"",
    };
    const auto sr = watchfile::core::run_command(args);
    REQUIRE(sr.started);
    CHECK_FALSE(sr.not_found);
    REQUIRE(sr.exit_code == 0);
    const auto got = read_dump(out);
    REQUIRE(got.size() == args.size());
    for (std::size_t i = 0; i < args.size(); ++i) {
        CHECK(got[i] == args[i]);
    }
}

TEST_CASE("成功启动后退出 126 与 127 保留真实退出码") {
    const std::string echo = WATCHFILE_ARGV_ECHO;
    for (const int code : {126, 127}) {
        const auto sr = watchfile::core::run_command({echo, "exit", std::to_string(code)});
        CHECK(sr.started);
        CHECK_FALSE(sr.not_found);
        CHECK(sr.exit_code == code);
    }
}

TEST_CASE("缺失命令是启动失败") {
    const auto sr = watchfile::core::run_command({"watchfile-no-such-cmd-v062"});
    CHECK(sr.not_found);
    CHECK_FALSE(sr.started);
    CHECK(sr.error.find("watchfile-no-such-cmd-v062") != std::string::npos);
}

TEST_CASE("空 argv 不启动") {
    const auto sr = watchfile::core::run_command({});
    CHECK(sr.not_found);
    CHECK_FALSE(sr.started);
}

TEST_CASE("准备命令时已停止，无启动失败也无子进程") {
    const std::atomic<bool> stop{true};
    for (const bool redirect : {false, true}) {
        const auto sr = watchfile::core::run_command({WATCHFILE_ARGV_ECHO, "exit", "37"}, {redirect, &stop});
        CHECK(sr.stopped);
        CHECK_FALSE(sr.started);
        CHECK_FALSE(sr.not_found);
        CHECK(sr.error.empty());
    }
}

#endif

#if defined(__linux__)

TEST_CASE("Linux 无执行权限时 exec 失败且不是找不到命令") {
    TempDir dir{std::filesystem::temp_directory_path() / "watchfile-v062-eacces"};
    const auto file = dir.path / "noexec.txt";
    {
        std::ofstream out(file, std::ios::binary);
        out << "not-a-program\n";
    }
    REQUIRE(::chmod(file.c_str(), 0644) == 0);
    const std::string path = watchfile::core::path_to_utf8(file);
    const auto sr = watchfile::core::run_command({path});
    CHECK_FALSE(sr.started);
    CHECK_FALSE(sr.not_found);
    CHECK(sr.error.find(path) != std::string::npos);
}

TEST_CASE("POSIX 非停止信号打断等待后仍取得子进程非零退出码") {
    const std::string echo = WATCHFILE_ARGV_ECHO;
    Usr1Guard guard;
    const auto sr = watchfile::core::run_command({echo, "signal-exit", "3"});
    CHECK(g_usr1_hits > 0);
    CHECK(sr.started);
    CHECK_FALSE(sr.not_found);
    CHECK(sr.exit_code == 3);
}

#endif
