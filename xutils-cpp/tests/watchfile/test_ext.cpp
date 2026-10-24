#include "core/ext.hpp"

#include <doctest/doctest.h>

#include <optional>
#include <string>
#include <string_view>
#include <vector>

TEST_CASE("validate_ext_token：txt 与 .txt 合法，空与非法拒绝") {
    CHECK(watchfile::core::validate_ext_token("txt").empty());
    CHECK(watchfile::core::validate_ext_token(".txt").empty());
    CHECK(watchfile::core::validate_ext_token("TXT").empty());
    CHECK(watchfile::core::validate_ext_token("log-file").empty());
    CHECK(watchfile::core::validate_ext_token("_a").empty());
    CHECK(watchfile::core::validate_ext_token(".txt-bak").empty());
    CHECK(watchfile::core::validate_ext_token("-bak").empty());

    CHECK_FALSE(watchfile::core::validate_ext_token("").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token(".").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("..txt").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("txt.md").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token(".txt.").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("txt,md").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("*.txt").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("a b").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("文档").empty());
    CHECK_FALSE(watchfile::core::validate_ext_token("txt/md").empty());
}

TEST_CASE("normalize_extensions：精确去重并保留首次顺序") {
    std::vector<std::string> out;
    const std::vector<std::string> raw{"txt", ".txt", "TXT", ".md", "md", "log-file"};
    CHECK(watchfile::core::normalize_extensions(raw, out).empty());
    REQUIRE(out.size() == 4);
    CHECK(out[0] == "txt");
    CHECK(out[1] == "TXT");
    CHECK(out[2] == "md");
    CHECK(out[3] == "log-file");

    std::vector<std::string> kept{"untouched"};
    CHECK_FALSE(watchfile::core::normalize_extensions({"txt", "txt,md"}, kept).empty());
    REQUIRE(kept.size() == 1);
    CHECK(kept[0] == "untouched");
}

TEST_CASE("basename_last_suffix：最后后缀与无后缀边界") {
    using watchfile::core::basename_last_suffix;
    const auto as_string = [](std::string_view path) {
        const auto suffix = basename_last_suffix(path);
        return suffix ? std::string(*suffix) : std::string{};
    };
    CHECK(as_string("a.b.txt") == "txt");
    CHECK(as_string("nested/foo.bar.txt") == "txt");
    CHECK(as_string(R"(nested\foo.bar.txt)") == "txt");
    CHECK(as_string(".env.local") == "local");
    CHECK(as_string("dir.with.dots/file.md") == "md");
    CHECK(as_string(".env").empty());
    CHECK(as_string("file.").empty());
    CHECK(as_string("README").empty());
    CHECK(as_string("nested/README").empty());
    CHECK(as_string(".env.").empty());
    CHECK(as_string("").empty());
    CHECK(as_string("dir/").empty());
}

TEST_CASE("event_ext_allowed：大小写敏感，renamed 任一侧，空名单放行") {
    const std::vector<std::string> ext{"txt", "md"};
    CHECK(watchfile::core::event_ext_allowed("keep.txt", std::nullopt, ext));
    CHECK(watchfile::core::event_ext_allowed("nested/keep.md", std::nullopt, ext));
    CHECK(watchfile::core::event_ext_allowed(R"(nested\keep.txt)", std::nullopt, ext));
    CHECK_FALSE(watchfile::core::event_ext_allowed("keep.TXT", std::nullopt, ext));
    CHECK_FALSE(watchfile::core::event_ext_allowed("noise.log", std::nullopt, ext));
    CHECK_FALSE(watchfile::core::event_ext_allowed(".env", std::nullopt, {"env"}));
    CHECK(watchfile::core::event_ext_allowed("note.env", std::nullopt, {"env"}));
    CHECK_FALSE(watchfile::core::event_ext_allowed("file.", std::nullopt, {"txt"}));
    CHECK_FALSE(watchfile::core::event_ext_allowed("README", std::nullopt, {"txt"}));
    CHECK(watchfile::core::event_ext_allowed("keep.txt", std::nullopt, {}));

    CHECK(watchfile::core::event_ext_allowed("keep.txt", std::optional<std::string>{"noise.log"}, ext));
    CHECK(watchfile::core::event_ext_allowed("gone.md", std::optional<std::string>{"keep.txt"}, ext));
    CHECK(watchfile::core::event_ext_allowed("gone.bin", std::optional<std::string>{"keep.md"}, ext));
    CHECK_FALSE(watchfile::core::event_ext_allowed("gone.bin", std::optional<std::string>{"noise.log"}, ext));
    CHECK(watchfile::core::event_ext_allowed("dir/keep.TXT", std::optional<std::string>{"old.TXT"}, {"TXT"}));
}
