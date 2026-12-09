#define NOMINMAX
#include "../comfort.h"
#include <d3d11_1.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <new>
#include "cs_Prepare.h"
#include "cs_Match.h"
#include "cs_Global.h"
#include "cs_Field.h"
#include "cs_Observe.h"

using Microsoft::WRL::ComPtr;
namespace {
constexpr int nx = 80, ny = 60;
void check(HRESULT hr) {
    if (FAILED(hr))
        throw hr;
}
struct Surface {
    ComPtr<ID3D11Texture2D> tex;
    ComPtr<ID3D11ShaderResourceView> srv;
    ComPtr<ID3D11UnorderedAccessView> uav;
    void create(ID3D11Device *dev, int width, int height, DXGI_FORMAT format) {
        D3D11_TEXTURE2D_DESC d{};
        d.Width = width;
        d.Height = height;
        d.Format = format;
        d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1;
        d.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS;
        check(dev->CreateTexture2D(&d, nullptr, &tex));
        check(dev->CreateShaderResourceView(tex.Get(), nullptr, &srv));
        check(dev->CreateUnorderedAccessView(tex.Get(), nullptr, &uav));
    }
};
struct Sample {
    ComPtr<ID3D11Texture2D> readback;
    ComPtr<ID3D11Texture2D> center;
    ComPtr<ID3D11Query> disjoint;
    std::array<ComPtr<ID3D11Query>, 4> time;
    int64_t token = 0;
    bool measurementOnly = false;
};
struct Stats {
    int64_t token;
    float shift, target, farLimit, status;
    double prepareMs, matchMs, fieldMs;
    double centerShift, peakShift, coverage;
};
struct Frame {
    unsigned packing, swap, fresh, pad;
    float dt, invWidth, invHeight, padding;
    float focusU, focusV, reserved[2];
};
struct GPU {
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext1> ctx;
    ComPtr<ID3DDeviceContextState> privateState;
    ComPtr<ID3D11ComputeShader> prepare, match, global, field, observe;
    ComPtr<ID3D11Buffer> params;
    ComPtr<ID3D11SamplerState> sampler;
    std::array<Surface, 2> thumbs, states, offsets;
    Surface matches, observed;
    // Source views are submission-local so closing a movie releases its texture.
    std::array<Sample, 12> samples;
    int index = 0;
    bool first = true;
    void init(ID3D11Device *device) {
        dev = device;
        ComPtr<ID3D11Device1> d1;
        check(dev.As(&d1));
        d1->GetImmediateContext1(&ctx);
        auto level = dev->GetFeatureLevel();
        check(d1->CreateDeviceContextState(0, &level, 1, D3D11_SDK_VERSION, __uuidof(ID3D11Device),
                                           nullptr, &privateState));
        check(dev->CreateComputeShader(cs_Prepare, sizeof(cs_Prepare), nullptr, &prepare));
        check(dev->CreateComputeShader(cs_Match, sizeof(cs_Match), nullptr, &match));
        check(dev->CreateComputeShader(cs_Global, sizeof(cs_Global), nullptr, &global));
        check(dev->CreateComputeShader(cs_Field, sizeof(cs_Field), nullptr, &field));
        check(dev->CreateComputeShader(cs_Observe, sizeof(cs_Observe), nullptr, &observe));
        D3D11_BUFFER_DESC b{};
        b.ByteWidth = sizeof(Frame);
        b.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        check(dev->CreateBuffer(&b, nullptr, &params));
        D3D11_SAMPLER_DESC s{};
        s.Filter = D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        s.AddressU = s.AddressV = s.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        s.MaxLOD = D3D11_FLOAT32_MAX;
        s.ComparisonFunc = D3D11_COMPARISON_NEVER;
        check(dev->CreateSamplerState(&s, &sampler));
        for (auto &t : thumbs)
            t.create(dev.Get(), 480, 240, DXGI_FORMAT_R16G16_FLOAT);
        for (auto &t : states)
            t.create(dev.Get(), 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT);
        matches.create(dev.Get(), nx, ny, DXGI_FORMAT_R16G16B16A16_FLOAT);
        for (auto &t : offsets) t.create(dev.Get(), nx, ny, DXGI_FORMAT_R8G8B8A8_UNORM);
        observed.create(dev.Get(), 1, 1, DXGI_FORMAT_R32G32B32A32_FLOAT);
        D3D11_TEXTURE2D_DESC sd{};
        states[0].tex->GetDesc(&sd);
        sd.Usage = D3D11_USAGE_STAGING;
        sd.BindFlags = 0;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        for (auto &slot : samples) {
            check(dev->CreateTexture2D(&sd, nullptr, &slot.readback));
            check(dev->CreateTexture2D(&sd, nullptr, &slot.center));
            D3D11_QUERY_DESC q{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
            check(dev->CreateQuery(&q, &slot.disjoint));
            q.Query = D3D11_QUERY_TIMESTAMP;
            for (auto &t : slot.time)
                check(dev->CreateQuery(&q, &t));
        }
    }
    void pass(ID3D11ComputeShader *shader, Surface &out,
              std::initializer_list<ID3D11ShaderResourceView *> in, unsigned x, unsigned y) {
        ctx->CSSetShader(shader, nullptr, 0);
        ctx->CSSetShaderResources(0, UINT(in.size()), in.begin());
        auto uav = out.uav.Get();
        ctx->CSSetUnorderedAccessViews(0, 1, &uav, nullptr);
        ctx->Dispatch(x, y, 1);
        ID3D11ShaderResourceView *empty[4]{};
        ID3D11UnorderedAccessView *none = nullptr;
        ctx->CSSetUnorderedAccessViews(0, 1, &none, nullptr);
        ctx->CSSetShaderResources(0, 4, empty);
    }
    HRESULT update(ID3D11Texture2D *source, ID3D11Texture2D *dest, uint32_t packing, bool swap,
                float dt, unsigned flags, int64_t token, float focusU=.5f, float focusV=.5f) {
        D3D11_TEXTURE2D_DESC movie{};
        source->GetDesc(&movie);
        if (dest) {
            D3D11_TEXTURE2D_DESC dst{};
            dest->GetDesc(&dst);
            ComPtr<ID3D11Device> owner;
            dest->GetDevice(&owner);
            if (owner.Get() != dev.Get()) return E_INVALIDARG;
            if (dst.Width != nx || dst.Height != ny || dst.ArraySize != 1 || dst.MipLevels != 1 ||
                dst.SampleDesc.Count != 1 || (dst.Format != DXGI_FORMAT_R8G8B8A8_UNORM &&
                dst.Format != DXGI_FORMAT_R8G8B8A8_TYPELESS)) return E_INVALIDARG;
        }
        D3D11_SHADER_RESOURCE_VIEW_DESC desc{};
        desc.Format = movie.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS ? DXGI_FORMAT_R8G8B8A8_UNORM : movie.Format;
        desc.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
        desc.Texture2D.MipLevels = 1;
        ComPtr<ID3D11ShaderResourceView> inputSRV;
        check(dev->CreateShaderResourceView(source, &desc, &inputSRV));
        Sample *slot = nullptr;
        for (auto &s : samples)
            if (!s.token) { slot = &s; break; }
        if (!slot) return S_FALSE; // Never issue unmeasured analysis on saturation.
        slot->token = token;
        slot->measurementOnly = dest == nullptr;
        Frame f{packing,
                swap,
                first || (flags & 1),
                flags,
                std::clamp(dt, 0.f, .1f),
                1.f / movie.Width,
                1.f / movie.Height,
                0, focusU, focusV, {}};
        // Unbind the game's draw state while our passes access its render target. Restore all
        // D3D11.1 bindings before returning to StereoKit. No Wait, Flush or readback here.
        ComPtr<ID3DDeviceContextState> saved;
        ctx->SwapDeviceContextState(privateState.Get(), &saved);
        ctx->Begin(slot->disjoint.Get());
        ctx->End(slot->time[0].Get());
        ctx->UpdateSubresource(params.Get(), 0, nullptr, &f, 0, 0);
        ctx->CSSetConstantBuffers(0, 1, params.GetAddressOf());
        ctx->CSSetSamplers(0, 1, sampler.GetAddressOf());
        int prev = index;
        index = 1 - index;
        pass(prepare.Get(), thumbs[index], {inputSRV.Get()}, 60, 30);
        ctx->End(slot->time[1].Get());
        pass(match.Get(), matches, {thumbs[index].srv.Get()}, nx, ny);
        ctx->End(slot->time[2].Get());
        pass(global.Get(), states[index],
             {matches.srv.Get(), thumbs[index].srv.Get(), thumbs[prev].srv.Get(),
              states[prev].srv.Get()},
             1, 1);
        if (dest) {
            pass(field.Get(), offsets[index], {matches.srv.Get(), states[index].srv.Get(), offsets[prev].srv.Get()}, (nx + 7) / 8,
                 (ny + 7) / 8);
            ctx->CopyResource(dest, offsets[index].tex.Get());
            pass(observe.Get(), observed, {offsets[index].srv.Get()}, 1, 1);
        }
        ctx->End(slot->time[3].Get());
        ctx->CopyResource(slot->readback.Get(), states[index].tex.Get());
        if (dest) ctx->CopyResource(slot->center.Get(), observed.tex.Get());
        ctx->End(slot->disjoint.Get());
        ctx->SwapDeviceContextState(saved.Get(), nullptr);
        first = false;
        return S_OK;
    }
    bool ready(HRESULT hr) {
        if (hr == DXGI_ERROR_WAS_STILL_DRAWING || hr == S_FALSE) return false;
        check(hr);
        return true;
    }
    bool poll(Stats &s) {
        Sample *slot = nullptr;
        for (auto &q : samples)
            if (q.token && (!slot || q.token < slot->token))
                slot = &q;
        if (!slot)
            return false;
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT d{};
        if (!ready(ctx->GetData(slot->disjoint.Get(), &d, sizeof(d), D3D11_ASYNC_GETDATA_DONOTFLUSH)))
            return false;
        UINT64 t[4]{};
        for (int i = 0; !d.Disjoint && d.Frequency && i < 4; i++)
            if (!ready(ctx->GetData(slot->time[i].Get(), &t[i], sizeof(t[i]),
                             D3D11_ASYNC_GETDATA_DONOTFLUSH)))
                return false;
        D3D11_MAPPED_SUBRESOURCE m{};
        if (!ready(ctx->Map(slot->readback.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m)))
            return false;
        const float *v = static_cast<const float *>(m.pData);
        bool valid = !d.Disjoint && d.Frequency && std::is_sorted(t, t + 4);
        double tick = valid ? 1000. / double(d.Frequency) : 0;
        s = {
            slot->token,         v[0], v[1], v[2], v[3], (t[1] - t[0]) * tick, (t[2] - t[1]) * tick,
            (t[3] - t[2]) * tick};
        if (!valid) s.prepareMs = s.matchMs = s.fieldMs = -1;
        ctx->Unmap(slot->readback.Get(), 0);
        if (!slot->measurementOnly) {
            if (!ready(ctx->Map(slot->center.Get(), 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m)))
                return false;
            const auto *values = static_cast<const float *>(m.pData);
            s.centerShift = values[0];
            s.peakShift = values[1];
            s.coverage = values[2];
            ctx->Unmap(slot->center.Get(), 0);
        }
        if (!std::isfinite(s.shift) || !std::isfinite(s.target) || !std::isfinite(s.farLimit) ||
            !std::isfinite(s.status) || !std::isfinite(s.centerShift) || !std::isfinite(s.peakShift) ||
            !std::isfinite(s.coverage) || s.coverage < 0 || s.coverage > 1)
            s = {slot->token, 0, 0, 0, 0, -1, -1, -1};
        slot->token = 0;
        return true;
    }
};
} // namespace
extern "C" {
PC_API int32_t pc_gpu_create(ID3D11Device *d, GPU **out) {
    if (!d || !out)
        return E_INVALIDARG;
    *out = nullptr;
    auto *p = new (std::nothrow) GPU;
    if (!p)
        return E_OUTOFMEMORY;
    try {
        p->init(d);
        *out = p;
        return S_OK;
    } catch (HRESULT hr) {
        delete p;
        *out = nullptr;
        return hr;
    }
}
PC_API int32_t pc_gpu_update(GPU *g, ID3D11Texture2D *in, ID3D11Texture2D *out, unsigned packing,
                             int swap, float dt, int flags, int64_t token) {
    if (!g || !in || !out || packing < 1 || packing > 2 || token <= 0 || !std::isfinite(dt) || (flags & ~7))
        return E_INVALIDARG;
    try {
        return g->update(in, out, packing, swap != 0, dt, flags, token);
    } catch (HRESULT hr) {
        return hr;
    }
}
PC_API int32_t pc_gpu_update_focus(GPU *g, ID3D11Texture2D *in, ID3D11Texture2D *out, unsigned packing,
                                   int swap, float dt, int flags, int64_t token, float u, float v) {
    if (!g || !in || !out || packing < 1 || packing > 2 || token <= 0 || !std::isfinite(dt) ||
        !std::isfinite(u) || !std::isfinite(v) || (flags & ~7)) return E_INVALIDARG;
    try {
        return g->update(in, out, packing, swap != 0, dt, flags | 8, token, u, v);
    } catch (HRESULT hr) { return hr; }
}
PC_API int32_t pc_gpu_measure_focus(GPU *g, ID3D11Texture2D *in, unsigned packing,
                                   int swap, int fresh, int64_t token, float u, float v) {
    if (!g || !in || packing < 1 || packing > 2 || token <= 0 ||
        !std::isfinite(u) || !std::isfinite(v)) return E_INVALIDARG;
    try {
        return g->update(in, nullptr, packing, swap != 0, 0.f, 24u | (fresh ? 1u : 0u), token, u, v);
    } catch (HRESULT hr) { return hr; }
}
PC_API int32_t pc_gpu_poll(GPU *g, Stats *s) {
    if (!g || !s) return E_INVALIDARG;
    try { return g->poll(*s); } catch (HRESULT hr) { return hr; }
}
PC_API void pc_gpu_destroy(GPU *g) { delete g; }
}
