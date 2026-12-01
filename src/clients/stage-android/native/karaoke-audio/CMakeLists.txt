cmake_minimum_required(VERSION 3.22)
project(karaoke_audio VERSION 0.1.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
    set(CMAKE_BUILD_TYPE RelWithDebInfo CACHE STRING "Build type" FORCE)
endif()

option(KARAOKE_AUDIO_BUILD_TESTS "Build the desktop gtest suite" ON)
option(KARAOKE_AUDIO_RT_GUARD
       "Enable the debug realtime allocation/lock guard (tests force it ON)" OFF)
set(KARAOKE_AUDIO_FFMPEG "ffmpeg" CACHE STRING
    "ffmpeg binary used by decoder_tests to build reference PCM")
set(KARAOKE_AUDIO_DEMO_TRACKS_DIR "" CACHE PATH
    "Directory containing the committed demo Opus stems")

get_filename_component(KARAOKE_AUDIO_REPO_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../../../.."
                       ABSOLUTE)
if(NOT KARAOKE_AUDIO_DEMO_TRACKS_DIR)
    set(KARAOKE_AUDIO_DEMO_TRACKS_DIR
        "${KARAOKE_AUDIO_REPO_ROOT}/src/clients/web/public/demo-tracks")
endif()

set(KARAOKE_AUDIO_ENGINE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/engine")

set(KARAOKE_AUDIO_COMMON_SOURCES
    "${KARAOKE_AUDIO_ENGINE_DIR}/oboe_engine.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/mixer.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/schroeder.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/drift_compensator.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/decoder_amedia.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/jni_bridge.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/youtube_pcm_jni.cpp"
    "${KARAOKE_AUDIO_ENGINE_DIR}/rt_guard.cpp")

if(ANDROID)
    include(FetchContent)
    # Oboe 1.9.3 predates CMake 4, which removed compatibility with
    # cmake_minimum_required(<3.5); this documented override lets the pinned
    # revision configure under CMake 4.x. Drop it when Oboe raises its minimum.
    set(CMAKE_POLICY_VERSION_MINIMUM "3.5" CACHE STRING "Allow Oboe 1.9.3 under CMake 4")
    FetchContent_Declare(oboe
        GIT_REPOSITORY https://github.com/google/oboe.git
        GIT_TAG 1.9.3
        GIT_SHALLOW TRUE)
    FetchContent_MakeAvailable(oboe)
    # Oboe's namespace alias exists only in its installed CMake config, not when
    # it is consumed through add_subdirectory/FetchContent.
    if(NOT TARGET oboe::oboe)
        add_library(oboe::oboe ALIAS oboe)
    endif()
    # Third-party headers must not fail our -Werror gate (Oboe's AudioStream.h
    # has an unused parameter in a default implementation), so consume them as
    # SYSTEM includes instead of through the target's normal include interface.
    set_target_properties(oboe PROPERTIES INTERFACE_INCLUDE_DIRECTORIES "")

    add_library(karaoke-audio SHARED
        ${KARAOKE_AUDIO_COMMON_SOURCES}
        "${KARAOKE_AUDIO_ENGINE_DIR}/stream_oboe.cpp"
        "${KARAOKE_AUDIO_ENGINE_DIR}/media_ndk.cpp")

    target_include_directories(karaoke-audio PUBLIC "${KARAOKE_AUDIO_ENGINE_DIR}")
    target_include_directories(karaoke-audio SYSTEM PRIVATE "${oboe_SOURCE_DIR}/include")
    target_compile_options(karaoke-audio PRIVATE -Wall -Wextra -Werror)
    target_compile_definitions(karaoke-audio PRIVATE KARAOKE_AUDIO_ANDROID=1)
    if(KARAOKE_AUDIO_RT_GUARD)
        target_compile_definitions(karaoke-audio PRIVATE KARAOKE_AUDIO_RT_GUARD=1)
    endif()
    # NDK system libraries are linked by plain name: find_library() returns
    # NOTFOUND under the system-CMake 4.5 + NDK toolchain combination, while the
    # NDK clang driver resolves plain names against the sysroot. The
    # --no-undefined guard below still makes any unresolved symbol a link error.
    target_link_libraries(karaoke-audio PRIVATE oboe::oboe log mediandk android)
    # Fail the NDK build on any unresolved symbol instead of shipping an
    # unloadable .so (media_ndk.cpp needs libmediandk, for example).
    # 16 KB page alignment for Android 15+/16 devices (removes the NDK warning).
    target_link_options(karaoke-audio PRIVATE -Wl,--no-undefined
                        -Wl,-z,max-page-size=16384)
    # Stable location for the .NET for Android MSBuild target that packages the
    # library via @(AndroidNativeLibrary).
    set_target_properties(karaoke-audio PROPERTIES
        OUTPUT_NAME "karaoke-audio"
        LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/native-libs"
        CXX_VISIBILITY_PRESET hidden
        VISIBILITY_INLINES_HIDDEN ON)
else()
    add_library(karaoke-audio STATIC
        ${KARAOKE_AUDIO_COMMON_SOURCES}
        "${KARAOKE_AUDIO_ENGINE_DIR}/stream_fake.cpp"
        "${KARAOKE_AUDIO_ENGINE_DIR}/media_fake.cpp")

    target_include_directories(karaoke-audio PUBLIC "${KARAOKE_AUDIO_ENGINE_DIR}")
    target_compile_options(karaoke-audio PRIVATE -Wall -Wextra -Werror)
    target_compile_definitions(karaoke-audio PRIVATE KARAOKE_AUDIO_DESKTOP=1)
    # The gtest harness is what exercises the guard, so the tests flavor forces
    # it ON regardless of the option.  A release desktop build with tests OFF
    # and the guard OFF pays nothing.
    if(KARAOKE_AUDIO_RT_GUARD OR KARAOKE_AUDIO_BUILD_TESTS)
        target_compile_definitions(karaoke-audio PUBLIC KARAOKE_AUDIO_RT_GUARD=1)
    endif()
    find_package(Threads REQUIRED)
    target_link_libraries(karaoke-audio PUBLIC Threads::Threads)

    if(KARAOKE_AUDIO_BUILD_TESTS)
        enable_testing()
        # Exposes test-only seams (drift seqlock) to the gtest suite.
        target_compile_definitions(karaoke-audio PUBLIC KARAOKE_AUDIO_TESTING=1)
        add_subdirectory(tests)
    endif()
endif()
