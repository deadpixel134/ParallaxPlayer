#include "shader_sources.h"
#include <EGL/egl.h>
#include <GLES3/gl31.h>

#include <GLES2/gl2ext.h>
#include <android/log.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <dlfcn.h>
#include <jni.h>
#include <memory>

struct Param {
  int type;
  void *data;
};
struct FrameInfo {
  uint64_t flags;
  int64_t target;
};
extern "C" {
int mpv_render_context_create(void **, void *, Param *);
void mpv_render_context_free(void *);
uint64_t mpv_render_context_update(void *);
int mpv_render_context_get_info(void *, Param);
int mpv_render_context_render(void *, Param *);
void mpv_render_context_set_update_callback(void *, void (*)(void *), void *);
}

extern "C" int av_jni_set_java_vm(void *, void *);
extern "C" JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM *vm, void *) {
  return av_jni_set_java_vm(vm, nullptr) < 0 ? JNI_ERR : JNI_VERSION_1_6;
}

// Keep libmpv and the compute passes out of StereoKit's GL state cache. A
// GPU-side fence orders access to shared textures without waiting on the render
// thread.
struct Context {
  EGLDisplay display = eglGetCurrentDisplay();
  EGLContext ctx = EGL_NO_CONTEXT;
  EGLSurface surface = EGL_NO_SURFACE;
  bool init() {
    EGLConfig config;
    EGLint n;
    EGLint attrs[] = {EGL_SURFACE_TYPE, EGL_PBUFFER_BIT, EGL_RENDERABLE_TYPE,
                      EGL_OPENGL_ES3_BIT, EGL_NONE};
    EGLint sharedId = 0, surfaceTypes = 0;
    eglQueryContext(display, eglGetCurrentContext(), EGL_CONFIG_ID, &sharedId);
    EGLint same[] = {EGL_CONFIG_ID, sharedId, EGL_NONE};
    if (!eglChooseConfig(display, same, &config, 1, &n) || !n ||
        !eglGetConfigAttrib(display, config, EGL_SURFACE_TYPE, &surfaceTypes) ||
        !(surfaceTypes & EGL_PBUFFER_BIT)) {
      if (!eglChooseConfig(display, attrs, &config, 1, &n) || !n)
        return false;
    }
    EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE};
    ctx = eglCreateContext(display, config, eglGetCurrentContext(), version);
    EGLint dims[] = {EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE};
    surface = eglCreatePbufferSurface(display, config, dims);
    return ctx != EGL_NO_CONTEXT && surface != EGL_NO_SURFACE;
  }
  ~Context() {
    if (ctx)
      eglDestroyContext(display, ctx);
    if (surface)
      eglDestroySurface(display, surface);
  }
};
struct Switch {
  Context &own;
  EGLContext previous = eglGetCurrentContext();
  EGLSurface draw = eglGetCurrentSurface(EGL_DRAW),
             read = eglGetCurrentSurface(EGL_READ);
  bool active;
  static GLsync fence() {
    GLsync s = glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
    glFlush();
    return s;
  }
  static void wait(GLsync sync) {
    if (sync) {
      glWaitSync(sync, 0, GL_TIMEOUT_IGNORED);
      glDeleteSync(sync);
    }
  }
  Switch(Context &c) : own(c) {
    auto f = fence();
    active = eglMakeCurrent(c.display, c.surface, c.surface, c.ctx);
    wait(f);
  }
  ~Switch() {
    if (active) {
      auto f = fence();
      eglMakeCurrent(own.display, draw, read, previous);
      wait(f);
    }
  }
};
struct Renderer {
  Context context;
  void *mpv = nullptr;
  GLuint fbo = 0;
  std::atomic<bool> updated{true};
};
static void *proc(void *, const char *name) {
  auto p = eglGetProcAddress(name);
  if (p)
    return reinterpret_cast<void *>(p);
  static void *lib = dlopen("libGLESv3.so", RTLD_NOW | RTLD_LOCAL);
  return lib ? dlsym(lib, name) : nullptr;
}
extern "C" void *pp_render_create(void *core) {
  auto r = std::make_unique<Renderer>();
  if (!r->context.init())
    return nullptr;
  Switch current(r->context);
  if (!current.active)
    return nullptr;
  struct {
    decltype(&proc) lookup;
    void *data;
  } init{proc, nullptr};
  Param params[] = {{1, (void *)"opengl"}, {2, &init}, {}};
  if (mpv_render_context_create(&r->mpv, core, params) < 0)
    return nullptr;
  glGenFramebuffers(1, &r->fbo);
  mpv_render_context_set_update_callback(
      r->mpv, [](void *p) { static_cast<Renderer *>(p)->updated = true; },
      r.get());
  return r.release();
}
extern "C" int pp_render(Renderer *r, uintptr_t tex, int w, int h, int force,
                         uint64_t *flags) {
  if (!r->updated.exchange(false) && !force)
    return 0;
  Switch current(r->context);
  if (!current.active)
    return -1;
  uint64_t changed = mpv_render_context_update(r->mpv);
  FrameInfo frame{};
  mpv_render_context_get_info(r->mpv, {11, &frame});
  if (!(changed & 1) && !(force && (frame.flags & 1)))
    return 0;
  glBindFramebuffer(GL_FRAMEBUFFER, r->fbo);
  glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D,
                         (GLuint)tex, 0);
  if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
    return -2;
  struct {
    int fbo, w, h, format;
  } target{(int)r->fbo, w, h, GL_RGBA8};
  int block = 0;
  Param params[] = {{3, &target}, {12, &block}, {}};
  *flags = frame.flags;
  int result = mpv_render_context_render(r->mpv, params);
  return result < 0 ? result : 1;
}
extern "C" void pp_render_destroy(Renderer *r) {
  if (!r)
    return;
  {
    Switch current(r->context);
    if (current.active) {
      mpv_render_context_free(r->mpv);
      glDeleteFramebuffers(1, &r->fbo);
    }
  }
  delete r;
}

static GLuint program(const char *text) {
  GLuint shader = glCreateShader(GL_COMPUTE_SHADER);
  glShaderSource(shader, 1, &text, nullptr);
  glCompileShader(shader);
  GLint ok;
  glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
  if (!ok) {
    char log[2048];
    glGetShaderInfoLog(shader, sizeof(log), nullptr, log);
    __android_log_print(ANDROID_LOG_ERROR, "Parallax", "%s", log);
    glDeleteShader(shader);
    return 0;
  }
  GLuint id = glCreateProgram();
  glAttachShader(id, shader);
  glLinkProgram(id);
  glDeleteShader(shader);
  glGetProgramiv(id, GL_LINK_STATUS, &ok);
  if (!ok) {
    glDeleteProgram(id);
    return 0;
  }
  return id;
}
struct Slot {
  GLuint buffer = 0, timers[3]{};
  GLsync fence = nullptr;
  int64_t token = 0;
};
struct Compute {
  Context context;
  GLuint prepare, match, global, copy, params, thumb[2], matches, state[2],
      sampler;
  PFNGLGETQUERYOBJECTUI64VEXTPROC queryTime = nullptr;
  Slot slots[2];
  int index = 0;
  bool first = true;
};
struct Stats {
  int64_t token;
  float shift, target, confidence, status;
  double prepare, match, global, center, peak, coverage;
};
static GLuint image(int w, int h) {
  GLuint t;
  glGenTextures(1, &t);
  glBindTexture(GL_TEXTURE_2D, t);
  glTexStorage2D(GL_TEXTURE_2D, 1, GL_RGBA32F, w, h);
  glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
  glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
  return t;
}
static void input(int i, GLuint t) {
  glActiveTexture(GL_TEXTURE0 + i);
  glBindTexture(GL_TEXTURE_2D, t);
}
static void pass(GLuint shader, GLuint dest, int x, int y) {
  glUseProgram(shader);
  glBindImageTexture(0, dest, 0, GL_FALSE, 0, GL_WRITE_ONLY, GL_RGBA32F);
  glDispatchCompute(x, y, 1);
  glMemoryBarrier(GL_TEXTURE_FETCH_BARRIER_BIT |
                  GL_SHADER_IMAGE_ACCESS_BARRIER_BIT);
}
extern "C" int pc_gpu_create(void *, Compute **out) {
  auto c = std::make_unique<Compute>();
  if (!c->context.init())
    return -1;
  Switch current(c->context);
  if (!current.active)
    return -1;
  c->prepare = program(Prepare);
  c->match = program(Match);
  c->global = program(Global);
  c->copy = program(
      "#version 310 es\nlayout(local_size_x=1) in;layout(binding=0) uniform "
      "highp sampler2D result;layout(std430,binding=0) buffer Output {vec4 "
      "value;};void main(){value=texelFetch(result,ivec2(0),0);}");
  if (!c->prepare || !c->match || !c->global || !c->copy)
    return -1;
  GLint count = 0;
  glGetIntegerv(GL_NUM_EXTENSIONS, &count);
  for (int i = 0; i < count; i++)
    if (!strcmp((const char *)glGetStringi(GL_EXTENSIONS, i),
                "GL_EXT_disjoint_timer_query"))
      c->queryTime = reinterpret_cast<PFNGLGETQUERYOBJECTUI64VEXTPROC>(
          eglGetProcAddress("glGetQueryObjectui64vEXT"));
  for (auto &slot : c->slots)
    if (c->queryTime)
      glGenQueries(3, slot.timers);
  for (int i = 0; i < 2; i++) {
    c->thumb[i] = image(480, 240);
    c->state[i] = image(1, 1);
    glGenBuffers(1, &c->slots[i].buffer);
    glBindBuffer(GL_SHADER_STORAGE_BUFFER, c->slots[i].buffer);
    glBufferData(GL_SHADER_STORAGE_BUFFER, 16, nullptr, GL_STREAM_READ);
  }
  c->matches = image(80, 60);
  glGenBuffers(1, &c->params);
  glGenSamplers(1, &c->sampler);
  glSamplerParameteri(c->sampler, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
  glSamplerParameteri(c->sampler, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
  glSamplerParameteri(c->sampler, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
  glSamplerParameteri(c->sampler, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
  *out = c.release();
  return 0;
}
extern "C" int pc_gpu_measure_focus(Compute *c, uintptr_t movie,
                                    unsigned packing, int swap, int fresh,
                                    int64_t token, float u, float v) {
  Slot *slot = nullptr;
  for (auto &s : c->slots)
    if (!s.token) {
      slot = &s;
      break;
    }
  if (!slot)
    return 1;
  Switch current(c->context);
  if (!current.active)
    return -1;
  input(0, (GLuint)movie);
  GLint w, h;
  glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_WIDTH, &w);
  glGetTexLevelParameteriv(GL_TEXTURE_2D, 0, GL_TEXTURE_HEIGHT, &h);
  if (!w || !h)
    return -1;
  struct {
    unsigned packing, swap, fresh, flags;
    float dt, iw, ih, pad, u, v, zero[2];
  } params{packing,
           (unsigned)swap,
           (unsigned)(c->first || fresh),
           24u | (fresh ? 1u : 0u),
           0,
           1.f / w,
           1.f / h,
           0,
           u,
           v,
           {}};
  glBindBuffer(GL_UNIFORM_BUFFER, c->params);
  glBufferData(GL_UNIFORM_BUFFER, sizeof(params), &params, GL_STREAM_DRAW);
  glBindBufferBase(GL_UNIFORM_BUFFER, 0, c->params);
  int prev = c->index, idx = 1 - prev;
  c->index = idx;
  c->first = false;
  auto dispatch = [&](int index, GLuint shader, GLuint destination, int x,
                      int y) {
    if (c->queryTime)
      glBeginQuery(GL_TIME_ELAPSED_EXT, slot->timers[index]);
    pass(shader, destination, x, y);
    if (c->queryTime)
      glEndQuery(GL_TIME_ELAPSED_EXT);
  };
  glBindSampler(0, c->sampler);
  dispatch(0, c->prepare, c->thumb[idx], 60, 30);
  glBindSampler(0, 0);
  input(0, c->thumb[idx]);
  dispatch(1, c->match, c->matches, 80, 60);
  input(0, c->matches);
  input(1, c->thumb[idx]);
  input(2, c->thumb[prev]);
  input(3, c->state[prev]);
  dispatch(2, c->global, c->state[idx], 1, 1);
  input(0, c->state[idx]);
  glUseProgram(c->copy);
  glBindBufferBase(GL_SHADER_STORAGE_BUFFER, 0, slot->buffer);
  glDispatchCompute(1, 1, 1);
  glMemoryBarrier(GL_BUFFER_UPDATE_BARRIER_BIT);
  slot->fence = Switch::fence();
  slot->token = token;
  return 0;
}
extern "C" int pc_gpu_poll(Compute *c, Stats *out) {
  Slot *slot = nullptr;
  for (auto &s : c->slots)
    if (s.token && (!slot || s.token < slot->token))
      slot = &s;
  if (!slot)
    return 0;
  Switch current(c->context);
  if (!current.active)
    return -1;
  GLenum status = glClientWaitSync(slot->fence, 0, 0);
  if (status == GL_TIMEOUT_EXPIRED)
    return 0;
  if (status == GL_WAIT_FAILED)
    return -1;
  glBindBuffer(GL_SHADER_STORAGE_BUFFER, slot->buffer);
  void *data =
      glMapBufferRange(GL_SHADER_STORAGE_BUFFER, 0, 16, GL_MAP_READ_BIT);
  if (!data)
    return -1;
  *out = {};
  out->token = slot->token;
  memcpy(&out->shift, data, 16);
  glUnmapBuffer(GL_SHADER_STORAGE_BUFFER);
  if (c->queryTime) {
    GLint disjoint;
    glGetIntegerv(GL_GPU_DISJOINT_EXT, &disjoint);
    double *times[] = {&out->prepare, &out->match, &out->global};
    for (int i = 0; !disjoint && i < 3; i++) {
      GLuint ready;
      glGetQueryObjectuiv(slot->timers[i], GL_QUERY_RESULT_AVAILABLE, &ready);
      if (ready) {
        GLuint64 ns = 0;
        c->queryTime(slot->timers[i], GL_QUERY_RESULT, &ns);
        *times[i] = ns / 1000000.;
      }
    }
  }
  glDeleteSync(slot->fence);
  slot->fence = nullptr;
  slot->token = 0;
  return 1;
}
extern "C" void pc_gpu_destroy(Compute *c) {
  if (!c)
    return;
  {
    Switch current(c->context);
    if (current.active) {
      for (auto &slot : c->slots) {
        if (c->queryTime)
          glDeleteQueries(3, slot.timers);
        if (slot.fence)
          glDeleteSync(slot.fence);
        glDeleteBuffers(1, &slot.buffer);
      }
      glDeleteBuffers(1, &c->params);
      glDeleteTextures(2, c->thumb);
      glDeleteTextures(2, c->state);
      glDeleteTextures(1, &c->matches);
      glDeleteSamplers(1, &c->sampler);
      for (GLuint id : {c->prepare, c->match, c->global, c->copy})
        glDeleteProgram(id);
    }
  }
  delete c;
}
