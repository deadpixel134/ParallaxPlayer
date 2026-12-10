"""Run the headset compute passes against a known stereo pair using Windows ANGLE/SwiftShader."""
import ctypes as c
from pathlib import Path
import os
import random
import struct
import sys

angle = Path(sys.argv[1]).resolve()
dll_directory = os.add_dll_directory(str(angle))
os.environ["VK_ICD_FILENAMES"] = str(angle / "vk_swiftshader_icd.json")
egl = c.WinDLL(str(angle / "libEGL.dll"))
gl = c.WinDLL(str(angle / "libGLESv2.dll"))
P, I, U, F = c.c_void_p, c.c_int, c.c_uint, c.c_float


def api(lib, name, restype, *args):
    fn = getattr(lib, name)
    fn.argtypes, fn.restype = args, restype
    return fn


def g(name, *args, result=None):
    return api(gl, "gl" + name, result, *args)


def attrs(*values):
    return (I * (len(values) + 1))(*values, 0x3038)


addr = api(egl, "eglGetProcAddress", P, c.c_char_p)(b"eglGetPlatformDisplayEXT")
get_display = c.WINFUNCTYPE(P, U, P, P)(addr)
display = get_display(0x3202, None, attrs(0x3203, 0x3450, 0x3209, 0x3487))
assert api(egl, "eglInitialize", U, P, P, P)(display, None, None)
config, count = P(), I()
assert api(egl, "eglChooseConfig", U, P, P, P, I, P)(display, attrs(0x3033, 1, 0x3040, 0x40), c.byref(config), 1, c.byref(count)) and count.value
ctx = api(egl, "eglCreateContext", P, P, P, P, P)(display, config, None, attrs(0x3098, 3, 0x30FB, 1))
surface = api(egl, "eglCreatePbufferSurface", P, P, P, P)(display, config, attrs(0x3057, 1, 0x3056, 1))
assert ctx and surface and api(egl, "eglMakeCurrent", U, P, P, P, P)(display, surface, surface, ctx)
print(g("GetString", U, result=c.c_char_p)(0x1F02).decode(), flush=True)


def program(name):
    shader = g("CreateShader", U, result=U)(0x91B9)
    source = (Path(__file__).resolve().parents[1] / "headset" / "shaders" / (name + ".comp")).read_bytes()
    g("ShaderSource", U, I, P, P)(shader, 1, c.byref(c.c_char_p(source)), None)
    g("CompileShader", U)(shader)
    status = I()
    g("GetShaderiv", U, U, P)(shader, 0x8B81, c.byref(status))
    if not status.value:
        log = c.create_string_buffer(8192)
        g("GetShaderInfoLog", U, I, P, P)(shader, len(log), None, log)
        raise ValueError(name, log.value)
    prog = g("CreateProgram", result=U)()
    g("AttachShader", U, U)(prog, shader)
    g("LinkProgram", U)(prog)
    g("GetProgramiv", U, U, P)(prog, 0x8B82, c.byref(status))
    assert status.value, name
    return prog


def generate(kind):
    value = U()
    g("Gen" + kind, I, P)(1, c.byref(value))
    return value.value


def texture(w, h, pixels=None):
    tex = generate("Textures")
    g("BindTexture", U, U)(0x0DE1, tex)
    g("TexStorage2D", U, I, U, I, I)(0x0DE1, 1, 0x8058 if pixels else 0x8814, w, h)
    for key, value in [(0x2801, 0x2601 if pixels else 0x2600), (0x2800, 0x2601 if pixels else 0x2600), (0x2802, 0x812F), (0x2803, 0x812F)]:
        g("TexParameteri", U, U, I)(0x0DE1, key, value)
    if pixels:
        g("TexSubImage2D", U, I, I, I, I, I, U, U, P)(0x0DE1, 0, 0, 0, w, h, 0x1908, 0x1401, pixels)
    return tex


def dispatch(prog, inputs, output, x, y):
    for unit, tex in enumerate(inputs):
        g("ActiveTexture", U)(0x84C0 + unit)
        g("BindTexture", U, U)(0x0DE1, tex)
    g("UseProgram", U)(prog)
    g("BindImageTexture", U, U, I, c.c_ubyte, I, U, U)(0, output, 0, 0, 0, 0x88B9, 0x8814)
    g("DispatchCompute", U, U, U)(x, y, 1)
    g("MemoryBarrier", U)(0xffffffff)
    assert g("GetError", result=U)() == 0


prepare, match, global_pass = map(program, ["Prepare", "Match", "Global"])
thumb, prior, matches, state, old = [texture(*dims) for dims in [(480,240), (480,240), (80,60), (1,1), (1,1)]]
ubo, fbo = generate("Buffers"), generate("Framebuffers")
g("BindBuffer", U, U)(0x8A11, ubo)
g("BindBufferBase", U, U, U)(0x8A11, 0, ubo)
random.seed(42)
eye = [random.randbytes(480) for _ in range(240)]
for packing, swap, disparity in [(1, 0, 8), (1, 1, 8), (2, 0, 8), (2, 0, 0)]:
    right = [row[disparity:] + row[:disparity] for row in eye]
    rows = [a+b for a,b in zip(eye,right)] if packing==1 else eye+right
    pixels = b"".join(bytes([value])*3+b"\xff" for value in b"".join(rows))
    w, h = len(rows[0]), len(rows)
    movie = texture(w,h,pixels)
    frame = struct.pack("<4I8f",packing,swap,1,25,0,1/w,1/h,0,.5,.5,0,0)
    g("BufferData", U, c.c_ssize_t, P, U)(0x8A11,len(frame),frame,0x88E8)
    dispatch(prepare,[movie],thumb,60,30)
    dispatch(match,[thumb],matches,80,60)
    dispatch(global_pass,[matches,thumb,prior,old],state,1,1)
    g("BindFramebuffer", U, U)(0x8D40,fbo)
    g("FramebufferTexture2D", U,U,U,U,I)(0x8D40,0x8CE0,0x0DE1,state,0)
    out=(F*4)()
    g("ReadPixels", I,I,I,I,U,U,P)(0,0,1,1,0x1908,0x1406,out)
    assert g("GetError", result=U)()==0
    print("packing",packing,"swap",swap,"shift",out[1],"confidence",out[2],"status",out[3],flush=True)
    assert abs(out[1] - (-disparity if swap else disparity)) < 1 and out[3]==1, list(out)
