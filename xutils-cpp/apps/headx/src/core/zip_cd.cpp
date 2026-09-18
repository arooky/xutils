#include "zip_cd.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <optional>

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

bool utf8_well_formed(std::span<const unsigned char> b) {
    std::size_t i = 0;
    while (i < b.size()) {
        const unsigned char c = b[i];
        int need = 0;
        if ((c & 0x80) == 0) {
            need = 0;
        } else if ((c & 0xe0) == 0xc0) {
            need = 1;
        } else if ((c & 0xf0) == 0xe0) {
            need = 2;
        } else if ((c & 0xf8) == 0xf0) {
            need = 3;
        } else {
            return false;
        }
        if (i + 1 + static_cast<std::size_t>(need) > b.size()) {
            return false;
        }
        for (int n = 1; n <= need; ++n) {
            if ((b[i + static_cast<std::size_t>(n)] & 0xc0) != 0x80) {
                return false;
            }
        }
        i += 1 + static_cast<std::size_t>(need);
    }
    return true;
}

std::string decode_name(std::span<const unsigned char> bytes, std::uint16_t flags) {
    const bool utf8_flag = (flags & 0x0800u) != 0;
    if (utf8_flag || utf8_well_formed(bytes)) {
        return std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size());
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
    std::uint64_t entries = 0;
    std::uint64_t cd_size = 0;
    std::uint64_t cd_offset = 0;
    bool multi_disk = false;
    bool zip64 = false;
};

std::optional<std::size_t> find_eocd_in_tail(std::span<const unsigned char> tail, std::uint64_t file_size) {
    if (file_size < 22 || tail.size() < 22) {
        return std::nullopt;
    }
    for (std::size_t i = tail.size() - 22;; --i) {
        if (looks_sig(tail, i, 0x05, 0x06)) {
            const std::uint16_t comment = le16(tail, i + 20);
            const std::uint64_t pos = file_size - tail.size() + i;
            if (pos + 22ull + static_cast<std::uint64_t>(comment) == file_size) {
                return i;
            }
        }
        if (i == 0) {
            break;
        }
    }
    return std::nullopt;
}

EocdInfo parse_eocd_fields(std::span<const unsigned char> eocd) {
    EocdInfo info;
    const std::uint16_t disk = le16(eocd, 4);
    const std::uint16_t entries = le16(eocd, 10);
    const std::uint32_t cd_size = le32(eocd, 12);
    const std::uint32_t cd_off = le32(eocd, 16);
    info.entries = entries;
    info.cd_size = cd_size;
    info.cd_offset = cd_off;
    info.multi_disk = disk != 0 && disk != 0xffff;
    info.zip64 = entries == 0xffff || cd_size == 0xffffffffu || cd_off == 0xffffffffu || disk == 0xffff;
    return info;
}

std::vector<std::string> parse_cd_blob(std::span<const unsigned char> cd) {
    std::vector<std::string> names;
    std::size_t off = 0;
    while (off + 46 <= cd.size() && names.size() < kMaxZipEntries) {
        if (!looks_sig(cd, off, 0x01, 0x02)) {
            break;
        }
        const std::uint16_t flags = le16(cd, off + 8);
        const std::uint16_t nlen = le16(cd, off + 28);
        const std::uint16_t elen = le16(cd, off + 30);
        const std::uint16_t clen = le16(cd, off + 32);
        const std::uint64_t rec = 46ull + nlen + elen + clen;
        if (off + rec > cd.size()) {
            break;
        }
        names.push_back(decode_name(cd.subspan(off + 46, nlen), flags));
        off += static_cast<std::size_t>(rec);
    }
    return names;
}

bool read_at(std::istream& in, std::uint64_t off, unsigned char* dst, std::size_t n) {
    if (n == 0) {
        return true;
    }
    if (off > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max())) {
        return false;
    }
    in.clear();
    in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
    if (!in) {
        return false;
    }
    in.read(reinterpret_cast<char*>(dst), static_cast<std::streamsize>(n));
    return static_cast<std::size_t>(in.gcount()) == n;
}

bool apply_zip64(std::span<const unsigned char> locator, std::span<const unsigned char> z64, EocdInfo& info) {
    if (locator.size() < 20 || !looks_sig(locator, 0, 0x06, 0x07)) {
        return false;
    }
    if (z64.size() < 56 || !looks_sig(z64, 0, 0x06, 0x06)) {
        return false;
    }
    const std::uint32_t disk = le32(z64, 16);
    info.multi_disk = disk != 0;
    info.entries = le64(z64, 32);
    info.cd_size = le64(z64, 40);
    info.cd_offset = le64(z64, 48);
    return true;
}

template <typename ReadFn>
ZipEntryList from_eocd(const EocdInfo& info, ReadFn&& read_fn, std::uint64_t extra_so_far, std::uint64_t file_size) {
    ZipEntryList out;
    out.extra_bytes_read = extra_so_far;
    if (info.multi_disk || info.entries == 0 || info.cd_size == 0) {
        return out;
    }
    if (info.cd_offset >= file_size) {
        return out;
    }
    const std::uint64_t want = std::min(info.cd_size, kMaxZipCdBytes);
    if (info.cd_offset + want > file_size) {
        return out;
    }
    if (want > std::numeric_limits<std::size_t>::max()) {
        return out;
    }
    std::vector<unsigned char> cd(static_cast<std::size_t>(want));
    if (!read_fn(info.cd_offset, cd.data(), cd.size())) {
        return out;
    }
    out.extra_bytes_read += cd.size();
    out.names = parse_cd_blob(cd);
    return out;
}

}  // namespace

ZipEntryList list_zip_central_directory(std::span<const unsigned char> whole) {
    ZipEntryList empty;
    const auto idx = find_eocd_in_tail(whole, whole.size());
    if (!idx) {
        return empty;
    }
    auto info = parse_eocd_fields(whole.subspan(*idx, 22));
    if (info.zip64 && *idx >= 20) {
        unsigned char z64[56];
        const auto loc = whole.subspan(*idx - 20, 20);
        if (loc.size() == 20 && looks_sig(loc, 0, 0x06, 0x07)) {
            const std::uint64_t zoff = le64(loc, 8);
            if (zoff + 56 <= whole.size()) {
                std::memcpy(z64, whole.data() + static_cast<std::size_t>(zoff), 56);
                apply_zip64(loc, std::span<const unsigned char>(z64, 56), info);
            }
        }
    }
    auto read_fn = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        if (off + n > whole.size()) {
            return false;
        }
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), n);
        return true;
    };
    auto listed = from_eocd(info, read_fn, 0, whole.size());
    listed.extra_bytes_read = 0;
    return listed;
}

ZipEntryList list_zip_central_directory(std::istream& in, std::uint64_t file_size) {
    ZipEntryList empty;
    if (file_size < 22) {
        return empty;
    }
    const std::uint64_t tail_n = std::min(file_size, static_cast<std::uint64_t>(65535 + 22));
    std::vector<unsigned char> tail(static_cast<std::size_t>(tail_n));
    if (!read_at(in, file_size - tail_n, tail.data(), tail.size())) {
        return empty;
    }
    const auto idx = find_eocd_in_tail(tail, file_size);
    if (!idx) {
        empty.extra_bytes_read = tail.size();
        return empty;
    }
    auto info = parse_eocd_fields(std::span<const unsigned char>(tail.data() + *idx, 22));
    std::uint64_t extra = tail.size();
    if (info.zip64) {
        const std::uint64_t eocd_pos = file_size - tail.size() + *idx;
        if (eocd_pos >= 20) {
            unsigned char loc[20];
            unsigned char z64[56];
            if (read_at(in, eocd_pos - 20, loc, 20)) {
                extra += 20;
                if (looks_sig(std::span<const unsigned char>(loc, 20), 0, 0x06, 0x07)) {
                    const std::uint64_t zoff = le64(std::span<const unsigned char>(loc, 20), 8);
                    if (read_at(in, zoff, z64, 56)) {
                        extra += 56;
                        apply_zip64(std::span<const unsigned char>(loc, 20),
                                    std::span<const unsigned char>(z64, 56), info);
                    }
                }
            }
        }
    }
    auto read_fn = [&](std::uint64_t off, unsigned char* dst, std::size_t n) { return read_at(in, off, dst, n); };
    return from_eocd(info, read_fn, extra, file_size);
}

}  // namespace headx::core
