cmake_minimum_required(VERSION 3.26)
project(ParallaxEyeCapture LANGUAGES CXX)
if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "This layer requires Windows x64.")
endif()
find_path(OPENXR_INCLUDE_DIR openxr/openxr_loader_negotiation.h REQUIRED)
add_library(ParallaxEyeCapture SHARED eye_capture.cpp)
target_include_directories(ParallaxEyeCapture PRIVATE "${OPENXR_INCLUDE_DIR}")
target_compile_features(ParallaxEyeCapture PRIVATE cxx_std_17)
target_compile_definitions(ParallaxEyeCapture PRIVATE XR_USE_GRAPHICS_API_D3D11 WIN32_LEAN_AND_MEAN NOMINMAX)
target_link_libraries(ParallaxEyeCapture PRIVATE d3d11)
add_custom_command(TARGET ParallaxEyeCapture POST_BUILD
  COMMAND ${CMAKE_COMMAND} -E copy_if_different
    "${CMAKE_CURRENT_SOURCE_DIR}/XR_APILAYER_PARALLAX_eye_capture.json" "$<TARGET_FILE_DIR:ParallaxEyeCapture>")
