#pragma once

// Windows dll 模块枚举的有界执行缝。task / cleanup / 时钟可注入，
// 以便测试覆盖「立即完成」与「先超时、稍后完成」，不依赖挂起进程或 sleep。

#include <atomic>
#include <chrono>
#include <memory>
#include <thread>
#include <utility>

namespace ownx::core {

enum class ModuleScan { Hit, Miss, Partial, Timeout };

inline ModuleScan scan_result(bool hit) { return hit ? ModuleScan::Hit : ModuleScan::Miss; }
inline ModuleScan scan_result(ModuleScan result) { return result; }

// 生产路径单 PID 预算。测试可传入其它 budget，不得改此常量。
inline constexpr auto kModuleScanBudget = std::chrono::milliseconds{200};

// 在 worker 上执行 task。task 返回之后、发布完成状态（result 与 done）之前恰好调用 cleanup 一次。
// 超过 budget 则 detach 并返回 Timeout；task 若稍后返回，仍会 cleanup 再发布。
// task 若永不返回，不调用 cleanup：永久阻塞必须继续持有其资源，不得提前清理。
// now 可注入；生产路径传入 steady_clock::now。轮询间隔保持 5ms。
template <typename Task, typename Cleanup, typename NowFn>
ModuleScan run_bounded_module_scan(Task task, Cleanup cleanup, std::chrono::milliseconds budget,
                                   NowFn now) {
    auto done = std::make_shared<std::atomic<bool>>(false);
    auto result = std::make_shared<std::atomic<ModuleScan>>(ModuleScan::Miss);
    std::thread worker([task = std::move(task), cleanup = std::move(cleanup), done, result]() mutable {
        const auto found = scan_result(task());
        cleanup();
        result->store(found, std::memory_order_release);
        done->store(true, std::memory_order_release);
    });
    const auto deadline = now() + budget;
    while (!done->load(std::memory_order_acquire)) {
        if (now() >= deadline) {
            worker.detach();
            return ModuleScan::Timeout;
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(5));
    }
    worker.join();
    return result->load(std::memory_order_acquire);
}

}  // namespace ownx::core
