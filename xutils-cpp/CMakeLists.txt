# xutils-cpp 孵化仓库根。hashx 是第一个工具；headx 已追加；encx 后来 add_subdirectory。
# 交叉点：后合并者 rebase（docs/conventions.md §13.3）。
cmake_minimum_required(VERSION 3.25)
project(xutils-cpp LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

if(MSVC)
  add_compile_options(/utf-8 /W4 /permissive-)
endif()

find_package(CLI11 CONFIG REQUIRED)
find_package(OpenSSL REQUIRED)
find_package(nlohmann_json CONFIG REQUIRED)

option(XUTILS_BUILD_TESTS "构建测试" ON)

add_subdirectory(apps/hashx)
add_subdirectory(apps/headx)

if(XUTILS_BUILD_TESTS)
  enable_testing()
  find_package(doctest CONFIG REQUIRED)
  add_subdirectory(tests/hashx)
  add_subdirectory(tests/headx)
endif()
