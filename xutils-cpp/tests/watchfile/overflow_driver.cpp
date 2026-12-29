#include "cli/run.hpp"
#include "core/watch.hpp"

#include <thread>
#include <utility>

// 只在此测试程序中替代平台事件源。过滤、防抖、--then 和输出使用产品实现。
namespace watchfile::core {
namespace {
class SequenceWatcher final : public Watcher {
public:
    explicit SequenceWatcher(const std::string& name) {
        const RawEvent overflow{EventKind::Overflow, name, {}};
        const RawEvent created{EventKind::Created, "a.txt", {}};
        const RawEvent modified{EventKind::Modified, "b.txt", {}};
        if (name == "first") events_ = {overflow, modified};
        if (name == "middle") events_ = {created, overflow, modified};
        if (name == "last") events_ = {created, overflow};
        if (name == "twice") events_ = {overflow, overflow, modified};
        if (name == "normal") events_ = {created, modified};
        const RawEvent bad{EventKind::Created, "a\xff.txt", {}};
        if (name == "bad-last") events_ = {overflow, bad};
        if (name == "bad-old") events_ = {{EventKind::Renamed, "new.txt", bad.path}};
        if (name == "filtered") events_ = {bad, modified};
    }

    WaitResult wait(std::chrono::milliseconds timeout) override {
        WaitResult result;
        if (!events_.empty()) {
            result.events = std::exchange(events_, {});
        } else if (timeout <= std::chrono::milliseconds{10}) {
            std::this_thread::sleep_for(timeout);
        } else {
            result.stopped = true;
        }
        return result;
    }
    void request_stop() override {}
    std::string backend() const override { return "sequence"; }

private:
    std::vector<RawEvent> events_;
};
}  // namespace

OpenWatch open_watch(const WatchConfig& cfg) {
    OpenWatch result;
    result.watcher = std::make_unique<SequenceWatcher>(cfg.user_path);
    return result;
}
}  // namespace watchfile::core

int main(int argc, char** argv) {
    return watchfile::cli::run(argc, argv);
}
