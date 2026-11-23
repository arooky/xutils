#include "core/exit_codes.hpp"
#include "core/files_from.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstring>
#include <filesystem>
#include <ios>
#include <random>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using namespace std::string_view_literals;
using hashx::core::parse_files_from;

namespace {

class ThrowAfterPrefix : public std::streambuf {
public:
    explicit ThrowAfterPrefix(std::string prefix) : prefix_(std::move(prefix)) {}

protected:
    std::streamsize xsgetn(char* s, std::streamsize n) override {
        if (!served_) {
            served_ = true;
            const auto count = std::min<std::streamsize>(n, static_cast<std::streamsize>(prefix_.size()));
            if (count > 0) {
                std::memcpy(s, prefix_.data(), static_cast<std::size_t>(count));
            }
            if (count < n) {
                throw std::ios_base::failure("模拟读取中途失败");
            }
            return count;
        }
        throw std::ios_base::failure("模拟读取中途失败");
    }

private:
    std::string prefix_;
    bool served_ = false;
};

std::string u8(const std::filesystem::path& p) {
    const auto s = p.u8string();
    return std::string(s.begin(), s.end());
}

std::vector<std::string> ok_paths(std::string_view bytes) {
    const auto r = parse_files_from(bytes);
    REQUIRE_MESSAGE(r.ok, r.message);
    return std::vector<std::string>(r.paths.begin(), r.paths.end());
}

void expect_reject(std::string_view bytes, std::string_view fragment) {
    const auto r = parse_files_from(bytes);
    CHECK_FALSE(r.ok);
    CHECK(r.paths.empty());
    CHECK_MESSAGE(r.message.find(fragment) != std::string::npos, r.message);
}

}  // namespace

TEST_CASE("files-from：LF、CRLF、混合换行与末行无换行") {
    CHECK(ok_paths("a\nb\n") == std::vector<std::string>{"a", "b"});
    CHECK(ok_paths("a\nb") == std::vector<std::string>{"a", "b"});
    CHECK(ok_paths("a\r\nb\r\n") == std::vector<std::string>{"a", "b"});
    CHECK(ok_paths("a\r\nb\nc") == std::vector<std::string>{"a", "b", "c"});
    CHECK(ok_paths("only") == std::vector<std::string>{"only"});
}

TEST_CASE("files-from：只剥一个开头 BOM") {
    CHECK(ok_paths("\xEF\xBB\xBF" "a\n") == std::vector<std::string>{"a"});
    CHECK(ok_paths("\xEF\xBB\xBF" "\xEF\xBB\xBF" "a") == std::vector<std::string>{"\xEF\xBB\xBF" "a"});
    CHECK(ok_paths("a\n\xEF\xBB\xBF" "b\n") == std::vector<std::string>{"a", "\xEF\xBB\xBF" "b"});
    expect_reject("\xEF\xBB\xBF", "为空");
}

TEST_CASE("files-from：记录原样保留，不 trim、不去引号、不展开，保序保重复") {
    const auto paths = ok_paths(" lead\ntrail \n\"q.txt\"\n'q'\n$HOME\n%TEMP%\n*.txt\n~/x\n-x\n--json\n./-\na\tb\n"
                                "中文 路径.txt\na\na\n");
    const std::vector<std::string> expected{" lead",  "trail ", "\"q.txt\"", "'q'",
                                            "$HOME",  "%TEMP%", "*.txt",     "~/x",
                                            "-x",     "--json", "./-",       "a\tb",
                                            "中文 路径.txt", "a", "a"};
    CHECK(paths == expected);
    CHECK(ok_paths(" -\n") == std::vector<std::string>{" -"});
    CHECK(ok_paths("--\n") == std::vector<std::string>{"--"});
}

TEST_CASE("files-from：空清单与空记录") {
    expect_reject("", "为空");
    expect_reject("\n", "第 1 行为空记录");
    expect_reject("\r\n", "第 1 行为空记录");
    expect_reject("a\n\n", "第 2 行为空记录");
    expect_reject("a\n\nb", "第 2 行为空记录");
    expect_reject("a\r\n\r\nb\r\n", "第 2 行为空记录");
}

TEST_CASE("files-from：精确为 - 的记录无效") {
    expect_reject("-", "第 1 行为 -");
    expect_reject("-\n", "第 1 行为 -");
    expect_reject("a\n-\r\n", "第 2 行为 -");
}

TEST_CASE("files-from：裸 CR 与 NUL") {
    expect_reject("a\rb\n", "第 1 行含裸 CR");
    expect_reject("a\r", "第 1 行含裸 CR");
    expect_reject("\r", "第 1 行含裸 CR");
    expect_reject("a\nb\r\r\n", "第 2 行含裸 CR");
    expect_reject("a\0b\n"sv, "第 1 行含 NUL");
    expect_reject("a\n\0"sv, "第 2 行含 NUL");
}

TEST_CASE("files-from：严格 UTF-8") {
    CHECK(ok_paths("\xF0\x9F\x98\x80\n") == std::vector<std::string>{"\xF0\x9F\x98\x80"});
    CHECK(ok_paths("\xEF\xBF\xBF\n").size() == 1);
    expect_reject("\xFF\n", "不是合法 UTF-8");
    expect_reject("\x80\n", "不是合法 UTF-8");
    expect_reject("\xC0\xAF\n", "不是合法 UTF-8");
    expect_reject("\xE0\x80\xAF\n", "不是合法 UTF-8");
    expect_reject("\xED\xA0\x80\n", "不是合法 UTF-8");
    expect_reject("\xF4\x90\x80\x80\n", "不是合法 UTF-8");
    expect_reject("\xE4\xB8", "不是合法 UTF-8");
    expect_reject("\xE4\xB8\n", "不是合法 UTF-8");
    expect_reject("ok\n\xFE\n", "第 2 行不是合法 UTF-8");
    expect_reject("\xEF\xBB\n", "不是合法 UTF-8");
}

TEST_CASE("files-from：读取失败为 io_error/1，解析失败为 invalid_input/3") {
    hashx::core::StreamRead failed;
    const auto io = hashx::core::files_from_read(failed, "x");
    CHECK_FALSE(io.ok);
    CHECK(io.exit_code == hashx::core::kExitNo);
    CHECK(io.error_code == "io_error");

    hashx::core::StreamRead bad{true, "a\n\n"};
    const auto invalid = hashx::core::files_from_read(bad, "x");
    CHECK(invalid.exit_code == hashx::core::kExitInvalid);
    CHECK(invalid.error_code == "invalid_input");
    CHECK(invalid.paths.empty());

    std::istringstream good("a\r\nb");
    const auto loaded = hashx::core::load_files_from_stream(good, "x");
    CHECK(loaded.ok);
    CHECK(loaded.exit_code == hashx::core::kExitOk);
    CHECK(loaded.paths == std::vector<std::string>{"a", "b"});
}

TEST_CASE("files-from：读到一半失败不泄露已解析前缀") {
    ThrowAfterPrefix buf("valid.txt\nother.txt\n");
    std::istream in(&buf);
    const auto r = hashx::core::load_files_from_stream(in, "x");
    CHECK_FALSE(r.ok);
    CHECK(r.exit_code == hashx::core::kExitNo);
    CHECK(r.error_code == "io_error");
    CHECK(r.paths.empty());
}

TEST_CASE("files-from：清单路径为空、不存在或是目录") {
    const auto empty = hashx::core::load_files_from("");
    CHECK(empty.exit_code == hashx::core::kExitInvalid);
    CHECK(empty.error_code == "invalid_input");

    std::random_device rd;
    const auto dir = std::filesystem::temp_directory_path() / ("hashx-ff-unit-" + std::to_string(rd()));
    std::filesystem::create_directories(dir);
    const auto missing = hashx::core::load_files_from(u8(dir / "missing.txt"));
    CHECK(missing.exit_code == hashx::core::kExitNotFound);
    CHECK(missing.error_code == "not_found");
    const auto as_dir = hashx::core::load_files_from(u8(dir));
    CHECK(as_dir.exit_code == hashx::core::kExitInvalid);
    CHECK(as_dir.error_code == "invalid_input");
    std::error_code ec;
    std::filesystem::remove_all(dir, ec);
}

namespace {

std::vector<std::string> ok_nul(std::string_view bytes) {
    const auto r = hashx::core::parse_files0_from(bytes);
    REQUIRE_MESSAGE(r.ok, r.message);
    return std::vector<std::string>(r.paths.begin(), r.paths.end());
}

void expect_nul_reject(std::string_view bytes, std::string_view fragment) {
    const auto r = hashx::core::parse_files0_from(bytes);
    CHECK_FALSE(r.ok);
    CHECK(r.paths.empty());
    CHECK_MESSAGE(r.message.find(fragment) != std::string::npos, r.message);
}

}  // namespace

TEST_CASE("files0-from：末尾 NUL、保序保重复，CR/LF 与 BOM 留在路径里") {
    CHECK(ok_nul("a\0b\0"sv) == std::vector<std::string>{"a", "b"});
    CHECK(ok_nul("only\0"sv) == std::vector<std::string>{"only"});
    CHECK(ok_nul("a\0a\0"sv) == std::vector<std::string>{"a", "a"});
    CHECK(ok_nul("a\r\nb\0c\n\0"sv) == std::vector<std::string>{"a\r\nb", "c\n"});
    CHECK(ok_nul(std::string_view("\xEF\xBB\xBF" "a\0", 5)) == std::vector<std::string>{"\xEF\xBB\xBF" "a"});
    CHECK(ok_nul(" a \0\"q\"\0"sv) == std::vector<std::string>{" a ", "\"q\""});
    CHECK(ok_nul("./-\0-x\0"sv) == std::vector<std::string>{"./-", "-x"});
    CHECK(ok_nul("中文 名.txt\0"sv) == std::vector<std::string>{"中文 名.txt"});
}

TEST_CASE("files0-from：空输入、连续 NUL、缺末尾 NUL、非法 UTF-8、记录 -") {
    expect_nul_reject("", "为空");
    expect_nul_reject("\0"sv, "第 1 条为空记录");
    expect_nul_reject("a\0\0"sv, "第 2 条为空记录");
    expect_nul_reject("\0a\0"sv, "第 1 条为空记录");
    expect_nul_reject("a", "不以 NUL 结尾");
    expect_nul_reject("a\0b"sv, "不以 NUL 结尾");
    expect_nul_reject("a\0\xFF"sv, "不以 NUL 结尾");
    expect_nul_reject("\xFF\0"sv, "第 1 条不是合法 UTF-8");
    expect_nul_reject("a\0\xFF\0"sv, "第 2 条不是合法 UTF-8");
    expect_nul_reject("\xC0\xAF\0"sv, "不是合法 UTF-8");
    expect_nul_reject("\xED\xA0\x80\0"sv, "不是合法 UTF-8");
    expect_nul_reject("\xE4\xB8\0"sv, "不是合法 UTF-8");
    expect_nul_reject("-\0"sv, "第 1 条为 -");
    expect_nul_reject("a\0-\0"sv, "第 2 条为 -");
    const auto prefix = hashx::core::parse_files0_from("keep\0\xFF\0"sv);
    CHECK_FALSE(prefix.ok);
    CHECK(prefix.paths.empty());
}
