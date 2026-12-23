add_executable(headx_tests
  test_main.cpp
  test_path_list.cpp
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
  HEADX_REPO_ROOT="${HEADX_REPO_ROOT}"
)
add_dependencies(headx_tests headx)
add_test(NAME headx_tests COMMAND headx_tests)
set_tests_properties(headx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:headx>")

find_program(HEADX_PWSH pwsh ${xutils_required_shells})
if(HEADX_PWSH)
  add_test(NAME headx_completion_tests COMMAND "${HEADX_PWSH}" -NoProfile
    -File "${CMAKE_CURRENT_SOURCE_DIR}/test_completion.ps1" -Executable "$<TARGET_FILE:headx>")
endif()
find_program(HEADX_BASH bash ${xutils_required_shells})
if(HEADX_BASH)
  add_test(NAME headx_bash_completion_tests COMMAND "${HEADX_BASH}"
    "${CMAKE_CURRENT_SOURCE_DIR}/test_completion.sh" "$<TARGET_FILE:headx>")
endif()

find_package(Python3 COMPONENTS Interpreter REQUIRED)
add_test(NAME headx_files0 COMMAND "${Python3_EXECUTABLE}" -X utf8
  "${CMAKE_CURRENT_SOURCE_DIR}/files0.py" "$<TARGET_FILE:headx>")
set_tests_properties(headx_files0 PROPERTIES TIMEOUT 90)
