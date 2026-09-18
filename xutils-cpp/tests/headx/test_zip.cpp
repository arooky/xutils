#include "core/zip_cd.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using headx::core::list_zip_central_directory;

namespace {

void put_le16(std::vector<unsigned char>& o, std::uint16_t v) {
    o.push_back(static_cast<unsigned char>(v & 0xff));
    o.push_back(static_cast<unsigned char>((v >> 8) & 0xff));
}

void put_le32(std::vector<unsigned char>& o, std::uint32_t v) {
    put_le16(o, static_cast<std::uint16_t>(v & 0xffff));
    put_le16(o, static_cast<std::uint16_t>((v >> 16) & 0xffff));
}

std::uint32_t crc32_ieee(std::string_view data) {
    std::uint32_t c = 0xffffffffu;
    for (unsigned char b : data) {
        c ^= b;
        for (int i = 0; i < 8; ++i) {
            c = (c & 1u) ? (c >> 1) ^ 0xedb88320u : (c >> 1);
        }
    }
    return ~c;
}

struct ZipItem {
    std::string name;
    std::string data;
    bool utf8 = false;
};

std::vector<unsigned char> make_store_zip(const std::vector<ZipItem>& items) {
    std::vector<unsigned char> local;
    std::vector<unsigned char> cd;
    for (const auto& it : items) {
        const auto local_off = static_cast<std::uint32_t>(local.size());
        const std::uint16_t flags = it.utf8 ? 0x0800 : 0;
        const auto crc = crc32_ieee(it.data);
        const auto sz = static_cast<std::uint32_t>(it.data.size());
        const auto nlen = static_cast<std::uint16_t>(it.name.size());

        local.insert(local.end(), {'P', 'K', 0x03, 0x04});
        put_le16(local, 20);
        put_le16(local, flags);
        put_le16(local, 0);
        put_le16(local, 0);
        put_le16(local, 0);
        put_le32(local, crc);
        put_le32(local, sz);
        put_le32(local, sz);
        put_le16(local, nlen);
        put_le16(local, 0);
        local.insert(local.end(), it.name.begin(), it.name.end());
        local.insert(local.end(), it.data.begin(), it.data.end());

        cd.insert(cd.end(), {'P', 'K', 0x01, 0x02});
        put_le16(cd, 20);
        put_le16(cd, 20);
        put_le16(cd, flags);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le32(cd, crc);
        put_le32(cd, sz);
        put_le32(cd, sz);
        put_le16(cd, nlen);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le16(cd, 0);
        put_le32(cd, 0);
        put_le32(cd, local_off);
        cd.insert(cd.end(), it.name.begin(), it.name.end());
    }

    const auto cd_off = static_cast<std::uint32_t>(local.size());
    const auto cd_sz = static_cast<std::uint32_t>(cd.size());
    local.insert(local.end(), cd.begin(), cd.end());
    local.insert(local.end(), {'P', 'K', 0x05, 0x06});
    put_le16(local, 0);
    put_le16(local, 0);
    put_le16(local, static_cast<std::uint16_t>(items.size()));
    put_le16(local, static_cast<std::uint16_t>(items.size()));
    put_le32(local, cd_sz);
    put_le32(local, cd_off);
    put_le16(local, 0);
    return local;
}

std::vector<unsigned char> empty_zip() {
    std::vector<unsigned char> z{'P', 'K', 0x05, 0x06};
    z.resize(22, 0);
    return z;
}

}  // namespace

TEST_CASE("空 ZIP（仅 EOCD）→ 文件名列表为空") {
    const auto z = empty_zip();
    const auto listed = list_zip_central_directory(z);
    CHECK(listed.names.empty());
}

TEST_CASE("store ZIP 列出 hello.txt 与 dir/") {
    const auto z = make_store_zip({
        {"hello.txt", "hi"},
        {"dir/", ""},
    });
    const auto listed = list_zip_central_directory(z);
    REQUIRE(listed.names.size() == 2);
    CHECK(listed.names[0] == "hello.txt");
    CHECK(listed.names[1] == "dir/");
}

TEST_CASE("UTF-8 标志位文件名原样保留") {
    const std::string name = "你好.txt";
    const auto z = make_store_zip({{name, "x", true}});
    const auto listed = list_zip_central_directory(z);
    REQUIRE(listed.names.size() == 1);
    CHECK(listed.names[0] == name);
}

TEST_CASE("Latin-1 文件名映射到 UTF-8") {
    std::string name(1, static_cast<char>(0xe9));
    name += ".txt";
    const auto z = make_store_zip({{name, "x", false}});
    const auto listed = list_zip_central_directory(z);
    REQUIRE(listed.names.size() == 1);
    CHECK(listed.names[0] == "\xC3\xA9.txt");
}

TEST_CASE("可 seek 流与内存缓冲列出同一组名字") {
    const auto z = make_store_zip({{"a.txt", "A"}, {"b.txt", "B"}});
    std::istringstream ss(std::string(reinterpret_cast<const char*>(z.data()), z.size()), std::ios::binary);
    const auto from_mem = list_zip_central_directory(z);
    const auto from_stream = list_zip_central_directory(ss, z.size());
    CHECK(from_mem.names == from_stream.names);
    REQUIRE(from_stream.names.size() == 2);
    CHECK(from_stream.names[0] == "a.txt");
    CHECK(from_stream.names[1] == "b.txt");
}

TEST_CASE("损坏中央目录 → 空列表") {
    auto z = make_store_zip({{"a.txt", "A"}});
    // 破坏 EOCD 签名
    z[z.size() - 22] = 0;
    const auto listed = list_zip_central_directory(z);
    CHECK(listed.names.empty());
}
