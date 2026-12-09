using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Before and after in one picture, split down the middle: the left half from the first shot, the
// right half from the second. Where the split hides the difference, one spot is boxed and shown
// enlarged twice, from each shot, on its own side.
public static class Pair
{
    const string Dir = @"C:\Users\kajet\WireMods\WiresShadows\images\new\";
    const int W = 2560, H = 1072;
    const float S = (float)W / 3440;

    static GraphicsPath Text(string text, float x, float y, bool right)
    {
        var p = new GraphicsPath();
        using (var fam = new FontFamily("Averia Serif Libre"))
            p.AddString(text, fam, (int)FontStyle.Bold, 92, new PointF(0, 0), StringFormat.GenericTypographic);
        RectangleF r = p.GetBounds();
        using (var m = new Matrix()) { m.Translate(right ? x - r.Right : x - r.X, y); p.Transform(m); }
        return p;
    }

    static void Label(Graphics g, string text, float x, float y, bool right)
    {
        using (GraphicsPath p = Text(text, x, y, right))
        {
            using (var edge = new Pen(Color.FromArgb(200, 20, 24, 32), 10) { LineJoin = LineJoin.Round }) g.DrawPath(edge, p);
            g.FillPath(Brushes.White, p);
        }
    }

    // split: where the first shot ends and the second begins, in shot pixels (of 3440).
    public static void Make(string before, string after, string labelA, string labelB, int split, string outPath)
    {
        using (var b = new Bitmap(W, H))
        using (Graphics g = Graphics.FromImage(b))
        using (Image a = Image.FromFile(Dir + before + ".jpg"))
        using (Image m = Image.FromFile(Dir + after + ".jpg"))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float cut = split * S;
            g.DrawImage(a, new RectangleF(0, 0, cut, H), new Rectangle(0, 0, split, 1440), GraphicsUnit.Pixel);
            g.DrawImage(m, new RectangleF(cut, 0, W - cut, H), new Rectangle(split, 0, 3440 - split, 1440), GraphicsUnit.Pixel);
            using (var pen = new Pen(Color.FromArgb(235, 240, 240, 240), 4)) g.DrawLine(pen, cut, 0, cut, H);
            Label(g, labelA, 60, 40, false);
            Label(g, labelB, W - 60, 40, true);
            var enc = Array.Find(ImageCodecInfo.GetImageEncoders(), e => e.MimeType == "image/jpeg");
            var ps = new EncoderParameters(1); ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            b.Save(outPath, enc, ps);
        }
    }

    // Close-ups instead of a split: each spot a row, the first shot on the left, the second on the right.
    public static void Grid(string before, string after, string labelA, string labelB, Rectangle[] spots, string outPath)
    {
        const int TW = 960, TH = 720;
        int w = TW * 2, h = TH * spots.Length;
        using (var b = new Bitmap(w, h))
        using (Graphics g = Graphics.FromImage(b))
        using (Image a = Image.FromFile(Dir + before + ".jpg"))
        using (Image m = Image.FromFile(Dir + after + ".jpg"))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            for (int i = 0; i < spots.Length; i++)
            {
                g.DrawImage(a, new Rectangle(0, i * TH, TW, TH), spots[i], GraphicsUnit.Pixel);
                g.DrawImage(m, new Rectangle(TW, i * TH, TW, TH), spots[i], GraphicsUnit.Pixel);
            }
            using (var pen = new Pen(Color.FromArgb(235, 240, 240, 240), 4))
            {
                g.DrawLine(pen, TW, 0, TW, h);
                for (int i = 1; i < spots.Length; i++) g.DrawLine(pen, 0, i * TH, w, i * TH);
            }
            Label(g, labelA, 50, 36, false);
            Label(g, labelB, w - 50, 36, true);
            var enc = Array.Find(ImageCodecInfo.GetImageEncoders(), e => e.MimeType == "image/jpeg");
            var ps = new EncoderParameters(1); ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
            b.Save(outPath, enc, ps);
        }
    }
}
