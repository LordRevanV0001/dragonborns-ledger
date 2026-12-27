using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DragonbornsLedger.Render;

public sealed record ContactSheetTile(
    int Index,
    byte[]? JpegBytes,
    string Name,
    string EditorId,
    string Category,
    string Plugin,
    string ModelPath,
    string? BadgeText,
    string? StatusNote,
    bool Failed,
    string? PlaceholderMessage = null,
    bool IsPlaceholder = false);

public static class ContactSheetComposer
{
    public static void SavePng(
        string outputPath,
        string headerTitle,
        string headerSubtitle,
        IReadOnlyList<ContactSheetTile> tiles,
        int columns = 6)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                ComposeAndSaveSta(outputPath, headerTitle, headerSubtitle, tiles, columns);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
        {
            throw new InvalidOperationException($"Failed to compose contact sheet: {error.Message}", error);
        }
    }

    private static void ComposeAndSaveSta(
        string outputPath,
        string headerTitle,
        string headerSubtitle,
        IReadOnlyList<ContactSheetTile> tiles,
        int columns)
    {
        columns = Math.Max(1, columns);
        var rows = Math.Max(1, (tiles.Count + columns - 1) / columns);

        const int margin = 20;
        const int gap = 14;
        const int headerH = 74;
        const int topBarH = 30;
        const int tileW = 420;
        const int imgPad = 8;
        const int imgW = tileW - imgPad * 2;
        const int imgH = 382;
        const int stageOffsetY = topBarH + 4;
        const int footerY = stageOffsetY + imgH + 8;
        const int tileH = footerY + 130;

        var totalW = margin * 2 + columns * tileW + (columns - 1) * gap;
        var totalH = margin * 2 + headerH + rows * tileH + (rows - 1) * gap;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x19));
            var tileBrush = new SolidColorBrush(Color.FromRgb(0x1d, 0x1f, 0x20));
            var stageBrush = new SolidColorBrush(Color.FromRgb(0x2f, 0x33, 0x35));
            var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(0x3a, 0x3f, 0x42)), 1.0);
            var placeholderBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(0x6c, 0x62, 0x48)), 1.5);
            var failBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(0xc9, 0x4f, 0x4f)), 2.0);
            var topBarBg = new SolidColorBrush(Color.FromRgb(0x18, 0x1b, 0x1d));
            var badgeBg = new SolidColorBrush(Color.FromArgb(0xEC, 0x23, 0x27, 0x2a));

            var titleColor = new SolidColorBrush(Color.FromRgb(0xec, 0xef, 0xf1));
            var accentColor = new SolidColorBrush(Color.FromRgb(0x8f, 0xb3, 0xc4));
            var subColor = new SolidColorBrush(Color.FromRgb(0xc4, 0xca, 0xce));
            var dimColor = new SolidColorBrush(Color.FromRgb(0x98, 0xa0, 0xa5));
            var warnColor = new SolidColorBrush(Color.FromRgb(0xe0, 0xb8, 0x6c));
            var errColor = new SolidColorBrush(Color.FromRgb(0xe5, 0x73, 0x73));

            var font = new FontFamily("Segoe UI");
            var tfRegular = new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var tfSemi = new Typeface(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var tfBold = new Typeface(font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            FormattedText MakeText(string text, Typeface tf, double size, Brush brush, double maxWidth, int maxLines = 1)
            {
                var ft = new FormattedText(
                    text,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    tf,
                    size,
                    brush,
                    1.0)
                {
                    MaxTextWidth = Math.Max(10, maxWidth),
                    MaxLineCount = maxLines,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                return ft;
            }

            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, totalW, totalH));

            // Header
            dc.DrawText(MakeText(headerTitle, tfBold, 26, titleColor, totalW - margin * 2, 1), new Point(margin, margin));
            dc.DrawText(MakeText(headerSubtitle, tfRegular, 14, subColor, totalW - margin * 2, 1), new Point(margin, margin + 36));
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x4a, 0x52, 0x56)), 1.0),
                new Point(margin, margin + headerH - 12),
                new Point(totalW - margin, margin + headerH - 12));

            for (var i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i];
                var col = i % columns;
                var row = i / columns;
                var x = margin + col * (tileW + gap);
                var y = margin + headerH + row * (tileH + gap);

                var tileRect = new Rect(x, y, tileW, tileH);
                var tilePen = tile.IsPlaceholder
                    ? placeholderBorderPen
                    : (tile.Failed ? failBorderPen : borderPen);
                dc.DrawRoundedRectangle(tileBrush, tilePen, tileRect, 3, 3);

                // Dedicated badge strip above the image stage so badges never cover the weapon.
                var barRect = new Rect(x + 1, y + 1, tileW - 2, topBarH);
                dc.DrawRectangle(topBarBg, null, barRect);

                var idxFt = MakeText($"#{tile.Index:00}", tfBold, 12, titleColor, 50, 1);
                dc.DrawRoundedRectangle(badgeBg, null, new Rect(x + imgPad, y + 5, idxFt.Width + 12, topBarH - 8), 2, 2);
                dc.DrawText(idxFt, new Point(x + imgPad + 6, y + 8));

                if (!string.IsNullOrWhiteSpace(tile.BadgeText))
                {
                    var badgeFt = MakeText(tile.BadgeText, tfSemi, 11, accentColor, tileW - 86, 1);
                    var bw = Math.Min(badgeFt.Width + 12, tileW - 76);
                    var bx = x + tileW - imgPad - bw;
                    dc.DrawRoundedRectangle(badgeBg, null, new Rect(bx, y + 5, bw, topBarH - 8), 2, 2);
                    dc.DrawText(badgeFt, new Point(bx + 6, y + 8.5));
                }

                var stageRect = new Rect(x + imgPad, y + stageOffsetY, imgW, imgH);
                dc.DrawRectangle(stageBrush, null, stageRect);

                if (tile.JpegBytes is { Length: > 0 } jpg)
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        using var ms = new MemoryStream(jpg, writable: false);
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();

                        var aspect = (double)bmp.PixelWidth / Math.Max(1, bmp.PixelHeight);
                        double drawW = imgW;
                        double drawH = drawW / aspect;
                        if (drawH > imgH)
                        {
                            drawH = imgH;
                            drawW = drawH * aspect;
                        }
                        var dx = stageRect.X + (imgW - drawW) * 0.5;
                        var dy = stageRect.Y + (imgH - drawH) * 0.5;
                        dc.DrawImage(bmp, new Rect(dx, dy, drawW, drawH));
                    }
                    catch
                    {
                        dc.DrawText(MakeText("Image decode failed", tfSemi, 14, errColor, imgW - 20, 2), new Point(stageRect.X + 10, stageRect.Y + imgH * 0.45));
                    }
                }
                else
                {
                    var msg = !string.IsNullOrWhiteSpace(tile.PlaceholderMessage)
                        ? tile.PlaceholderMessage
                        : (!string.IsNullOrWhiteSpace(tile.StatusNote) ? tile.StatusNote : "Failed to render");
                    var msgBrush = tile.IsPlaceholder ? subColor : errColor;
                    var msgFt = MakeText(msg, tfSemi, 15, msgBrush, imgW - 40, 2);
                    msgFt.TextAlignment = TextAlignment.Center;
                    dc.DrawText(msgFt, new Point(stageRect.X + 20, stageRect.Y + (imgH - msgFt.Height) * 0.5));
                }

                // Footer text lines: Name, Editor ID, Category | Plugin, Model Path, optional status note.
                var tx = x + 10;
                var tw = tileW - 20;
                double ty = y + footerY;

                var nameFt = MakeText(tile.Name, tfSemi, 14.5, titleColor, tw, 2);
                dc.DrawText(nameFt, new Point(tx, ty));
                ty += Math.Max(20, nameFt.Height + 2);

                var edidFt = MakeText(tile.EditorId, tfRegular, 12, accentColor, tw, 1);
                dc.DrawText(edidFt, new Point(tx, ty));
                ty += edidFt.Height + 2;

                var metaFt = MakeText($"{tile.Category}  |  {tile.Plugin}", tfRegular, 11.5, subColor, tw, 1);
                dc.DrawText(metaFt, new Point(tx, ty));
                ty += metaFt.Height + 2;

                var modelFt = MakeText(tile.ModelPath, tfRegular, 10.5, dimColor, tw, 2);
                dc.DrawText(modelFt, new Point(tx, ty));
                ty += modelFt.Height + 2;

                if (!string.IsNullOrWhiteSpace(tile.StatusNote))
                {
                    var noteBrush = tile.Failed ? errColor : warnColor;
                    var noteFt = MakeText(tile.StatusNote, tfRegular, 10.5, noteBrush, tw, 1);
                    dc.DrawText(noteFt, new Point(tx, Math.Min(ty, y + tileH - 18)));
                }
            }
        }

        var rtb = new RenderTargetBitmap(totalW, totalH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
    }
}
