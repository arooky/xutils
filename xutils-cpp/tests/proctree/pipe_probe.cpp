#include <chrono>
#include <cstdio>
#include <string>
#include <string_view>
#include <thread>

int main(int argc, char** argv) {
    if (argc != 2) return 2;
    const std::string_view mode = argv[1];
    if (mode == "flood") {
        // 保持 stdout 打开，等待父进程排空远超管道容量的 stderr。
        const std::string block(1024 * 1024, 'E');
        if (std::fwrite(block.data(), 1, block.size(), stderr) != block.size() ||
            std::fflush(stderr) != 0) return 1;
        return std::fputs("done", stdout) < 0 ? 1 : 0;
    }
    if (mode == "hang") {
        std::this_thread::sleep_for(std::chrono::seconds{30});
        return 124;
    }
    return 2;
}
