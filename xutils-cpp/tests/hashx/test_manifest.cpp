#include "core/fsx.hpp"
#include "core/gnu_checksum.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>

#include <string>
#include <sstream>

namespace {

std::string manifest_with_files(std::string_view files_json) {
    std::string text = R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","algorithm":"sha256","root":".","files":)";
    text.append(files_json);
    text.append("}}");
    return text;
}

hashx::output::ParsedManifest parse_files(std::string_view files_json) {
    return hashx::output::parse_manifest_envelope(manifest_with_files(files_json));
}

}  // namespace

TEST_CASE("JSON manifest 相对路径：合法、绝对与 ..") {
    using hashx::core::is_json_manifest_relative_path;
    CHECK(is_json_manifest_relative_path("a.txt"));
    CHECK(is_json_manifest_relative_path("dir/a.txt"));
    CHECK(is_json_manifest_relative_path("dir/./a.txt"));
    CHECK_FALSE(is_json_manifest_relative_path(""));
    CHECK_FALSE(is_json_manifest_relative_path(".."));
    CHECK_FALSE(is_json_manifest_relative_path("../secret"));
    CHECK_FALSE(is_json_manifest_relative_path("a/../../secret"));
    CHECK_FALSE(is_json_manifest_relative_path("foo/../bar"));
    CHECK_FALSE(is_json_manifest_relative_path("/abs/secret"));
#ifdef _WIN32
    CHECK(is_json_manifest_relative_path("dir\\a.txt"));
    CHECK_FALSE(is_json_manifest_relative_path("dir\\..\\a.txt"));
    CHECK_FALSE(is_json_manifest_relative_path("C:/abs.txt"));
    CHECK_FALSE(is_json_manifest_relative_path("C:\\abs.txt"));
    CHECK_FALSE(is_json_manifest_relative_path("\\\\server\\share\\a.txt"));
    CHECK_FALSE(is_json_manifest_relative_path("C:relative.txt"));
#endif
}

TEST_CASE("parse_manifest_envelope 合法相对路径") {
    const auto ok = parse_files(R"([{"path":"dir/a.txt","size":3,"hash":"ab"}])");
    CHECK(ok.ok);
    REQUIRE(ok.report.files.size() == 1);
    CHECK(ok.report.files[0].path == "dir/a.txt");
    CHECK(ok.report.files[0].size == 3);
    CHECK(ok.report.files[0].hash == "ab");
}

TEST_CASE("verify spill 外存清单仍区分未声明大小和零字节") {
    std::string rows = "[";
    for (int i = 0; i < 1030; ++i) {
        if (i) rows += ',';
        rows += R"({"path":"file)" + std::to_string(i) + R"(","hash":"abc")";
        rows += (i % 2) ? R"(,"size":0})" : "}";
    }
    const auto parsed = parse_files(rows + "]");
    REQUIRE(parsed.ok);
    REQUIRE(parsed.report.files.size() == 1030);
    CHECK_FALSE(parsed.report.files[0].has_size);
    CHECK(parsed.report.files[1].has_size);
    CHECK_FALSE(parsed.report.files[1028].has_size);
    CHECK(parsed.report.files[1029].has_size);
    CHECK(parsed.report.files[1029].size == 0);
}

TEST_CASE("parse_manifest_envelope 非对象 files 项与错误字段类型") {
    const char* bad_items[] = {
        R"([1])",
        R"(["nope"])",
        R"([null])",
        R"([[]])",
    };
    for (const char* item : bad_items) {
        const auto parsed = parse_files(item);
        CHECK_FALSE(parsed.ok);
        CHECK(parsed.error_code == "invalid_manifest");
    }

    const char* bad_docs[] = {
        R"({"tool":1,"command":"manifest","result":{"schema":"hashx/manifest/v1","files":[]}})",
        R"({"tool":"hashx","command":true,"result":{"schema":"hashx/manifest/v1","files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":[]})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":1,"files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","algorithm":1,"files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","root":1,"files":[]}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":{}}})",
        R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v1","files":"x"}})",
    };
    for (const char* doc : bad_docs) {
        const auto parsed = hashx::output::parse_manifest_envelope(doc);
        CHECK_FALSE(parsed.ok);
        CHECK(parsed.error_code == "invalid_manifest");
    }

    const auto bad_path_type = parse_files(R"([{"path":1,"size":1,"hash":"ab"}])");
    CHECK_FALSE(bad_path_type.ok);
    CHECK(bad_path_type.error_code == "invalid_manifest");

    const auto bad_size = parse_files(R"([{"path":"a.txt","size":"3","hash":"ab"}])");
    CHECK_FALSE(bad_size.ok);
    CHECK(bad_size.error_code == "invalid_manifest");

    const auto bad_hash = parse_files(R"([{"path":"a.txt","size":3,"hash":1}])");
    CHECK_FALSE(bad_hash.ok);
    CHECK(bad_hash.error_code == "invalid_manifest");

    const auto neg_size = parse_files(R"([{"path":"a.txt","size":-1,"hash":"ab"}])");
    CHECK_FALSE(neg_size.ok);
    CHECK(neg_size.error_code == "invalid_manifest");
}

TEST_CASE("verify 拒绝缺项、非成功、字段重复及计数矛盾的 v1 清单") {
    for (const auto fields : {
            R"("schema":"hashx/manifest/v1")",
            R"("schema":"hashx/manifest/v1","files":[{"path":"a","size":1}])",
            R"("schema":"hashx/manifest/v1","files":[{"path":"a","hash":""}])",
            R"("schema":"hashx/manifest/v1","files":[],"files":[])",
            R"("schema":"hashx/manifest/v1","files":[],"errors":[{"path":"b"}])",
            R"("schema":"hashx/manifest/v1","files":[],"errors":null)",
            R"("schema":"hashx/manifest/v1","files":[],"file_count":1)",
            R"("schema":"hashx/manifest/v1","files":[],"file_count":"0")",
            R"("schema":"hashx/manifest/v1","files":[],"directory_count":0)",
            R"("schema":"hashx/manifest/v1","files":[],"root":"bad\u0000name")"}) {
        CAPTURE(fields);
        std::string doc = R"({"tool":"hashx","command":"manifest","result":{)";
        const auto parsed = hashx::output::parse_manifest_envelope(doc + fields + "}}");
        CHECK_FALSE(parsed.ok);
        CHECK(parsed.error_code == "invalid_manifest");
    }
    for (const auto failure : {R"("ok":false)", R"("error":{"code":"partial_failure"})"}) {
        const auto doc = std::string("{") + failure + "," + manifest_with_files("[]").substr(1);
        CHECK_FALSE(hashx::output::parse_manifest_envelope(doc).ok);
    }
}

TEST_CASE("parse_manifest_envelope 拒绝绝对路径与 ..") {
    const auto abs_posix = parse_files(R"([{"path":"/etc/passwd","size":1,"hash":"ab"}])");
    CHECK_FALSE(abs_posix.ok);
    CHECK(abs_posix.error_code == "invalid_manifest");

    const auto parent = parse_files(R"([{"path":"../secret","size":1,"hash":"ab"}])");
    CHECK_FALSE(parent.ok);
    CHECK(parent.error_code == "invalid_manifest");

    const auto nested = parse_files(R"([{"path":"a/../../secret","size":1,"hash":"ab"}])");
    CHECK_FALSE(nested.ok);
    CHECK(nested.error_code == "invalid_manifest");

#ifdef _WIN32
    const auto drive = parse_files(R"([{"path":"C:/outside.txt","size":1,"hash":"ab"}])");
    CHECK_FALSE(drive.ok);
    CHECK(drive.error_code == "invalid_manifest");
#endif
}

TEST_CASE("parse_gnu_checksum 仍接受绝对路径") {
    constexpr const char* hex = "deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196";
    const auto win = hashx::core::parse_gnu_checksum(std::string(hex) + "  C:/abs/file.txt\n");
    CHECK(win.ok);
    REQUIRE(win.file.files.size() == 1);
    CHECK(win.file.files[0].path == "C:/abs/file.txt");

    const auto posix = hashx::core::parse_gnu_checksum(std::string(hex) + "  /tmp/abs.txt\n");
    CHECK(posix.ok);
    CHECK(posix.file.files[0].path == "/tmp/abs.txt");
}

TEST_CASE("v2 拒绝不完整结构，离线清单必须完整且摘要有效") {
    const auto offline = [](std::string text) {
        std::istringstream input{std::move(text)};
        return hashx::output::parse_manifest_stream(input, true);
    };
    for (const auto files : {R"([{"path":"x","size":0,"hash":"zz"}])", R"([{"path":"x","size":0}])",
                             R"([{"path":"x","size":0,"size":1,"hash":"00"}])"}) {
        CHECK_FALSE(offline(manifest_with_files(files)).ok);
    }
    const std::string v2 = R"({"tool":"hashx","command":"manifest","result":{"schema":"hashx/manifest/v2","root":".","algorithm":"md5","files":[],"directory_count":1,"directories":)";
    CHECK(offline(v2 + R"(["empty"]}})").ok);
    CHECK_FALSE(offline(v2 + R"(["missing/child"]}})").ok);
    CHECK_FALSE(offline(v2 + R"(["."]}})").ok);
    CHECK_FALSE(offline(v2 + R"([false]}})").ok);
    CHECK_FALSE(offline(v2 + R"(["empty"],"errors":[{}]}})").ok);
    CHECK_FALSE(offline(v2 + R"(["a"],"directories":["empty"]}})").ok);
}
