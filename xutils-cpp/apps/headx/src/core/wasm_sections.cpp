#include "wasm_sections.hpp"
#include "strict_utf8.hpp"

#include <cstddef>
#include <limits>
#include <optional>
#include <string>
#include <string_view>
#include <utility>

namespace headx::core {
namespace {

constexpr std::uint64_t kWasmHeader = 8;

bool add_u64(std::uint64_t a, std::uint64_t b, std::uint64_t& out) {
    if (a > std::numeric_limits<std::uint64_t>::max() - b) {
        return false;
    }
    out = a + b;
    return true;
}

void note_read(std::uint64_t off, std::uint64_t already_read, std::uint64_t& extra) {
    if (off >= already_read && extra < std::numeric_limits<std::uint64_t>::max()) {
        ++extra;
    }
}

bool read_at(std::istream& in, std::uint64_t off, unsigned char& dst) {
    if (off > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max())) {
        return false;
    }
    in.clear();
    in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
    if (!in) {
        return false;
    }
    in.read(reinterpret_cast<char*>(&dst), 1);
    return static_cast<bool>(in) && in.gcount() == 1;
}

// 最多 5 字节的 u32 LEB128。第五字节高 4 位必须为 0。不要求最短编码。
// 失败时已读过的字节仍记入 extra，调用方停止并保留已收集项。
template <typename ReadByte>
bool read_leb_u32(ReadByte&& read_byte, std::uint64_t pos, std::uint64_t file_size, std::uint64_t already_read,
                  std::uint64_t& extra, std::uint32_t& value, std::uint32_t& nbytes) {
    value = 0;
    nbytes = 0;
    for (int i = 0; i < 5; ++i) {
        if (pos >= file_size) {
            return false;
        }
        unsigned char b = 0;
        if (!read_byte(pos, b)) {
            return false;
        }
        note_read(pos, already_read, extra);
        if (i == 4 && (b & 0xF0) != 0) {
            return false;
        }
        const auto shift = static_cast<unsigned>(7 * i);
        const auto piece = static_cast<std::uint32_t>(b & 0x7Fu);
        if (shift >= 32 || piece > (std::numeric_limits<std::uint32_t>::max() >> shift)) {
            return false;
        }
        value |= piece << shift;
        nbytes = static_cast<std::uint32_t>(i + 1);
        if ((b & 0x80) == 0) {
            return true;
        }
        if (pos == std::numeric_limits<std::uint64_t>::max()) {
            return false;
        }
        ++pos;
    }
    return false;
}

// 只在本节 payload 内逐字节读取名称。失败返回 nullopt，已读字节仍计入预算与 extra。
// 不按声明长度分配；超过 4096 或超出本节时不读取名称正文。
template <typename ReadByte>
std::optional<std::string> read_custom_name(ReadByte&& read_byte, std::uint64_t payload_off, std::uint64_t payload_end,
                                            std::uint64_t already_read, std::uint64_t& extra, std::uint64_t& budget_used) {
    if (budget_used >= kMaxWasmCustomNameBudget) {
        return std::nullopt;
    }
    auto take = [&](std::uint64_t pos, unsigned char& dst) -> bool {
        if (budget_used >= kMaxWasmCustomNameBudget || pos >= payload_end) {
            return false;
        }
        if (!read_byte(pos, dst)) {
            return false;
        }
        note_read(pos, already_read, extra);
        ++budget_used;
        return true;
    };

    std::uint32_t name_len = 0;
    std::uint32_t leb_len = 0;
    bool leb_ok = false;
    std::uint64_t pos = payload_off;
    for (int i = 0; i < 5; ++i) {
        unsigned char b = 0;
        if (!take(pos, b)) {
            return std::nullopt;
        }
        if (i == 4 && (b & 0xF0) != 0) {
            return std::nullopt;
        }
        const auto shift = static_cast<unsigned>(7 * i);
        const auto piece = static_cast<std::uint32_t>(b & 0x7Fu);
        if (shift >= 32 || piece > (std::numeric_limits<std::uint32_t>::max() >> shift)) {
            return std::nullopt;
        }
        name_len |= piece << shift;
        leb_len = static_cast<std::uint32_t>(i + 1);
        if ((b & 0x80) == 0) {
            leb_ok = true;
            break;
        }
        if (pos == std::numeric_limits<std::uint64_t>::max()) {
            return std::nullopt;
        }
        ++pos;
    }
    if (!leb_ok || name_len > kMaxWasmCustomNameBytes) {
        return std::nullopt;
    }
    std::uint64_t body = 0;
    if (!add_u64(payload_off, leb_len, body) || body > payload_end ||
        static_cast<std::uint64_t>(name_len) > payload_end - body) {
        return std::nullopt;
    }

    std::string name;
    name.reserve(name_len);
    for (std::uint32_t i = 0; i < name_len; ++i) {
        unsigned char b = 0;
        if (!take(body + i, b)) {
            return std::nullopt;
        }
        name.push_back(static_cast<char>(b));
    }
    if (!strict_utf8(name)) {
        return std::nullopt;
    }
    return name;
}

template <typename ReadByte>
WasmSectionList walk(ReadByte&& read_byte, std::uint64_t file_size, std::uint64_t already_read, bool custom_names) {
    WasmSectionList out;
    if (file_size < kWasmHeader) {
        return out;
    }
    std::uint64_t name_budget = 0;
    std::uint64_t pos = kWasmHeader;
    while (out.sections.size() < kMaxWasmSections) {
        if (pos >= file_size) {
            break;
        }
        unsigned char idb = 0;
        if (!read_byte(pos, idb)) {
            break;
        }
        note_read(pos, already_read, out.extra_bytes_read);
        const std::uint64_t id_off = pos;
        if (pos == std::numeric_limits<std::uint64_t>::max()) {
            break;
        }
        std::uint32_t size = 0;
        std::uint32_t leb_len = 0;
        if (!read_leb_u32(read_byte, pos + 1, file_size, already_read, out.extra_bytes_read, size, leb_len)) {
            break;
        }
        std::uint64_t payload_off = 0;
        if (!add_u64(id_off, 1, payload_off) || !add_u64(payload_off, leb_len, payload_off)) {
            break;
        }
        if (payload_off > file_size || static_cast<std::uint64_t>(size) > file_size - payload_off) {
            break;
        }
        std::uint64_t next = 0;
        if (!add_u64(payload_off, size, next)) {
            break;
        }
        output::WasmSection sec{static_cast<std::uint32_t>(idb), id_off, size, false, std::nullopt};
        if (custom_names && idb == 0) {
            sec.has_name = true;
            sec.name = read_custom_name(read_byte, payload_off, next, already_read, out.extra_bytes_read, name_budget);
        }
        out.sections.push_back(std::move(sec));
        pos = next;
    }
    return out;
}

}  // namespace

WasmSectionList list_wasm_sections(std::span<const unsigned char> whole, bool custom_names) {
    auto read_byte = [&](std::uint64_t off, unsigned char& dst) {
        if (off >= whole.size()) {
            return false;
        }
        dst = whole[static_cast<std::size_t>(off)];
        return true;
    };
    auto listed = walk(read_byte, static_cast<std::uint64_t>(whole.size()), static_cast<std::uint64_t>(whole.size()),
                       custom_names);
    listed.extra_bytes_read = 0;
    return listed;
}

WasmSectionList list_wasm_sections(std::istream& in, std::uint64_t file_size, std::uint64_t already_read,
                                   bool custom_names) {
    auto read_byte = [&](std::uint64_t off, unsigned char& dst) { return read_at(in, off, dst); };
    return walk(read_byte, file_size, already_read, custom_names);
}

}  // namespace headx::core
