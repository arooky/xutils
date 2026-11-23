#pragma once
#include "disk_rows.hpp"

namespace hashx::core {
class PathGroup {
public:
    PathGroup() = default;
    PathGroup(std::shared_ptr<DiskStore> store, std::string key, std::uint64_t count) : store_(std::move(store)), key_(std::move(key)), count_(count) {}
    using iterator = DiskRows<std::string>::iterator;
    iterator begin() const { return store_ ? iterator(store_->cursor_key(key_)) : iterator{}; }
    iterator end() const { return {}; }
    std::uint64_t size() const { return count_; }
    std::string operator[](std::size_t index) const { auto item = begin(); while (index-- > 0) ++item; return *item; }
private:
    std::shared_ptr<DiskStore> store_;
    std::string key_;
    std::uint64_t count_ = 0;
};
struct PathGroupView { std::string hash; PathGroup paths; };

// 分组键和组内路径排序均由分页索引提供；单组有百万路径时也不建立内存数组。
class GroupedPaths {
public:
    explicit GroupedPaths(std::uint64_t minimum = 2) : minimum_(minimum) {}
    void append(std::string_view key, const std::string& path) {
        if (!store_) store_ = std::make_shared<DiskStore>();
        std::string bytes; detail::pack(bytes, path); store_->append(key, bytes, path);
        count_.reset();
    }
    class iterator {
    public:
        iterator() = default;
        iterator(std::shared_ptr<DiskStore> store, std::uint64_t minimum) : store_(std::move(store)), cursor_(store_->groups(minimum)) { ++*this; }
        const PathGroupView& operator*() const { return value_; }
        const PathGroupView* operator->() const { return &value_; }
        iterator& operator++() {
            std::string key; std::uint64_t count = 0;
            if (!cursor_ || !cursor_->next(key, count)) cursor_.reset();
            else value_ = {key, PathGroup(store_, key, count)};
            return *this;
        }
        bool operator==(const iterator& other) const { return cursor_ == other.cursor_; }
    private:
        std::shared_ptr<DiskStore> store_;
        std::shared_ptr<DiskStore::GroupCursor> cursor_;
        PathGroupView value_;
    };
    iterator begin() const { return store_ ? iterator(store_, minimum_) : iterator{}; }
    iterator end() const { return {}; }
    std::uint64_t size() const { if (!count_) count_ = store_ ? store_->group_count(minimum_) : 0; return *count_; }
    bool empty() const { return size() == 0; }
    PathGroupView operator[](std::size_t index) const { auto item = begin(); while (index-- > 0) ++item; return *item; }
private:
    std::shared_ptr<DiskStore> store_;
    std::uint64_t minimum_;
    mutable std::optional<std::uint64_t> count_;
};
}
