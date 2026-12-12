# ownx 可执行文件 + 可单测的 core/output 静态库。
set(OWNX_VERSION_VALUE "0.10.3")

set(OWNX_CORE_SRCS src/core/parse.cpp src/core/maps.cpp)
if(WIN32)
  list(APPEND OWNX_CORE_SRCS src/core/snapshot_win.cpp)
else()
  list(APPEND OWNX_CORE_SRCS src/core/snapshot_linux.cpp src/core/maps_linux.cpp)
endif()

add_library(ownx_core STATIC ${OWNX_CORE_SRCS})
target_include_directories(ownx_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_compile_definitions(ownx_core PUBLIC OWNX_VERSION="${OWNX_VERSION_VALUE}")
if(WIN32)
  target_link_libraries(ownx_core PUBLIC iphlpapi ws2_32 Rstrtmgr psapi Advapi32)
endif()
if(MSVC)
  target_compile_options(ownx_core PUBLIC /EHsc)
endif()

add_library(ownx_output STATIC
  src/output/envelope.cpp
)
target_include_directories(ownx_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(ownx_output PUBLIC nlohmann_json::nlohmann_json ownx_core)

add_executable(ownx
  src/main.cpp
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
)
target_link_libraries(ownx PRIVATE ownx_core ownx_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(ownx PRIVATE shell32)
endif()
