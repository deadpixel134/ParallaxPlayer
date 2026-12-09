#include "comfort.h"
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <random>
#include <thread>
#include <vector>

#define REQUIRE(x)                                                                                 \
    do {                                                                                           \
        if (!(x)) {                                                                                \
            std::fprintf(stderr, "line %d: %s\n", __LINE__, #x);                                   \
            std::exit(1);                                                                          \
        }                                                                                          \
    } while (0)
namespace {
constexpr int w = 160, h = 120, ls = 171, rs = 181;
struct Pair {
    std::vector<uint8_t> l, r;
    Pair() : l(ls * h, 13), r(rs * h, 57) {}
};
Pair pair(int dx, int dy = 0, bool repeat = false, int seed = 45) {
    Pair p;
    std::mt19937 rng(seed);
    for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x)
            p.l[y * ls + x] = repeat ? uint8_t(11 + (x % 5) * 48) : uint8_t(rng());
    for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x)
            p.r[y * rs + x] = p.l[std::clamp(y + dy, 0, h - 1) * ls + std::clamp(x + dx, 0, w - 1)];
    return p;
}
struct Run {
    pc_context *c = pc_create();
    uint64_t gen = 1;
    double t = 0;
    double shown = -1;
    pc_output o{};
    ~Run() { pc_destroy(c); }
    void frame(const Pair &p, double budget = 100) {
        shown = t;
        pc_update_rectified(c, gen, p.l.data(), ls, p.r.data(), rs, w, h, t, t, budget, 0, 0);
        sample();
    }
    void sample() {
        pc_sample_frame(c, 1, t, shown, &o);
        t += 1. / 60;
    }
};
// One-dimensional linear per-eye texture sampling, followed by an independent
// integer block match on the rendered output. Wrong UV sign doubles disparity.
float pixel(const std::vector<uint8_t> &eye, int stride, int y, float x) {
    const int i = int(std::floor(x));
    const float f = x - i;
    return (1 - f) * eye[y * stride + i] + f * eye[y * stride + i + 1];
}
int output_shift(const Pair &p, const pc_output &o) {
    int best = 0;
    float minimum = 1e30f;
    for (int d = -20; d <= 20; ++d) {
        float cost = 0;
        for (int y = 48; y < 72; ++y)
            for (int x = 60; x < 100; ++x)
                cost += std::abs(pixel(p.l, ls, y, x + w * o.left_u) -
                                 pixel(p.r, rs, y, x - d + w * o.right_u));
        if (cost < minimum) {
            minimum = cost;
            best = d;
        }
    }
    return best;
}
void direction(int d) {
    Run a;
    auto p = pair(d);
    for (int i = 0; i < 60; ++i)
        a.frame(p);
    REQUIRE(a.o.status == PC_TRACKING);
    REQUIRE(std::abs(a.o.target_disparity * w - d) < .2);
    REQUIRE(output_shift(p, {}) == d);
    REQUIRE(std::abs(output_shift(p, a.o)) <= std::abs(d) * .25);
    REQUIRE(a.o.left_u == -a.o.right_u);
    if (!d)
        REQUIRE(a.o.left_u == 0 && a.o.right_u == 0);
    for (int i = 0; i < 30; ++i)
        a.sample();
    REQUIRE(a.o.status == PC_TRACKING); // the user can pause and compare indefinitely
    a.shown = a.t; // different displayed pixels without a corresponding measurement
    a.sample();
    REQUIRE(a.o.status == PC_STALE && a.o.left_u == 0);
}
void asynchronous(int hz) {
    Run a;
    auto p = pair(8);
    std::atomic<int> requested{-1}, published{-1};
    std::thread producer([&] {
        for (int i = 0; i < 62; i++) {
            while (requested.load() < i)
                std::this_thread::yield();
            pc_update_rectified(a.c, 1, p.l.data(), ls, p.r.data(), rs, w, h, i / 30., i / 30., 100,
                                0, 0);
            published.store(i);
        }
    });
    float minShift = 100, maxShift = 0;
    for (int tick = 0; tick <= 2 * hz; tick++) {
        double shown = tick / double(hz);
        int index = int(shown * 30);
        requested.store(index + 1);
        while (published.load() < index + 1)
            std::this_thread::yield();
        pc_sample_frame(a.c, 1, shown + .04, index / 30., &a.o);
        REQUIRE(a.o.status == PC_TRACKING);
        if (tick > hz) {
            minShift = std::min(minShift, 2 * w * a.o.left_u);
            maxShift = std::max(maxShift, 2 * w * a.o.left_u);
        }
    }
    producer.join();
    REQUIRE(minShift > 6 && maxShift - minShift < .01);
    pc_sample_frame(a.c, 1, 22, 2, &a.o);
    REQUIRE(a.o.status == PC_TRACKING && 2 * w * a.o.left_u > 6);
}
} // namespace
int main() {
    direction(8);
    direction(-8);
    direction(0);
    asynchronous(72);
    asynchronous(90);
    Run a;
    auto p = pair(8);
    for (int i = 0; i < 30; ++i)
        a.frame(p);
    REQUIRE(a.o.left_u > 0);
    pc_output off{};
    pc_sample(a.c, 0, a.t, &off);
    REQUIRE(off.status == PC_OFF && off.left_u == 0 && off.right_u == 0);
    a.gen = pc_reset(a.c);
    REQUIRE(pc_update(a.c, 1, p.l.data(), ls, p.r.data(), rs, w, h, 0, a.t, 20) == PC_STALE);
    a.sample();
    REQUIRE(a.o.status == PC_NO_DATA && a.o.left_u == 0);
    for (int i = 0; i < 25; ++i)
        a.frame(p);
    const auto q = pair(-6, 0, false, 105);
    a.frame(q);
    REQUIRE(a.o.status == PC_SCENE_CUT && a.o.target_disparity == 0);
    for (int i = 0; i < 50; ++i)
        a.frame(q);
    REQUIRE(a.o.left_u < 0);
    for (int i = 0; i < 30; ++i)
        a.frame(q, 0);
    REQUIRE(a.o.status == PC_OVER_BUDGET && a.o.left_u == 0);
    a.frame(q, .000001);
    REQUIRE(a.o.status == PC_OVER_BUDGET);
    for (auto uncertain : {pair(6, 2), pair(6, 0, true), pair(19)}) {
        a.gen = pc_reset(a.c);
        for (int i = 0; i < 10; ++i)
            a.frame(uncertain);
        REQUIRE(a.o.status == PC_UNCERTAIN && a.o.left_u == 0);
    }
    a.gen = pc_reset(a.c);
    auto hidden = p;
    std::fill(hidden.r.begin(), hidden.r.end(), 127);
    for (int i = 0; i < 20; ++i)
        a.frame(p);
    for (int i = 0; i < 30; ++i)
        a.frame(hidden);
    REQUIRE(a.o.status == PC_UNCERTAIN && a.o.left_u == 0);
    a.gen = pc_reset(a.c);
    for (int i = 0; i < 25; ++i)
        a.frame(p);
    REQUIRE(a.o.guard == PC_MARGIN_AVAILABLE);
    pc_sample_frame(a.c, 1, a.t, a.t, &a.o); // displayed frame has no matching estimate
    REQUIRE(a.o.status == PC_STALE && a.o.guard == PC_UNKNOWN_FAR_FIELD && a.o.left_u == 0);
    pc_update_rectified(a.c, a.gen, p.l.data(), ls, p.r.data(), rs, w, h, a.t, a.t, 100, 0,
                        4.f / w); // binocular uncertainty is twice the per-eye bound
    a.shown = a.t;
    a.sample();
    REQUIRE(a.o.guard == PC_NO_MARGIN && a.o.left_u == 0);
    pc_update(a.c, a.gen, p.l.data(), ls, p.r.data(), rs, w, h, a.t, a.t, 100);
    a.shown = a.t;
    a.sample();
    REQUIRE(a.o.guard == PC_UNKNOWN_FAR_FIELD && a.o.left_u == 0);
    auto unknown = p;
    for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x)
            if (y < h / 3 || y > 2 * h / 3 || x < w / 3 || x > 2 * w / 3)
                unknown.l[y * ls + x] = unknown.r[y * rs + x] = 128;
    for (int i = 0; i < 20; ++i)
        a.frame(unknown);
    REQUIRE(a.o.status == PC_TRACKING && a.o.guard == PC_UNKNOWN_FAR_FIELD && a.o.left_u == 0);
    a.gen = pc_reset(a.c);
    for (int i = 0; i < 35; i++)
        a.frame(p);
    const float settled = a.o.left_u;
    a.frame(p, 0);
    REQUIRE(a.o.status == PC_OVER_BUDGET && a.o.left_u == 0);
    a.frame(p);
    REQUIRE(a.o.left_u > settled * .85); // a single missed analysis does not restart the filter
    bool weak = false;
    for (int end = w / 2 - 8; end < w * 2 / 3 && !weak; end += 2) {
        auto partial = p;
        for (int y = h / 3; y < 2 * h / 3; y++)
            for (int x = w / 2 - 12; x < end; x++)
                partial.r[y * rs + x] = 127;
        a.gen = pc_reset(a.c);
        for (int i = 0; i < 45; i++)
            a.frame(partial);
        weak = a.o.status == PC_TRACKING && a.o.confidence > .15 && a.o.confidence < .48;
        if (weak)
            REQUIRE(a.o.left_u > 0 && a.o.left_u < settled * .83);
    }
    REQUIRE(weak);
    REQUIRE(pc_update(a.c, a.gen, p.l.data(), ls, p.r.data(), rs, w, h, 0, a.t - 1, 10) ==
            PC_STALE);
    REQUIRE(pc_update(a.c, a.gen, p.l.data(), 12, p.r.data(), rs, w, h, 0, a.t, 10) == PC_INVALID);
    std::puts("signed rendered A/B, identical eyes, cuts, seek generations, stale, budget, "
              "vertical, ambiguity, range and occlusion passed");
}
