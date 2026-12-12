#include "core/maps.hpp"
#include "cli/execute.hpp"
#include "core/snapshot.hpp"
#include "output/envelope.hpp"
#include <doctest/doctest.h>
#include <nlohmann/json.hpp>
#include <filesystem>
#include <fstream>
#include <sstream>
#if defined(__linux__)
#include <sys/stat.h>
#include <unistd.h>
#endif

using namespace ownx::core;

TEST_CASE("maps 解析完整字段并保留路径空格与 proc 歧义") {
    MappingRecord record;
    bool keep = false;
    REQUIRE(parse_mapping_line("0000000000001000-0000000000002000 r-xp 00000000 08:01 23    /tmp/中文 a  ", record, keep));
    CHECK(keep);
    CHECK(record.path == "/tmp/中文 a  ");
    CHECK(record.end - record.start == 4096);
    REQUIRE(parse_mapping_line(R"(2000-3000 r--s 0 00:00 0 /tmp/a\012 (deleted))", record, keep));
    CHECK(record.deleted);
    CHECK(record.path == R"(/tmp/a\012)");
    for (const auto* line : {"2000-3000 rw-p 0 00:00 0", "2000-3000 rw-p 0 00:00 0 [heap]",
                             "2000-3000 rw-p 0 00:00 0 [anon_shmem:a]"}) {
        CHECK(parse_mapping_line(line, record, keep));
        CHECK_FALSE(keep);
    }
    for (const auto* line : {"", "bad", "3000-2000 r--p 0 00:00 0 /a", "2000-2000 r--p 0 00:00 0 /a",
        "0-10000000000000000 r--p 0 00:00 0 /a", "0-1000 r--p xyz 00:00 0 /a",
        "0-1000 r--p 0 bad 0 /a", "0-1000 r--p 0 00:00 -1 /a", "0-1000 r--z 0 00:00 0 /a"}) {
        CHECK_FALSE(parse_mapping_line(line, record, keep));
    }
}

TEST_CASE("maps 流失败不返回部分列表，按数值排序且不去重") {
    std::istringstream input("10000-11000 r--p 0 00:00 1 /a\n9000-a000 r--p 0 00:00 1 /a\n");
    const auto data = read_mapping_stream(input);
    REQUIRE(data.status == MapsStatus::Ok);
    REQUIRE(data.maps.size() == 2);
    CHECK(data.maps[0].start == 0x9000);
    std::istringstream malformed("1000-2000 r--p 0 00:00 1 /a\nbroken\n");
    const auto failed = read_mapping_stream(malformed);
    CHECK(failed.maps.empty());
    CHECK(failed.status == MapsStatus::IoError);
    std::istringstream io;
    io.setstate(std::ios::badbit);
    CHECK(read_mapping_stream(io).status == MapsStatus::IoError);
    CHECK(mapping_address(UINT64_MAX) == "0xffffffffffffffff");
}

TEST_CASE("maps Windows 推进、动态消失、正常结束与 API 错误测试缝") {
    const auto named = [](const MappingRegion&, std::string& path) { path = "/a"; return NameStatus::Named; };
    for (const auto status : {RegionStatus::Denied, RegionStatus::Exited, RegionStatus::IoError}) {
        auto result = scan_mapping_regions(0x3000, [&](auto cursor, MappingRegion& r) {
            if (cursor == 0) { r = {0, 0x1000, true}; return RegionStatus::Region; }
            return status;
        }, named);
        CHECK(result.status != MapsStatus::Ok);
        CHECK(result.maps.empty());
    }
    for (const auto status : {NameStatus::Denied, NameStatus::Exited, NameStatus::IoError,
                             NameStatus::Unnamed, NameStatus::Vanished}) {
        auto result = scan_mapping_regions(0x1000, [](auto, MappingRegion& r) {
            r = {0, 0x1000, true}; return RegionStatus::Region;
        }, [&](const auto&, auto&) { return status; });
        CHECK(result.maps.empty());
        CHECK((result.status == MapsStatus::Ok) == (status == NameStatus::Unnamed || status == NameStatus::Vanished));
    }
    for (const auto region : {MappingRegion{0, 0, false}, MappingRegion{1, 4, false},
                              MappingRegion{UINT64_MAX, 4, false}}) {
        CHECK(scan_mapping_regions(UINT64_MAX, [&](auto, auto& r) {r = region; return RegionStatus::Region;}, named).status == MapsStatus::IoError);
    }
    CHECK(scan_mapping_regions(10, [](auto, auto&) { return RegionStatus::End; }, named).status == MapsStatus::Ok);
    const auto stalled = scan_mapping_regions(20, [](auto, auto& r) {
        r = {0, 10, false}; return RegionStatus::Region;
    }, named);
    CHECK(stalled.status == MapsStatus::IoError);
}

TEST_CASE("maps JSON 精度、空模型与人类轨安全转义同源") {
    using namespace ownx::output;
    QueryResult model;
    model.kind = QueryKind::Maps; model.command = "maps"; model.pid = 123;
    model.platform = "linux"; model.process_name = "夹具";
    model.maps = {{"/a\t\n\x1b\\中文", 0x20000000000001ULL, 0x40000000000002ULL, true}};
    RenderOptions opts;
    opts.json = true;
    std::ostringstream out, err;
    write_query(out, err, model, opts);
    const auto json = nlohmann::json::parse(out.str());
    CHECK(json["result"]["maps"][0]["path"] == model.maps[0].path);
    CHECK(json["result"]["maps"][0]["start_address"] == "0x20000000000001");
    CHECK(json["result"]["maps"][0]["mapped_bytes"].get<std::uint64_t>() == 0x20000000000001ULL);
    CHECK(json["result"]["maps"][0]["deleted"] == true);
    opts.json = false; opts.no_color = true; opts.verbose = 1;
    out.str(""); err.str(""); write_query(out, err, model, opts);
    CHECK(out.str() == "/a\\x09\\x0a\\x1b\\\\中文\t0x20000000000001-0x40000000000002\t9007199254740993\n");
    CHECK(err.str().find("map_count=1") != std::string::npos);
    opts.quiet = true; out.str(""); err.str(""); write_query(out, err, model, opts);
    CHECK(out.str() == "/a\\x09\\x0a\\x1b\\\\中文\n"); CHECK(err.str().empty());
    CHECK(escape_mapping_text("\xc2\x9b\xe2\x80\xa8") == "\\u009b\\u2028");
    model.maps.clear(); model.exit_code = 1; model.error = ErrorInfo{"no_mapping", "无映射"};
    opts.json = true; out.str(""); write_query(out, err, model, opts);
    const auto empty = nlohmann::json::parse(out.str());
    CHECK(empty["ok"] == false); CHECK(empty["result"]["pid"] == 123);
    CHECK(empty["result"]["maps"].empty());
    for (const auto* code : {"permission_denied", "not_found", "io_error"}) {
        model.error = ErrorInfo{code, "失败"}; out.str(""); write_query(out, err, model, opts);
        CHECK(nlohmann::json::parse(out.str())["result"].is_null());
    }
}

#if defined(__linux__)
TEST_CASE("maps 自建 proc I/O、权限、空列表与退出状态") {
    namespace fs = std::filesystem;
    const auto root = fs::temp_directory_path() / ("ownx-proc-maps-" + std::to_string(getpid()));
    fs::create_directory(root); fs::create_directory(root / "123");
    const auto process = root / "123";
    auto stat = [&](char state) {
        std::ofstream out(process / "stat"); out << "123 (中文 ) 夹具) " << state;
        for (int field = 4; field <= 22; ++field) out << " 1";
    };
    stat('S'); { std::ofstream out(process / "comm"); out << "夹具\n"; }
    { std::ofstream out(process / "maps"); }
    auto result = take_maps_snapshot_at(123, root.string());
    CHECK(result.ok); CHECK(result.maps.empty()); CHECK(result.name == "夹具");
    { std::ofstream out(process / "maps"); out << "bad\n"; }
    result = take_maps_snapshot_at(123, root.string());
    CHECK(result.error_code == "io_error"); CHECK(result.maps.empty());
    fs::remove(process / "maps");
    CHECK(take_maps_snapshot_at(123, root.string()).error_code == "io_error");
    { std::ofstream out(process / "maps"); }
    chmod((process / "maps").c_str(), 0000);
    CHECK(take_maps_snapshot_at(123, root.string()).exit_code == 5);
    chmod((process / "maps").c_str(), 0600);
    stat('Z'); CHECK(take_maps_snapshot_at(123, root.string()).exit_code == 4);
    fs::remove(process / "stat"); fs::remove(process / "comm"); fs::remove(process / "maps");
    fs::remove(process); fs::remove(root);
    CHECK(take_maps_snapshot_at(123, root.string()).exit_code == 4);
}
#endif


TEST_CASE("maps 可见性诊断保留空模型并标识读取不全") {
    using namespace ownx;
    cli::GlobalOptions opts;
    opts.pid_text = "123";
    const auto result = cli::exec_maps(opts, [](std::uint32_t pid) {
        core::MapsSnapshot s;
        s.pid = pid;
        s.ok = true;
        s.gap = core::Gap::PartialRead;
        return s;
    });
    REQUIRE(result.exit_code == 1);
    output::RenderOptions render;
    render.json = true;
    render.quiet = true;
    render.diagnostics = true;
    std::ostringstream out, err;
    output::write_query(out, err, result, render);
    CHECK(err.str().empty());
    const auto body = nlohmann::json::parse(out.str());
    CHECK(body["error"]["code"] == "no_mapping");
    CHECK(body["result"]["maps"] == nlohmann::json::array());
    CHECK(body["diagnostics"]["scope"] == "file_mappings");
    CHECK(body["diagnostics"]["observation"] == "unknown");
    CHECK(body["diagnostics"]["reason"] == "partial_read");
}

TEST_CASE("maps 查询调度的空结果、错误与 PID 访问前校验") {
    using namespace ownx;
    cli::GlobalOptions opts; opts.pid_text = "123";
    auto empty = cli::exec_maps(opts, [](std::uint32_t pid) {
        core::MapsSnapshot s; s.ok = true; s.pid = pid; s.name = "夹具"; s.platform = "linux"; return s;
    });
    CHECK(empty.exit_code == 1); REQUIRE(empty.error); CHECK(empty.error->code == "no_mapping");
    CHECK(empty.pid == 123); CHECK(empty.process_name == "夹具"); CHECK(empty.maps.empty());
    for (const auto* text : {"", "0", "overflow", "4294967296"}) {
        opts.pid_text = text;
        const auto invalid = cli::exec_maps(opts, [](std::uint32_t) -> core::MapsSnapshot {
            FAIL("非法 PID 不应访问进程"); return {};
        });
        CHECK(invalid.exit_code == (opts.pid_text.empty() ? 2 : 3));
    }
    opts.pid_text = "123";
    const auto failed = cli::exec_maps(opts, [](std::uint32_t) {
        core::MapsSnapshot s; s.error_code = "io_error"; s.error_message = "读取失败"; s.exit_code = 1;
        s.maps = {{"不能泄漏的部分列表", 0, 4096, false}}; return s;
    });
    CHECK(failed.maps.empty()); REQUIRE(failed.error); CHECK(failed.error->code == "io_error");
}
