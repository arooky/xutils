# pidofx 可执行文件 + 可单测的 core/output 静态库。
set(PIDOFX_VERSION_VALUE "0.6.4")

set(PIDOFX_CORE_SRCS src/core/match.cpp src/core/started.cpp src/core/memory.cpp)
if(WIN32)
  list(APPEND PIDOFX_CORE_SRCS src/core/snapshot_win.cpp)
else()
  list(APPEND PIDOFX_CORE_SRCS src/core/snapshot_linux.cpp)
endif()

add_library(pidofx_core STATIC ${PIDOFX_CORE_SRCS})
target_include_directories(pidofx_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_compile_definitions(pidofx_core PUBLIC PIDOFX_VERSION="${PIDOFX_VERSION_VALUE}")
if(WIN32)
  target_link_libraries(pidofx_core PUBLIC ole32 oleaut32 wbemuuid psapi)
endif()
if(MSVC)
  target_compile_options(pidofx_core PUBLIC /EHsc)
endif()

add_library(pidofx_output STATIC
  src/output/envelope.cpp
)
target_include_directories(pidofx_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(pidofx_output PUBLIC nlohmann_json::nlohmann_json pidofx_core)

add_executable(pidofx
  src/main.cpp
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
)
target_link_libraries(pidofx PRIVATE pidofx_core pidofx_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(pidofx PRIVATE shell32)
endif()
