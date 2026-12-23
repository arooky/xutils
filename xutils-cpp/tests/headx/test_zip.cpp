#include "core/zip_cd.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <limits>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using headx::core::list_zip_central_directory;
using headx::core::ZipFinding;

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

namespace {

using Bytes = std::vector<unsigned char>;

void put_le64(Bytes& out, std::uint64_t value) {
    put_le32(out, static_cast<std::uint32_t>(value));
    put_le32(out, static_cast<std::uint32_t>(value >> 32));
}

void store64(Bytes& zip, std::size_t at, std::uint64_t value) {
    for (unsigned i = 0; i < 8; ++i) {
        zip[at + i] = static_cast<unsigned char>(value >> (8 * i));
    }
}

// 重复引用同一本地记录，独立调整目录条数和注释长度，避免解压或生成同量的数据区。
Bytes directory_sample(std::size_t count, std::size_t comment_bytes, bool zip64) {
    const auto sample = make_store_zip({{"z", ""}});
    constexpr std::size_t local = 31;
    constexpr std::size_t header = 47;
    Bytes zip(sample.begin(), sample.begin() + local);
    zip.reserve(local + count * header + comment_bytes + 98);
    for (std::size_t i = 0; i < count; ++i) {
        const auto start = zip.size();
        zip.insert(zip.end(), sample.begin() + local, sample.begin() + local + header);
        const auto comment = std::min<std::size_t>(comment_bytes, 65535);
        zip[start + 32] = static_cast<unsigned char>(comment);
        zip[start + 33] = static_cast<unsigned char>(comment >> 8);
        zip.insert(zip.end(), comment, 0);
        comment_bytes -= comment;
    }
    REQUIRE(comment_bytes == 0);
    const auto offset = zip.size();
    if (zip64) {
        put_le32(zip, 0x06064b50);
        put_le64(zip, 44);
        put_le16(zip, 45);
        put_le16(zip, 45);
        put_le32(zip, 0);
        put_le32(zip, 0);
        put_le64(zip, count);
        put_le64(zip, count);
        put_le64(zip, offset - local);
        put_le64(zip, local);
        put_le32(zip, 0x07064b50);
        put_le32(zip, 0);
        put_le64(zip, offset);
        put_le32(zip, 1);
    }
    put_le32(zip, 0x06054b50);
    put_le32(zip, 0);
    const auto n = static_cast<std::uint16_t>(zip64 ? 0xffff : count);
    put_le16(zip, n);
    put_le16(zip, n);
    put_le32(zip, zip64 ? 0xffffffffu : static_cast<std::uint32_t>(offset - local));
    put_le32(zip, zip64 ? 0xffffffffu : static_cast<std::uint32_t>(local));
    put_le16(zip, 0);
    return zip;
}

void check_finding(const Bytes& bytes, ZipFinding expected) {
    const auto memory = list_zip_central_directory(bytes);
    std::istringstream stream(std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size()));
    const auto file = list_zip_central_directory(stream, bytes.size());
    CHECK(memory.finding == expected);
    CHECK(file.finding == expected);
    CHECK(memory.names == file.names);
    CHECK(memory.extra_bytes_read == 0);
}

}  // namespace

TEST_CASE("ZIP 目录诊断区分空、输入不足和伪空") {
    auto z = empty_zip();
    check_finding(z, ZipFinding::empty_directory);
    z[20] = 1;
    check_finding(z, ZipFinding::end_not_found);
    z.push_back('!');
    check_finding(z, ZipFinding::empty_directory);
    z.insert(z.begin(), {'P', 'K', 3, 4});
    check_finding(z, ZipFinding::directory_bounds);
    z[4 + 16] = 4;
    check_finding(z, ZipFinding::directory_bounds);
    std::istringstream missing("PK");
    const auto partial = list_zip_central_directory(missing, 22);
    CHECK(partial.finding == ZipFinding::short_read);
    CHECK(partial.extra_bytes_read == 2);

    auto with_comment = make_store_zip({{"a", "x"}});
    with_comment[with_comment.size() - 2] = 22;
    const auto fake_end = empty_zip();
    with_comment.insert(with_comment.end(), fake_end.begin(), fake_end.end());
    check_finding(with_comment, ZipFinding::directory_read);
}

TEST_CASE("ZIP 目录诊断核对记录、盘号、条数并保留前一完整项") {
    auto z = directory_sample(2, 0, false);
    const auto end = z.size() - 22;
    SUBCASE("损坏第二条") {
        z[31 + 47] = 0;
        check_finding(z, ZipFinding::entry_record);
        CHECK(list_zip_central_directory(z).names.size() == 1);
    }
    SUBCASE("越界的记录长度") {
        z[31 + 29] = 255;
        check_finding(z, ZipFinding::entry_record);
    }
    SUBCASE("非法 UTF-8 标记名") {
        z[31 + 9] = 8;
        z[31 + 46] = 255;
        check_finding(z, ZipFinding::entry_record);
    }
    SUBCASE("错误数量") {
        z[end + 10] = 0;
        check_finding(z, ZipFinding::entry_count);
        z[end + 8] = 0;
        check_finding(z, ZipFinding::entry_count);
        z[end + 8] = z[end + 10] = 1;
        check_finding(z, ZipFinding::entry_count);
    }
    SUBCASE("目录跨卷") {
        z[end + 6] = 1;
        check_finding(z, ZipFinding::multi_disk);
    }
    SUBCASE("条目跨卷") {
        z[31 + 34] = 1;
        check_finding(z, ZipFinding::multi_disk);
    }
    SUBCASE("识别未支持的扩展") {
        z[31 + 47 + 2] = 5;
        z[31 + 47 + 3] = 5;
        check_finding(z, ZipFinding::directory_extension);
    }
}

TEST_CASE("ZIP64 目录诊断拒绝缺失、冲突和溢出结构") {
    auto z = directory_sample(1, 0, true);
    const auto z64 = z.size() - 98;
    const auto loc = z64 + 56;
    constexpr auto huge = std::numeric_limits<std::uint64_t>::max();
    SUBCASE("合法的单卷 ZIP64") { check_finding(z, ZipFinding::directory_read); }
    SUBCASE("缺定位器") {
        z[loc] = 0;
        check_finding(z, ZipFinding::zip64_record);
    }
    SUBCASE("定位偏移不会回绕") {
        store64(z, loc + 8, huge - 8);
        check_finding(z, ZipFinding::zip64_record);
    }
    SUBCASE("异常记录长度") {
        store64(z, z64 + 4, huge);
        check_finding(z, ZipFinding::zip64_record);
    }
    SUBCASE("目录偏移不会回绕") {
        store64(z, z64 + 48, huge - 8);
        check_finding(z, ZipFinding::directory_bounds);
    }
    SUBCASE("错误的 ZIP64 盘内数") {
        z[z64 + 24] = 2;
        check_finding(z, ZipFinding::zip64_record);
    }
    SUBCASE("多卷定位器") {
        z[loc + 16] = 2;
        check_finding(z, ZipFinding::multi_disk);
    }
}

TEST_CASE("ZIP 目录读取精确区分达到和超过两个预算") {
    const auto count = headx::core::kMaxZipEntries;
    SUBCASE("条数") {
        CHECK(list_zip_central_directory(directory_sample(65535, 0, false)).finding == ZipFinding::directory_read);
        CHECK(list_zip_central_directory(directory_sample(count, 0, true)).finding == ZipFinding::directory_read);
        const auto more = list_zip_central_directory(directory_sample(count + 1, 0, true));
        CHECK(more.finding == ZipFinding::entry_limit);
        CHECK(more.names.size() == count);
    }
    SUBCASE("中央目录字节数") {
        constexpr std::size_t items = 256;
        constexpr auto comments = headx::core::kMaxZipCdBytes - 47 * items;
        CHECK(list_zip_central_directory(directory_sample(items, comments, false)).finding == ZipFinding::directory_read);
        const auto more = list_zip_central_directory(directory_sample(items, comments + 1, false));
        CHECK(more.finding == ZipFinding::directory_limit);
        CHECK(more.names.size() == items - 1);
    }
}
