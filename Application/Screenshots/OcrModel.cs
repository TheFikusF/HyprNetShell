using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HyprNetShell.Application.Screenshots;

internal sealed partial class OcrModel : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string HYPR_OCR_LIBRARY = "hypr_ocr";

    private OcrModel() : base(ownsHandle: true) { }

    internal static unsafe OcrModel Load(byte[] parameters, byte[] weights)
    {
        var model = new OcrModel();
        fixed (byte* parameterData = parameters, weightData = weights)
        {
            int status = hypr_ocr_create(parameterData, (nuint)parameters.Length, weightData, (nuint)weights.Length,
                Math.Min(4, Environment.ProcessorCount), out nint handle);
            model.SetHandle(handle);
            if (status != 0 || model.IsInvalid)
            {
                model.Dispose();
                throw new InvalidDataException($"ncnn model load failed (status {status}).");
            }
        }

        return model;
    }

    internal unsafe float[] Run(float[] pixels, int width, int height, bool detector, out int outputWidth, out int outputHeight)
    {
        nint output = 0;
        try
        {
            fixed (float* input = pixels)
            {
                int status = hypr_ocr_run(this, input, (nuint)pixels.Length, width, height, detector ? 1 : 0,
                    out output, out outputWidth, out outputHeight);
                if (status != 0 || output == 0)
                {
                    throw new InvalidDataException($"ncnn inference failed (status {status}).");
                }
            }

            var values = new float[checked(outputWidth * outputHeight)];
            Marshal.Copy(output, values, 0, values.Length);
            return values;
        }
        finally
        {
            if (output != 0)
            {
                hypr_ocr_free_output(output);
            }
        }
    }

    protected override bool ReleaseHandle()
    {
        hypr_ocr_destroy(handle);
        return true;
    }

    [LibraryImport(HYPR_OCR_LIBRARY)]
    private static unsafe partial int hypr_ocr_create(byte* parameters, nuint parameterSize, byte* weights,
        nuint weightSize, int threads, out nint model);

    [LibraryImport(HYPR_OCR_LIBRARY)]
    private static partial void hypr_ocr_destroy(nint model);

    [LibraryImport(HYPR_OCR_LIBRARY)]
    private static unsafe partial int hypr_ocr_run(OcrModel model, float* pixels, nuint pixelCount, int width,
        int height, int detector, out nint output, out int outputWidth, out int outputHeight);

    [LibraryImport(HYPR_OCR_LIBRARY)]
    private static partial void hypr_ocr_free_output(nint output);
}
