using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Visit.Core;

namespace Visit.Desktop;

/// <summary>Логотип хранится обычным 8-битным PNG: 16-битные, CMYK и чересстрочные картинки принимают не все форматы документов.</summary>
internal static class LogoImage
{
    private const int MaxSide = 1200;

    public static byte[] Normalize(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data);
            BitmapSource image = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            double k = Math.Min(1, (double)MaxSide / Math.Max(image.PixelWidth, image.PixelHeight));
            if (k < 1) image = new TransformedBitmap(image, new ScaleTransform(k, k));
            image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            // Пиксели копируются отдельно, поэтому описание и метаданные исходного файла в документы не попадают.
            int stride = image.PixelWidth * 4;
            byte[] pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            var png = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride)));
            using var output = new MemoryStream();
            png.Save(output);
            return output.ToArray();
        }
        catch (Exception x) when (x is NotSupportedException or FileFormatException or ArgumentException or OverflowException or InvalidOperationException or IOException or System.Runtime.InteropServices.COMException)
        {
            throw new DomainException(Tr.T("Картинку не удалось прочитать. Сохраните логотип в PNG или JPEG и повторите."));
        }
    }
}
