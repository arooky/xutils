add_executable(hashx_tests
  test_main.cpp
  test_digest.cpp
  test_gnu.cpp
  test_stream_read.cpp
  test_files_from.cpp
  test_glob.cpp
  test_cli.cpp
  test_walk.cpp
  test_manifest.cpp
  test_interaction.cpp
  test_workspace.cpp
)
target_link_libraries(hashx_tests PRIVATE hashx_cli doctest::doctest)
if(WIN32)
  target_link_libraries(hashx_tests PRIVATE advapi32)
endif()
file(REAL_PATH "${CMAKE_CURRENT_SOURCE_DIR}/../../.." HASHX_REPO_ROOT)
target_compile_definitions(hashx_tests PRIVATE
  HASHX_EXECUTABLE="$<TARGET_FILE:hashx>"
  HASHX_REPO_ROOT="${HASHX_REPO_ROOT}"
)
add_dependencies(hashx_tests hashx)
add_test(NAME hashx_tests COMMAND hashx_tests)
find_program(HASHX_PWSH pwsh ${xutils_required_shells})
if(HASHX_PWSH)
  add_test(NAME hashx_completion_tests COMMAND "${HASHX_PWSH}" -NoProfile
    -File "${CMAKE_CURRENT_SOURCE_DIR}/test_completion.ps1" -Executable "$<TARGET_FILE:hashx>")
endif()
find_program(HASHX_BASH bash ${xutils_required_shells})
if(HASHX_BASH)
  add_test(NAME hashx_bash_completion_tests COMMAND "${HASHX_BASH}"
    "${CMAKE_CURRENT_SOURCE_DIR}/test_completion.sh" "$<TARGET_FILE:hashx>")
endif()
# 与可执行文件同目录，便于加载 vcpkg applocal 的 OpenSSL DLL
set_tests_properties(hashx_tests PROPERTIES WORKING_DIRECTORY "$<TARGET_FILE_DIR:hashx>")
