#pragma once

#include <cstdio>
#include <cstdlib>
#include <doctest/doctest.h>

// CI显式启用的旁路观察者；不筛选用例、不更改断言与产品行为。
struct XutilsCiTrace : doctest::IReporter {
    explicit XutilsCiTrace(const doctest::ContextOptions&) {}
    void report_query(const doctest::QueryData&) override {}
    void test_run_start() override {}
    void test_run_end(const doctest::TestRunStats&) override {}
    void test_case_start(const doctest::TestCaseData& data) override {
        const char* enabled = std::getenv("XUTILS_CI_TEST_TRACE");
        if (enabled && enabled[0] == '1' && enabled[1] == '\0') {
            std::fprintf(stderr, "[xutils-case-start] %s:%u %s\n", data.m_file.c_str(), data.m_line, data.m_name);
            std::fflush(stderr);
        }
    }
    void test_case_reenter(const doctest::TestCaseData& data) override {
        const char* enabled = std::getenv("XUTILS_CI_TEST_TRACE");
        if (enabled && enabled[0] == '1' && enabled[1] == '\0') {
            std::fprintf(stderr, "[xutils-case-reenter] %s:%u %s\n", data.m_file.c_str(), data.m_line, data.m_name);
            std::fflush(stderr);
        }
    }
    void test_case_end(const doctest::CurrentTestCaseStats&) override {
        const char* enabled = std::getenv("XUTILS_CI_TEST_TRACE");
        if (enabled && enabled[0] == '1' && enabled[1] == '\0') {
            std::fputs("[xutils-case-end]\n", stderr);
            std::fflush(stderr);
        }
    }
    void test_case_exception(const doctest::TestCaseException&) override {}
    void subcase_start(const doctest::SubcaseSignature&) override {}
    void subcase_end() override {}
    void log_assert(const doctest::AssertData&) override {}
    void log_message(const doctest::MessageData&) override {}
    void test_case_skipped(const doctest::TestCaseData&) override {}
};

DOCTEST_REGISTER_LISTENER("xutils-ci-trace", 0, XutilsCiTrace);
