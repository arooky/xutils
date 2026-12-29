add_executable(ownx_tests
  test_main.cpp
  ../../apps/ownx/src/cli/execute.cpp
  test_maps.cpp
  test_parse.cpp
  test_module_scan.cpp
  test_cli.cpp
  test_output_failure.cpp
  ../../apps/ownx/src/cli/run.cpp
)
target_link_libraries(ownx_tests PRIVATE ownx_core ownx_output doctest::doctest CLI11::CLI11)
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." OWNX_REPO_ROOT)
target_compile_definitions(ownx_tests PRIVATE
  OWNX_MAPS_FIXTURE="$<TARGET_FILE:ownx_maps_fixture>"
  OWNX_EXECUTABLE="$<TARGET_FILE:ownx>"
  OWNX_VERSION="0.13.0"
  OWNX_REPO_ROOT="${OWNX_REPO_ROOT}"
)
add_executable(ownx_maps_fixture maps_fixture.cpp)
target_link_libraries(ownx_maps_fixture PRIVATE nlohmann_json::nlohmann_json)
if(WIN32)
  target_link_libraries(ownx_maps_fixture PRIVATE Advapi32)
endif()
add_dependencies(ownx_tests ownx ownx_maps_fixture)
add_test(NAME ownx_tests COMMAND ownx_tests)
set_tests_properties(ownx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:ownx>")
if(WIN32)
  target_link_libraries(ownx_tests PRIVATE ws2_32 Advapi32)
endif()
