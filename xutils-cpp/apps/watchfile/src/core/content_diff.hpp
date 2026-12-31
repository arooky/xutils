#pragma once

#include "event.hpp"
#include "watch.hpp"

#include <cstddef>
#include <filesystem>
#include <map>
#include <optional>
#include <string>
#include <string_view>

namespace watchfile::core {

inline constexpr std::size_t kDiffOutputLimit = 4096;
inline constexpr std::size_t kDiffSourceLimit = 256 * 1024;
inline constexpr std::size_t kRecursiveDiffBudget = 32 * 1024 * 1024;
inline constexpr std::size_t kDiffEntryCharge = 128;

struct DiffText {
    std::string text;
    bool truncated = false;
};

// 普通文件 UTF-8 正文；目录 / 缺失 / NUL / 非法 UTF-8 / 超过快照上限返回 nullopt。读文件是 I/O。
std::optional<std::string> read_utf8_text(const std::filesystem::path& native);

// 有限 unified（不是 git diff 全家桶）。相同文本返回空字符串。输出按 4096 字节截断。纯函数。
enum class DiffHeader { Machine, Human };
DiffText unified_diff(std::string_view old_text, std::string_view new_text, std::string_view path,
                      DiffHeader header = DiffHeader::Machine);

class DiffStore {
public:
    explicit DiffStore(std::size_t recursive_budget = kRecursiveDiffBudget) : budget_(recursive_budget) {}
    void seed(const WatchConfig& cfg);
    // overflow / watch_gone 不调用。逐事件采样，只在出批时格式化差异。
    DiffObservation capture(const RawEvent& e, const std::filesystem::path& watch_dir);
    std::size_t cached_bytes() const { return used_; }
    const auto& snapshots() const { return last_; }

private:
    TextSnapshot remove(const std::string& path);
    void remember(std::string path, TextSnapshot text, std::string* seed_cutoff = nullptr);

    std::map<std::string, TextSnapshot> last_;
    std::size_t budget_;
    std::size_t used_ = 0;
    bool recursive_ = false;
    bool limited_ = false;
};

}  // namespace watchfile::core
