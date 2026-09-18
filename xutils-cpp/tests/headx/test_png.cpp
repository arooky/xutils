#include "core/png_chunks.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using headx::core::list_png_chunks;

namespace {

void put_be32(std::vector<unsigned char>& o, std::uint32_t v) {
    o.push_back(static_cast<unsigned char>((v >> 24) & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 16) & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 8) & 0xff));
    o.push_back(static_cast<unsigned char>(v & 0xff));
}

void add_chunk(std::vector<unsigned char>& o, std::string_view type, const std::vector<unsigned char>& data) {
    put_be32(o, static_cast<std::uint32_t>(data.size()));
    o.insert(o.end(), type.begin(), type.end());
    o.insert(o.end(), data.begin(), data.end());
    put_be32(o, 0);
}

std::vector<unsigned char> png_sig() {
    return {0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a};
}

std::vector<unsigned char> ihdr_data(std::uint32_t w, std::uint32_t h) {
    std::vector<unsigned char> d;
    put_be32(d, w);
    put_be32(d, h);
    d.push_back(8);
    d.push_back(2);
    d.push_back(0);
    d.push_back(0);
    d.push_back(0);
    return d;
}

std::vector<unsigned char> make_png_ihdr_only() {
    auto b = png_sig();
    add_chunk(b, "IHDR", ihdr_data(1, 1));
    return b;
}

std::vector<unsigned char> make_png_idat_iend(std::uint32_t idat_len) {
    auto b = png_sig();
    add_chunk(b, "IHDR", ihdr_data(1, 1));
    add_chunk(b, "IDAT", std::vector<unsigned char>(idat_len, 0xab));
    add_chunk(b, "IEND", {});
    return b;
}

}  // namespace

TEST_CASE("仅 IHDR → chunks 空数组") {
    const auto bytes = make_png_ihdr_only();
    const auto listed = list_png_chunks(bytes);
    CHECK(listed.chunks.empty());
    CHECK(listed.extra_bytes_read == 0);
}

TEST_CASE("IHDR + IDAT + IEND 列出后两者") {
    const auto bytes = make_png_idat_iend(12);
    const auto listed = list_png_chunks(bytes);
    REQUIRE(listed.chunks.size() == 2);
    CHECK(listed.chunks[0].type == "IDAT");
    CHECK(listed.chunks[0].length == 12);
    CHECK(listed.chunks[1].type == "IEND");
    CHECK(listed.chunks[1].length == 0);
}

TEST_CASE("截断的后续 chunk 只保留完整项") {
    auto bytes = make_png_idat_iend(12);
    bytes.resize(bytes.size() - 6);  // 截断 IEND
    const auto listed = list_png_chunks(bytes);
    REQUIRE(listed.chunks.size() == 1);
    CHECK(listed.chunks[0].type == "IDAT");
    CHECK(listed.chunks[0].length == 12);
}

TEST_CASE("可 seek 大 payload 只读头并给出 length") {
    constexpr std::uint32_t kBig = 256 * 1024;
    const auto bytes = make_png_idat_iend(kBig);
    std::stringstream in(std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size()),
                         std::ios::in | std::ios::binary);
    const auto listed = list_png_chunks(in, bytes.size(), 0);
    REQUIRE(listed.chunks.size() == 2);
    CHECK(listed.chunks[0].type == "IDAT");
    CHECK(listed.chunks[0].length == kBig);
    CHECK(listed.chunks[1].type == "IEND");
    CHECK(listed.chunks[1].length == 0);
}

TEST_CASE("第一个 chunk 不是 IHDR 则从第一个列入") {
    auto b = png_sig();
    add_chunk(b, "tEXt", {'a', 'b'});
    add_chunk(b, "IEND", {});
    const auto listed = list_png_chunks(b);
    REQUIRE(listed.chunks.size() == 2);
    CHECK(listed.chunks[0].type == "tEXt");
    CHECK(listed.chunks[0].length == 2);
    CHECK(listed.chunks[1].type == "IEND");
}

TEST_CASE("IEND 之后的数据忽略") {
    auto bytes = make_png_idat_iend(4);
    add_chunk(bytes, "tEXt", {'x'});
    const auto listed = list_png_chunks(bytes);
    REQUIRE(listed.chunks.size() == 2);
    CHECK(listed.chunks[1].type == "IEND");
}
