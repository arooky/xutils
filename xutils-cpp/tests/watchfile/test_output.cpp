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
