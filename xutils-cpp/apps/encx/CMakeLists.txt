# encx 可执行文件 + 可单测的 core/output 静态库。
set(ENCX_VERSION_VALUE "0.15.0")

find_package(Iconv REQUIRED)

add_library(encx_core STATIC
  src/core/backup_plan.cpp
  src/core/encoding.cpp
  src/core/fsx.cpp
  src/core/glob.cpp
)
target_include_directories(encx_core PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(encx_core PUBLIC Iconv::Iconv)
if(WIN32)
  target_link_libraries(encx_core PUBLIC bcrypt)
endif()
target_compile_definitions(encx_core PUBLIC ENCX_VERSION="${ENCX_VERSION_VALUE}")
if(MSVC)
  target_compile_options(encx_core PUBLIC /EHsc)
endif()

add_library(encx_output STATIC
  src/output/envelope.cpp
)
target_include_directories(encx_output PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_link_libraries(encx_output PUBLIC nlohmann_json::nlohmann_json encx_core)

add_executable(encx
  src/main.cpp
  src/cli/run.cpp
  src/cli/utf8.cpp
  src/cli/execute.cpp
)
target_link_libraries(encx PRIVATE encx_core encx_output CLI11::CLI11)
if(WIN32)
  target_link_libraries(encx PRIVATE shell32)
endif()
