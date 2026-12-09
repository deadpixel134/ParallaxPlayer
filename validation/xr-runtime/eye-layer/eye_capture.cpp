#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include <openxr/openxr_loader_negotiation.h>

#include <chrono>
#include <cstring>
#include <cwchar>
#include <deque>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

namespace {
using Microsoft::WRL::ComPtr;
using Clock = std::chrono::steady_clock;

// This diagnostic supports a single Parallax instance and its D3D11 session.
PFN_xrGetInstanceProcAddr nextGet;
PFN_xrCreateSession nextCreateSession;
PFN_xrDestroySession nextDestroySession;
PFN_xrCreateSwapchain nextCreateSwapchain;
PFN_xrDestroySwapchain nextDestroySwapchain;
PFN_xrEnumerateSwapchainImages nextEnumerateImages;
PFN_xrAcquireSwapchainImage nextAcquire;
PFN_xrWaitSwapchainImage nextWait;
PFN_xrReleaseSwapchainImage nextRelease;
PFN_xrBeginFrame nextBegin;
PFN_xrEndFrame nextEnd;

struct Acquisition {
    uint32_t index;
    bool waited = false;
};
struct Readback {
    uint64_t frame = 0;
    uint32_t image = 0, width = 0, height = 0;
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    std::vector<std::vector<char>> slices;
    double cpuMs = 0;
};
struct Swapchain {
    std::deque<Acquisition> acquired;
    Readback captured;
};

std::mutex mutex;
std::unordered_map<XrSwapchain, Swapchain> swapchains;
XrSession captureSession = XR_NULL_HANDLE;
ComPtr<ID3D11Device> device;
std::filesystem::path output;
uint64_t selectedFrame, frame;
bool written;

void diagnostic(const char* reason) {
    std::ofstream(output / "layer-status.txt", std::ios::app) << reason << '\n';
}

// The waited image is still owned by the application before release.
bool capture(XrSwapchain handle, Swapchain& chain) {
    const auto start = Clock::now();
    uint32_t count = 0;
    if (XR_FAILED(nextEnumerateImages(handle, 0, &count, nullptr)) || !count || count > 32) return false;
    std::vector<XrSwapchainImageD3D11KHR> images(count, { XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR });
    if (XR_FAILED(nextEnumerateImages(handle, count, &count,
        reinterpret_cast<XrSwapchainImageBaseHeader*>(images.data())))) return false;
    const uint32_t index = chain.acquired.front().index;
    if (index >= count || !images[index].texture) return false;

    ID3D11Texture2D* source = images[index].texture;
    D3D11_TEXTURE2D_DESC desc{};
    source->GetDesc(&desc);
    const bool rgba = desc.Format == DXGI_FORMAT_R8G8B8A8_UNORM ||
                      desc.Format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ||
                      desc.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS;
    const bool bgra = desc.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                      desc.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB ||
                      desc.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS;
    if ((!rgba && !bgra) || desc.SampleDesc.Count != 1 || !desc.ArraySize || desc.ArraySize > 2 ||
        desc.Width > 4096 || desc.Height > 4096) return false;

    auto stagingDesc = desc;
    stagingDesc.MipLevels = 1;
    stagingDesc.Usage = D3D11_USAGE_STAGING;
    stagingDesc.BindFlags = 0;
    stagingDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    stagingDesc.MiscFlags = 0;
    ComPtr<ID3D11Texture2D> staging;
    if (FAILED(device->CreateTexture2D(&stagingDesc, nullptr, &staging))) return false;
    ComPtr<ID3D11DeviceContext> context;
    device->GetImmediateContext(&context);
    if (!context) return false;
    for (uint32_t slice = 0; slice < desc.ArraySize; ++slice) {
        context->CopySubresourceRegion(staging.Get(), slice, 0, 0, 0, source,
            D3D11CalcSubresource(0, slice, desc.MipLevels), nullptr);
    }

    Readback data;
    data.frame = frame;
    data.image = index;
    data.width = desc.Width;
    data.height = desc.Height;
    data.format = desc.Format;
    for (uint32_t slice = 0; slice < desc.ArraySize; ++slice) {
        auto& rgb = data.slices.emplace_back(size_t(desc.Width) * desc.Height * 3);
        D3D11_MAPPED_SUBRESOURCE map{};
        if (FAILED(context->Map(staging.Get(), slice, D3D11_MAP_READ, 0, &map))) return false;
        for (uint32_t y = 0; y < desc.Height; ++y) {
            auto* src = static_cast<const unsigned char*>(map.pData) + size_t(y) * map.RowPitch;
            auto* dst = rgb.data() + size_t(y) * desc.Width * 3;
            for (uint32_t x = 0; x < desc.Width; ++x, src += 4, dst += 3) {
                dst[0] = static_cast<char>(src[bgra ? 2 : 0]);
                dst[1] = static_cast<char>(src[1]);
                dst[2] = static_cast<char>(src[bgra ? 0 : 2]);
            }
        }
        context->Unmap(staging.Get(), slice);
    }
    data.cpuMs = std::chrono::duration<double, std::milli>(Clock::now() - start).count();
    chain.captured = std::move(data);
    return true;
}

bool saveView(uint32_t view, const XrSwapchainSubImage& subImage, const Readback& data) {
    const auto rect = subImage.imageRect;
    if (rect.offset.x < 0 || rect.offset.y < 0 || rect.extent.width <= 0 || rect.extent.height <= 0 ||
        uint64_t(rect.offset.x) + rect.extent.width > data.width ||
        uint64_t(rect.offset.y) + rect.extent.height > data.height ||
        subImage.imageArrayIndex >= data.slices.size()) return false;

    const auto& rgb = data.slices[subImage.imageArrayIndex];
    std::ofstream file(output / ("view-" + std::to_string(view) + ".ppm"), std::ios::binary);
    file << "P6\n" << rect.extent.width << ' ' << rect.extent.height << "\n255\n";
    for (int32_t y = 0; y < rect.extent.height; ++y) {
        const auto pos = (size_t(rect.offset.y + y) * data.width + rect.offset.x) * 3;
        file.write(rgb.data() + pos, std::streamsize(rect.extent.width) * 3);
    }
    return file.good();
}

XrResult XRAPI_CALL createSession(XrInstance instance, const XrSessionCreateInfo* info, XrSession* session) {
    const XrResult result = nextCreateSession(instance, info, session);
    if (XR_SUCCEEDED(result)) {
        std::lock_guard lock(mutex);
        for (auto* ext = static_cast<const XrBaseInStructure*>(info->next); ext; ext = ext->next) {
            if (ext->type == XR_TYPE_GRAPHICS_BINDING_D3D11_KHR && captureSession == XR_NULL_HANDLE) {
                device = reinterpret_cast<const XrGraphicsBindingD3D11KHR*>(ext)->device;
                captureSession = *session;
                diagnostic("D3D11 session");
                break;
            }
        }
    }
    return result;
}

XrResult XRAPI_CALL createSwapchain(XrSession session, const XrSwapchainCreateInfo* info, XrSwapchain* handle) {
    const XrResult result = nextCreateSwapchain(session, info, handle);
    std::lock_guard lock(mutex);
    if (XR_SUCCEEDED(result) && session == captureSession &&
        (info->usageFlags & XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT)) swapchains.try_emplace(*handle);
    return result;
}

XrResult XRAPI_CALL destroySession(XrSession session) {
    const XrResult result = nextDestroySession(session);
    std::lock_guard lock(mutex);
    if (XR_SUCCEEDED(result) && session == captureSession) {
        captureSession = XR_NULL_HANDLE;
        swapchains.clear();
        device.Reset();
    }
    return result;
}

XrResult XRAPI_CALL destroySwapchain(XrSwapchain handle) {
    const XrResult result = nextDestroySwapchain(handle);
    if (XR_SUCCEEDED(result)) {
        std::lock_guard lock(mutex);
        swapchains.erase(handle);
    }
    return result;
}

XrResult XRAPI_CALL acquire(XrSwapchain handle, const XrSwapchainImageAcquireInfo* info, uint32_t* index) {
    const XrResult result = nextAcquire(handle, info, index);
    std::lock_guard lock(mutex);
    auto chain = swapchains.find(handle);
    if (XR_SUCCEEDED(result) && chain != swapchains.end()) chain->second.acquired.push_back({ *index });
    return result;
}

XrResult XRAPI_CALL wait(XrSwapchain handle, const XrSwapchainImageWaitInfo* info) {
    const XrResult result = nextWait(handle, info);
    std::lock_guard lock(mutex);
    auto chain = swapchains.find(handle);
    if (result == XR_SUCCESS && chain != swapchains.end()) {
        for (auto& image : chain->second.acquired) {
            if (!image.waited) { image.waited = true; break; }
        }
    }
    return result;
}

XrResult XRAPI_CALL release(XrSwapchain handle, const XrSwapchainImageReleaseInfo* info) {
    std::lock_guard lock(mutex);
    auto found = swapchains.find(handle);
    if (found == swapchains.end()) return nextRelease(handle, info);
    auto& chain = found->second;
    if (!written && device && frame == selectedFrame && !chain.acquired.empty() &&
        chain.acquired.front().waited && !capture(handle, chain)) diagnostic("selected color image readback unavailable");
    const XrResult result = nextRelease(handle, info);
    if (XR_SUCCEEDED(result) && !chain.acquired.empty()) chain.acquired.pop_front();
    if (XR_FAILED(result)) chain.captured = {};
    return result;
}

XrResult XRAPI_CALL begin(XrSession session, const XrFrameBeginInfo* info) {
    const XrResult result = nextBegin(session, info);
    std::lock_guard lock(mutex);
    if (XR_SUCCEEDED(result) && session == captureSession) ++frame;
    return result;
}

XrResult XRAPI_CALL end(XrSession session, const XrFrameEndInfo* info) {
    const XrResult result = nextEnd(session, info);
    std::lock_guard lock(mutex);
    if (XR_FAILED(result) || written || session != captureSession || frame != selectedFrame) return result;
    for (uint32_t l = 0; l < info->layerCount; ++l) {
        if (info->layers[l]->type != XR_TYPE_COMPOSITION_LAYER_PROJECTION) continue;
        const auto& projection = *reinterpret_cast<const XrCompositionLayerProjection*>(info->layers[l]);
        if (projection.viewCount != 2) continue;
        for (uint32_t i = 0; i < 2; ++i) {
            const auto& sub = projection.views[i].subImage;
            auto found = swapchains.find(sub.swapchain);
            if (found == swapchains.end() || found->second.captured.frame != selectedFrame ||
                !saveView(i, sub, found->second.captured)) {
                diagnostic("submitted view had no matching pre-release copy");
                return result;
            }
        }
        std::ofstream manifest(output / "submitted.csv");
        manifest << "xr_frame,display_time,xr_result,view,swapchain_image,array_index,dxgi_format,x,y,w,h,"
                    "eye_x,eye_y,eye_z,qx,qy,qz,qw,fov_left,fov_right,fov_up,fov_down,pre_release_cpu_ms\n";
        for (uint32_t i = 0; i < 2; ++i) {
            const auto& view = projection.views[i];
            const auto& sub = view.subImage;
            const auto& data = swapchains.at(sub.swapchain).captured;
            manifest << frame << ',' << info->displayTime << ',' << result << ',' << i << ','
                << data.image << ',' << sub.imageArrayIndex << ',' << data.format << ',' << sub.imageRect.offset.x << ','
                << sub.imageRect.offset.y << ',' << sub.imageRect.extent.width << ',' << sub.imageRect.extent.height
                << ',' << view.pose.position.x << ',' << view.pose.position.y << ',' << view.pose.position.z
                << ',' << view.pose.orientation.x << ',' << view.pose.orientation.y << ',' << view.pose.orientation.z
                << ',' << view.pose.orientation.w << ',' << view.fov.angleLeft << ',' << view.fov.angleRight
                << ',' << view.fov.angleUp << ',' << view.fov.angleDown << ',' << data.cpuMs << '\n';
        }
        written = true;
        diagnostic("saved two views from successful xrEndFrame");
        return result;
    }
    diagnostic("selected frame did not contain a stereo projection");
    return result;
}

XrResult XRAPI_CALL getProc(XrInstance instance, const char* name, PFN_xrVoidFunction* function) {
#define INTERCEPT(xrName, handler) if (std::strcmp(name, #xrName) == 0) { \
    *function = reinterpret_cast<PFN_xrVoidFunction>(handler); return XR_SUCCESS; }
    INTERCEPT(xrGetInstanceProcAddr, getProc)
    INTERCEPT(xrCreateSession, createSession)
    INTERCEPT(xrDestroySession, destroySession)
    INTERCEPT(xrCreateSwapchain, createSwapchain)
    INTERCEPT(xrDestroySwapchain, destroySwapchain)
    INTERCEPT(xrAcquireSwapchainImage, acquire)
    INTERCEPT(xrWaitSwapchainImage, wait)
    INTERCEPT(xrReleaseSwapchainImage, release)
    INTERCEPT(xrBeginFrame, begin)
    INTERCEPT(xrEndFrame, end)
#undef INTERCEPT
    return nextGet(instance, name, function);
}

XrResult XRAPI_CALL createLayer(const XrInstanceCreateInfo* info, const XrApiLayerCreateInfo* layer, XrInstance* instance) {
    XrApiLayerCreateInfo forwarded = *layer;
    forwarded.nextInfo = layer->nextInfo->next;
    nextGet = layer->nextInfo->nextGetInstanceProcAddr;
    const XrResult result = layer->nextInfo->nextCreateApiLayerInstance(info, &forwarded, instance);
    if (XR_FAILED(result)) return result;
#define LOAD(xrName, field) { PFN_xrVoidFunction fn = nullptr; nextGet(*instance, #xrName, &fn); \
    field = reinterpret_cast<PFN_##xrName>(fn); }
    LOAD(xrCreateSession, nextCreateSession)
    LOAD(xrDestroySession, nextDestroySession)
    LOAD(xrCreateSwapchain, nextCreateSwapchain)
    LOAD(xrDestroySwapchain, nextDestroySwapchain)
    LOAD(xrEnumerateSwapchainImages, nextEnumerateImages)
    LOAD(xrAcquireSwapchainImage, nextAcquire)
    LOAD(xrWaitSwapchainImage, nextWait)
    LOAD(xrReleaseSwapchainImage, nextRelease)
    LOAD(xrBeginFrame, nextBegin)
    LOAD(xrEndFrame, nextEnd)
#undef LOAD
    diagnostic("Parallax explicit capture layer initialized");
    return result;
}
}

extern "C" __declspec(dllexport) XrResult XRAPI_CALL xrNegotiateLoaderApiLayerInterface(
    const XrNegotiateLoaderInfo* loader, const char* name, XrNegotiateApiLayerRequest* request) {
    wchar_t exe[MAX_PATH]{}, directory[4096]{}, requested[32]{};
    if (!GetModuleFileNameW(nullptr, exe, MAX_PATH) ||
        _wcsicmp(std::filesystem::path(exe).filename().c_str(), L"ParallaxPlayer.exe") != 0 ||
        std::strcmp(name, "XR_APILAYER_PARALLAX_eye_capture") != 0)
        return XR_ERROR_INITIALIZATION_FAILED;
    const DWORD dirLen = GetEnvironmentVariableW(L"PARALLAX_EYE_DIR", directory, 4096);
    const DWORD frameLen = GetEnvironmentVariableW(L"PARALLAX_EYE_FRAME", requested, 32);
    if (!dirLen || dirLen >= 4096 || !frameLen || frameLen >= 32 ||
        !std::filesystem::is_directory(directory) || loader->minInterfaceVersion > 1 ||
        loader->maxInterfaceVersion < 1) return XR_ERROR_INITIALIZATION_FAILED;
    wchar_t* end = nullptr;
    selectedFrame = std::wcstoull(requested, &end, 10);
    if (!selectedFrame || *end) return XR_ERROR_INITIALIZATION_FAILED;
    output = directory;
    request->layerInterfaceVersion = 1;
    request->layerApiVersion = XR_MAKE_VERSION(1, 1, 0);
    request->getInstanceProcAddr = getProc;
    request->createApiLayerInstance = createLayer;
    return XR_SUCCESS;
}
