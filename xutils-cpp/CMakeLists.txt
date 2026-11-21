# xutils-cpp 孵化仓库根。hashx / headx / encx / proctree / watchfile / pidofx / ownx 已落地。
# 交叉点：后合并者 rebase（docs/conventions.md §13.3）。
cmake_minimum_required(VERSION 3.25)
include(cmake/MsvcIncludes.cmake)
project(xutils-cpp LANGUAGES CXX)
xutils_configure_msvc_includes()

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
add_subdirectory(apps/encx)
add_subdirectory(apps/proctree)
add_subdirectory(apps/watchfile)
add_subdirectory(apps/pidofx)
add_subdirectory(apps/ownx)

if(XUTILS_BUILD_TESTS)
  enable_testing()
  find_package(doctest CONFIG REQUIRED)
  add_subdirectory(tests/hashx)
  add_subdirectory(tests/headx)
  add_subdirectory(tests/encx)
  add_subdirectory(tests/proctree)
  add_subdirectory(tests/watchfile)
  add_subdirectory(tests/pidofx)
  add_subdirectory(tests/ownx)
endif()
