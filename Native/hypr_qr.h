#ifndef HYPR_QR_H
#define HYPR_QR_H

#include <stdint.h>

#ifdef __cplusplus
extern "C"
{
#endif

    /* Scan borrows width*height grayscale bytes for this call only. The returned
     * scanner is owned by the caller and must be destroyed, including on no
     * matches. NULL means invalid dimensions or scanner failure. */
    void *hypr_qr_scan(const uint8_t *pixels, int width, int height);
    void hypr_qr_destroy(void *scanner);
    int hypr_qr_count(void *scanner);
    /* Returns raw payload length, 0 for an undecodable/empty code, or -1 on
     * failure. Output capacity must be at least 8896 bytes. No NUL terminator is
     * written. ECI is 0 for untagged data, 26 for UTF-8, or UINT32_MAX for
     * unsupported encodings. data_type is retained for ABI compatibility. */
    int hypr_qr_decode(void *scanner, int index, uint8_t *output, int capacity, uint32_t *eci, int *data_type);

#ifdef __cplusplus
}
#endif

#endif
