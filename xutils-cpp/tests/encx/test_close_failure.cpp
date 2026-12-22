// 通过真实 OS 文件限额拒绝写入；刷新与关闭失败另由测试专属系统调用包装覆盖。
// 仅限制 fork 子进程；父进程与当前用户环境不变。此处不是故障注入。
#include "core/fsx.hpp"
#include <doctest/doctest.h>
#ifndef _WIN32
#include <csignal>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>
#include <sys/resource.h>
#include <sys/wait.h>
#include <unistd.h>

TEST_CASE("atomic_write 和 backup 真实文件限额写入失败保留原目标并清理本次临时文件") {
    const auto dir = std::filesystem::temp_directory_path() /
                     ("encx-close-" + std::to_string(::getpid()));
    REQUIRE(std::filesystem::create_directory(dir));
    struct Cleanup {
        std::filesystem::path path;
        ~Cleanup() { std::error_code ec; std::filesystem::remove_all(path, ec); }
    } cleanup{dir};
    for (const bool backup : {false, true}) {
        const auto base = dir / (backup ? "backup.txt" : "target.txt");
        auto dest = base;
        if (backup) dest += ".bak";
        { std::ofstream out(dest, std::ios::binary); out << "original"; }
        const auto pid = ::fork();
        REQUIRE(pid >= 0);
        if (pid == 0) {
            const struct rlimit limit {1, 1};
            if (::setrlimit(RLIMIT_FSIZE, &limit) != 0) ::_exit(100);
            std::signal(SIGXFSZ, SIG_IGN);
            const std::vector<std::byte> payload(4, std::byte{'N'});
            std::string error;
            const bool ok = backup
                ? encx::core::write_backup(encx::core::path_to_utf8(base), payload, error, 0600)
                : encx::core::atomic_write(encx::core::path_to_utf8(base), payload, error);
            ::_exit(!ok && !error.empty() ? 0 : 101);
        }
        int status = 0;
        REQUIRE(::waitpid(pid, &status, 0) == pid);
        CHECK(WIFEXITED(status));
        CHECK(WEXITSTATUS(status) == 0);
        std::ifstream in(dest, std::ios::binary);
        const std::string after((std::istreambuf_iterator<char>(in)), {});
        CHECK(after == "original");
        auto tmp = dest;
        tmp += ".encx.tmp";
        CHECK_FALSE(std::filesystem::exists(tmp));
    }
}
#endif