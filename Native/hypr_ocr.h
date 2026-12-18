#ifndef HYPR_OCR_H
#define HYPR_OCR_H

#include <stddef.h>

#ifdef __cplusplus
extern "C"
{
#endif

    /* Model buffers are borrowed for this call only. On success, destroy the model
     * with hypr_ocr_destroy. Functions return zero on success or a negative status. */
    int hypr_ocr_create(const char *param, size_t param_size, const void *weights, size_t weights_size, int threads,
                        void **model);
    void hypr_ocr_destroy(void *model);

    /* Input is three contiguous float planes. Output is a row-major float matrix;
     * on success, release it with hypr_ocr_free_output. */
    int hypr_ocr_run(void *model, const float *pixels, size_t pixel_count, int width, int height, int detector,
                     float **output, int *output_width, int *output_height);
    void hypr_ocr_free_output(float *output);

#ifdef __cplusplus
}
#endif

#endif
