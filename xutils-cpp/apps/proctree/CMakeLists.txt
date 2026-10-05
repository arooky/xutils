# proctree 可执行文件 + 可单测的 core/output 静态库。
set(PROCTREE_VERSION_VALUE "0.5.1")

set(PROCTREE_CORE_SRCS src/core/tree.cpp src/core/show.cpp src/core/dot.cpp src/core/duration.cpp src/core/memory.cpp)
if(WIN32)
  list(APPEND PROCTREE_CORE_SRCS src/core/snapshot_win.cpp)
else()
  list(APPEND PROCTREE_CORE_SRCS src/core/snapshot_linux.cpp)
endif()

add_library(proctree_core STATIC ${PROCTREE_CORE_SRCS})
target_include_directories(proctree_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_compile_definitions(proctree_core PUBLIC PROCTREE_VERSION="${PROCTREE_VERSION_VALUE}")
if(WIN32)
  target_link_libraries(proctree_core PUBLIC psapi advapi32)
endif()
if(MSVC)
  target_compile_options(proctree_core PUBLIC /EHsc)
endif()

add_library(proctree_output STATIC
  src/output/envelope.cpp
)
target_include_directories(proctree_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(proctree_output PUBLIC nlohmann_json::nlohmann_json proctree_core)

add_executable(proctree
  src/main.cpp
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
  src/cli/watch.cpp
)
target_link_libraries(proctree PRIVATE proctree_core proctree_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(proctree PRIVATE shell32)
endif()
