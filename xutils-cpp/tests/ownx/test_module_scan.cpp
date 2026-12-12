#include "core/module_scan.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <condition_variable>
#include <mutex>

using ownx::core::kModuleScanBudget;
using ownx::core::ModuleScan;
using ownx::core::run_bounded_module_scan;

TEST_CASE("模块扫描预算保持约 200ms") {
    CHECK(kModuleScanBudget == std::chrono::milliseconds{200});
}

TEST_CASE("模块扫描立即完成只清理一次") {
    const auto start = std::chrono::steady_clock::now();
    const auto frozen = [start] { return start; };
    int cleans = 0;

    const auto hit = run_bounded_module_scan(
        [] { return true; }, [&] { ++cleans; }, std::chrono::hours{1}, frozen);
    CHECK(hit == ModuleScan::Hit);
    CHECK(cleans == 1);

    const auto miss = run_bounded_module_scan(
        [] { return false; }, [&] { ++cleans; }, std::chrono::hours{1}, frozen);
    CHECK(miss == ModuleScan::Miss);
    CHECK(cleans == 2);

    const auto partial = run_bounded_module_scan(
        [] { return ModuleScan::Partial; }, [&] { ++cleans; }, std::chrono::hours{1}, frozen);
    CHECK(partial == ModuleScan::Partial);
    CHECK(cleans == 3);
}

TEST_CASE("模块扫描先超时随后完成仍只清理一次") {
    std::mutex mu;
    std::condition_variable cv;
    bool release = false;
    int cleans = 0;
    const auto start = std::chrono::steady_clock::now();

    const auto scan = run_bounded_module_scan(
        [&] {
            std::unique_lock lock(mu);
            cv.wait(lock, [&] { return release; });
            return true;
        },
        [&] {
            std::lock_guard lock(mu);
            ++cleans;
            cv.notify_all();
        },
        std::chrono::milliseconds{0}, [start] { return start; });

    CHECK(scan == ModuleScan::Timeout);
    {
        std::lock_guard lock(mu);
        CHECK(cleans == 0);
    }
    {
        std::unique_lock lock(mu);
        release = true;
        cv.notify_all();
        cv.wait(lock, [&] { return cleans == 1; });
        CHECK(cleans == 1);
    }
}
