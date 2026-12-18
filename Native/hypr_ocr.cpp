#include "hypr_ocr.h"

#include <datareader.h>
#include <net.h>

#include <climits>
#include <cstring>
#include <memory>
#include <string>

namespace
{
    class WeightReader final : public ncnn::DataReader
    {
      public:
        WeightReader(const void *data, size_t size) : data_(static_cast<const unsigned char *>(data)), remaining_(size)
        {
        }

        size_t read(void *buffer, size_t size) const override
        {
            if (size > remaining_)
            {
                return 0;
            }

            std::memcpy(buffer, data_, size);
            data_ += size;
            remaining_ -= size;
            return size;
        }

        size_t reference(size_t, const void **) const override
        {
            // Force ncnn to copy into its own aligned storage instead of retaining a managed pointer.
            return 0;
        }

      private:
        mutable const unsigned char *data_;
        mutable size_t remaining_;
    };
} // namespace

int hypr_ocr_create(const char *param, size_t param_size, const void *weights, size_t weights_size, int threads,
                    void **model)
{
    if (!model)
    {
        return -1;
    }

    *model = nullptr;
    if (!param || !param_size || !weights || !weights_size || threads <= 0)
    {
        return -1;
    }

    try
    {
        auto net = std::make_unique<ncnn::Net>();
        net->opt.num_threads = threads;
        net->opt.use_packing_layout = false;
        net->opt.use_fp16_packed = false;
        net->opt.use_fp16_storage = false;
        net->opt.use_fp16_arithmetic = false;
        net->opt.use_bf16_storage = false;

        const std::string text(param, param_size);
        if (net->load_param_mem(text.c_str()) != 0)
        {
            return -2;
        }

        const WeightReader reader(weights, weights_size);
        if (net->load_model(reader) != 0)
        {
            return -3;
        }

        *model = net.release();
        return 0;
    }
    catch (...)
    {
        return -6;
    }
}

void hypr_ocr_destroy(void *model)
{
    delete static_cast<ncnn::Net *>(model);
}

int hypr_ocr_run(void *model, const float *pixels, size_t pixel_count, int width, int height, int detector,
                 float **output, int *output_width, int *output_height)
{
    if (!output || !output_width || !output_height)
    {
        return -1;
    }

    *output = nullptr;
    *output_width = 0;
    *output_height = 0;
    if (!model || !pixels || width <= 0 || height <= 0 || width > INT_MAX / 3 / height)
    {
        return -1;
    }

    const size_t plane_size = static_cast<size_t>(width) * height;
    if (pixel_count != 3 * plane_size)
    {
        return -1;
    }

    try
    {
        ncnn::Mat input(width, height, 3);
        if (input.empty())
        {
            return -6;
        }

        for (int c = 0; c < 3; ++c)
        {
            float *channel = input.channel(c);
            std::memcpy(channel, pixels + c * plane_size, plane_size * sizeof(float));
        }

        auto extractor = static_cast<ncnn::Net *>(model)->create_extractor();
        ncnn::Mat result;
        if (extractor.input("in0", input) != 0 || extractor.extract("out0", result) != 0)
        {
            return -4;
        }

        if (result.empty() || result.elempack != 1 || result.elemsize != sizeof(float) ||
            (result.dims != 2 && !(detector && result.dims == 3 && result.c == 1)) || result.w <= 0 || result.h <= 0 ||
            result.w > INT_MAX / result.h)
        {
            return -5;
        }

        const size_t count = static_cast<size_t>(result.w) * result.h;
        std::unique_ptr<float[]> copy(new float[count]);
        std::memcpy(copy.get(), result.data, count * sizeof(float));
        *output_width = result.w;
        *output_height = result.h;
        *output = copy.release();
        return 0;
    }
    catch (...)
    {
        return -6;
    }
}

void hypr_ocr_free_output(float *output)
{
    delete[] output;
}
