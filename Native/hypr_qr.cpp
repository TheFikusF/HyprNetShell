#include "hypr_qr.h"

#include <ZXing/ReadBarcode.h>
#include <climits>
#include <cstring>

namespace
{
constexpr int MAX_PAYLOAD = 8896;
constexpr uint32_t UTF8_ECI = 26;

uint32_t payload_eci(const ZXing::Barcode &code)
{
    if (!code.hasECI())
    {
        return 0;
    }

    // ZXing's ECI stream starts with a three-byte symbology identifier and
    // escapes literal backslashes by doubling them. Check every encoding block.
    const auto eci_bytes = code.bytesECI();
    const auto stream = eci_bytes.asString();
    for (size_t i = 3; i < stream.size(); ++i)
    {
        if (stream[i] != '\\')
        {
            continue;
        }

        if (i + 1 < stream.size() && stream[i + 1] == '\\')
        {
            ++i;
        }
        else if (stream.substr(i + 1, 6) == "000026")
        {
            i += 6;
        }
        else
        {
            return UINT32_MAX;
        }
    }

    return UTF8_ECI;
}
} // namespace

void *hypr_qr_scan(const uint8_t *pixels, int width, int height)
{
    if (!pixels || width <= 0 || height <= 0 || width > INT_MAX / height)
    {
        return nullptr;
    }

    try
    {
        const ZXing::ImageView image(pixels, width, height, ZXing::ImageFormat::Lum);
        const auto options = ZXing::ReaderOptions()
                                 .setFormats(ZXing::BarcodeFormat::QRCode)
                                 .setMaxNumberOfSymbols(0)
                                 .setReturnErrors(true);
        return new ZXing::Barcodes(ZXing::ReadBarcodes(image, options));
    }
    catch (...)
    {
        return nullptr;
    }
}

void hypr_qr_destroy(void *scanner)
{
    delete static_cast<ZXing::Barcodes *>(scanner);
}

int hypr_qr_count(void *scanner)
{
    return scanner ? static_cast<int>(static_cast<ZXing::Barcodes *>(scanner)->size()) : 0;
}

int hypr_qr_decode(void *scanner, int index, uint8_t *output, int capacity, uint32_t *eci, int *data_type)
{
    if (!output || !eci || !data_type || capacity < MAX_PAYLOAD || index < 0 || index >= hypr_qr_count(scanner))
    {
        return -1;
    }

    const auto &code = (*static_cast<ZXing::Barcodes *>(scanner))[index];
    if (!code.isValid() || code.bytes().empty())
    {
        return 0;
    }

    const auto &bytes = code.bytes();
    if (bytes.size() > static_cast<size_t>(capacity))
    {
        return -1;
    }

    try
    {
        *eci = payload_eci(code);
        *data_type = 0;
        std::memcpy(output, bytes.data(), bytes.size());
        return static_cast<int>(bytes.size());
    }
    catch (...)
    {
        return -1;
    }
}
