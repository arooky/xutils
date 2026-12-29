# headx 可执行文件 + 可单测的 core/output 静态库。
set(HEADX_VERSION_VALUE "0.17.0")

add_library(headx_core STATIC
  src/core/file_input.cpp
  src/core/fsx.cpp
  src/core/sniff.cpp
  src/core/zip_cd.cpp
  src/core/png_chunks.cpp
  src/core/pe_deep.cpp
  src/core/wasm_sections.cpp
  src/core/macho_load_commands.cpp
)
target_include_directories(headx_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_compile_definitions(headx_core PUBLIC HEADX_VERSION="${HEADX_VERSION_VALUE}")
if(MSVC)
  target_compile_options(headx_core PUBLIC /EHsc)
endif()

add_library(headx_output STATIC
  src/output/envelope.cpp
)
target_include_directories(headx_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(headx_output PUBLIC nlohmann_json::nlohmann_json headx_core)

add_executable(headx
  src/main.cpp
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
)
target_link_libraries(headx PRIVATE headx_core headx_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(headx PRIVATE shell32)
endif()
