#ifndef PARALLAX_COMFORT_H
#define PARALLAX_COMFORT_H
#include <stdint.h>
#if defined(_WIN32) && defined(PC_BUILD_DLL)
#define PC_API __declspec(dllexport)
#else
#define PC_API
#endif
#ifdef __cplusplus
extern "C" {
#endif

typedef struct pc_context pc_context;
enum pc_status {
    PC_OFF,
    PC_NO_DATA,
    PC_TRACKING,
    PC_UNCERTAIN,
    PC_SCENE_CUT,
    PC_STALE,
    PC_OVER_BUDGET,
    PC_INVALID
};
enum pc_guard { PC_UNKNOWN_FAR_FIELD, PC_NO_MARGIN, PC_MARGIN_AVAILABLE };
typedef struct pc_output {
    float left_u, right_u;     /* sample input at output UV + (eye_u, 0), before SBS/TB packing */
    float target_disparity;    /* xLeft - xRight, normalized by one eye width */
    float confidence;          /* heuristic correspondence/support score, [0,1] */
    int32_t status;            /* pc_status; target/confidence valid only for PC_TRACKING */
    int32_t guard;             /* unknown far field vetoes correction; no margin vetoes positive */
    float positive_limit_uv;   /* largest allowed positive binocular shift, eye widths */
    float background_lower_uv; /* measured conservative bound, valid for a known far field */
} pc_output;

/* Creation starts at generation 1. One analysis producer and one render consumer per context.
   Call reset on the consumer thread at seeks, source/layout changes and re-enabling.
   Tag work at enqueue time with its generation. Stop/join both threads before destroy. */
PC_API pc_context *pc_create(void);
PC_API uint64_t pc_reset(pc_context *ctx);
/* Left/right are rectified 8-bit luma views with individual positive byte strides.
   64..512 pixels wide, 48..256 high. Horizontal resolution controls margin precision.
   capture_s is monotonic host time at acquisition; pts_s is media time.
   budget_ms is positive analysis time allowance; 0 explicitly reports a missed deadline.
   This uncalibrated call measures the target and keeps output at original.
   Return a pc_status. Pointers need only live through this call. */
PC_API int32_t pc_update(pc_context *ctx, uint64_t generation, const uint8_t *left,
                         int32_t left_stride, const uint8_t *right, int32_t right_stride,
                         int32_t width, int32_t height, double pts_s, double capture_s,
                         double budget_ms);
/* Optional calibrated path. Caller has verified the reconstruction's infinity disparity
   and that the peripheral regions cover the farthest background. Include calibration
   uncertainty as a nonnegative per-eye UV error. The guard subtracts twice this error
   from the binocular margin. Otherwise use pc_update (unknown).
   Positive shifts require reliable correspondence in each of four peripheral regions. */
PC_API int32_t pc_update_rectified(pc_context *ctx, uint64_t generation, const uint8_t *left,
                                   int32_t left_stride, const uint8_t *right, int32_t right_stride,
                                   int32_t width, int32_t height, double pts_s, double capture_s,
                                   double budget_ms, float infinity_disparity_uv,
                                   float calibration_error_uv);
/* now_s uses the capture clock. enabled = 0 immediately returns exact zero offsets.
   Call every displayed frame, even when no fresh analysis exists. */
PC_API void pc_sample(pc_context *ctx, int32_t enabled, double now_s, pc_output *out);
/* Correction needs the exact capture_s of the frame being displayed. Repetition or
   pause on the same verified identity preserves its geometry. A mismatch vetoes the output.
   pc_sample is suitable when the displayed frame has no such identity. */
PC_API void pc_sample_frame(pc_context *ctx, int32_t enabled, double now_s,
                            double display_capture_s, pc_output *out);
PC_API void pc_destroy(pc_context *ctx);
#ifdef __cplusplus
}
#endif
#endif
