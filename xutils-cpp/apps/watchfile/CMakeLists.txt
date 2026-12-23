# watchfile 可执行文件 + 可单测的 core/output 静态库。
set(WATCHFILE_VERSION_VALUE "0.8.6")

set(WATCHFILE_CORE_SRCS
  src/core/duration.cpp
  src/core/debounce.cpp
  src/core/glob.cpp
  src/core/ext.cpp
  src/core/fsx.cpp
  src/core/snapshot.cpp
  src/core/content_hash.cpp
  src/core/content_diff.cpp
)
if(WIN32)
  list(APPEND WATCHFILE_CORE_SRCS src/core/watch_win.cpp src/core/watch_poll.cpp src/core/spawn_win.cpp)
elseif(UNIX AND NOT APPLE)
  list(APPEND WATCHFILE_CORE_SRCS src/core/watch_linux.cpp src/core/watch_poll.cpp src/core/spawn_posix.cpp)
else()
  list(APPEND WATCHFILE_CORE_SRCS src/core/watch_stub.cpp src/core/spawn_stub.cpp)
endif()

add_library(watchfile_core STATIC ${WATCHFILE_CORE_SRCS})
target_include_directories(watchfile_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_compile_definitions(watchfile_core PUBLIC WATCHFILE_VERSION="${WATCHFILE_VERSION_VALUE}")
target_link_libraries(watchfile_core PUBLIC OpenSSL::Crypto)
if(MSVC)
  target_compile_options(watchfile_core PUBLIC /EHsc)
endif()

add_library(watchfile_output STATIC
  src/output/envelope.cpp
)
target_include_directories(watchfile_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(watchfile_output PUBLIC nlohmann_json::nlohmann_json watchfile_core)

add_library(watchfile_cli STATIC
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
)
target_link_libraries(watchfile_cli PUBLIC watchfile_core watchfile_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(watchfile_cli PUBLIC shell32)
endif()
add_executable(watchfile src/main.cpp)
target_link_libraries(watchfile PRIVATE watchfile_cli)
