cmake_minimum_required(VERSION 3.18)

# Windows: link the C/C++ runtime statically so the engine starts on a PC without
# the Visual C++ redistributable. (Must be set before project().)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

project(klipper_capture VERSION 1.0.0 LANGUAGES C CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_C_STANDARD 11)

if(NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
  set(CMAKE_BUILD_TYPE Release CACHE STRING "" FORCE)
endif()

# ---------------------------------------------------------------- JSON (IPC)
include(FetchContent)
FetchContent_Declare(json
  URL https://github.com/nlohmann/json/releases/download/v3.11.3/json.tar.xz)
FetchContent_MakeAvailable(json)

# -------------------------------------------------------------------- FFmpeg
# Two ways to find FFmpeg:
#   -DFFMPEG_ROOT=<dir>   a "shared" FFmpeg bundle with include/ and lib/ (release builds; the
#                         libraries are shipped next to the binary)
#   (nothing)             the system FFmpeg through pkg-config (local Linux builds)
set(FFMPEG_ROOT "" CACHE PATH "Root of a shared FFmpeg build (include/, lib/, bin/)")
set(KC_FFMPEG_LIBS avcodec avformat avutil swresample swscale)

add_library(kc_ffmpeg INTERFACE)
if(FFMPEG_ROOT)
  find_path(KC_FFMPEG_INCLUDE_DIR libavcodec/avcodec.h
    PATHS "${FFMPEG_ROOT}/include" NO_DEFAULT_PATH REQUIRED)
  target_include_directories(kc_ffmpeg INTERFACE "${KC_FFMPEG_INCLUDE_DIR}")
  set(_kc_saved_suffixes "${CMAKE_FIND_LIBRARY_SUFFIXES}")
  if(WIN32)
    set(CMAKE_FIND_LIBRARY_SUFFIXES ".lib" ".dll.a")
  endif()
  foreach(_lib ${KC_FFMPEG_LIBS})
    find_library(KC_FFMPEG_${_lib}_LIBRARY NAMES ${_lib} lib${_lib}
      PATHS "${FFMPEG_ROOT}/lib" "${FFMPEG_ROOT}/bin" NO_DEFAULT_PATH REQUIRED)
    target_link_libraries(kc_ffmpeg INTERFACE "${KC_FFMPEG_${_lib}_LIBRARY}")
  endforeach()
  set(CMAKE_FIND_LIBRARY_SUFFIXES "${_kc_saved_suffixes}")
else()
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(KC_FFMPEG_PC REQUIRED IMPORTED_TARGET
    libavcodec libavformat libavutil libswresample libswscale)
  target_link_libraries(kc_ffmpeg INTERFACE PkgConfig::KC_FFMPEG_PC)
endif()

# ---------------------------------------------------------------- the engine
set(KC_CORE_SOURCES
  core/common.cpp
  core/ipc.cpp
  core/config.cpp
  core/hotkey_names.cpp
  core/packet_ring.cpp
  core/video_encoder.cpp
  core/audio_mixer.cpp
  core/mp4_writer.cpp
  core/engine.cpp
  core/main.cpp)

if(WIN32)
  set(KC_PLATFORM_SOURCES
    win/win_video_dxgi.cpp
    win/win_audio_wasapi.cpp
    win/win_hotkeys.cpp
    win/win_platform.cpp)
elseif(UNIX AND NOT APPLE)
  set(KC_PLATFORM_SOURCES
    linux/linux_video_kms.cpp
    linux/linux_video_x11.cpp
    linux/linux_audio_pulse.cpp
    linux/linux_hotkeys_x11.cpp
    linux/linux_platform.cpp)
else()
  message(FATAL_ERROR "klipper-capture supports Windows and Linux only.")
endif()

add_executable(klipper-capture ${KC_CORE_SOURCES} ${KC_PLATFORM_SOURCES})
target_include_directories(klipper-capture PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
target_compile_definitions(klipper-capture PRIVATE KC_VERSION="${PROJECT_VERSION}")
target_link_libraries(klipper-capture PRIVATE kc_ffmpeg nlohmann_json::nlohmann_json)

find_package(Threads REQUIRED)
target_link_libraries(klipper-capture PRIVATE Threads::Threads)

if(WIN32)
  target_compile_definitions(klipper-capture PRIVATE
    NOMINMAX WIN32_LEAN_AND_MEAN UNICODE _UNICODE _CRT_SECURE_NO_WARNINGS)
  target_link_libraries(klipper-capture PRIVATE d3d11 dxgi ole32 oleaut32 winmm user32 gdi32 uuid)
  if(MSVC)
    target_compile_options(klipper-capture PRIVATE /W3 /utf-8 /EHsc)
  endif()
else()
  find_package(PkgConfig REQUIRED)
  pkg_check_modules(KC_LINUX REQUIRED IMPORTED_TARGET
    libdrm egl glesv2 libpulse-simple x11 xext xrandr xfixes xi)
  target_link_libraries(klipper-capture PRIVATE PkgConfig::KC_LINUX ${CMAKE_DL_LIBS})
  target_compile_options(klipper-capture PRIVATE -Wall -Wextra -Wno-unused-parameter)

  # The bundled FFmpeg libraries live in ./lib next to the binary.
  set_target_properties(klipper-capture PROPERTIES
    BUILD_WITH_INSTALL_RPATH ON
    INSTALL_RPATH "\$ORIGIN/lib")

  # Tiny privileged helper: hands KMS framebuffers (DMA-BUF) to the engine.
  # It must stay free of bundled libraries because it runs with a file capability.
  pkg_check_modules(KC_DRM REQUIRED IMPORTED_TARGET libdrm)
  add_executable(klipper-kms-helper linux/kms_helper.c)
  target_link_libraries(klipper-kms-helper PRIVATE PkgConfig::KC_DRM)
  target_compile_options(klipper-kms-helper PRIVATE -Wall -Wextra)
  install(TARGETS klipper-kms-helper RUNTIME DESTINATION .)
endif()

install(TARGETS klipper-capture RUNTIME DESTINATION .)
