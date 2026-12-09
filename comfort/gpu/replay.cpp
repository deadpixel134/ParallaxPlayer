// Hardware replay for deterministic, source-clock transitions and native failure paths.
// Input: uint32 width,height,count followed by count [uint32 flags, RGBA8 image] records.
#define NOMINMAX
#include <d3d11.h>
#include <wrl/client.h>
#include <algorithm>
#include <chrono>
#include <cstdint>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

using Microsoft::WRL::ComPtr;
struct Stats {
    int64_t token;
    float shift,target,limit,status;
    double prepare,match,field,center,peak,coverage;
};
extern "C" {
int pc_gpu_create(ID3D11Device*,void**);
int pc_gpu_update(void*,ID3D11Texture2D*,ID3D11Texture2D*,unsigned,int,float,int,int64_t);
int pc_gpu_update_focus(void*,ID3D11Texture2D*,ID3D11Texture2D*,unsigned,int,float,int,int64_t,float,float);
int pc_gpu_poll(void*,Stats*);
void pc_gpu_destroy(void*);
}
static void check(HRESULT hr) {
    if (FAILED(hr)) throw std::runtime_error("D3D failure " + std::to_string(hr));
}
int main(int argc, char** argv) {
    // Optional focus track contains one normalized eye-UV pair per frame.
    if (argc!=2 && argc!=3) return 2;
    std::ifstream focus;
    if (argc==3) { focus.open(argv[2]); if (!focus) return 2; }
    std::ifstream input(argv[1],std::ios::binary);
    uint32_t w=0,h=0,count=0;
    auto read=[&](auto &v){ input.read(reinterpret_cast<char*>(&v),sizeof(v)); };
    read(w); read(h); read(count);
    if (!input || !w || !h || w>8192 || h>8192 || !count || count>2048) return 2;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    check(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,
                            &dev,nullptr,&ctx));
    void* gpu=nullptr;
    check(pc_gpu_create(dev.Get(),&gpu));
    struct Cleanup { void* gpu; ~Cleanup(){ pc_gpu_destroy(gpu); } } cleanup{gpu};
    auto texture=[&](unsigned width,unsigned height){
        ComPtr<ID3D11Texture2D> t;
        D3D11_TEXTURE2D_DESC d{};
        d.Width=width; d.Height=height; d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
        d.MipLevels=d.ArraySize=d.SampleDesc.Count=1; d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        check(dev->CreateTexture2D(&d,nullptr,&t));
        return t;
    };
    auto movie=texture(w,h), warp=texture(80,60), bad=texture(80,59);
    if (pc_gpu_update(gpu,movie.Get(),bad.Get(),1,0,1.f/60,1,1)!=E_INVALIDARG) return 3;
    D3D11_TEXTURE2D_DESC stage{};
    warp->GetDesc(&stage);
    stage.Usage=D3D11_USAGE_STAGING;
    stage.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    stage.BindFlags=0;
    ComPtr<ID3D11Texture2D> staging;
    check(dev->CreateTexture2D(&stage,nullptr,&staging));
    std::vector<unsigned char> previous(80*60);
    std::vector<char> image(size_t(w)*h*4);
    std::cout << "token,status,global720,center720,peak720,coverage,max_tile_step720,gpu_ms\n";
    for (unsigned i=1;i<=count;i++) {
        uint32_t flags=0;
        read(flags);
        input.read(image.data(),image.size());
        if (!input) return 2;
        ctx->UpdateSubresource(movie.Get(),0,nullptr,image.data(),w*4,0);
        float u=.5f,v=.5f;
        if (argc==3 && !(focus>>u>>v)) return 2;
        auto hr=argc==3 ? pc_gpu_update_focus(gpu,movie.Get(),warp.Get(),1,0,1.f/60,flags,i,u,v)
                        : pc_gpu_update(gpu,movie.Get(),warp.Get(),1,0,1.f/60,flags,i);
        if (hr!=S_OK) return 4;
        // Only the test waits, so identical input sequences cover every transition despite host load.
        ctx->Flush();
        Stats sample{};
        auto deadline=std::chrono::steady_clock::now()+std::chrono::seconds(5);
        while (true) {
            int r=pc_gpu_poll(gpu,&sample);
            check(r);
            if (r) break;
            if (std::chrono::steady_clock::now()>deadline) return 5;
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        }
        if (sample.token!=i) return 6;
        ctx->CopyResource(staging.Get(),warp.Get());
        D3D11_MAPPED_SUBRESOURCE field{};
        check(ctx->Map(staging.Get(),0,D3D11_MAP_READ,0,&field));
        int maxStep=0;
        for (int y=0;y<60;y++) {
            auto row=static_cast<const unsigned char*>(field.pData)+y*field.RowPitch;
            for (int x=0;x<80;x++) {
                auto& last=previous[y*80+x];
                maxStep=std::max(maxStep,std::abs(int(row[x*4])-int(last)));
                last=row[x*4];
            }
        }
        ctx->Unmap(staging.Get(),0);
        std::cout<<i<<','<<sample.status<<','<<sample.shift*1.5<<','<<sample.center*1.5<<','
                 <<sample.peak*1.5<<','<<sample.coverage<<','<<maxStep*(720*.06/255)<<','<<sample.prepare+sample.match+sample.field<<'\n';
    }
    // A saturated, deliberately unpolled native ring must refuse additional work.
    for (int i=1;i<=12;i++)
        if (pc_gpu_update(gpu,movie.Get(),warp.Get(),1,0,1.f/60,1,count+i)!=S_OK) return 7;
    return pc_gpu_update(gpu,movie.Get(),warp.Get(),1,0,1.f/60,1,count+13)==S_FALSE ? 0 : 8;
}
