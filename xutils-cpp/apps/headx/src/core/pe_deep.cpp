#include "pe_deep.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <optional>
#include <vector>

namespace headx::core {
namespace {

constexpr std::size_t kCoffSize = 20;
constexpr std::size_t kSectionSize = 40;
constexpr std::size_t kImportDescSize = 20;
constexpr std::size_t kMaxDllName = 260;

std::uint16_t le16(const unsigned char* p) {
    return static_cast<std::uint16_t>(p[0] | (static_cast<unsigned>(p[1]) << 8));
}

std::uint32_t le32(const unsigned char* p) {
    return static_cast<std::uint32_t>(p[0] | (static_cast<unsigned>(p[1]) << 8) |
                                      (static_cast<unsigned>(p[2]) << 16) |
                                      (static_cast<unsigned>(p[3]) << 24));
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
    return in && static_cast<std::size_t>(in.gcount()) == n;
}

void account(PeDeepList& out, std::uint64_t off, std::size_t n, std::uint64_t already_read) {
    const std::uint64_t end = off + n;
    if (end <= already_read) {
        return;
    }
    if (off >= already_read) {
        out.extra_bytes_read += n;
    } else {
        out.extra_bytes_read += end - already_read;
    }
}

std::string section_name(const unsigned char* raw8) {
    std::size_t n = 8;
    while (n > 0 && raw8[n - 1] == 0) {
        --n;
    }
    return std::string(reinterpret_cast<const char*>(raw8), n);
}

bool desc_is_null(const unsigned char* d) {
    for (std::size_t i = 0; i < kImportDescSize; ++i) {
        if (d[i] != 0) {
            return false;
        }
    }
    return true;
}

struct SectionRaw {
    output::PeSection listed;
    std::uint32_t virtual_address = 0;
    std::uint32_t pointer_to_raw = 0;
    std::uint32_t virtual_size = 0;
    std::uint32_t raw_size = 0;
};

std::optional<std::uint64_t> rva_to_off(const std::vector<SectionRaw>& secs, std::uint32_t rva) {
    const auto rva64 = static_cast<std::uint64_t>(rva);
    for (const auto& s : secs) {
        const auto span = static_cast<std::uint64_t>(std::max(s.virtual_size, s.raw_size));
        if (span == 0) {
            continue;
        }
        const auto va = static_cast<std::uint64_t>(s.virtual_address);
        // 区间上界用 64 位：virtual_address + span 在 uint32 上会回绕，把高位 RVA 判出区间。
        if (rva64 >= va && rva64 - va < span) {
            return static_cast<std::uint64_t>(s.pointer_to_raw) + (rva64 - va);
        }
    }
    return std::nullopt;
}

template <typename ReadN>
PeDeepList parse(ReadN&& read_n, std::uint64_t file_size, std::uint64_t already_read) {
    PeDeepList out;
    if (file_size < 0x40) {
        return out;
    }
    unsigned char dos[0x40];
    if (!read_n(0, dos, 0x40)) {
        return out;
    }
    account(out, 0, 0x40, already_read);
    if (dos[0] != 'M' || dos[1] != 'Z') {
        return out;
    }
    const std::uint32_t lfanew = le32(dos + 0x3c);
    if (lfanew < 0x40) {
        return out;
    }
    const std::uint64_t sig_off = lfanew;
    if (sig_off > file_size || file_size - sig_off < 4 + kCoffSize) {
        return out;
    }
    unsigned char sig_coff[4 + kCoffSize];
    if (!read_n(sig_off, sig_coff, sizeof(sig_coff))) {
        return out;
    }
    account(out, sig_off, sizeof(sig_coff), already_read);
    if (!(sig_coff[0] == 'P' && sig_coff[1] == 'E' && sig_coff[2] == 0 && sig_coff[3] == 0)) {
        return out;
    }
    const unsigned char* coff = sig_coff + 4;
    const std::uint16_t nsec = le16(coff + 2);
    const std::uint16_t opt_size = le16(coff + 16);
    const std::uint64_t opt_off = sig_off + 4 + kCoffSize;
    if (opt_size < 2 || opt_off > file_size || file_size - opt_off < opt_size) {
        return out;
    }

    std::vector<unsigned char> opt(opt_size);
    if (!read_n(opt_off, opt.data(), opt_size)) {
        return out;
    }
    account(out, opt_off, opt_size, already_read);

    const std::uint64_t sect_off = opt_off + opt_size;
    const std::uint16_t nsec_use = static_cast<std::uint16_t>(std::min<std::size_t>(nsec, kMaxPeSections));
    std::vector<SectionRaw> secs;
    secs.reserve(nsec_use);
    for (std::uint16_t i = 0; i < nsec_use; ++i) {
        const std::uint64_t off = sect_off + static_cast<std::uint64_t>(i) * kSectionSize;
        if (off > file_size || file_size - off < kSectionSize) {
            break;
        }
        unsigned char sh[kSectionSize];
        if (!read_n(off, sh, kSectionSize)) {
            break;
        }
        account(out, off, kSectionSize, already_read);
        SectionRaw s;
        s.listed.name = section_name(sh);
        s.listed.virtual_size = le32(sh + 8);
        s.listed.raw_size = le32(sh + 16);
        s.virtual_size = s.listed.virtual_size;
        s.virtual_address = le32(sh + 12);
        s.raw_size = s.listed.raw_size;
        s.pointer_to_raw = le32(sh + 20);
        out.sections.push_back(s.listed);
        secs.push_back(s);
    }

    const std::uint16_t magic = le16(opt.data());
    std::size_t dd_off = 0;
    if (magic == 0x10b) {
        dd_off = 96;
    } else if (magic == 0x20b) {
        dd_off = 112;
    } else {
        return out;
    }
    if (opt_size < dd_off + 4) {
        return out;
    }
    const std::uint32_t n_rva = le32(opt.data() + (magic == 0x10b ? 92 : 108));
    if (n_rva < 2 || opt_size < dd_off + 16) {
        return out;
    }
    const std::uint32_t import_rva = le32(opt.data() + dd_off + 8);
    const std::uint32_t import_size = le32(opt.data() + dd_off + 12);
    if (import_rva == 0 || import_size < kImportDescSize) {
        return out;
    }
    const auto import_off = rva_to_off(secs, import_rva);
    if (!import_off) {
        return out;
    }

    const std::size_t max_desc = static_cast<std::size_t>(import_size / kImportDescSize);
    for (std::size_t i = 0; i < max_desc && out.imports.size() < kMaxPeImports; ++i) {
        const std::uint64_t off = *import_off + i * kImportDescSize;
        if (off > file_size || file_size - off < kImportDescSize) {
            break;
        }
        unsigned char desc[kImportDescSize];
        if (!read_n(off, desc, kImportDescSize)) {
            break;
        }
        account(out, off, kImportDescSize, already_read);
        if (desc_is_null(desc)) {
            break;
        }
        const std::uint32_t name_rva = le32(desc + 12);
        if (name_rva == 0) {
            break;
        }
        const auto name_off = rva_to_off(secs, name_rva);
        if (!name_off) {
            continue;
        }
        unsigned char namebuf[kMaxDllName + 1];
        std::size_t got = 0;
        const std::uint64_t noff = *name_off;
        if (noff >= file_size) {
            continue;
        }
        const std::size_t want = static_cast<std::size_t>(
            std::min<std::uint64_t>(kMaxDllName, file_size - noff));
        if (!read_n(noff, namebuf, want)) {
            continue;
        }
        account(out, noff, want, already_read);
        namebuf[want] = 0;
        while (got < want && namebuf[got] != 0) {
            ++got;
        }
        if (got == 0) {
            continue;
        }
        out.imports.emplace_back(reinterpret_cast<const char*>(namebuf), got);
    }
    return out;
}

}  // namespace

PeDeepList list_pe_deep(std::span<const unsigned char> whole) {
    auto read_n = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        if (n == 0) {
            return true;
        }
        if (off > whole.size() || whole.size() - static_cast<std::size_t>(off) < n) {
            return false;
        }
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), n);
        return true;
    };
    auto listed = parse(read_n, whole.size(), whole.size());
    listed.extra_bytes_read = 0;
    return listed;
}

PeDeepList list_pe_deep(std::istream& in, std::uint64_t file_size, std::uint64_t already_read) {
    auto read_n = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        return read_at(in, off, dst, n);
    };
    return parse(read_n, file_size, already_read);
}

}  // namespace headx::core
