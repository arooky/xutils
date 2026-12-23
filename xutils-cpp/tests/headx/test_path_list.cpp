#include "core/path_list.hpp"

#include <ostream>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

using headx::core::PathList;

TEST_CASE("清单单项按原始字节计，96 KiB 不含 NUL，UTF-8 可跨块") {
    std::string path(65535, 'x');
    path += "界";
    path.resize(96 * 1024, 'y');
    const std::string_view bytes(path);
    PathList list;
    REQUIRE_FALSE(list.append(bytes.substr(0, 65536)).has_value());
    REQUIRE_FALSE(list.append(bytes.substr(65536)).has_value());
    REQUIRE_FALSE(list.append(std::string_view("\0", 1)).has_value());
    REQUIRE_FALSE(list.finish().has_value());
    REQUIRE(list.paths.size() == 1);
    CHECK(list.paths[0] == path);

    PathList over;
    REQUIRE_FALSE(over.append(path).has_value());
    const auto error = over.append("x");
    REQUIRE(error.has_value());
    CHECK(std::string_view(error->code) == "invalid_path");
    CHECK(std::string_view(error->message).find("96 KiB") != std::string_view::npos);
}

TEST_CASE("清单累计 16 MiB 含每个终止 NUL，超出一字节即拒绝") {
    PathList list;
    std::string block(65536, 'a');
    block.back() = '\0';
    for (int i = 0; i < 255; ++i) {
        REQUIRE_FALSE(list.append(block).has_value());
    }
    SUBCASE("同一读块内先出现的坏编码优先于累计超限") {
        REQUIRE_FALSE(list.append(std::string_view("x\0", 2)).has_value());
        block[0] = '\xff';
        block[1] = '\0';
        const auto error = list.append(block);
        REQUIRE(error.has_value());
        CHECK(std::string_view(error->code) == "invalid_encoding");
    }
    SUBCASE("完整记录恰到累计上限") {
        REQUIRE_FALSE(list.append(block).has_value());
        REQUIRE_FALSE(list.finish().has_value());
        REQUIRE(list.paths.size() == 256);
        CHECK(list.paths.back().size() == 65535);
        const auto error = list.append("x");
        REQUIRE(error.has_value());
        CHECK(std::string_view(error->message).find("16 MiB") != std::string_view::npos);
    }
}

TEST_CASE("清单中重复短路径逐项计数，100000 项可用，下一项拒绝") {
    PathList list;
    std::string block;
    for (int i = 0; i < 1000; ++i) block.append("x\0", 2);
    for (int i = 0; i < 100; ++i) {
        REQUIRE_FALSE(list.append(block).has_value());
    }
    REQUIRE_FALSE(list.finish().has_value());
    REQUIRE(list.paths.size() == 100000);
    CHECK(list.paths.front() == "x");
    CHECK(list.paths.back() == "x");
    const auto error = list.append(std::string_view("x\0", 2));
    REQUIRE(error.has_value());
    CHECK(std::string_view(error->message).find("100000") != std::string_view::npos);
}
