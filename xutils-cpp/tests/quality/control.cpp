#include <climits>
#include <memory>
#include <string_view>

// 只对自建的单字节缓冲区和局部整数运行检测器对照。
int main(int argc, char** argv) {
    if (argc != 2) return 2;
    const std::string_view mode(argv[1]);
    volatile int one = argc - 1;
    if (mode == "ubsan") {
        volatile int result = INT_MAX + one;
        return result == 0;
    }
    if (mode != "asan" && mode != "clean") return 2;
    auto buffer = std::make_unique<char[]>(one);
    volatile char* bytes = buffer.get();
    bytes[mode == "asan" ? one : 0] = 'x';
    return 0;
}
