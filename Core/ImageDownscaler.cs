namespace AirToss;

/// <summary>
/// Separable premultiplied BGRA8 low-pass downscaler that suppresses high-frequency
/// mesh moiré while keeping alpha edges free of dark halos.
/// </summary>
public static class ImageDownscaler
{
    public static byte[] DownscaleBgraPremultiplied(ReadOnlySpan<byte> src, int srcWidth, int srcHeight, int dstWidth, int dstHeight)
    {
        if (srcWidth <= 0 || srcHeight <= 0) throw new ArgumentOutOfRangeException(nameof(srcWidth), "Source dimensions must be positive.");
        if (dstWidth <= 0 || dstHeight <= 0) throw new ArgumentOutOfRangeException(nameof(dstWidth), "Destination dimensions must be positive.");
        int expectedLength = checked(srcWidth * srcHeight * 4);
        if (src.Length < expectedLength) throw new ArgumentException("Source buffer is smaller than expected BGRA8 frame.", nameof(src));

        if (srcWidth == dstWidth && srcHeight == dstHeight)
        {
            return src[..expectedLength].ToArray();
        }

        // Intermediate float buffer in premultiplied BGRA order after horizontal pass.
        var horiz = new float[checked(dstWidth * srcHeight * 4)];
        float scaleX = (float)srcWidth / dstWidth;
        float radiusX = Math.Max(1.0f, 1.25f * scaleX);
        var xKernel = BuildAxisWeights(srcWidth, dstWidth, scaleX, radiusX);

        for (int y = 0; y < srcHeight; y++)
        {
            int srcRow = y * srcWidth * 4;
            int dstRow = y * dstWidth * 4;
            for (int dx = 0; dx < dstWidth; dx++)
            {
                var (start, count, weightOffset) = xKernel.Ranges[dx];
                float b = 0, g = 0, r = 0, a = 0;
                for (int k = 0; k < count; k++)
                {
                    float w = xKernel.Weights[weightOffset + k];
                    int s = srcRow + (start + k) * 4;
                    b += src[s] * w;
                    g += src[s + 1] * w;
                    r += src[s + 2] * w;
                    a += src[s + 3] * w;
                }
                int d = dstRow + dx * 4;
                horiz[d] = b;
                horiz[d + 1] = g;
                horiz[d + 2] = r;
                horiz[d + 3] = a;
            }
        }

        var output = new byte[checked(dstWidth * dstHeight * 4)];
        float scaleY = (float)srcHeight / dstHeight;
        float radiusY = Math.Max(1.0f, 1.25f * scaleY);
        var yKernel = BuildAxisWeights(srcHeight, dstHeight, scaleY, radiusY);

        for (int dy = 0; dy < dstHeight; dy++)
        {
            var (start, count, weightOffset) = yKernel.Ranges[dy];
            int dstRow = dy * dstWidth * 4;
            for (int dx = 0; dx < dstWidth; dx++)
            {
                float b = 0, g = 0, r = 0, a = 0;
                for (int k = 0; k < count; k++)
                {
                    float w = yKernel.Weights[weightOffset + k];
                    int h = ((start + k) * dstWidth + dx) * 4;
                    b += horiz[h] * w;
                    g += horiz[h + 1] * w;
                    r += horiz[h + 2] * w;
                    a += horiz[h + 3] * w;
                }
                int d = dstRow + dx * 4;
                output[d] = ClampToByte(b);
                output[d + 1] = ClampToByte(g);
                output[d + 2] = ClampToByte(r);
                output[d + 3] = ClampToByte(a);
            }
        }

        return output;
    }

    static byte ClampToByte(float value)
    {
        if (value <= 0f) return 0;
        if (value >= 255f) return 255;
        return (byte)(value + 0.5f);
    }

    readonly record struct AxisKernel((int Start, int Count, int WeightOffset)[] Ranges, float[] Weights);

    static AxisKernel BuildAxisWeights(int srcLen, int dstLen, float scale, float radius)
    {
        var ranges = new (int Start, int Count, int WeightOffset)[dstLen];
        var weights = new List<float>(dstLen * (int)Math.Ceiling(radius * 2f + 2f));
        float invRadius = 1.0f / radius;

        for (int dst = 0; dst < dstLen; dst++)
        {
            float center = (dst + 0.5f) * scale - 0.5f;
            int start = Math.Max(0, (int)Math.Ceiling(center - radius));
            int end = Math.Min(srcLen - 1, (int)Math.Floor(center + radius));
            if (end < start)
            {
                int nearest = Math.Clamp((int)Math.Round(center), 0, srcLen - 1);
                start = nearest;
                end = nearest;
            }

            int offset = weights.Count;
            float sum = 0f;
            for (int src = start; src <= end; src++)
            {
                float dist = Math.Abs(src - center);
                float w = Math.Max(0f, 1.0f - dist * invRadius);
                weights.Add(w);
                sum += w;
            }

            int count = end - start + 1;
            if (sum > 0f)
            {
                float invSum = 1.0f / sum;
                for (int k = 0; k < count; k++)
                {
                    weights[offset + k] *= invSum;
                }
            }
            else
            {
                weights[offset] = 1.0f;
            }

            ranges[dst] = (start, count, offset);
        }

        return new AxisKernel(ranges, [.. weights]);
    }
}
