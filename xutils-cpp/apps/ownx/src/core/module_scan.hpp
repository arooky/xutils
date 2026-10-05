#pragma once

// Windows dll 模块枚举的有界执行缝。task / cleanup / 时钟可注入，
// 以便测试覆盖「立即完成」与「先超时、稍后完成」，不依赖挂起进程或 sleep。

#include <atomic>
#include <chrono>
#include <memory>
#include <thread>
#include <utility>

namespace ownx::core {

enum class ModuleScan { Hit, Miss, Timeout };

// 生产路径单 PID 预算。测试可传入其它 budget，不得改此常量。
inline constexpr auto kModuleScanBudget = std::chrono::milliseconds{200};

// 在 worker 上执行 task。task 返回之后、发布完成状态（hit 与 done）之前恰好调用 cleanup 一次。
// 超过 budget 则 detach 并返回 Timeout；task 若稍后返回，仍会 cleanup 再发布。
// task 若永不返回，不调用 cleanup：永久阻塞必须继续持有其资源，不得提前清理。
// now 可注入；生产路径传入 steady_clock::now。轮询间隔保持 5ms。
template <typename Task, typename Cleanup, typename NowFn>
ModuleScan run_bounded_module_scan(Task task, Cleanup cleanup, std::chrono::milliseconds budget,
                                   NowFn now) {
    auto done = std::make_shared<std::atomic<bool>>(false);
    auto hit = std::make_shared<std::atomic<bool>>(false);
    std::thread worker([task = std::move(task), cleanup = std::move(cleanup), done, hit]() mutable {
        const bool found = static_cast<bool>(task());
        cleanup();
        hit->store(found, std::memory_order_release);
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
    return hit->load(std::memory_order_acquire) ? ModuleScan::Hit : ModuleScan::Miss;
}

}  // namespace ownx::core
