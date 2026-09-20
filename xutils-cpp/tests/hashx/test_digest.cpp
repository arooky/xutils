#include "core/algorithm.hpp"
#include "core/digest.hpp"

#include <doctest/doctest.h>

#include <sstream>
#include <string>

TEST_CASE("parse_algorithm 大小写不敏感，拒绝带连字符") {
    using hashx::core::parse_algorithm;
    using hashx::core::Algorithm;

    CHECK(parse_algorithm("sha256") == Algorithm::Sha256);
    CHECK(parse_algorithm("SHA256") == Algorithm::Sha256);
    CHECK(parse_algorithm("Sha256") == Algorithm::Sha256);
    CHECK(parse_algorithm("md5") == Algorithm::Md5);
    CHECK(parse_algorithm("SHA1") == Algorithm::Sha1);
    CHECK(parse_algorithm("sha512") == Algorithm::Sha512);
    CHECK(parse_algorithm("blake3") == Algorithm::Blake3);
    CHECK(parse_algorithm("BLAKE3") == Algorithm::Blake3);
    CHECK_FALSE(parse_algorithm("sha-256").has_value());
    CHECK_FALSE(parse_algorithm("blake-3").has_value());
    CHECK_FALSE(parse_algorithm("b3").has_value());
    CHECK_FALSE(parse_algorithm("").has_value());
}

TEST_CASE("NIST 空消息 SHA-256") {
    std::istringstream in{""};
    const auto d = hashx::core::digest_stream(in, hashx::core::Algorithm::Sha256);
    REQUIRE(d.ok);
    CHECK(d.bytes == 0);
    CHECK(d.hex == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
}

TEST_CASE("NIST abc 四算法") {
    auto hex = [](hashx::core::Algorithm a) {
        std::istringstream in{"abc"};
        const auto d = hashx::core::digest_stream(in, a);
        REQUIRE(d.ok);
        CHECK(d.bytes == 3);
        return d.hex;
    };
    CHECK(hex(hashx::core::Algorithm::Md5) == "900150983cd24fb0d6963f7d28e17f72");
    CHECK(hex(hashx::core::Algorithm::Sha1) == "a9993e364706816aba3e25717850c26c9cd0d89d");
    CHECK(hex(hashx::core::Algorithm::Sha256) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    CHECK(hex(hashx::core::Algorithm::Sha512) ==
          "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a"
          "2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f");
    CHECK(hex(hashx::core::Algorithm::Blake3) ==
          "6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85");
}

TEST_CASE("BLAKE3 空消息官方向量") {
    std::istringstream in{""};
    const auto d = hashx::core::digest_stream(in, hashx::core::Algorithm::Blake3);
    REQUIRE(d.ok);
    CHECK(d.bytes == 0);
    CHECK(d.hex == "af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262");
}

TEST_CASE("分块边界长度 SHA-256") {
    for (std::size_t n : {std::size_t{0}, std::size_t{63}, std::size_t{64}, std::size_t{65}}) {
        const std::string s(n, 'a');
        std::istringstream in{s};
        const auto d = hashx::core::digest_stream(in, hashx::core::Algorithm::Sha256);
        REQUIRE(d.ok);
        CHECK(d.bytes == n);
    }
}
