"""Read-only per-manifest system availability using the Khronos loader/runtime ABI."""
import ctypes as C
import json
import os
from pathlib import Path
import sys

u32, u64, ptr = C.c_uint32, C.c_uint64, C.c_void_p


class LoaderInfo(C.Structure):
    _fields_ = [("type",u32),("version",u32),("size",C.c_size_t),("min_interface",u32),
                ("max_interface",u32),("min_api",u64),("max_api",u64)]


class Runtime(C.Structure):
    _fields_ = [("type",u32),("version",u32),("size",C.c_size_t),("interface",u32),("api",u64),("get",ptr)]


class App(C.Structure):
    _fields_ = [("name",C.c_char*128),("version",u32),("engine",C.c_char*128),("engine_version",u32),("api",u64)]


class Create(C.Structure):
    _fields_ = [("type",u32),("next",ptr),("flags",u64),("app",App),("layers",u32),
                ("layer_names",ptr),("extensions",u32),("ext_names",ptr)]


class SystemInfo(C.Structure):
    _fields_ = [("type",u32),("next",ptr),("form_factor",u32)]


def probe(path):
    manifest=json.loads(path.read_text())["runtime"]
    library=(path.parent/manifest["library_path"]).resolve()
    result={"manifest":str(path),"runtime":manifest.get("name"),"library":str(library)}
    # Version-1 negotiation can be used directly for a diagnostic with zero
    # API layers. The installed application's loader chooses its own runtime.
    with os.add_dll_directory(str(library.parent)):
        dll=C.WinDLL(str(library))
        negotiate=getattr(dll,manifest.get("functions",{}).get("xrNegotiateLoaderRuntimeInterface","xrNegotiateLoaderRuntimeInterface"))
        info=LoaderInfo(1,1,C.sizeof(LoaderInfo),1,1,1<<48,(1<<48)|(0x3ff<<32)|0xfff)
        runtime=Runtime(3,1,C.sizeof(Runtime))
        result["negotiate"]=negotiate(C.byref(info),C.byref(runtime))
        if result["negotiate"]<0:return result
        get=C.WINFUNCTYPE(C.c_int,ptr,C.c_char_p,C.POINTER(ptr))(runtime.get)
        def function(instance,name,*types):
            address=ptr()
            rc=get(instance,name.encode(),C.byref(address))
            if rc<0 or not address:raise RuntimeError((name,rc))
            return C.WINFUNCTYPE(C.c_int,*types)(address.value)
        instance=ptr()
        create=Create(3,None,0,App(b"Parallax System Probe",1,b"Parallax",1,1<<48))
        result["xrCreateInstance"]=function(None,"xrCreateInstance",C.POINTER(Create),C.POINTER(ptr))(C.byref(create),C.byref(instance))
        if result["xrCreateInstance"]>=0:
            try:
                system=u64()
                result["xrGetSystem"]=function(instance,"xrGetSystem",ptr,C.POINTER(SystemInfo),C.POINTER(u64))(
                    instance,C.byref(SystemInfo(4,None,1)),C.byref(system))
                result["systemId"]=system.value
            finally:
                result["xrDestroyInstance"]=function(instance,"xrDestroyInstance",ptr)(instance)
    return result


if __name__=="__main__":
    print(json.dumps(probe(Path(sys.argv[1]).resolve()),indent=2))
