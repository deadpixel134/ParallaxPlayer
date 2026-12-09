// Test-only optional plugin for the published player's fallback checks.
#include <windows.h>
#include <cstdint>

extern "C" {
__declspec(dllexport) int pc_gpu_create(void*,void** output) {
    char mode[16]{};
    GetEnvironmentVariableA("PARALLAX_TEST_FAULT",mode,sizeof(mode));
    *output=nullptr;
    if (lstrcmpA(mode,"memory")==0) return E_OUTOFMEMORY;
    if (lstrcmpA(mode,"unsupported")==0) return E_NOTIMPL;
    *output=reinterpret_cast<void*>(1);
    return S_OK;
}
__declspec(dllexport) int pc_gpu_update_focus(void*,void*,void*,unsigned,int,float,int,int64_t,float,float) {
    return HRESULT_FROM_WIN32(ERROR_DEVICE_NOT_AVAILABLE);
}
__declspec(dllexport) int pc_gpu_poll(void*,void*) { return 0; }
__declspec(dllexport) void pc_gpu_destroy(void*) {}
}
