add_executable(headx_tests
  test_main.cpp
  test_sniff.cpp
  test_zip.cpp
  test_png.cpp
  test_pe.cpp
  test_cli.cpp
  test_wasm.cpp
  test_macho_lc.cpp
)
target_link_libraries(headx_tests PRIVATE headx_core headx_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." HEADX_REPO_ROOT)
target_compile_definitions(headx_tests PRIVATE
  HEADX_EXECUTABLE="$<TARGET_FILE:headx>"
  HEADX_VERSION="0.12.1"
  HEADX_REPO_ROOT="${HEADX_REPO_ROOT}"
)
add_dependencies(headx_tests headx)
add_test(NAME headx_tests COMMAND headx_tests)
set_tests_properties(headx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:headx>")
