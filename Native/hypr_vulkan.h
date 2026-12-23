#pragma once
#include <stdint.h>
struct wl_display;
struct wl_surface;
struct vk_renderer;
struct vk_target;

struct vk_renderer *hns_renderer_create(struct wl_display *display);
void hns_renderer_destroy(struct vk_renderer *r);
void hns_target_destroy(struct vk_target **slot);

enum hns_acquire_result
{
    HNS_ACQUIRE_FAILED,
    HNS_ACQUIRED,
    HNS_RETRY
};

enum hns_acquire_result hns_select(struct vk_renderer *r,
                                   struct vk_target **slot,
                                   struct wl_surface *surface, uint32_t width,
                                   uint32_t height);
int hns_present(struct vk_target *target);

int hns_pipeline(struct vk_renderer *r, uint32_t index, const uint32_t *vert,
                 uint32_t vert_size, const uint32_t *frag, uint32_t frag_size);
int hns_begin(struct vk_renderer *r, float red, float green, float blue,
              float alpha);
void hns_viewport(struct vk_renderer *r, float x, float y, float width,
                  float height);
int hns_draw(struct vk_renderer *r, uint32_t index, const float *vertices,
             uint32_t bytes, const void *uniforms, uint32_t size,
             uint32_t texture);
uint32_t hns_texture(struct vk_renderer *r, const void *pixels, uint32_t width,
                     uint32_t height, uint32_t format);
void hns_release(struct vk_renderer *r, uint32_t texture);
