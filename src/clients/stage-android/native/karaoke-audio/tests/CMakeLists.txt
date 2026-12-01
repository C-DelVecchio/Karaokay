include(FetchContent)

set(gtest_force_shared_crt ON CACHE BOOL "" FORCE)
set(INSTALL_GTEST OFF CACHE BOOL "" FORCE)
set(BUILD_GMOCK OFF CACHE BOOL "" FORCE)

FetchContent_Declare(googletest
    GIT_REPOSITORY https://github.com/google/googletest.git
    GIT_TAG v1.15.2
    GIT_SHALLOW TRUE)
FetchContent_MakeAvailable(googletest)

function(karaoke_add_native_test name source)
    add_executable(${name} ${source})
    target_link_libraries(${name} PRIVATE karaoke-audio GTest::gtest_main)
    target_include_directories(${name} PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}"
                                               "${CMAKE_CURRENT_SOURCE_DIR}/..")
    target_compile_options(${name} PRIVATE -Wall -Wextra -Werror)
    target_compile_definitions(${name} PRIVATE
        KARAOKE_FFMPEG_BIN="${KARAOKE_AUDIO_FFMPEG}"
        KARAOKE_DEMO_TRACKS_DIR="${KARAOKE_AUDIO_DEMO_TRACKS_DIR}")
    add_test(NAME ${name} COMMAND ${name})
    set_tests_properties(${name} PROPERTIES
        TIMEOUT 300
        ENVIRONMENT "KARAOKE_FFMPEG_BIN=${KARAOKE_AUDIO_FFMPEG};KARAOKE_DEMO_TRACKS_DIR=${KARAOKE_AUDIO_DEMO_TRACKS_DIR}")
endfunction()

karaoke_add_native_test(ring_tests ring_tests.cpp)
karaoke_add_native_test(drift_tests drift_tests.cpp)
karaoke_add_native_test(decoder_tests decoder_tests.cpp)
karaoke_add_native_test(mixer_tests mixer_tests.cpp)
karaoke_add_native_test(reverb_tests reverb_tests.cpp)
karaoke_add_native_test(realtime_guard_tests realtime_guard_tests.cpp)
karaoke_add_native_test(engine_tests engine_tests.cpp)
