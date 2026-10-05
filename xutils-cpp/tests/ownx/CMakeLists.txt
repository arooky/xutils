add_executable(ownx_tests
  test_main.cpp
  test_parse.cpp
  test_module_scan.cpp
  test_cli.cpp
)
target_link_libraries(ownx_tests PRIVATE ownx_core ownx_output doctest::doctest)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." OWNX_REPO_ROOT)
target_compile_definitions(ownx_tests PRIVATE
  OWNX_EXECUTABLE="$<TARGET_FILE:ownx>"
  OWNX_VERSION="0.6.1"
  OWNX_REPO_ROOT="${OWNX_REPO_ROOT}"
)
add_dependencies(ownx_tests ownx)
add_test(NAME ownx_tests COMMAND ownx_tests)
set_tests_properties(ownx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:ownx>")
if(WIN32)
  target_link_libraries(ownx_tests PRIVATE ws2_32 Advapi32)
endif()
