#include "png_chunks.hpp"

#include <cstring>
#include <limits>

namespace headx::core {
namespace {

constexpr std::size_t kPngSig = 8;

std::uint32_t be32(const unsigned char* p) {
    return (static_cast<std::uint32_t>(p[0]) << 24) | (static_cast<std::uint32_t>(p[1]) << 16) |
           (static_cast<std::uint32_t>(p[2]) << 8) | static_cast<std::uint32_t>(p[3]);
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

template <typename ReadHdr>
PngChunkList walk(ReadHdr&& read_hdr, std::uint64_t file_size, std::uint64_t already_read) {
    PngChunkList out;
    if (file_size < kPngSig) {
        return out;
    }
    std::uint64_t pos = kPngSig;
    bool first = true;
    while (out.chunks.size() < kMaxPngChunks) {
        if (pos > file_size || file_size - pos < 8) {
            break;
        }
        unsigned char hdr[8];
        if (!read_hdr(pos, hdr)) {
            break;
        }
        if (pos >= already_read) {
            out.extra_bytes_read += 8;
        } else if (pos + 8 > already_read) {
            out.extra_bytes_read += (pos + 8) - already_read;
        }
        const std::uint32_t length = be32(hdr);
        const std::string type(reinterpret_cast<const char*>(hdr + 4), 4);
        const std::uint64_t need = 12ull + static_cast<std::uint64_t>(length);
        if (file_size - pos < need) {
            break;
        }
        if (!(first && type == "IHDR")) {
            out.chunks.push_back(output::PngChunk{type, length});
        }
        first = false;
        if (type == "IEND") {
            break;
        }
        pos += need;
    }
    return out;
}

}  // namespace

PngChunkList list_png_chunks(std::span<const unsigned char> whole) {
    auto read_hdr = [&](std::uint64_t off, unsigned char* dst) {
        if (off + 8 > whole.size()) {
            return false;
        }
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), 8);
        return true;
    };
    auto listed = walk(read_hdr, whole.size(), whole.size());
    listed.extra_bytes_read = 0;
    return listed;
}

PngChunkList list_png_chunks(std::istream& in, std::uint64_t file_size, std::uint64_t already_read) {
    auto read_hdr = [&](std::uint64_t off, unsigned char* dst) { return read_at(in, off, dst, 8); };
    return walk(read_hdr, file_size, already_read);
}

}  // namespace headx::core
