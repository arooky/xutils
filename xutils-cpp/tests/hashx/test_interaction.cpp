#include "cli/run.hpp"
#include "cli/execute.hpp"
#include "core/digest.hpp"
#include "core/diff.hpp"
#include "core/duplicates.hpp"
#include "core/walk.hpp"
#include "docs/artifacts.hpp"
#include "output/progress.hpp"

#include <CLI/CLI.hpp>
#include <nlohmann/json.hpp>
#include <doctest/doctest.h>

#include <algorithm>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <limits>
#include <iostream>
#include <sstream>
#include <vector>

#ifndef _WIN32
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace {
using Clock = hashx::output::ProgressDisplay::Clock;
struct Result { int code; std::string out; std::string err; };
Result invoke(std::vector<std::string> args, bool tty = true) {
    args.insert(args.begin(), "hashx");
    std::ostringstream out, err;
    Clock::time_point time{};
    const int code = hashx::cli::run_arguments(std::move(args), out, err, tty, 240,
        [&] { time += std::chrono::milliseconds(100); return time; });
    return {code, out.str(), err.str()};
}
std::string utf8(const std::filesystem::path& path) {
    const auto bytes = path.u8string();
    return {reinterpret_cast<const char*>(bytes.data()), bytes.size()};
}
struct Tree {
    std::filesystem::path root = std::filesystem::temp_directory_path() /
        ("hashx-interaction-" + std::to_string(Clock::now().time_since_epoch().count()));
    Tree() {
        std::filesystem::create_directories(root / "tree");
        std::ofstream(root / "tree" / "a.txt", std::ios::binary) << "same";
        std::ofstream(root / "tree" / "b.txt", std::ios::binary) << "same";
        std::ofstream(root / "tree" / "space name.txt", std::ios::binary) << "longer";
    }
    ~Tree() { std::error_code ec; std::filesystem::remove_all(root, ec); }
};
}  // namespace

TEST_CASE("工件覆盖实际 CLI11 命令树及其短长选项") {
    std::ostringstream out, err;
    bool inspected = false;
    hashx::cli::run_arguments({"hashx", "--help"}, out, err, false, 80, [] { return Clock::now(); },
        [&](const CLI::App& app) {
            inspected = true;
            const auto commands = app.get_subcommands([](const CLI::App*) { return true; });
            REQUIRE(commands.size() == 8);
            std::vector<std::string> texts{hashx::docs::completion_script("bash"),
                hashx::docs::completion_script("zsh"), hashx::docs::completion_script("pwsh"),
                hashx::docs::man_page()};
            auto check_options = [&](const CLI::App& node) {
                for (const auto* option : node.get_options()) {
                    for (const auto& name : option->get_lnames()) {
                        for (const auto& text : texts) CHECK(text.find("--" + name) != std::string::npos);
                    }
                    for (const auto& name : option->get_snames()) {
                        for (const auto& text : texts) CHECK(text.find("-" + name) != std::string::npos);
                    }
                }
            };
            check_options(app);
            for (const auto* command : commands) {
                for (const auto& text : texts) CHECK(text.find(command->get_name()) != std::string::npos);
                check_options(*command);
                const bool artifact = command->get_name() == "completion" || command->get_name() == "man";
                bool progress = false;
                for (const auto* option : command->get_options()) {
                    if (option->get_lnames() == std::vector<std::string>{"progress"}) progress = true;
                }
                CHECK(progress == !artifact);
            }
            for (const auto& text : texts) {
                for (const auto* value : {"md5", "sha1", "sha256", "sha512", "blake3", "bash", "zsh", "pwsh"}) {
                    CHECK(text.find(value) != std::string::npos);
                }
            }
        });
    CHECK(inspected);
}

TEST_CASE("工件拒绝数据选项，通用展示旗标不改变静态正文") {
    for (const auto& command : std::vector<std::vector<std::string>>{{"completion", "bash"}, {"man"}}) {
        const auto plain = invoke(command);
        REQUIRE(plain.code == 0);
        for (const auto& bad : std::vector<std::vector<std::string>>{{"--json"}, {"--progress"},
                {"--algorithm", "sha256"}, {"--exclude", "*.txt"}, {"--fast"}, {"--files-from", "missing"}}) {
            auto args = command;
            args.insert(args.end(), bad.begin(), bad.end());
            const auto result = invoke(args);
            CHECK(result.code == 2);
            CHECK(result.out.empty());
        }
        auto args = command;
        args.insert(args.end(), {"-q", "-vv", "--no-color"});
        const auto decorated = invoke(args);
        CHECK(decorated.out == plain.out);
        CHECK(decorated.err.empty());
    }
}

TEST_CASE("假时钟进度至多 10Hz，单行清除和未知总量") {
    std::ostringstream err;
    Clock::time_point time{};
    hashx::output::ProgressDisplay display(err, true, 240, [&] { return time; });
    display.enable(true, false);
    hashx::core::ProgressEvent event{0, 0, 2, 100, "space name\n.txt"};
    display.update(event);
    const auto first = err.str();
    CHECK(first.find("[0/2] 0/100B (0.0%) space name?.txt") != std::string::npos);
    CHECK(first.find('\n') == std::string::npos);
    for (int i = 1; i <= 99; ++i) {
        time = Clock::time_point{} + std::chrono::milliseconds(i);
        event.bytes = i;
        display.update(event);
    }
    CHECK(err.str() == first);
    time += std::chrono::milliseconds(1);
    event.bytes = 200;
    display.update(event);
    CHECK(err.str().find("100.0%") != std::string::npos);
    display.clear();
    CHECK(err.str().back() == '\r');
    const auto cleared = err.str();
    display.clear();
    CHECK(err.str() == cleared);
    time += std::chrono::milliseconds(100);
    event.path = "abcdef";
    display.update(event);
    const auto ascii_frame = err.str();
    time += std::chrono::milliseconds(100);
    event.path = "中文";
    display.update(event);
    const auto unicode_frame = err.str().substr(ascii_frame.size());
    const auto previous_length = ascii_frame.size() - ascii_frame.rfind('\r') - 1;
    CHECK(unicode_frame.starts_with("\r" + std::string(previous_length, ' ') + "\r"));
    display.clear();
    const auto unicode_cleared = err.str();
    time += std::chrono::milliseconds(100);
    event.total_bytes.reset();
    display.update(event);
    CHECK(err.str().substr(unicode_cleared.size()) == "\r200B");
}

TEST_CASE("进度禁用不输出，析构清行，窄终端不换行") {
    for (bool tty : {false, true}) {
        for (bool quiet : {false, true}) {
            std::ostringstream err;
            {
                hashx::output::ProgressDisplay display(err, tty, 12);
                display.enable(true, quiet);
                display.update({0, 0, 1, 100, "中文\tfilename"});
            }
            if (!tty || quiet) CHECK(err.str().empty());
            else {
                CHECK_FALSE(err.str().empty());
                CHECK(err.str().back() == '\r');
                CHECK(err.str().find('\n') == std::string::npos);
            }
        }
    }
}

TEST_CASE("五算法按读取块回报累计字节，摘要不变") {
    using hashx::core::Algorithm;
    for (auto algorithm : {Algorithm::Md5, Algorithm::Sha1, Algorithm::Sha256, Algorithm::Sha512, Algorithm::Blake3}) {
        for (std::size_t length : {std::size_t{0}, std::size_t{65536}, std::size_t{131073}}) {
            const std::string bytes(length, 'x');
            std::istringstream plain(bytes), reported(bytes);
            std::vector<std::uint64_t> events;
            const auto a = hashx::core::digest_stream(plain, algorithm);
            const auto b = hashx::core::digest_stream(reported, algorithm,
                [&](std::uint64_t n) { events.push_back(n); });
            CHECK(a.ok == b.ok);
            CHECK(a.hex == b.hex);
            CHECK(a.bytes == b.bytes);
            CHECK(std::is_sorted(events.begin(), events.end()));
            if (length) REQUIRE(events.back() == length);
            else CHECK(events.empty());
        }
    }
    std::istringstream interrupted("some bytes");
    CHECK_THROWS_AS(hashx::core::digest_stream(interrupted, Algorithm::Sha256,
        [](std::uint64_t) { throw std::runtime_error("callback"); }), std::runtime_error);
    std::optional<std::uint64_t> total = std::numeric_limits<std::uint64_t>::max();
    hashx::core::add_total(total, 1);
    CHECK_FALSE(total);
}

TEST_CASE("六命令两轨 stdout、退出码不受 TTY 进度影响，非 TTY 和 quiet stderr 不变") {
    Tree tree;
    const auto root = utf8(tree.root / "tree");
    const auto a = utf8(tree.root / "tree" / "a.txt");
    const auto b = utf8(tree.root / "tree" / "b.txt");
    const auto manifest = utf8(tree.root / "manifest.json");
    const auto data = invoke({"manifest", "--json", root});
    REQUIRE(data.code == 0);
    std::ofstream(tree.root / "manifest.json", std::ios::binary) << data.out;
    const std::vector<std::vector<std::string>> commands{
        {"hash", a, b}, {"compare", a, b}, {"manifest", root}, {"manifest", a}, {"verify", manifest},
        {"duplicates", "--quick", root}, {"diff", root, root},
        {"hash", a, utf8(tree.root / "missing")}, {"compare", a, utf8(tree.root / "missing")},
        {"manifest", utf8(tree.root / "missing")}, {"verify", utf8(tree.root / "missing")},
        {"duplicates", utf8(tree.root / "missing")}, {"diff", utf8(tree.root / "missing"), root}};
    for (auto args : commands) {
        for (bool json : {false, true}) {
            if (json) args.push_back("--json");
            for (bool quiet : {false, true}) {
                if (quiet) args.push_back("--quiet");
                const auto plain = invoke(args);
                auto with_progress = args;
                with_progress.push_back("--progress");
                const auto tty = invoke(with_progress);
                const auto pipe = invoke(with_progress, false);
                CHECK(tty.code == plain.code);
                CHECK(tty.out == plain.out);
                CHECK(pipe.out == plain.out);
                CHECK(pipe.err == plain.err);
                if (quiet) {
                    CHECK(tty.err == plain.err);
                    args.pop_back();
                }
            }
            if (json) args.pop_back();
        }
    }
}

#ifndef _WIN32
TEST_CASE("TTY 进度不改变权限、FIFO 与符号链接失败语义") {
    REQUIRE(geteuid() != 0);
    Tree tree;
    const auto root = utf8(tree.root / "tree");
    const auto a = utf8(tree.root / "tree" / "a.txt");
    const auto fifo = tree.root / "pipe";
    REQUIRE(mkfifo(fifo.c_str(), 0600) == 0);
    std::filesystem::create_symlink(fifo, tree.root / "tree" / "pipe-link");
    std::filesystem::create_symlink(tree.root / "missing", tree.root / "broken-link");
    std::filesystem::permissions(tree.root / "tree" / "a.txt", std::filesystem::perms::none);
    const std::vector<std::vector<std::string>> commands{
        {"hash", a}, {"hash", utf8(fifo)}, {"hash", utf8(tree.root / "broken-link")},
        {"compare", utf8(fifo), a}, {"manifest", root}, {"manifest", "--follow", root},
        {"duplicates", root}, {"duplicates", "--quick", root}, {"diff", root, root}};
    for (auto args : commands) {
        for (bool json : {false, true}) {
            if (json) args.push_back("--json");
            const auto plain = invoke(args);
            REQUIRE(plain.code != 0);
            args.push_back("--progress");
            const auto tty = invoke(args);
            const auto pipe = invoke(args, false);
            CHECK(tty.code == plain.code);
            CHECK(tty.out == plain.out);
            CHECK(pipe.code == plain.code);
            CHECK(pipe.out == plain.out);
            CHECK(pipe.err == plain.err);
            args.pop_back();
            if (json) args.pop_back();
        }
    }
}
#endif

TEST_CASE("verbose 行前清除进度，结束无残留") {
    Tree tree;
    const auto a = utf8(tree.root / "tree" / "a.txt");
    const auto result = invoke({"hash", "--progress", "-vv", a, a});
    REQUIRE(result.code == 0);
    CHECK(result.err.find("hashed=4B") != std::string::npos);
    std::size_t pos = 0;
    while ((pos = result.err.find("hashx: ", pos)) != std::string::npos) {
        REQUIRE(pos > 1);
        CHECK(result.err[pos - 1] == '\r');
        CHECK(result.err[pos - 2] == ' ');
        ++pos;
    }
    CHECK(result.err.back() == '\n');
}

TEST_CASE("目录扫描总量在哈希前确定，quick 仅非单例桶，diff 合并两侧") {
    Tree tree;
    const auto root = utf8(tree.root / "tree");
    std::vector<hashx::core::ProgressEvent> events;
    const auto callback = [&](const auto& event) { events.push_back(event); };
    const auto manifest = hashx::core::walk_manifest(root, hashx::core::Algorithm::Sha256, false, {}, callback);
    REQUIRE(manifest.exit_code == 0);
    REQUIRE_FALSE(events.empty());
    CHECK(events.front().total_files == 3);
    CHECK(events.front().total_bytes == 14);
    CHECK(events.back().bytes == 14);
    CHECK(events.back().completed_files == 3);
    events.clear();
    const auto duplicates = hashx::core::find_duplicates(root, hashx::core::Algorithm::Sha256, true, {}, callback);
    REQUIRE(duplicates.exit_code == 0);
    CHECK(events.front().total_files == 2);
    CHECK(events.front().total_bytes == 8);
    CHECK(events.back().bytes == 8);
    events.clear();
    const auto diff = hashx::core::diff_trees(root, root, hashx::core::Algorithm::Sha256, {}, callback);
    REQUIRE(diff.exit_code == 0);
    CHECK(events.front().total_files == 6);
    CHECK(events.front().total_bytes == 28);
    CHECK(events.back().completed_files == 6);
    CHECK(events.back().bytes == 28);
}

TEST_CASE("stdin 及 verify - 全程只绘制累计字节") {
    Tree tree;
    const auto root = utf8(tree.root / "tree");
    const auto manifest = invoke({"manifest", "--json", root});
    for (const auto& args : std::vector<std::vector<std::string>>{
            {"hash", "--progress", "-"}, {"verify", "--progress", "-"}}) {
        std::istringstream input(args.front() == "hash" ? "stdin bytes" : manifest.out);
        auto* original = std::cin.rdbuf(input.rdbuf());
        const auto result = invoke(args);
        input.clear();
        input.seekg(0);
        std::cin.clear();
        auto plain_args = args;
        plain_args.erase(plain_args.begin() + 1);
        const auto plain = invoke(plain_args);
        std::cin.rdbuf(original);
        std::cin.clear();
        REQUIRE(result.code == 0);
        CHECK(result.code == plain.code);
        CHECK(result.out == plain.out);
        CHECK(result.err.find("B") != std::string::npos);
        CHECK(result.err.find("%") == std::string::npos);
        CHECK(result.err.find("[") == std::string::npos);
        CHECK(result.err.find('\n') == std::string::npos);
    }
}

TEST_CASE("v2 目录结构与两份离线清单比较不依赖仍在原处的根") {
    Tree tree;
    const auto root = tree.root / "tree";
    const auto left = tree.root / "old.json", right = tree.root / "new.json";
    std::filesystem::create_directories(root / "nested" / "empty");
    const auto snapshot = [&](const std::filesystem::path& file) {
        const auto result = invoke({"manifest", "--directories", utf8(root), "--json"});
        REQUIRE(result.code == 0);
        std::ofstream(file, std::ios::binary) << result.out;
    };
    snapshot(left);
    std::filesystem::rename(root / "a.txt", root / "new.txt");
    std::filesystem::rename(root / "nested" / "empty", root / "moved");
    snapshot(right);
    const auto verify = invoke({"verify", "--strict", utf8(left), "--json"});
    REQUIRE(verify.code == 1);
    const auto check = nlohmann::json::parse(verify.out);
    CHECK(check["result"]["missing"] == 2);
    CHECK(check["result"]["extra"] == 2);
    std::filesystem::rename(root, tree.root / "absent");
    const auto diff = invoke({"diff", "--manifests", "--renames", utf8(left), utf8(right), "--json"});
    REQUIRE(diff.code == 1);
    CHECK(diff.err.empty());
    const auto doc = nlohmann::json::parse(diff.out);
    CHECK(doc["error"]["code"] == "not_equal");
    const auto& result = doc["result"];
    CHECK(result["unchanged_count"] == 2);
    CHECK(result["added_directories"].at(0) == "moved");
    CHECK(result["removed_directories"].at(0) == "nested/empty");
    const auto& candidate = result["rename_candidates"].at(0);
    CHECK(candidate["removed"].at(0) == "a.txt");
    CHECK(candidate["added"].at(0) == "new.txt");
    CHECK(candidate["size"] == 4);
    CHECK(invoke({"diff", "--manifests", "-q", utf8(left), utf8(left)}).out.empty());
    CHECK(invoke({"verify", utf8(left), "--json"}).code == 4);
    CHECK(invoke({"verify", "--root", utf8(tree.root / "absent"), utf8(right), "--json"}).code == 0);
}

TEST_CASE("离线参数冲突先于清单读取") {
    for (auto args : std::vector<std::vector<std::string>>{
             {"diff", "--renames", "absent", "also-absent"},
             {"diff", "--manifests", "--progress", "absent", "also-absent"},
             {"diff", "--manifests", "--exclude", "*", "absent", "also-absent"},
             {"diff", "--manifests", "absent", "-"}}) {
        args.emplace_back("--json");
        const auto result = invoke(std::move(args));
        CHECK(result.code == 2);
        CHECK(result.err.empty());
        const auto doc = nlohmann::json::parse(result.out);
        CHECK(doc["error"]["code"] == "usage_error");
        CHECK(doc["result"].is_null());
    }
}
