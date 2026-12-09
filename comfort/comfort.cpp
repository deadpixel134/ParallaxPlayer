#include "comfort.h"
#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <limits>
#include <new>

namespace {
using Clock = std::chrono::steady_clock;
constexpr int max_search = 32;
constexpr float max_correction = 0.06f; // binocular shift in eye widths
constexpr double stale_s = 0.125;
struct Estimate {
    uint64_t generation = 0, scene = 0;
    double captured = -1;
    int status = PC_NO_DATA;
    float disparity = 0, confidence = 0;
    int guard = PC_UNKNOWN_FAR_FIELD;
    float lower = 0, limit = 0;
};
struct View {
    const uint8_t *data;
    int stride;
    const uint8_t *row(int y) const { return data + std::ptrdiff_t(y) * stride; }
};
struct Match {
    float shift, quality;
};

// Nine by seven support, with a fixed upper bound on horizontal candidates.
int sad(View a, int ax, View b, int bx, int y, int dy = 0) {
    int cost = 0;
    for (int j = -3; j <= 3; ++j) {
        auto p = a.row(y + j) + ax;
        auto q = b.row(y + j + dy) + bx;
        for (int i = -4; i <= 4; ++i)
            cost += std::abs(p[i] - q[i]);
    }
    return cost;
}
Match match(View l, View r, int x, int y, int radius) {
    int sum = 0, sum2 = 0;
    for (int j = -3; j <= 3; ++j) {
        auto p = l.row(y + j) + x;
        for (int i = -4; i <= 4; ++i) {
            sum += p[i];
            sum2 += p[i] * p[i];
        }
    }
    const float sigma = std::sqrt(std::max(0.f, sum2 / 63.f - (sum / 63.f) * (sum / 63.f)));
    if (sigma < 4)
        return {};
    std::array<int, 2 * max_search + 1> costs{};
    int best = 0;
    for (int d = -radius; d <= radius; ++d) {
        costs[d + radius] = sad(l, x, r, x - d, y);
        if (d == -radius || costs[d + radius] < costs[best + radius])
            best = d;
    }
    if (std::abs(best) == radius)
        return {}; // truncated minima
    const int idx = best + radius, cost = costs[idx];
    int other = std::numeric_limits<int>::max();
    for (int d = -radius; d <= radius; ++d)
        if (std::abs(d - best) > 1)
            other = std::min(other, costs[d + radius]);
    const float gap = (other - cost) / float(std::max(other, 63));
    if (gap < .21f || cost / 63.f > .58f * sigma + 2)
        return {};
    // A good match in a different row indicates vertical misregistration.
    for (int dy : {-2, -1, 1, 2})
        if (sad(l, x, r, x - best, y, dy) + 63 < .78f * cost)
            return {};
    // Reject occlusion edges: the corresponding right patch must return to this left patch.
    int reverse = 0, reverse_cost = std::numeric_limits<int>::max();
    for (int d = -radius; d <= radius; ++d) {
        const int c = sad(r, x - best, l, x - best + d, y);
        if (c < reverse_cost) {
            reverse = d;
            reverse_cost = c;
        }
    }
    if (std::abs(reverse - best) > 1)
        return {};
    const int a = costs[idx - 1], b = costs[idx + 1];
    const float fine =
        cost == 0 ? 0.f : std::clamp(.5f * (a - b) / std::max(1, a + b - 2 * cost), -.5f, .5f);
    return {best + fine, std::min(1.f, gap * 1.8f)};
}
struct Anchor {
    Match hit{};
    float weight = 0;
};
void far_field(Estimate &e, View l, View r, int w, int h, float infinity, float error) {
    const int radius = std::min(max_search, std::max(4, int(.09 * w)));
    float lowest = float(radius);
    bool covered = true, any = false;
    for (int side = 0; side < 4; ++side) {
        int hits = 0;
        for (int k = 1; k <= 5; ++k) {
            int x = side < 2 ? k * w / 6 : (side == 2 ? w / 5 : 4 * w / 5);
            int y = side < 2 ? (side == 0 ? h / 5 : 4 * h / 5) : k * h / 6;
            x = std::clamp(x, 2 * radius + 4, w - 2 * radius - 5);
            auto m = match(l, r, x, y, radius);
            if (m.quality >= .65f) {
                ++hits;
                any = true;
                lowest = std::min(lowest, m.shift);
            }
        }
        if (hits < 3)
            covered = false;
    }
    // A single credible far point can veto a shift. Granting a positive margin
    // needs support in every peripheral region.
    const float lower = (lowest - 1.f) / w; // one thumbnail sample of matching tolerance
    const float binocular_error = 2.f * error;
    if (!any || (!covered && lower > infinity + binocular_error))
        return;
    e.lower = lower;
    e.limit = std::clamp(e.lower - infinity - binocular_error, 0.f, max_correction);
    e.guard = e.limit > 0 ? PC_MARGIN_AVAILABLE : PC_NO_MARGIN;
}
struct History {
    uint64_t generation = 0, scene = 0;
    int width = 0, height = 0;
    double capture = -1, pts = -1;
    std::array<uint8_t, 16 * 12> signature{};
    std::array<uint8_t, 35> centers{};
    bool have_signature = false;
    double last_target_time = -1;
    float last_target_px = 0;
};
bool scene_change(History &h, View l, int w, int height) {
    int changed = 0, subtle = 0;
    double old_sum = 0, new_sum = 0, old_sq = 0, new_sq = 0, cross = 0;
    for (int y = 0; y < 12; ++y) {
        for (int x = 0; x < 16; ++x) {
            const int cur = l.row((2 * y + 1) * height / 24)[(2 * x + 1) * w / 32];
            auto &prev = h.signature[16 * y + x];
            changed += std::abs(cur - prev) > 22;
            subtle += std::abs(cur - prev) > 4;
            old_sum += prev;
            new_sum += cur;
            old_sq += prev * prev;
            new_sq += cur * cur;
            cross += prev * cur;
            prev = uint8_t(cur);
        }
    }
    constexpr double n = 16 * 12;
    const double norm = std::sqrt(std::max(0., old_sq - old_sum * old_sum / n) *
                                  std::max(0., new_sq - new_sum * new_sum / n));
    return changed > 84 || (subtle > 96 && norm > 0 && cross - old_sum * new_sum / n < .4 * norm);
}
void estimate(Estimate &e, History &h, View l, View r, int w, int height, Clock::time_point start,
              double budget_ms) {
    const int radius = std::min(max_search, std::max(4, int(.09 * w)));
    std::array<Anchor, 35> anchors{};
    float available = 0;
    for (int j = -2; j <= 2; ++j) {
        if (std::chrono::duration<double, std::milli>(Clock::now() - start).count() >= budget_ms) {
            e.status = PC_OVER_BUDGET;
            return;
        }
        for (int i = -3; i <= 3; ++i) {
            constexpr float x_offset[] = {-.15f, -.065f, -.032f, 0, .032f, .065f, .15f};
            constexpr float y_offset[] = {-.10f, -.035f, 0, .035f, .10f};
            const int x =
                std::clamp(int((.5f + x_offset[i + 3]) * w), 2 * radius + 4, w - 2 * radius - 5);
            const int y = int((.5f + y_offset[j + 2]) * height);
            const int k = (j + 2) * 7 + i + 3;
            const int value = l.row(y)[x];
            const int motion = h.have_signature ? std::abs(value - h.centers[k]) : 0;
            h.centers[k] = uint8_t(value);
            const float center = 1.f / (1.f + .6f * i * i + .75f * j * j);
            const float weight = center * (1.f + std::min(motion / 20.f, 2.f));
            anchors[k] = {match(l, r, x, y, radius), weight};
            available += weight;
        }
    }
    // Pick a coherent depth layer. Averaging the two sides of a depth edge would
    // create a false intermediate estimate. Near-tied distinct layers abstain.
    std::array<float, 2 * max_search + 1> votes{};
    for (int d = -radius; d <= radius; ++d)
        for (auto &a : anchors)
            if (std::abs(a.hit.shift - d) <= 1.0f)
                votes[d + radius] += a.weight * a.hit.quality;
    // When a foreground passes in front of the subject, prefer a still-visible
    // layer near its recent measurement. Every new frame needs fresh matches.
    const bool recent = h.last_target_time >= 0 && e.captured - h.last_target_time <= .20;
    auto scores = votes;
    for (int d = -radius; d <= radius; ++d) {
        int central_support = 0;
        for (int j = 1; j <= 3; ++j)
            for (int i = 2; i <= 4; ++i) {
                const Match &m = anchors[j * 7 + i].hit;
                central_support += m.quality >= .5f && std::abs(m.shift - d) <= 1.f;
            }
        if (central_support < 3)
            scores[d + radius] = 0;
        else if (recent)
            scores[d + radius] *=
                1.f + 1.8f * std::max(0.f, 1.f - std::abs(d - h.last_target_px) / 2.5f);
    }
    const int best =
        int(std::max_element(scores.begin(), scores.begin() + 2 * radius + 1) - scores.begin()) -
        radius;
    float rival = 0, sum = 0, weight = 0;
    for (int d = -radius; d <= radius; ++d)
        if (std::abs(d - best) > 2)
            rival = std::max(rival, scores[d + radius]);
    for (auto &a : anchors) {
        if (std::abs(a.hit.shift - best) <= 1.0f) {
            const float v = a.weight * a.hit.quality;
            sum += a.hit.shift * v;
            weight += v;
        }
    }
    const bool continuing = recent && std::abs(best - h.last_target_px) <= 2;
    if (scores[best + radius] == 0 || weight < (continuing ? .18f : .32f) * available ||
        rival > .78f * scores[best + radius])
        return;
    const float pixels = sum / weight;
    e.disparity = std::abs(pixels) < .1f ? 0.f : pixels / w;
    e.confidence =
        std::clamp(weight / available * (1.f - .5f * rival / scores[best + radius]), 0.f, 1.f);
    e.status = PC_TRACKING;
}
float step(float from, float to, float amount) {
    return from + std::clamp(to - from, -amount, amount);
}
} // namespace

struct pc_context {
    std::atomic<uint64_t> generation{1};
    History history; // analysis thread only
    // SPSC triple buffer. Snapshot history also permits a display which is one
    // or more source frames behind its decoder to select its own measurement.
    using Snapshot = std::array<Estimate, 4>;
    Snapshot recent{};
    std::array<Snapshot, 3> buffers{};
    std::atomic<unsigned> middle{1};
    unsigned writing = 0, reading = 2;
    uint64_t shown_scene = 0;
    double last_sample = -1;
    float applied = 0;
};

pc_context *pc_create(void) { return new (std::nothrow) pc_context; }
void pc_destroy(pc_context *c) { delete c; }
uint64_t pc_reset(pc_context *c) {
    if (!c)
        return 0;
    c->applied = 0;
    c->last_sample = -1;
    c->shown_scene = 0;
    return ++c->generation;
}
int32_t pc_update(pc_context *c, uint64_t generation, const uint8_t *left, int32_t ls,
                  const uint8_t *right, int32_t rs, int32_t w, int32_t height, double pts,
                  double capture, double budget) {
    return pc_update_rectified(c, generation, left, ls, right, rs, w, height, pts, capture, budget,
                               std::numeric_limits<float>::quiet_NaN(), 0);
}
int32_t pc_update_rectified(pc_context *c, uint64_t generation, const uint8_t *left, int32_t ls,
                            const uint8_t *right, int32_t rs, int32_t w, int32_t height, double pts,
                            double capture, double budget, float infinity, float error) {
    if (!c || !std::isfinite(capture) || capture < 0)
        return PC_INVALID;
    if (generation != c->generation.load())
        return PC_STALE;
    auto &h = c->history;
    if (h.generation != generation) {
        h = {};
        h.generation = generation;
    }
    if (capture <= h.capture)
        return PC_STALE;
    const auto start = Clock::now();
    Estimate e{generation, h.scene, capture, PC_UNCERTAIN};
    const bool valid = left && right && w >= 64 && w <= 512 && height >= 48 && height <= 256 &&
                       ls >= w && rs >= w && std::isfinite(pts) && std::isfinite(budget) &&
                       budget >= 0 &&
                       uint64_t(std::max(ls, rs)) * uint64_t(height) <= uint64_t(PTRDIFF_MAX);
    if (budget == 0)
        e.status = PC_OVER_BUDGET;
    else if (!valid)
        e.status = PC_INVALID;
    else {
        const bool discontinuity =
            h.have_signature && (w != h.width || height != h.height || pts < h.pts ||
                                 pts - h.pts > .5 || capture - h.capture > .5);
        const bool changed = scene_change(h, {left, ls}, w, height);
        if (discontinuity || (h.have_signature && changed)) {
            e.status = PC_SCENE_CUT;
            e.scene = ++h.scene;
            h.centers.fill(0);
            h.last_target_time = -1;
        } else {
            estimate(e, h, {left, ls}, {right, rs}, w, height, start, budget);
            if (e.status != PC_OVER_BUDGET && std::isfinite(infinity) && std::isfinite(error) &&
                error >= 0)
                far_field(e, {left, ls}, {right, rs}, w, height, infinity, error);
        }
        h.pts = pts;
        h.width = w;
        h.height = height;
        h.have_signature = true;
        if (std::chrono::duration<double, std::milli>(Clock::now() - start).count() >= budget)
            e.status = PC_OVER_BUDGET;
        if (e.status == PC_TRACKING) {
            h.last_target_time = capture;
            h.last_target_px = e.disparity * w;
        }
    }
    h.capture = capture;
    if (generation != c->generation.load())
        return PC_STALE;
    std::move_backward(c->recent.begin(), c->recent.end() - 1, c->recent.end());
    c->recent.front() = e;
    c->buffers[c->writing] = c->recent;
    c->writing = c->middle.exchange(c->writing | 4u) & 3u;
    return e.status;
}
void pc_sample(pc_context *c, int32_t enabled, double now, pc_output *out) {
    pc_sample_frame(c, enabled, now, -1, out);
}
void pc_sample_frame(pc_context *c, int32_t enabled, double now, double display_capture,
                     pc_output *out) {
    if (!out)
        return;
    *out = {};
    if (!c || !std::isfinite(now) || now < 0 || (c->last_sample >= 0 && now < c->last_sample)) {
        if (c) {
            c->applied = 0;
            c->last_sample = -1;
        }
        out->status = PC_INVALID;
        return;
    }
    const float dt = c->last_sample < 0 ? 0.f : float(std::min(.5, now - c->last_sample));
    c->last_sample = now;
    if (!enabled) {
        c->applied = 0;
        return;
    }
    if (c->middle.load() & 4u)
        c->reading = c->middle.exchange(c->reading) & 3u;
    const auto &frames = c->buffers[c->reading];
    const auto generation = c->generation.load();
    Estimate e = frames.front().generation == generation ? frames.front() : Estimate{};
    for (const auto &frame : frames)
        if (frame.generation == generation && frame.captured == display_capture) {
            e = frame;
            break;
        }
    const bool identical = e.captured >= 0 && e.captured == display_capture;
    if (e.scene != c->shown_scene) {
        c->applied = 0;
        c->shown_scene = e.scene;
    }
    int status = e.status;
    if (e.captured >= 0 &&
        (now < e.captured || (!identical && (display_capture >= 0 || now - e.captured > stale_s))))
        status = PC_STALE;
    out->status = status;
    float target = 0;
    if ((status == PC_TRACKING || status == PC_UNCERTAIN) && e.captured == display_capture) {
        out->guard = e.guard;
        out->background_lower_uv = e.lower;
        out->positive_limit_uv = e.limit;
    }
    if (status == PC_TRACKING) {
        out->target_disparity = e.disparity;
        out->confidence = e.confidence;
        if (out->guard != PC_UNKNOWN_FAR_FIELD)
            target =
                std::clamp(.85f * e.disparity * std::clamp((e.confidence - .10f) / .48f, 0.f, 1.f),
                           -max_correction, out->positive_limit_uv);
    }
    if (!target) {
        c->applied = step(c->applied, 0, .24f * dt);
    } else {
        const float filtered = c->applied + (target - c->applied) * (-std::expm1(-dt / .055f));
        c->applied = step(c->applied, filtered, .24f * dt);
    }
    // A disappearing geometric margin takes precedence over the visual slew rate.
    // Keep the controller warm across a dropped result. A newly displayed
    // picture without geometry must still be presented unchanged.
    if (!identical || status == PC_OVER_BUDGET || status == PC_INVALID)
        return;
    c->applied = std::min(c->applied, out->positive_limit_uv);
    if (out->guard == PC_UNKNOWN_FAR_FIELD)
        c->applied = 0;
    out->left_u = .5f * c->applied;
    out->right_u = -out->left_u;
}
