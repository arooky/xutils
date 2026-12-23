#include "zip_cd.hpp"

#include "strict_utf8.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <optional>
#include <string_view>
#include <utility>

namespace headx::core {
namespace {

std::uint16_t le16(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint16_t>(b[off] | (static_cast<unsigned>(b[off + 1]) << 8));
}

std::uint32_t le32(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint32_t>(b[off] | (static_cast<unsigned>(b[off + 1]) << 8) |
                                      (static_cast<unsigned>(b[off + 2]) << 16) |
                                      (static_cast<unsigned>(b[off + 3]) << 24));
}

std::uint64_t le64(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint64_t>(le32(b, off)) | (static_cast<std::uint64_t>(le32(b, off + 4)) << 32);
}

bool looks_sig(std::span<const unsigned char> b, std::size_t off, unsigned char a, unsigned char c) {
    return off + 3 < b.size() && b[off] == 'P' && b[off + 1] == 'K' && b[off + 2] == a && b[off + 3] == c;
}

std::optional<std::string> decode_name(std::span<const unsigned char> bytes, std::uint16_t flags) {
    const std::string_view name(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    if (strict_utf8(name)) {
        return std::string(name);
    }
    if (flags & 0x0800u) {
        return std::nullopt;
    }
    std::string out;
    out.reserve(bytes.size() * 2);
    for (unsigned char c : bytes) {
        if (c < 0x80) {
            out.push_back(static_cast<char>(c));
        } else {
            out.push_back(static_cast<char>(0xc0 | (c >> 6)));
            out.push_back(static_cast<char>(0x80 | (c & 0x3f)));
        }
    }
    return out;
}

struct EocdInfo {
    std::uint64_t entries;
    std::uint64_t cd_size;
    std::uint64_t cd_offset;
};

std::optional<std::size_t> find_eocd_in_tail(std::span<const unsigned char> tail, std::uint64_t file_size) {
    if (tail.size() < 22) {
        return std::nullopt;
    }
    std::optional<std::size_t> fallback;
    for (std::size_t i = tail.size() - 22;; --i) {
        if (looks_sig(tail, i, 0x05, 0x06) && le16(tail, i + 20) == tail.size() - i - 22) {
            // 注释可能恰好以另一段 EOCD 字节收尾。优先用与目录边界一致的候选，
            // 没有匹配时仍交给后续逻辑说明损坏、ZIP64 或分卷原因。
            const auto pos = file_size - tail.size() + i;
            const auto size = le32(tail, i + 12);
            const auto offset = le32(tail, i + 16);
            if ((offset <= pos && size == pos - offset && (size != 0 || pos == 0)) ||
                (i >= 20 && looks_sig(tail, i - 20, 0x06, 0x07))) {
                return i;
            }
            if (!fallback) {
                fallback = i;
            }
        }
        if (i == 0) {
            return fallback;
        }
    }
}

ZipFinding parse_cd_blob(std::span<const unsigned char> cd, const EocdInfo& info, std::vector<std::string>& names) {
    const bool clipped = cd.size() < info.cd_size;
    std::size_t off = 0;
    while (off < cd.size()) {
        if (names.size() == kMaxZipEntries) {
            return ZipFinding::entry_limit;
        }
        if (looks_sig(cd, off, 0x05, 0x05) || looks_sig(cd, off, 0x06, 0x08)) {
            return ZipFinding::directory_extension;
        }
        if (cd.size() - off < 46) {
            return info.cd_size - off < 46 ? ZipFinding::entry_record : ZipFinding::directory_limit;
        }
        if (!looks_sig(cd, off, 0x01, 0x02)) {
            return ZipFinding::entry_record;
        }
        const std::uint16_t flags = le16(cd, off + 8);
        const std::uint16_t nlen = le16(cd, off + 28);
        const std::uint16_t elen = le16(cd, off + 30);
        const std::uint16_t clen = le16(cd, off + 32);
        const std::uint16_t disk = le16(cd, off + 34);
        if (disk != 0) {
            return disk == 0xffff ? ZipFinding::directory_extension : ZipFinding::multi_disk;
        }
        const std::size_t rec = 46u + nlen + elen + clen;
        if (nlen == 0 || rec > info.cd_size - off) {
            return ZipFinding::entry_record;
        }
        if (rec > cd.size() - off) {
            return ZipFinding::directory_limit;
        }
        auto name = decode_name(cd.subspan(off + 46, nlen), flags);
        if (!name) {
            return ZipFinding::entry_record;
        }
        names.push_back(std::move(*name));
        off += rec;
    }
    if (clipped) {
        return ZipFinding::directory_limit;
    }
    return names.size() == info.entries ? ZipFinding::directory_read : ZipFinding::entry_count;
}

std::size_t read_at(std::istream& in, std::uint64_t off, unsigned char* dst, std::size_t n) {
    if (off > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max())) {
        return 0;
    }
    in.clear();
    in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
    if (!in) {
        return 0;
    }
    in.read(reinterpret_cast<char*>(dst), static_cast<std::streamsize>(n));
    return static_cast<std::size_t>(in.gcount());
}

// 先证实定位器与 ZIP64 结束记录所在区间，再按减法检查长度。未饱和的旧字段应与扩展值一致。
template <typename ReadFn>
std::optional<ZipFinding> resolve_end(std::span<const unsigned char> eocd, std::uint64_t& end,
                                      EocdInfo& info, ReadFn& read_fn) {
    const auto disk = le16(eocd, 4);
    const auto start_disk = le16(eocd, 6);
    const auto count = le16(eocd, 8);
    if ((disk != 0 && disk != 0xffff) || (start_disk != 0 && start_disk != 0xffff)) {
        return ZipFinding::multi_disk;
    }
    const bool needs_zip64 = disk == 0xffff || start_disk == 0xffff ||
                             info.cd_size == 0xffffffffu || info.cd_offset == 0xffffffffu;
    // 正好 65535 项的普通 ZIP 可以没有 ZIP64 定位器。小归档也可主动使用 ZIP64。
    const bool directory_fits = info.cd_offset <= end && info.cd_size == end - info.cd_offset;
    if (!needs_zip64 && directory_fits) {
        if (count != info.entries) {
            return ZipFinding::entry_count;
        }
        return std::nullopt;
    }
    if (end < 20) {
        return needs_zip64 ? ZipFinding::zip64_record : ZipFinding::directory_bounds;
    }
    unsigned char loc[20];
    if (!read_fn(end - 20, loc, sizeof(loc))) {
        return ZipFinding::short_read;
    }
    if (!looks_sig(loc, 0, 0x06, 0x07)) {
        return needs_zip64 || info.entries == 0xffff || count == 0xffff
            ? ZipFinding::zip64_record : ZipFinding::directory_bounds;
    }
    if (le32(loc, 4) != 0 || le32(loc, 16) > 1) {
        return ZipFinding::multi_disk;
    }
    const auto zoff = le64(loc, 8);
    unsigned char z64[56];
    if (le32(loc, 16) == 0 || zoff > end - 20 || end - 20 - zoff < sizeof(z64)) {
        return ZipFinding::zip64_record;
    }
    if (!read_fn(zoff, z64, sizeof(z64))) {
        return ZipFinding::short_read;
    }
    if (!looks_sig(z64, 0, 0x06, 0x06) || le64(z64, 4) != end - 20 - zoff - 12) {
        return ZipFinding::zip64_record;
    }
    if (le32(z64, 16) != 0 || le32(z64, 20) != 0) {
        return ZipFinding::multi_disk;
    }
    const EocdInfo extended{le64(z64, 32), le64(z64, 40), le64(z64, 48)};
    if (le64(z64, 24) != extended.entries ||
        (count != 0xffff && count != extended.entries) ||
        (info.entries != 0xffff && info.entries != extended.entries) ||
        (info.cd_size != 0xffffffffu && info.cd_size != extended.cd_size) ||
        (info.cd_offset != 0xffffffffu && info.cd_offset != extended.cd_offset)) {
        return ZipFinding::zip64_record;
    }
    if (le64(z64, 4) != 44) {
        return ZipFinding::directory_extension;
    }
    info = extended;
    end = zoff;
    return std::nullopt;
}

template <typename ReadFn>
ZipFinding inspect_directory(std::span<const unsigned char> tail, std::uint64_t file_size,
                             ReadFn& read_fn, std::vector<std::string>& names) {
    const auto idx = find_eocd_in_tail(tail, file_size);
    if (!idx) {
        return ZipFinding::end_not_found;
    }
    const auto eocd = tail.subspan(*idx, 22);
    auto end = file_size - tail.size() + *idx;
    EocdInfo info{le16(eocd, 10), le32(eocd, 12), le32(eocd, 16)};
    if (const auto failure = resolve_end(eocd, end, info, read_fn)) {
        return *failure;
    }
    // 非零前缀后附一个全零 EOCD 不足以证明归档为空。
    if (info.cd_offset > end || info.cd_size != end - info.cd_offset) {
        return ZipFinding::directory_bounds;
    }
    if (info.entries == 0 || info.cd_size == 0) {
        if (info.entries != 0 || info.cd_size != 0) {
            return ZipFinding::entry_count;
        }
        return info.cd_offset == 0 ? ZipFinding::empty_directory : ZipFinding::directory_bounds;
    }
    if (info.entries > info.cd_size / 46) {
        return ZipFinding::entry_count;
    }
    const auto want = std::min(info.cd_size, kMaxZipCdBytes);
    std::vector<unsigned char> cd(static_cast<std::size_t>(want));
    if (!read_fn(info.cd_offset, cd.data(), cd.size())) {
        return ZipFinding::short_read;
    }
    return parse_cd_blob(cd, info, names);
}

constexpr std::size_t kTailSize = 65535 + 22;

}  // namespace

ZipEntryList list_zip_central_directory(std::span<const unsigned char> whole) {
    ZipEntryList out;
    auto read_fn = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        if (off > whole.size() || n > whole.size() - off) {
            return false;
        }
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), n);
        return true;
    };
    const auto tail = whole.last(std::min(whole.size(), kTailSize));
    out.finding = inspect_directory(tail, whole.size(), read_fn, out.names);
    return out;
}

ZipEntryList list_zip_central_directory(std::istream& in, std::uint64_t file_size) {
    ZipEntryList out;
    if (file_size < 22) {
        return out;
    }
    auto read_fn = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        const auto got = read_at(in, off, dst, n);
        out.extra_bytes_read += got;
        return got == n;
    };
    const auto tail_n = static_cast<std::size_t>(std::min<std::uint64_t>(file_size, kTailSize));
    std::vector<unsigned char> tail(tail_n);
    if (!read_fn(file_size - tail_n, tail.data(), tail_n)) {
        out.finding = ZipFinding::short_read;
        return out;
    }
    out.finding = inspect_directory(tail, file_size, read_fn, out.names);
    return out;
}

}  // namespace headx::core
