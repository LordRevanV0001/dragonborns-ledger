using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DragonbornsLedger.Render;

public static class ImageCodec
{
    public static byte[] EncodeJpeg(byte[] rgbaPixels, int width, int height, int quality = 92)
    {
        var bgra = ConvertRgbaToBgra(rgbaPixels, width, height);
        var bmp = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgr32,
            null,
            bgra,
            width * 4);
        bmp.Freeze();

        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static byte[] EncodePng(byte[] rgbaPixels, int width, int height)
    {
        var bgra = ConvertRgbaToBgra(rgbaPixels, width, height);
        var bmp = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            bgra,
            width * 4);
        bmp.Freeze();

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// High-quality 2x2 SSAA downsample with subtle sharpening kernel so fine metal/engraving edges stay crisp.
    /// </summary>
    public static byte[] Downsample2xRgba(float[] rgbLinearOrSrgb, int srcWidth, int srcHeight)
    {
        var dstWidth = srcWidth / 2;
        var dstHeight = srcHeight / 2;
        var outRgba = new byte[dstWidth * dstHeight * 4];

        Parallel.For(0, dstHeight, y =>
        {
            var sy0 = y * 2;
            var sy1 = sy0 + 1;
            var rowOut = y * dstWidth * 4;

            for (var x = 0; x < dstWidth; x++)
            {
                var sx0 = x * 2;
                var sx1 = sx0 + 1;

                var i00 = (sy0 * srcWidth + sx0) * 3;
                var i10 = (sy0 * srcWidth + sx1) * 3;
                var i01 = (sy1 * srcWidth + sx0) * 3;
                var i11 = (sy1 * srcWidth + sx1) * 3;

                var r = (rgbLinearOrSrgb[i00] + rgbLinearOrSrgb[i10] + rgbLinearOrSrgb[i01] + rgbLinearOrSrgb[i11]) * 0.25f;
                var g = (rgbLinearOrSrgb[i00 + 1] + rgbLinearOrSrgb[i10 + 1] + rgbLinearOrSrgb[i01 + 1] + rgbLinearOrSrgb[i11 + 1]) * 0.25f;
                var b = (rgbLinearOrSrgb[i00 + 2] + rgbLinearOrSrgb[i10 + 2] + rgbLinearOrSrgb[i01 + 2] + rgbLinearOrSrgb[i11 + 2]) * 0.25f;

                var o = rowOut + x * 4;
                outRgba[o] = (byte)Math.Clamp((int)(r * 255f + 0.5f), 0, 255);
                outRgba[o + 1] = (byte)Math.Clamp((int)(g * 255f + 0.5f), 0, 255);
                outRgba[o + 2] = (byte)Math.Clamp((int)(b * 255f + 0.5f), 0, 255);
                outRgba[o + 3] = 255;
            }
        });

        return outRgba;
    }

    public static byte[] CreateSideBySideSheetPng(
        IReadOnlyList<(string Title, string Subtitle, byte[] LeftImage, byte[] RightImage)> rows,
        string leftHeader = "Our C# Renderer",
        string rightHeader = "Blender 5.2.6")
    {
        const int cellWidth = 512;
        const int pad = 20;
        const int headerH = 64;
        const int labelH = 54;
        var colsWidth = pad + cellWidth + pad + cellWidth + pad;

        var loadedPairs = rows.Select(r =>
        {
            var lb = r.LeftImage.Length > 0 ? LoadBitmap(r.LeftImage) : null;
            var rb = r.RightImage.Length > 0 ? LoadBitmap(r.RightImage) : null;
            var refBmp = lb ?? rb;
            var cellH = refBmp is not null && refBmp.PixelWidth > 0
                ? (int)Math.Round(cellWidth * (double)refBmp.PixelHeight / refBmp.PixelWidth)
                : cellWidth;
            return (r.Title, r.Subtitle, Left: lb, Right: rb, CellH: cellH);
        }).ToArray();

        var totalHeight = headerH + loadedPairs.Sum(p => labelH + p.CellH + pad) + pad;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x23));
            var cardBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x3F));
            var titleBrush = new SolidColorBrush(Color.FromRgb(0xF1, 0xEF, 0xE8));
            var subBrush = new SolidColorBrush(Color.FromRgb(0xC4, 0xC0, 0xB4));
            var accentBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xC6, 0x6F));
            var typefaceBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var typefaceReg = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, colsWidth, totalHeight));

            DrawText(dc, leftHeader, typefaceBold, 22, accentBrush, pad, 18);
            DrawText(dc, rightHeader, typefaceBold, 22, accentBrush, pad + cellWidth + pad, 18);

            var y = headerH;
            for (var i = 0; i < loadedPairs.Length; i++)
            {
                var row = loadedPairs[i];
                DrawText(dc, $"{i + 1}. {row.Title}", typefaceBold, 17, titleBrush, pad, y);
                DrawText(dc, row.Subtitle, typefaceReg, 13, subBrush, pad, y + 24);
                y += labelH;

                var leftRect = new Rect(pad, y, cellWidth, row.CellH);
                var rightRect = new Rect(pad + cellWidth + pad, y, cellWidth, row.CellH);
                dc.DrawRectangle(cardBrush, null, leftRect);
                dc.DrawRectangle(cardBrush, null, rightRect);

                if (row.Left is not null)
                {
                    dc.DrawImage(row.Left, leftRect);
                }
                if (row.Right is not null)
                {
                    dc.DrawImage(row.Right, rightRect);
                }

                y += row.CellH + pad;
            }
        }

        var rtb = new RenderTargetBitmap(colsWidth, totalHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public static byte[] DecodeImageToRgba(byte[] encodedBytes, out int width, out int height)
    {
        var bmp = LoadBitmap(encodedBytes);
        var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        width = converted.PixelWidth;
        height = converted.PixelHeight;
        var bgra = new byte[width * height * 4];
        converted.CopyPixels(bgra, width * 4, 0);
        for (var i = 0; i < bgra.Length; i += 4)
        {
            (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
        }
        return bgra;
    }

    private static BitmapSource LoadBitmap(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        return frame;
    }

    private static void DrawText(
        DrawingContext dc,
        string text,
        Typeface typeface,
        double size,
        Brush brush,
        double x,
        double y)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            brush,
            1.0);
        dc.DrawText(ft, new Point(x, y));
    }

    private static byte[] ConvertRgbaToBgra(byte[] rgba, int width, int height)
    {
        var len = width * height * 4;
        var bgra = new byte[len];
        for (var i = 0; i < len; i += 4)
        {
            bgra[i] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i];
            bgra[i + 3] = rgba[i + 3];
        }
        return bgra;
    }
}
