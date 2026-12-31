#include "core/fsx.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <sstream>
#include <streambuf>

namespace {
class FailedBuffer final : public std::streambuf {
public:
    explicit FailedBuffer(int mode) : mode_(mode) {}
private:
    std::streamsize xsputn(const char*, std::streamsize size) override {
        return mode_ == 2 ? size : mode_ == 1 && size > 0 ? size - 1 : 0;
    }
    int_type overflow(int_type ch) override {
        return mode_ == 2 ? traits_type::not_eof(ch) : traits_type::eof();
    }
    int sync() override { return mode_ == 2 ? -1 : 0; }
    int mode_;
};
}

TEST_CASE("改名摘要分开转义两端，JSON 和静默路径保留原值") {
    watchfile::output::EventResult event;
    event.kind = watchfile::core::EventKind::Renamed;
    event.path = "新\n\\n\t\x1b[31m\u202e.txt";
    event.old_path = "旧\\n\n\\t\r\u061c\u200e\u2069.txt";
    watchfile::output::RenderOptions render;
    render.no_color = true;
    std::ostringstream out, err;
    SUBCASE("摘要") {
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        CHECK(out.str().substr(12) == "  renamed  旧\\\\n\\n\\\\t\\r\\u061c\\u200e\\u2069.txt -> "
                                     "新\\n\\\\n\\t\\x1b[31m\\u202e.txt\n");
    }
    SUBCASE("普通事件和坏字节") {
        event.kind = watchfile::core::EventKind::Created;
        event.old_path.reset();
        event.path = "文件\xff\ufffd\U0001f600\xe4\xb8\n";
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        CHECK(out.str().substr(12) == "  created  文件\\xff\ufffd\U0001f600\\xe4\\xb8\\n\n");
    }
    SUBCASE("JSON") {
        render.json = true;
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        const auto result = nlohmann::json::parse(out.str()).at("result");
        CHECK(result.at("path") == event.path);
        CHECK(result.at("old_path") == *event.old_path);
    }
    SUBCASE("静默路径") {
        render.quiet = true;
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        CHECK(out.str() == event.path + "\n");
    }
    CHECK(err.str().empty());
}

TEST_CASE("人读诊断区分控制符与反斜杠写法") {
    std::ostringstream err;
    watchfile::output::write_human_error(err, "目录/\t\\t\n\\n\x1b[31m\u202e");
    CHECK(err.str() == "watchfile: 目录/\\t\\\\t\\n\\\\n\\x1b[31m\\u202e\n");
}

TEST_CASE("事件输出首写、短写和仅刷新失败均传给调用者") {
    watchfile::output::EventResult event;
    event.path = "中文 probe.txt";
    event.backend = "poll";
    for (int mode = 0; mode != 3; ++mode) {
        for (int render_mode = 0; render_mode != 3; ++render_mode) {
            FailedBuffer buffer(mode);
            std::ostream out(&buffer);
            std::ostringstream err;
            watchfile::output::RenderOptions render;
            render.json = render_mode == 1;
            render.quiet = render_mode == 2;
            render.no_color = true;
            INFO("故障=", mode, " 渲染=", render_mode);
            CHECK_FALSE(watchfile::output::write_event(out, err, event, render));
            CHECK(err.str().empty());
        }
    }
}

TEST_CASE("健康事件双轨与then_failed单个JSON保持") {
    watchfile::output::EventResult event;
    event.path = "probe.txt";
    event.backend = "poll";
    event.then_exit_code = 7;
    event.overflowed = true;
    std::ostringstream out;
    std::ostringstream err;
    watchfile::output::RenderOptions render;
    render.json = true;
    REQUIRE(watchfile::output::write_event(out, err, event, render));
    const auto body = nlohmann::json::parse(out.str());
    CHECK(body["ok"] == false);
    CHECK(body["error"]["code"] == "then_failed");
    CHECK(body["result"]["then_exit_code"] == 7);
    CHECK(body["result"].at("overflowed") == true);
    CHECK(err.str().empty());
}

TEST_CASE("路径与差异正文严格检查 UTF-8，合法替代字符和换行保持原样") {
    using watchfile::core::valid_utf8_text;
    CHECK(valid_utf8_text("中文\n\xef\xbf\xbd\xf4\x8f\xbf\xbf"));
    CHECK_FALSE(valid_utf8_text(std::string_view("a\0b", 3)));
    CHECK_FALSE(valid_utf8_text("\xc0\x80"));
    CHECK_FALSE(valid_utf8_text("\xed\xa0\x80"));
    CHECK_FALSE(valid_utf8_text("\xf4\x90\x80\x80"));
    CHECK_FALSE(valid_utf8_text("\xe4\xb8"));
}

TEST_CASE("JSON 异常输出保留单个失败对象，不回显坏字节") {
    std::ostringstream out, err;
    std::string code;
    SUBCASE("其他字段序列化失败") {
        watchfile::output::EventResult event;
        event.path = "probe.txt";
        event.backend = "poll";
        event.include_diff = event.has_diff = true;
        event.diff = "\xff";
        watchfile::output::RenderOptions render;
        render.json = true;
        CHECK_FALSE(watchfile::output::write_event(out, err, event, render));
        code = "serialization_failed";
    }
    SUBCASE("诊断中有坏字节，保留原错误码") {
        watchfile::output::write_error_envelope(out, "usage_error", "参数 \xff");
        code = "usage_error";
    }
    const auto body = nlohmann::json::parse(out.str());
    CHECK(body.at("ok") == false);
    CHECK(body.at("result").is_null());
    CHECK(body.at("error").at("code") == code);
    CHECK(out.str().find("\xef\xbf\xbd") == std::string::npos);
    CHECK(err.str().empty());
}

TEST_CASE("递归缓存缺旧证据的双轨提示、静默路径和长计数") {
    watchfile::output::EventResult event;
    event.path = "目录/文件.txt";
    event.backend = "poll";
    event.count = 4'294'967'297ULL;
    event.include_diff = true;
    event.diff_cache_limited = true;
    std::ostringstream out, err;
    watchfile::output::RenderOptions render;
    render.no_color = true;
    render.verbose = 1;
    SUBCASE("JSON 省略差异，不写成相同") {
        render.json = true;
        render.quiet = true;
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        const auto body = nlohmann::json::parse(out.str());
        const auto& result = body.at("result");
        CHECK(result.at("count") == event.count);
        CHECK(result.at("diff_cache_limited") == true);
        CHECK_FALSE(result.contains("diff"));
        CHECK_FALSE(result.contains("truncated"));
    }
    SUBCASE("恢复比较后空差异有明确值") {
        render.json = true;
        event.diff_cache_limited = false;
        event.has_diff = true;
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        const auto body = nlohmann::json::parse(out.str());
        const auto& result = body.at("result");
        CHECK_FALSE(result.contains("diff_cache_limited"));
        CHECK(result.at("diff") == "");
        CHECK(result.at("truncated") == false);
    }
    SUBCASE("文本保留路径和原因") {
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        CHECK(out.str().substr(12) ==
              "  modified  目录/文件.txt  缺少旧快照，未比较（递归缓存曾达上限）  backend=poll count=4294967297\n");
    }
    SUBCASE("静默输出不夹提示") {
        render.quiet = true;
        REQUIRE(watchfile::output::write_event(out, err, event, render));
        CHECK(out.str() == "目录/文件.txt\n");
    }
    CHECK(err.str().empty());
}
