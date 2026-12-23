#define VK_USE_PLATFORM_WAYLAND_KHR
#include "hypr_vulkan.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <vulkan/vulkan.h>

enum pipeline
{
    COLORED,
    ROUNDED,
    TEXTURE,
    SVG,
    SHADOW,
    CRYSTAL,
    SPHERE,
    ALPHA,
    EMOJI,
    PIPELINE_COUNT
};

enum
{
    ARENA_SIZE = 16 * 1024 * 1024,
    MAX_DRAWS = 8192
};

struct buffer
{
    VkBuffer handle;
    VkDeviceMemory memory;
    void *data;
};

struct texture
{
    VkImage image;
    VkImageView view;
    VkDeviceMemory memory;
    int retired;
};

struct frame_image
{
    VkImage image;
    VkImageView view;
    VkSemaphore ready;
};

struct vk_target
{
    struct vk_renderer *r;
    VkSurfaceKHR surface;
    VkSwapchainKHR chain;
    VkExtent2D extent;
    struct frame_image *images;
    uint32_t count, index;
    int stale;
};

struct vk_renderer
{
    struct wl_display *display;
    VkInstance instance;
    VkPhysicalDevice physical;
    VkDevice device;
    uint32_t family;
    VkQueue queue;
    VkCommandPool pool;
    VkCommandBuffer cmd, upload;
    VkSemaphore acquired;
    VkFence done;
    VkDescriptorSetLayout descriptors;
    VkPipelineLayout layout;
    VkDescriptorPool sets;
    VkSampler sampler;
    VkPipeline pipelines[PIPELINE_COUNT];
    struct buffer arena;
    VkDeviceSize alignment, used;
    struct texture *textures;
    uint32_t capacity;
    struct vk_target *target;
};

static int success(VkResult result, const char *operation)
{
    if (result == VK_SUCCESS)
    {
        return 1;
    }

    fprintf(stderr, "Vulkan: %s failed (%d)\n", operation, result);
    return 0;
}

#define CHECK(call)                                                            \
    do                                                                         \
    {                                                                          \
        if (!success((call), #call))                                           \
        {                                                                      \
            return 0;                                                          \
        }                                                                      \
    } while (0)

static int allocate(struct vk_renderer *r, VkMemoryRequirements requirements,
                    VkMemoryPropertyFlags flags, VkDeviceMemory *memory)
{
    VkPhysicalDeviceMemoryProperties props;
    vkGetPhysicalDeviceMemoryProperties(r->physical, &props);
    for (uint32_t i = 0; i < props.memoryTypeCount; i++)
    {
        if ((requirements.memoryTypeBits & (1u << i)) &&
            (props.memoryTypes[i].propertyFlags & flags) == flags)
        {
            VkMemoryAllocateInfo info = {
                .sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                .allocationSize = requirements.size,
                .memoryTypeIndex = i};
            CHECK(vkAllocateMemory(r->device, &info, NULL, memory));
            return 1;
        }
    }

    fprintf(stderr, "Vulkan: no matching memory type for flags %u\n", flags);
    return 0;
}

static int create_buffer(struct vk_renderer *r, struct buffer *b,
                         VkDeviceSize size, VkBufferUsageFlags usage)
{
    VkBufferCreateInfo info = {.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
                               .size = size,
                               .usage = usage};
    CHECK(vkCreateBuffer(r->device, &info, NULL, &b->handle));
    VkMemoryRequirements req;
    vkGetBufferMemoryRequirements(r->device, b->handle, &req);
    if (!allocate(r, req,
                  VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
                      VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                  &b->memory))
    {
        return 0;
    }

    CHECK(vkBindBufferMemory(r->device, b->handle, b->memory, 0));
    CHECK(vkMapMemory(r->device, b->memory, 0, size, 0, &b->data));
    return 1;
}

static void destroy_buffer(VkDevice device, struct buffer *b)
{
    if (b->data)
    {
        vkUnmapMemory(device, b->memory);
    }

    vkDestroyBuffer(device, b->handle, NULL);
    vkFreeMemory(device, b->memory, NULL);
}

static int choose_device(struct vk_renderer *r)
{
    uint32_t count = 0;
    CHECK(vkEnumeratePhysicalDevices(r->instance, &count, NULL));
    VkPhysicalDevice *devices = calloc(count, sizeof(*devices));
    if (!devices)
    {
        return 0;
    }

    if (!success(vkEnumeratePhysicalDevices(r->instance, &count, devices),
                 "enumerate devices"))
    {
        free(devices);
        return 0;
    }

    for (uint32_t i = 0; i < count && !r->device; i++)
    {
        VkPhysicalDeviceProperties props;
        vkGetPhysicalDeviceProperties(devices[i], &props);
        if (props.apiVersion < VK_API_VERSION_1_3)
        {
            continue;
        }

        uint32_t n = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(devices[i], &n, NULL);
        VkQueueFamilyProperties *families = calloc(n, sizeof(*families));
        if (!families)
        {
            break;
        }

        vkGetPhysicalDeviceQueueFamilyProperties(devices[i], &n, families);
        for (uint32_t j = 0; j < n; j++)
        {
            if (!(families[j].queueFlags & VK_QUEUE_GRAPHICS_BIT) ||
                !vkGetPhysicalDeviceWaylandPresentationSupportKHR(devices[i], j,
                                                                  r->display))
            {
                continue;
            }

            float priority = 1;
            VkDeviceQueueCreateInfo queue = {
                .sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
                .queueFamilyIndex = j,
                .queueCount = 1,
                .pQueuePriorities = &priority};
            VkPhysicalDeviceDynamicRenderingFeatures features = {
                .sType =
                    VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DYNAMIC_RENDERING_FEATURES,
                .dynamicRendering = VK_TRUE};
            const char *extension = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
            VkDeviceCreateInfo info = {.sType =
                                           VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
                                       .pNext = &features,
                                       .queueCreateInfoCount = 1,
                                       .pQueueCreateInfos = &queue,
                                       .enabledExtensionCount = 1,
                                       .ppEnabledExtensionNames = &extension};
            VkDevice device;
            if (success(vkCreateDevice(devices[i], &info, NULL, &device),
                        "create device"))
            {
                r->device = device;
                r->physical = devices[i];
                r->family = j;
                r->alignment = props.limits.minUniformBufferOffsetAlignment;
                vkGetDeviceQueue(device, j, 0, &r->queue);
                break;
            }
        }

        free(families);
    }

    free(devices);
    if (!r->device)
    {
        fprintf(stderr, "Vulkan 1.3 with dynamic rendering and Wayland "
                        "presentation required\n");
        return 0;
    }

    return 1;
}

static int initialize(struct vk_renderer *r)
{
    const char *extensions[] = {VK_KHR_SURFACE_EXTENSION_NAME,
                                VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME};
    VkApplicationInfo app = {.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO,
                             .pApplicationName = "HyprNetShell",
                             .apiVersion = VK_API_VERSION_1_3};
    VkInstanceCreateInfo info = {.sType =
                                     VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
                                 .pApplicationInfo = &app,
                                 .enabledExtensionCount = 2,
                                 .ppEnabledExtensionNames = extensions};
    CHECK(vkCreateInstance(&info, NULL, &r->instance));
    if (!choose_device(r))
    {
        return 0;
    }

    VkDevice d = r->device;
    VkCommandPoolCreateInfo pool = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
        .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT,
        .queueFamilyIndex = r->family};
    CHECK(vkCreateCommandPool(d, &pool, NULL, &r->pool));
    VkCommandBufferAllocateInfo alloc = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
        .commandPool = r->pool,
        .commandBufferCount = 1};
    CHECK(vkAllocateCommandBuffers(d, &alloc, &r->cmd));
    CHECK(vkAllocateCommandBuffers(d, &alloc, &r->upload));
    VkSemaphoreCreateInfo sem = {.sType =
                                     VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO};
    CHECK(vkCreateSemaphore(d, &sem, NULL, &r->acquired));
    VkFenceCreateInfo fence = {.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
                               .flags = VK_FENCE_CREATE_SIGNALED_BIT};
    CHECK(vkCreateFence(d, &fence, NULL, &r->done));
    VkDescriptorSetLayoutBinding bindings[] = {
        {0, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
         VK_SHADER_STAGE_FRAGMENT_BIT, NULL},
        {1, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, 1, VK_SHADER_STAGE_FRAGMENT_BIT,
         NULL}};
    VkDescriptorSetLayoutCreateInfo descriptors = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
        .bindingCount = 2,
        .pBindings = bindings};
    CHECK(vkCreateDescriptorSetLayout(d, &descriptors, NULL, &r->descriptors));
    VkPushConstantRange viewport = {VK_SHADER_STAGE_VERTEX_BIT, 0, 8};
    VkPipelineLayoutCreateInfo layout = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
        .setLayoutCount = 1,
        .pSetLayouts = &r->descriptors,
        .pushConstantRangeCount = 1,
        .pPushConstantRanges = &viewport};
    CHECK(vkCreatePipelineLayout(d, &layout, NULL, &r->layout));
    VkDescriptorPoolSize sizes[] = {
        {VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, MAX_DRAWS},
        {VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, MAX_DRAWS}};
    VkDescriptorPoolCreateInfo sets = {
        .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
        .maxSets = MAX_DRAWS,
        .poolSizeCount = 2,
        .pPoolSizes = sizes};
    CHECK(vkCreateDescriptorPool(d, &sets, NULL, &r->sets));
    VkSamplerCreateInfo sampler = {
        .sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
        .magFilter = VK_FILTER_LINEAR,
        .minFilter = VK_FILTER_LINEAR,
        .addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
        .addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE};
    CHECK(vkCreateSampler(d, &sampler, NULL, &r->sampler));
    if (!create_buffer(r, &r->arena, ARENA_SIZE,
                       VK_BUFFER_USAGE_VERTEX_BUFFER_BIT |
                           VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT))
    {
        return 0;
    }

    uint32_t white = UINT32_MAX;
    return hns_texture(r, &white, 1, 1, 0) == 1;
}

struct vk_renderer *hns_renderer_create(struct wl_display *display)
{
    struct vk_renderer *r = calloc(1, sizeof(*r));
    if (r)
    {
        r->display = display;
        if (!initialize(r))
        {
            hns_renderer_destroy(r);
            return NULL;
        }
    }

    return r;
}

static void destroy_texture(VkDevice d, struct texture *t)
{
    vkDestroyImageView(d, t->view, NULL);
    vkDestroyImage(d, t->image, NULL);
    vkFreeMemory(d, t->memory, NULL);
    *t = (struct texture){0};
}

void hns_renderer_destroy(struct vk_renderer *r)
{
    if (!r)
    {
        return;
    }

    VkDevice d = r->device;
    if (d)
    {
        success(vkDeviceWaitIdle(d), "wait during shutdown");
        vkDestroyCommandPool(d, r->pool, NULL);
        vkDestroyDescriptorPool(d, r->sets, NULL);
        for (uint32_t i = 0; i < PIPELINE_COUNT; i++)
        {
            vkDestroyPipeline(d, r->pipelines[i], NULL);
        }

        vkDestroyPipelineLayout(d, r->layout, NULL);
        vkDestroyDescriptorSetLayout(d, r->descriptors, NULL);
        vkDestroySampler(d, r->sampler, NULL);
        for (uint32_t i = 0; i < r->capacity; i++)
        {
            destroy_texture(d, &r->textures[i]);
        }

        free(r->textures);
        destroy_buffer(d, &r->arena);
        vkDestroyFence(d, r->done, NULL);
        vkDestroySemaphore(d, r->acquired, NULL);
        vkDestroyDevice(d, NULL);
    }

    vkDestroyInstance(r->instance, NULL);
    free(r);
}

static int image_view(VkDevice device, VkImage image, VkFormat format,
                      VkImageView *view)
{
    VkImageViewCreateInfo info = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
        .image = image,
        .viewType = VK_IMAGE_VIEW_TYPE_2D,
        .format = format,
        .subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1}};
    CHECK(vkCreateImageView(device, &info, NULL, view));
    return 1;
}

static void drop_chain(struct vk_target *t)
{
    VkDevice d = t->r->device;
    if (t->chain)
    {
        success(vkDeviceWaitIdle(d), "wait before swapchain destruction");
        for (uint32_t i = 0; t->images && i < t->count; i++)
        {
            vkDestroyImageView(d, t->images[i].view, NULL);
            vkDestroySemaphore(d, t->images[i].ready, NULL);
        }

        free(t->images);
        vkDestroySwapchainKHR(d, t->chain, NULL);
        t->images = NULL;
        t->chain = VK_NULL_HANDLE;
        t->count = 0;
    }
}

void hns_target_destroy(struct vk_target **slot)
{
    struct vk_target *t = *slot;
    if (t)
    {
        drop_chain(t);
        if (t->r->target == t)
        {
            t->r->target = NULL;
        }

        vkDestroySurfaceKHR(t->r->instance, t->surface, NULL);
        free(t);
        *slot = NULL;
    }
}

static int create_chain(struct vk_target *t, uint32_t width, uint32_t height)
{
    struct vk_renderer *r = t->r;
    VkSurfaceCapabilitiesKHR caps;
    CHECK(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(r->physical, t->surface,
                                                    &caps));
    uint32_t count = caps.minImageCount + 1;
    if (caps.maxImageCount && count > caps.maxImageCount)
    {
        count = caps.maxImageCount;
    }

    uint32_t n = 0;
    CHECK(vkGetPhysicalDeviceSurfaceFormatsKHR(r->physical, t->surface, &n,
                                               NULL));
    VkSurfaceFormatKHR *formats = calloc(n, sizeof(*formats));
    if (!formats)
    {
        return 0;
    }

    int supported = 0;
    if (success(vkGetPhysicalDeviceSurfaceFormatsKHR(r->physical, t->surface,
                                                     &n, formats),
                "query surface formats"))
    {
        for (uint32_t i = 0; i < n; i++)
        {
            if (formats[i].format == VK_FORMAT_B8G8R8A8_UNORM &&
                formats[i].colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR)
            {
                supported = 1;
            }
        }
    }

    free(formats);
    if (!supported || !(caps.supportedCompositeAlpha &
                        VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR))
    {
        fprintf(
            stderr,
            "Vulkan: Wayland surface requires premultiplied BGRA8 support\n");
        return 0;
    }

    t->extent = (VkExtent2D){width, height};
    VkSwapchainCreateInfoKHR info = {
        .sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
        .surface = t->surface,
        .minImageCount = count,
        .imageFormat = VK_FORMAT_B8G8R8A8_UNORM,
        .imageColorSpace = VK_COLOR_SPACE_SRGB_NONLINEAR_KHR,
        .imageExtent = t->extent,
        .imageArrayLayers = 1,
        .imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT,
        .preTransform = caps.currentTransform,
        .compositeAlpha = VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
        .presentMode = VK_PRESENT_MODE_FIFO_KHR,
        .clipped = VK_TRUE};
    CHECK(vkCreateSwapchainKHR(r->device, &info, NULL, &t->chain));
    CHECK(vkGetSwapchainImagesKHR(r->device, t->chain, &t->count, NULL));
    t->images = calloc(t->count, sizeof(*t->images));
    VkImage *images = calloc(t->count, sizeof(*images));
    if (!images || !t->images ||
        !success(
            vkGetSwapchainImagesKHR(r->device, t->chain, &t->count, images),
            "get swapchain images"))
    {
        free(images);
        return 0;
    }

    for (uint32_t i = 0; i < t->count; i++)
    {
        t->images[i].image = images[i];
    }

    free(images);
    VkSemaphoreCreateInfo sem = {.sType =
                                     VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO};
    for (uint32_t i = 0; i < t->count; i++)
    {
        if (!image_view(r->device, t->images[i].image, info.imageFormat,
                        &t->images[i].view))
        {
            return 0;
        }

        CHECK(vkCreateSemaphore(r->device, &sem, NULL, &t->images[i].ready));
    }

    t->stale = 0;
    return 1;
}

enum hns_acquire_result hns_select(struct vk_renderer *r,
                                   struct vk_target **slot,
                                   struct wl_surface *surface, uint32_t width,
                                   uint32_t height)
{
    if (!*slot)
    {
        struct vk_target *target = calloc(1, sizeof(*target));
        if (!target)
        {
            return 0;
        }

        target->r = r;
        VkWaylandSurfaceCreateInfoKHR info = {
            .sType = VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR,
            .display = r->display,
            .surface = surface};
        if (!success(vkCreateWaylandSurfaceKHR(r->instance, &info, NULL,
                                               &target->surface),
                     "create Wayland surface"))
        {
            free(target);
            return 0;
        }

        *slot = target;
    }

    struct vk_target *t = *slot;
    CHECK(vkWaitForFences(r->device, 1, &r->done, VK_TRUE, UINT64_MAX));
    if (t->stale || !t->chain || t->extent.width != width ||
        t->extent.height != height)
    {
        drop_chain(t);
        if (!create_chain(t, width, height))
        {
            drop_chain(t);
            return 0;
        }
    }

    // An occluded layer may never receive a frame callback. Keep polling other
    // outputs.
    VkResult result = vkAcquireNextImageKHR(
        r->device, t->chain, 5000000, r->acquired, VK_NULL_HANDLE, &t->index);
    if (result == VK_TIMEOUT || result == VK_NOT_READY)
    {
        return HNS_RETRY;
    }

    if (result == VK_ERROR_OUT_OF_DATE_KHR)
    {
        t->stale = 1;
        return HNS_RETRY;
    }

    if (result == VK_SUBOPTIMAL_KHR)
    {
        t->stale = 1;
    }
    else if (!success(result, "acquire image"))
    {
        return 0;
    }

    r->target = t;
    return HNS_ACQUIRED;
}

static void transition(VkCommandBuffer cmd, VkImage image, VkImageLayout old,
                       VkImageLayout next, VkPipelineStageFlags src,
                       VkPipelineStageFlags dst, VkAccessFlags read,
                       VkAccessFlags write)
{
    VkImageMemoryBarrier barrier = {
        .sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
        .srcAccessMask = read,
        .dstAccessMask = write,
        .oldLayout = old,
        .newLayout = next,
        .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
        .image = image,
        .subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1}};
    vkCmdPipelineBarrier(cmd, src, dst, 0, 0, NULL, 0, NULL, 1, &barrier);
}

void hns_viewport(struct vk_renderer *r, float x, float y, float width,
                  float height)
{
    VkViewport viewport = {x, y, width, height, 0, 1};
    vkCmdSetViewport(r->cmd, 0, 1, &viewport);
}

int hns_begin(struct vk_renderer *r, float red, float green, float blue,
              float alpha)
{
    struct vk_target *t = r->target;
    if (!t)
    {
        return 0;
    }

    CHECK(vkResetDescriptorPool(r->device, r->sets, 0));
    r->used = 0;
    for (uint32_t i = 0; i < r->capacity; i++)
    {
        if (r->textures[i].retired)
        {
            destroy_texture(r->device, &r->textures[i]);
        }
    }

    VkCommandBufferBeginInfo begin = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT};
    CHECK(vkBeginCommandBuffer(r->cmd, &begin));
    struct frame_image *image = &t->images[t->index];
    transition(r->cmd, image->image, VK_IMAGE_LAYOUT_UNDEFINED,
               VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
               VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
               VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT, 0,
               VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT);
    VkRenderingAttachmentInfo color = {
        .sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO,
        .imageView = image->view,
        .imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        .loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR,
        .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
        .clearValue.color.float32 = {red * alpha, green * alpha, blue * alpha,
                                     alpha}};
    VkRenderingInfo info = {.sType = VK_STRUCTURE_TYPE_RENDERING_INFO,
                            .renderArea.extent = t->extent,
                            .layerCount = 1,
                            .colorAttachmentCount = 1,
                            .pColorAttachments = &color};
    vkCmdBeginRendering(r->cmd, &info);
    vkCmdSetScissor(r->cmd, 0, 1, &info.renderArea);
    hns_viewport(r, 0, 0, t->extent.width, t->extent.height);
    return 1;
}

int hns_present(struct vk_target *t)
{
    if (!t || t->r->target != t)
    {
        return 0;
    }

    struct vk_renderer *r = t->r;
    struct frame_image *image = &t->images[t->index];
    vkCmdEndRendering(r->cmd);
    transition(r->cmd, image->image, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
               VK_IMAGE_LAYOUT_PRESENT_SRC_KHR,
               VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
               VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT,
               VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT, 0);
    CHECK(vkEndCommandBuffer(r->cmd));
    VkPipelineStageFlags stage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    VkSubmitInfo submit = {.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
                           .waitSemaphoreCount = 1,
                           .pWaitSemaphores = &r->acquired,
                           .pWaitDstStageMask = &stage,
                           .commandBufferCount = 1,
                           .pCommandBuffers = &r->cmd,
                           .signalSemaphoreCount = 1,
                           .pSignalSemaphores = &image->ready};
    CHECK(vkResetFences(r->device, 1, &r->done));
    CHECK(vkQueueSubmit(r->queue, 1, &submit, r->done));
    VkPresentInfoKHR present = {.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR,
                                .waitSemaphoreCount = 1,
                                .pWaitSemaphores = &image->ready,
                                .swapchainCount = 1,
                                .pSwapchains = &t->chain,
                                .pImageIndices = &t->index};
    VkResult result = vkQueuePresentKHR(r->queue, &present);
    r->target = NULL;
    if (result == VK_SUBOPTIMAL_KHR || result == VK_ERROR_OUT_OF_DATE_KHR)
    {
        t->stale = 1;
        return 1;
    }

    return success(result, "present");
}

static int upload_texture(struct vk_renderer *r, struct texture *t,
                          struct buffer *staging, const void *pixels,
                          uint32_t width, uint32_t height, uint32_t format)
{
    VkDeviceSize size = (VkDeviceSize)width * height * (format == 1 ? 1 : 4);
    if (!create_buffer(r, staging, size, VK_BUFFER_USAGE_TRANSFER_SRC_BIT))
    {
        return 0;
    }

    memcpy(staging->data, pixels, size);
    VkFormat formats[] = {VK_FORMAT_R8G8B8A8_UNORM, VK_FORMAT_R8_UNORM,
                          VK_FORMAT_B8G8R8A8_UNORM};
    VkImageCreateInfo info = {.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
                              .imageType = VK_IMAGE_TYPE_2D,
                              .format = formats[format],
                              .extent = {width, height, 1},
                              .mipLevels = 1,
                              .arrayLayers = 1,
                              .samples = VK_SAMPLE_COUNT_1_BIT,
                              .usage = VK_IMAGE_USAGE_TRANSFER_DST_BIT |
                                       VK_IMAGE_USAGE_SAMPLED_BIT};
    CHECK(vkCreateImage(r->device, &info, NULL, &t->image));
    VkMemoryRequirements req;
    vkGetImageMemoryRequirements(r->device, t->image, &req);
    if (!allocate(r, req, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, &t->memory))
    {
        return 0;
    }

    CHECK(vkBindImageMemory(r->device, t->image, t->memory, 0));
    if (!image_view(r->device, t->image, info.format, &t->view))
    {
        return 0;
    }

    VkCommandBuffer cmd = r->upload;
    VkCommandBufferBeginInfo begin = {
        .sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
        .flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT};
    CHECK(vkBeginCommandBuffer(cmd, &begin));
    transition(cmd, t->image, VK_IMAGE_LAYOUT_UNDEFINED,
               VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
               VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
               VK_PIPELINE_STAGE_TRANSFER_BIT, 0, VK_ACCESS_TRANSFER_WRITE_BIT);
    VkBufferImageCopy copy = {
        .imageSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1},
        .imageExtent = info.extent};
    vkCmdCopyBufferToImage(cmd, staging->handle, t->image,
                           VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);
    transition(cmd, t->image, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
               VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
               VK_PIPELINE_STAGE_TRANSFER_BIT,
               VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
               VK_ACCESS_TRANSFER_WRITE_BIT, VK_ACCESS_SHADER_READ_BIT);
    CHECK(vkEndCommandBuffer(cmd));
    VkSubmitInfo submit = {.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO,
                           .commandBufferCount = 1,
                           .pCommandBuffers = &cmd};
    CHECK(vkQueueSubmit(r->queue, 1, &submit, VK_NULL_HANDLE));
    CHECK(vkQueueWaitIdle(r->queue));
    return 1;
}

uint32_t hns_texture(struct vk_renderer *r, const void *pixels, uint32_t width,
                     uint32_t height, uint32_t format)
{
    if (!pixels || !width || !height || format > 2)
    {
        return 0;
    }

    uint32_t i = 0;
    while (i < r->capacity && r->textures[i].image)
    {
        i++;
    }

    if (i == r->capacity)
    {
        uint32_t capacity = i + 256;
        struct texture *textures =
            realloc(r->textures, capacity * sizeof(*textures));
        if (!textures)
        {
            return 0;
        }

        memset(textures + i, 0, 256 * sizeof(*textures));
        r->textures = textures;
        r->capacity = capacity;
    }

    struct buffer staging = {0};
    int ok = upload_texture(r, &r->textures[i], &staging, pixels, width, height,
                            format);
    destroy_buffer(r->device, &staging);
    if (!ok)
    {
        destroy_texture(r->device, &r->textures[i]);
        return 0;
    }

    return i + 1;
}

void hns_release(struct vk_renderer *r, uint32_t texture)
{
    // Already recorded draws may still reference this image until the next
    // fence.
    if (texture > 1 && texture <= r->capacity)
    {
        r->textures[texture - 1].retired = 1;
    }
}

int hns_pipeline(struct vk_renderer *r, uint32_t index, const uint32_t *vert,
                 uint32_t vert_size, const uint32_t *frag, uint32_t frag_size)
{
    if (index >= PIPELINE_COUNT || r->pipelines[index])
    {
        return 0;
    }

    VkPipelineShaderStageCreateInfo stages[] = {
        {.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
         .stage = VK_SHADER_STAGE_VERTEX_BIT,
         .pName = "main"},
        {.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
         .stage = VK_SHADER_STAGE_FRAGMENT_BIT,
         .pName = "main"}};
    VkShaderModuleCreateInfo module = {
        .sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
        .codeSize = vert_size,
        .pCode = vert};
    CHECK(vkCreateShaderModule(r->device, &module, NULL, &stages[0].module));
    module.codeSize = frag_size;
    module.pCode = frag;
    if (!success(
            vkCreateShaderModule(r->device, &module, NULL, &stages[1].module),
            "fragment module"))
    {
        vkDestroyShaderModule(r->device, stages[0].module, NULL);
        return 0;
    }

    VkVertexInputBindingDescription binding = {
        0,
        index == COLORED   ? 24
        : index == ROUNDED ? 96
        : index >= ALPHA   ? 16
                           : 32,
        index == ROUNDED ? VK_VERTEX_INPUT_RATE_INSTANCE
                         : VK_VERTEX_INPUT_RATE_VERTEX};
    VkVertexInputAttributeDescription attrs[6] = {
        {0, 0, VK_FORMAT_R32G32_SFLOAT, 0},
        {1, 0,
         index == COLORED ? VK_FORMAT_R32G32B32A32_SFLOAT
                          : VK_FORMAT_R32G32_SFLOAT,
         8},
        {2, 0, VK_FORMAT_R32G32B32A32_SFLOAT, 16}};
    uint32_t count = index == COLORED || index >= ALPHA ? 2 : 3;
    if (index == ROUNDED)
    {
        count = 6;
        for (uint32_t i = 0; i < count; i++)
        {
            attrs[i] = (VkVertexInputAttributeDescription){
                i + 1, 0, VK_FORMAT_R32G32B32A32_SFLOAT, i * 16};
        }
    }

    VkPipelineVertexInputStateCreateInfo input = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO,
        .vertexBindingDescriptionCount = 1,
        .pVertexBindingDescriptions = &binding,
        .vertexAttributeDescriptionCount = count,
        .pVertexAttributeDescriptions = attrs};
    VkPipelineInputAssemblyStateCreateInfo assembly = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
        .topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST};
    VkPipelineViewportStateCreateInfo viewport = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
        .viewportCount = 1,
        .scissorCount = 1};
    VkPipelineRasterizationStateCreateInfo raster = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
        .lineWidth = 1};
    VkPipelineMultisampleStateCreateInfo samples = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
        .rasterizationSamples = VK_SAMPLE_COUNT_1_BIT};
    VkPipelineColorBlendAttachmentState color = {
        .blendEnable = VK_TRUE,
        .srcColorBlendFactor =
            index == EMOJI ? VK_BLEND_FACTOR_ONE : VK_BLEND_FACTOR_SRC_ALPHA,
        .dstColorBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA,
        .srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE,
        .dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA,
        .colorWriteMask = 15};
    VkPipelineColorBlendStateCreateInfo blend = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
        .attachmentCount = 1,
        .pAttachments = &color};
    VkDynamicState states[] = {VK_DYNAMIC_STATE_VIEWPORT,
                               VK_DYNAMIC_STATE_SCISSOR};
    VkPipelineDynamicStateCreateInfo dynamic = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
        .dynamicStateCount = 2,
        .pDynamicStates = states};
    VkFormat format = VK_FORMAT_B8G8R8A8_UNORM;
    VkPipelineRenderingCreateInfo rendering = {
        .sType = VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO,
        .colorAttachmentCount = 1,
        .pColorAttachmentFormats = &format};
    VkGraphicsPipelineCreateInfo pipeline = {
        .sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
        .pNext = &rendering,
        .stageCount = 2,
        .pStages = stages,
        .pVertexInputState = &input,
        .pInputAssemblyState = &assembly,
        .pViewportState = &viewport,
        .pRasterizationState = &raster,
        .pMultisampleState = &samples,
        .pColorBlendState = &blend,
        .pDynamicState = &dynamic,
        .layout = r->layout};
    VkResult result = vkCreateGraphicsPipelines(
        r->device, VK_NULL_HANDLE, 1, &pipeline, NULL, &r->pipelines[index]);
    vkDestroyShaderModule(r->device, stages[0].module, NULL);
    vkDestroyShaderModule(r->device, stages[1].module, NULL);
    return success(result, "graphics pipeline");
}

int hns_draw(struct vk_renderer *r, uint32_t index, const float *vertices,
             uint32_t bytes, const void *uniforms, uint32_t size,
             uint32_t texture)
{
    if (index >= PIPELINE_COUNT || !r->target || !r->pipelines[index] ||
        texture > r->capacity)
    {
        return 0;
    }

    VkDeviceSize offset = r->used;
    VkDeviceSize data =
        (offset + bytes + r->alignment - 1) & ~(r->alignment - 1);
    if (data + size > ARENA_SIZE)
    {
        fprintf(stderr, "Vulkan: frame upload arena exhausted\n");
        return 0;
    }

    memcpy((char *)r->arena.data + offset, vertices, bytes);
    r->used = data + size;
    VkCommandBuffer cmd = r->cmd;
    vkCmdBindPipeline(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                      r->pipelines[index]);
    vkCmdBindVertexBuffers(cmd, 0, 1, &r->arena.handle, &offset);
    float viewport[] = {r->target->extent.width, r->target->extent.height};
    vkCmdPushConstants(cmd, r->layout, VK_SHADER_STAGE_VERTEX_BIT, 0, 8,
                       viewport);
    if (size || index == SVG)
    {
        if (size)
        {
            memcpy((char *)r->arena.data + data, uniforms, size);
        }

        VkDescriptorSet set;
        VkDescriptorSetAllocateInfo alloc = {
            .sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
            .descriptorPool = r->sets,
            .descriptorSetCount = 1,
            .pSetLayouts = &r->descriptors};
        CHECK(vkAllocateDescriptorSets(r->device, &alloc, &set));
        VkDescriptorImageInfo image = {
            r->sampler, r->textures[texture ? texture - 1 : 0].view,
            VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL};
        VkDescriptorBufferInfo buffer = {r->arena.handle, data, size};
        VkWriteDescriptorSet writes[] = {
            {.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
             .dstSet = set,
             .dstBinding = 0,
             .descriptorCount = 1,
             .descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
             .pImageInfo = &image},
            {.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET,
             .dstSet = set,
             .dstBinding = 1,
             .descriptorCount = 1,
             .descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER,
             .pBufferInfo = &buffer}};
        vkUpdateDescriptorSets(r->device, size ? 2 : 1, writes, 0, NULL);
        vkCmdBindDescriptorSets(cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, r->layout,
                                0, 1, &set, 0, NULL);
    }

    uint32_t stride = index == COLORED ? 24 : index >= ALPHA ? 16 : 32;
    vkCmdDraw(cmd, index == ROUNDED ? 6 : bytes / stride,
              index == ROUNDED ? bytes / 96 : 1, 0, 0);
    return 1;
}
