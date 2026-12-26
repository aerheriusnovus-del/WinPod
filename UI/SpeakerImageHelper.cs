using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace AirToss.UI;

internal static class SpeakerImageHelper
{
    sealed record DecodedImage(byte[] Pixels, int Width, int Height);

    static readonly Dictionary<string, DecodedImage> DecodedCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<(string Path, int Size), SoftwareBitmapSource> SourceCache = new();
    static readonly SemaphoreSlim DecodeGate = new(1, 1);

    public static async Task<ImageSource> LoadAsync(Uri uri, double logicalSize, double rasterizationScale)
    {
        double scale = double.IsFinite(rasterizationScale) && rasterizationScale > 0 ? rasterizationScale : 1.0;
        int requestedPixels = Math.Max(48, (int)Math.Round(logicalSize * scale));

        try
        {
            string localPath = uri.LocalPath;
            if (!File.Exists(localPath))
            {
                return Fallback(uri, logicalSize);
            }

            DecodedImage decoded;
            await DecodeGate.WaitAsync();
            try
            {
                if (!DecodedCache.TryGetValue(localPath, out decoded!))
                {
                    var file = await StorageFile.GetFileFromPathAsync(localPath);
                    using var stream = await file.OpenReadAsync();
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    var data = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        new BitmapTransform(),
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.DoNotColorManage);
                    decoded = new DecodedImage(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
                    DecodedCache[localPath] = decoded;
                }
            }
            finally
            {
                DecodeGate.Release();
            }

            int maxDim = Math.Max(decoded.Width, decoded.Height);
            int targetPixels = Math.Clamp(requestedPixels, 48, Math.Max(48, maxDim));
            var cacheKey = (localPath, targetPixels);
            if (SourceCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            int dstW, dstH;
            if (decoded.Width >= decoded.Height)
            {
                dstW = targetPixels;
                dstH = Math.Max(1, (int)Math.Round((double)decoded.Height * targetPixels / decoded.Width));
            }
            else
            {
                dstH = targetPixels;
                dstW = Math.Max(1, (int)Math.Round((double)decoded.Width * targetPixels / decoded.Height));
            }

            byte[] scaled = await Task.Run(() =>
                ImageDownscaler.DownscaleBgraPremultiplied(decoded.Pixels, decoded.Width, decoded.Height, dstW, dstH));

            var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, dstW, dstH, BitmapAlphaMode.Premultiplied);
            bitmap.CopyFromBuffer(scaled.AsBuffer());
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            SourceCache[cacheKey] = source;
            return source;
        }
        catch (Exception)
        {
            return Fallback(uri, logicalSize);
        }
    }

    static BitmapImage Fallback(Uri uri, double logicalSize) => new(uri)
    {
        DecodePixelType = DecodePixelType.Logical,
        DecodePixelWidth = Math.Max(48, (int)Math.Round(logicalSize))
    };
}
