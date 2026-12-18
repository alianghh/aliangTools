using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AliangTools
{
    static class MemoImages
    {
        public static BitmapImage FromFile(string path, int width)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Decode(stream, width);
        }

        static BitmapImage Decode(Stream stream, int width)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = width;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public static List<BitmapSource> ForPaste(IDataObject data)
        {
            var images = new List<BitmapSource>();
            var bitmap = ClipboardImage(data);
            if (bitmap != null) images.Add(bitmap);
            else if (data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null)
                    foreach (string path in files)
                        switch (Path.GetExtension(path).ToLowerInvariant())
                        {
                            case ".png": case ".jpg": case ".jpeg": case ".bmp": case ".gif": case ".tif": case ".tiff":
                                images.Add(FromFile(path, 0));
                                break;
                        }
            }
            return images;
        }

        static BitmapSource ClipboardImage(IDataObject data)
        {
            // 浏览器和截图工具常给 PNG；优先保留其透明通道。
            if (data.GetDataPresent("PNG", false))
            {
                var stream = data.GetData("PNG", false) as Stream;
                if (stream != null && stream.CanSeek)
                {
                    stream.Position = 0;
                    try { return Decode(stream, 0); } catch (NotSupportedException) { }
                }
            }
            var bitmap = data.GetData(DataFormats.Bitmap) as BitmapSource;
            if (bitmap == null || (bitmap.Format != PixelFormats.Bgra32 && bitmap.Format != PixelFormats.Pbgra32)) return bitmap;
            // 很多 GDI 截图的第 4 个字节全部为零，WPF 却把它当作有效透明度。
            int stride = checked(bitmap.PixelWidth * 4);
            byte[] pixels = new byte[checked(stride * bitmap.PixelHeight)];
            bitmap.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return bitmap;
            var opaque = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DpiX, bitmap.DpiY,
                PixelFormats.Bgr32, null, pixels, stride);
            opaque.Freeze();
            return opaque;
        }
    }
}
