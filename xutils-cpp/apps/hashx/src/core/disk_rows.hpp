#pragma once

#include <cstdint>
#include <cstring>
#include <functional>
#include <filesystem>
#include <iterator>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <string_view>
#include <tuple>
#include <type_traits>
#include <vector>
#include <utility>
#include <algorithm>
#include <initializer_list>

namespace hashx::core {
bool is_private_workspace(const std::filesystem::path& path);

// 仅进程内临时工作区，非文件格式或对外协议。SQLite负责私有文件、分页、索引和清理。
class WorkspaceError : public std::runtime_error { public: using std::runtime_error::runtime_error; };
class DiskStore {
public:
    class Cursor;
    class GroupCursor;
    struct StorageInfo { int cache_bytes = 0; int temp_store = 0; int cache_limit_kib = 0; std::uint64_t disk_bytes = 0; std::string directory; };
    DiskStore();
    ~DiskStore();
    DiskStore(const DiskStore&) = delete;
    DiskStore& operator=(const DiskStore&) = delete;
    void append(std::string_view key, std::string_view payload, std::string_view order = {});
    std::string get(std::uint64_t index) const;
    bool contains(std::string_view key) const;
    StorageInfo storage_info() const;
    std::shared_ptr<Cursor> cursor(bool sorted) const;
    std::shared_ptr<Cursor> cursor_key(std::string_view key) const;
    std::shared_ptr<GroupCursor> groups(std::uint64_t minimum) const;
    std::uint64_t group_count(std::uint64_t minimum) const;
private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};
class DiskStore::GroupCursor {
public:
    ~GroupCursor();
    bool next(std::string& key, std::uint64_t& count);
private:
    friend class DiskStore;
    explicit GroupCursor(void* statement);
    void* statement_;
};
class DiskStore::Cursor {
public:
    ~Cursor();
    bool next(std::string& payload);
private:
    friend class DiskStore;
    explicit Cursor(void* statement);
    void* statement_;
};

namespace detail {
template<class T> void pack(std::string& out, const T& value);
template<class T> void unpack(std::string_view& in, T& value);
template<class T> struct Optional : std::false_type {};
template<class T> struct Optional<std::optional<T>> : std::true_type {};
template<class T> void pack(std::string& out, const T& value) {
    if constexpr (std::is_same_v<T, std::string>) {
        pack(out, static_cast<std::uint64_t>(value.size())); out.append(value);
    } else if constexpr (Optional<T>::value) {
        pack(out, value.has_value()); if (value) pack(out, *value);
    } else if constexpr (std::is_arithmetic_v<T>) {
        out.append(reinterpret_cast<const char*>(&value), sizeof(value));
    } else if constexpr (requires { value.size(); value.begin(); value.end(); }) {
        pack(out, static_cast<std::uint64_t>(value.size()));
        for (const auto& item : value) pack(out, item);
    } else {
        std::apply([&](const auto&... fields) { (pack(out, fields), ...); }, row_fields(const_cast<T&>(value)));
    }
}
template<class T> void unpack(std::string_view& in, T& value) {
    if constexpr (std::is_same_v<T, std::string>) {
        std::uint64_t length = 0; unpack(in, length);
        if (length > in.size()) throw WorkspaceError("临时工作区记录损坏");
        value.assign(in.substr(0, static_cast<std::size_t>(length))); in.remove_prefix(static_cast<std::size_t>(length));
    } else if constexpr (Optional<T>::value) {
        bool present = false; unpack(in, present);
        if (present) { value.emplace(); unpack(in, *value); } else value.reset();
    } else if constexpr (std::is_arithmetic_v<T>) {
        if (in.size() < sizeof(value)) throw WorkspaceError("临时工作区记录损坏");
        std::memcpy(&value, in.data(), sizeof(value)); in.remove_prefix(sizeof(value));
    } else if constexpr (requires { value.clear(); typename T::value_type; }) {
        std::uint64_t count = 0; unpack(in, count);
        if (count > in.size()) throw WorkspaceError("临时工作区记录损坏");
        value.clear();
        for (std::uint64_t i = 0; i < count; ++i) {
            typename T::value_type item{}; unpack(in, item);
            if constexpr (requires { value.push_back(std::move(item)); }) value.push_back(std::move(item));
            else value.insert(std::move(item));
        }
    } else {
        std::apply([&](auto&... fields) { (unpack(in, fields), ...); }, row_fields(value));
    }
}
template<class T> std::string_view key(const T& value) {
    if constexpr (std::is_same_v<T, std::string>) return value;
    else return value.path;
}
}

template<class T> class DiskRows {
public:
    class iterator {
    public:
        using iterator_category = std::input_iterator_tag;
        using value_type = T; using difference_type = std::ptrdiff_t;
        using pointer = const T*; using reference = const T&;
        iterator() = default;
        explicit iterator(std::shared_ptr<DiskStore::Cursor> cursor) : cursor_(std::move(cursor)) { ++*this; }
        explicit iterator(const std::vector<T>* memory) : memory_(memory) {}
        const T& operator*() const { return memory_ ? (*memory_)[index_] : value_; }
        const T* operator->() const { return &**this; }
        iterator& operator++() {
            if (memory_) { if (++index_ == memory_->size()) { memory_ = nullptr; index_ = 0; } return *this; }
            std::string bytes;
            if (!cursor_ || !cursor_->next(bytes)) cursor_.reset();
            else { std::string_view view(bytes); detail::unpack(view, value_); }
            return *this;
        }
        iterator operator++(int) { auto previous = *this; ++*this; return previous; }
        bool operator==(const iterator& other) const { return cursor_ == other.cursor_ && memory_ == other.memory_ && index_ == other.index_; }
    private:
        std::shared_ptr<DiskStore::Cursor> cursor_;
        T value_{};
        const std::vector<T>* memory_ = nullptr;
        std::size_t index_ = 0;
    };
    DiskRows() = default;
    DiskRows(std::initializer_list<T> values) { for (const auto& value : values) push_back(value); }
    DiskRows(const DiskRows& other) { for (const auto& value : other) push_back(value); sorted_ = other.sorted_; }
    DiskRows(DiskRows&& other) noexcept : store_(std::move(other.store_)), memory_(std::move(other.memory_)),
        memory_bytes_(std::exchange(other.memory_bytes_, 0)), size_(std::exchange(other.size_, 0)), sorted_(std::exchange(other.sorted_, false)) {}
    DiskRows& operator=(DiskRows&& other) noexcept {
        if (this != &other) { store_ = std::move(other.store_); memory_ = std::move(other.memory_); memory_bytes_ = std::exchange(other.memory_bytes_, 0);
            size_ = std::exchange(other.size_, 0); sorted_ = std::exchange(other.sorted_, false); }
        return *this;
    }
    DiskRows& operator=(const DiskRows& other) {
        if (this != &other) { DiskRows copy(other); *this = std::move(copy); } return *this;
    }
    void push_back(const T& value) {
        std::string bytes; detail::pack(bytes, value);
        if (!store_ && memory_.size() < 1024 && bytes.size() <= 256 * 1024 - memory_bytes_) {
            memory_.push_back(value); memory_bytes_ += bytes.size(); ++size_;
            if (sorted_) sort_by_path();
            return;
        }
        if (!store_) {
            store_ = std::make_shared<DiskStore>();
            for (const auto& previous : memory_) {
                std::string encoded; detail::pack(encoded, previous);
                store_->append(detail::key(previous), encoded);
            }
            std::vector<T>().swap(memory_); memory_bytes_ = 0;
        }
        store_->append(detail::key(value), bytes); ++size_;
    }
    template<class... Args> void emplace_back(Args&&... args) { push_back(T(std::forward<Args>(args)...)); }
    std::size_t size() const { return size_; }
    bool empty() const { return size_ == 0; }
    void reserve(std::size_t) {}
    template<class Input> void insert(iterator, Input first, Input last) { for (; first != last; ++first) push_back(*first); }
    void clear() { store_.reset(); memory_.clear(); memory_bytes_ = 0; size_ = 0; sorted_ = false; }
    T operator[](std::size_t index) const {
        if (index >= size_) throw std::out_of_range("临时工作区下标越界");
        if (!store_) return memory_[index];
        if (sorted_) { auto it = begin(); while (index-- > 0) ++it; return *it; }
        const auto bytes = store_->get(index); std::string_view view(bytes); T value{}; detail::unpack(view, value); return value;
    }
    iterator begin() const { return store_ ? iterator(store_->cursor(sorted_)) : memory_.empty() ? iterator{} : iterator(&memory_); }
    iterator end() const { return {}; }
    void sort_by_path() {
        sorted_ = true;
        if (!store_) std::stable_sort(memory_.begin(), memory_.end(), [](const auto& a, const auto& b) {
            const auto left = detail::key(a), right = detail::key(b);
            return std::lexicographical_compare(left.begin(), left.end(), right.begin(), right.end(),
                                                [](unsigned char x, unsigned char y) { return x < y; });
        });
    }
    bool contains(std::string_view key) const {
        if (store_) return store_->contains(key);
        return std::any_of(memory_.begin(), memory_.end(), [&](const auto& value) { return detail::key(value) == key; });
    }
    bool operator==(const std::vector<T>& other) const {
        if (size_ != other.size()) return false;
        auto right = other.begin(); for (const auto& value : *this) if (!(value == *right++)) return false;
        return true;
    }
private:
    std::shared_ptr<DiskStore> store_;
    std::vector<T> memory_;
    std::size_t memory_bytes_ = 0;
    std::size_t size_ = 0;
    bool sorted_ = false;
};
}
