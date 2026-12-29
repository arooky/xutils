#include "core/algorithm.hpp"
#include "core/gnu_checksum.hpp"

#include <doctest/doctest.h>

#include <cctype>
#include <string>

TEST_CASE("algorithm_from_hex_length") {
    using hashx::core::algorithm_from_hex_length;
    using hashx::core::algorithm_name;
    using hashx::core::Algorithm;

    CHECK(algorithm_from_hex_length(32) == Algorithm::Md5);
    CHECK(algorithm_from_hex_length(40) == Algorithm::Sha1);
    CHECK(algorithm_from_hex_length(64) == Algorithm::Sha256);
    CHECK(algorithm_from_hex_length(128) == Algorithm::Sha512);
    CHECK_FALSE(algorithm_from_hex_length(0).has_value());
    CHECK_FALSE(algorithm_from_hex_length(63).has_value());
    CHECK(std::string(algorithm_name(*algorithm_from_hex_length(64))) == "sha256");
}

TEST_CASE("looks_like_json_object 剥 BOM 与空白") {
    CHECK(hashx::core::looks_like_json_object("{"));
    CHECK(hashx::core::looks_like_json_object("  \n{"));
    const char bom[] = "\xEF\xBB\xBF{ \"tool\": \"hashx\" }";
    CHECK(hashx::core::looks_like_json_object(bom));
    CHECK_FALSE(hashx::core::looks_like_json_object("abc  file"));
    CHECK_FALSE(hashx::core::looks_like_json_object(""));
    CHECK_FALSE(hashx::core::looks_like_json_object("deac66cc  path"));
}

TEST_CASE("parse_gnu_checksum 两空格与星号") {
    constexpr const char* hex = "deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196";
    const auto two = hashx::core::parse_gnu_checksum(std::string(hex) + "  samples/a.cpp\n");
    REQUIRE(two.ok);
    CHECK(two.file.algorithm == "sha256");
    REQUIRE(two.file.files.size() == 1);
    CHECK(two.file.files[0].hash == hex);
    CHECK(two.file.files[0].path == "samples/a.cpp");

    const auto star = hashx::core::parse_gnu_checksum(std::string(hex) + " *samples/b.cpp\r\n");
    REQUIRE(star.ok);
    CHECK(star.file.files[0].path == "samples/b.cpp");

    const std::string upper_hex(hex);
    std::string upper;
    for (char c : upper_hex) {
        upper.push_back(static_cast<char>(std::toupper(static_cast<unsigned char>(c))));
    }
    const auto up = hashx::core::parse_gnu_checksum(upper + "  WinPath.cpp\n");
    REQUIRE(up.ok);
    CHECK(up.file.files[0].hash == hex);
}

TEST_CASE("GNU 行不得把带 NUL 的路径截成另一项") {
    const std::string digest(64, 'a');
    for (const auto& path : {std::string(1, '\0') + "abc", std::string("abc") + '\0' + ".bak",
                             std::string("abc") + '\0'}) {
        const auto parsed = hashx::core::parse_gnu_checksum(digest + "  ok\r\n" + digest + " *" + path);
        CHECK_FALSE(parsed.ok);
        CHECK(parsed.error_code == "invalid_manifest");
        CHECK(parsed.error_message.find("NUL") != std::string::npos);
        CHECK(parsed.file.files.empty());
    }
}

TEST_CASE("GNU 路径按平台保留可无损读取的名字") {
    const std::string digest(64, 'a');
    const std::string name = "x\xff.txt";
    const auto parsed = hashx::core::parse_gnu_checksum(digest + "  " + name + "\n");
#ifdef _WIN32
    CHECK_FALSE(parsed.ok);
    CHECK(parsed.error_code == "invalid_manifest");
#else
    REQUIRE(parsed.ok);
    CHECK(parsed.file.files[0].path == name);
#endif
    CHECK(hashx::core::parse_gnu_checksum(digest + "  x\xef\xbf\xbd.txt\n").ok);
}

TEST_CASE("parse_gnu_checksum 空行跳过、非法与混长度") {
    constexpr const char* sha = "deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196";
    constexpr const char* md5 = "900150983cd24fb0d6963f7d28e17f72";

    const auto blank = hashx::core::parse_gnu_checksum(std::string("\n\n") + sha + "  a\n\n");
    REQUIRE(blank.ok);
    CHECK(blank.file.files.size() == 1);

    const auto empty = hashx::core::parse_gnu_checksum("\n\n");
    CHECK_FALSE(empty.ok);
    CHECK(empty.error_code == "invalid_manifest");

    const auto bad = hashx::core::parse_gnu_checksum("not json\n");
    CHECK_FALSE(bad.ok);

    const auto mixed = hashx::core::parse_gnu_checksum(std::string(sha) + "  a\n" + md5 + "  b\n");
    CHECK_FALSE(mixed.ok);
    CHECK(mixed.error_message.find("多种") != std::string::npos);
}
