# hashx 可执行文件 + 可单测的 core/output 静态库。
set(HASHX_VERSION_VALUE "0.13.1")

find_package(blake3 CONFIG REQUIRED)
find_package(unofficial-sqlite3 CONFIG REQUIRED)

add_library(hashx_core STATIC
  src/core/algorithm.cpp
  src/core/digest.cpp
  src/core/disk_rows.cpp
  src/core/diff.cpp
  src/core/duplicates.cpp
  src/core/files_from.cpp
  src/core/file_input.cpp
  src/core/fsx.cpp
  src/core/glob.cpp
  src/core/gnu_checksum.cpp
  src/core/hash_file.cpp
  src/core/stream_read.cpp
  src/core/walk.cpp
)
target_include_directories(hashx_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(hashx_core PUBLIC OpenSSL::Crypto BLAKE3::blake3 unofficial::sqlite3::sqlite3)
if(WIN32)
  target_link_libraries(hashx_core PUBLIC advapi32)
endif()
target_compile_definitions(hashx_core PUBLIC HASHX_VERSION="${HASHX_VERSION_VALUE}")
if(MSVC)
  target_compile_options(hashx_core PUBLIC /EHsc)
endif()

add_library(hashx_output STATIC
  src/output/envelope.cpp
  src/output/manifest_stream.cpp
  src/output/progress.cpp
)
target_include_directories(hashx_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(hashx_output PUBLIC nlohmann_json::nlohmann_json hashx_core)

add_library(hashx_cli STATIC
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
  src/docs/artifacts.cpp
)
target_link_libraries(hashx_cli PUBLIC hashx_core hashx_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(hashx_cli PUBLIC shell32)
endif()
add_executable(hashx src/main.cpp)
target_link_libraries(hashx PRIVATE hashx_cli)
