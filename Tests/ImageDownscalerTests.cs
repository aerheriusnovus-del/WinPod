using AirToss;
using Xunit;

namespace AirToss.Tests;

public sealed class ImageDownscalerTests
{
    [Fact]
    public void PreservesFlatColorAndDimensions()
    {
        const int srcW = 128, srcH = 128, dstW = 32, dstH = 32;
        var src = new byte[srcW * srcH * 4];
        for (int i = 0; i < src.Length; i += 4)
        {
            src[i] = 180;
            src[i + 1] = 200;
            src[i + 2] = 220;
            src[i + 3] = 255;
        }

        var dst = ImageDownscaler.DownscaleBgraPremultiplied(src, srcW, srcH, dstW, dstH);
        Assert.Equal(dstW * dstH * 4, dst.Length);
        for (int i = 0; i < dst.Length; i += 4)
        {
            Assert.Equal(180, dst[i]);
            Assert.Equal(200, dst[i + 1]);
            Assert.Equal(220, dst[i + 2]);
            Assert.Equal(255, dst[i + 3]);
        }
    }

    [Fact]
    public void SuppressesDarkHaloOnTransparentEdges()
    {
        // Left half fully transparent (0,0,0,0), right half opaque white (255,255,255,255).
        const int srcW = 64, srcH = 8, dstW = 16, dstH = 8;
        var src = new byte[srcW * srcH * 4];
        for (int y = 0; y < srcH; y++)
        {
            for (int x = srcW / 2; x < srcW; x++)
            {
                int idx = (y * srcW + x) * 4;
                src[idx] = 255;
                src[idx + 1] = 255;
                src[idx + 2] = 255;
                src[idx + 3] = 255;
            }
        }

        var dst = ImageDownscaler.DownscaleBgraPremultiplied(src, srcW, srcH, dstW, dstH);
        for (int i = 0; i < dst.Length; i += 4)
        {
            // In premultiplied space, every channel of a white/transparent blend must equal alpha.
            byte a = dst[i + 3];
            Assert.Equal(a, dst[i]);
            Assert.Equal(a, dst[i + 1]);
            Assert.Equal(a, dst[i + 2]);
        }
    }

    [Fact]
    public void SuppressesHighFrequencyWeaveMoireAtSmallSize()
    {
        // Synthetic 496x496 diagonal mesh mimicking HomePod mini fabric weave.
        const int srcSize = 496, dstSize = 64;
        var src = new byte[srcSize * srcSize * 4];
        for (int y = 0; y < srcSize; y++)
        {
            for (int x = 0; x < srcSize; x++)
            {
                int d1 = (x + y) % 8;
                int d2 = (x - y + srcSize * 8) % 8;
                byte lum = (byte)((d1 < 2 || d2 < 2) ? 140 : 230);
                int idx = (y * srcSize + x) * 4;
                src[idx] = lum;
                src[idx + 1] = lum;
                src[idx + 2] = lum;
                src[idx + 3] = 255;
            }
        }

        var dst = ImageDownscaler.DownscaleBgraPremultiplied(src, srcSize, srcSize, dstSize, dstSize);
        int min = 255, max = 0;
        for (int y = 8; y < dstSize - 8; y++)
        {
            for (int x = 8; x < dstSize - 8; x++)
            {
                byte v = dst[(y * dstSize + x) * 4];
                if (v < min) min = v;
                if (v > max) max = v;
            }
        }

        // Source swings by 90 levels; anti-aliased 64px output should converge tightly around mean (~191).
        Assert.True(max - min <= 12, $"Expected low moiré ripple, got min={min}, max={max}");
    }
}
