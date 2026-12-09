using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

public class Comp
{
    public static string ShotDir = @"C:\Program Files (x86)\Steam\userdata\1149924396\760\remote\892970\screenshots";
    public Bitmap B;
    public Graphics G;
    // Shifts everything drawn after the background, to center the layout.
    public float DX;
    FontFamily fam;

    public static Image Shot(string n)
    {
        string p = File.Exists(n) ? n : Path.Combine(ShotDir, n + "_1.jpg");
        return Image.FromFile(p);
    }

    public Comp(int w, int h, string bgShot, Rectangle bgRect, int darken)
    {
        B = new Bitmap(w, h);
        G = Graphics.FromImage(B);
        G.SmoothingMode = SmoothingMode.AntiAlias;
        G.InterpolationMode = InterpolationMode.HighQualityBicubic;
        G.PixelOffsetMode = PixelOffsetMode.HighQuality;
        G.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        fam = new FontFamily("Averia Serif Libre");
        using (Image src = Shot(bgShot))
        {
            // blur: shrink a lot, then scale back up smoothly
            int sw = Math.Max(8, bgRect.Width / 28), sh = Math.Max(4, bgRect.Height / 28);
            using (Bitmap small = new Bitmap(sw, sh))
            using (Graphics sg = Graphics.FromImage(small))
            {
                sg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                sg.DrawImage(src, new Rectangle(0, 0, sw, sh), bgRect, GraphicsUnit.Pixel);
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    G.DrawImage(small, new Rectangle(0, 0, w, h), 0, 0, sw, sh, GraphicsUnit.Pixel, ia);
                }
            }
        }
        using (SolidBrush b = new SolidBrush(Color.FromArgb(darken, 8, 10, 14)))
            G.FillRectangle(b, 0, 0, w, h);
    }

    static GraphicsPath Round(RectangleF r, float rad)
    {
        GraphicsPath p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // Draws a screenshot crop scaled into dst, with rounded corners and a soft shadow.
    public void Panel(string shot, Rectangle src, RectangleF dst)
    {
        dst.X += DX;
        for (int i = 6; i >= 1; i--)
        {
            RectangleF s = new RectangleF(dst.X - i * 2 + 6, dst.Y - i * 2 + 10, dst.Width + i * 4, dst.Height + i * 4);
            using (GraphicsPath sp = Round(s, 22 + i * 2))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(14, 0, 0, 0)))
                G.FillPath(sb, sp);
        }
        using (Image img = Shot(shot))
        using (GraphicsPath p = Round(dst, 18))
        {
            GraphicsState st = G.Save();
            G.SetClip(p);
            G.DrawImage(img, dst, src, GraphicsUnit.Pixel);
            G.Restore(st);
            using (Pen pen = new Pen(Color.FromArgb(70, 255, 255, 255), 2f))
                G.DrawPath(pen, p);
        }
    }

    public void Picture(string file, RectangleF dst)
    {
        dst.X += DX;
        using (Image img = Image.FromFile(file))
            G.DrawImage(img, dst);
    }

    // align: 0 left, 1 center, 2 right
    public SizeF Text(string s, float x, float y, float size, int align, Color c, bool bold)
    {
        using (Font f = new Font(fam, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
        {
            SizeF sz = G.MeasureString(s, f, 4000, StringFormat.GenericTypographic);
            x += DX;
            float px = align == 0 ? x : align == 1 ? x - sz.Width / 2 : x - sz.Width;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddString(s, fam, (int)(bold ? FontStyle.Bold : FontStyle.Regular), size, new PointF(px, y), StringFormat.GenericTypographic);
                using (Pen sp = new Pen(Color.FromArgb(150, 0, 0, 0), size / 7f) { LineJoin = LineJoin.Round })
                    G.DrawPath(sp, gp);
                using (SolidBrush b = new SolidBrush(c))
                    G.FillPath(b, gp);
            }
            return sz;
        }
    }

    public void Line(float x1, float y1, float x2, float y2)
    {
        x1 += DX; x2 += DX;
        using (Pen sh = new Pen(Color.FromArgb(120, 0, 0, 0), 6f))
            G.DrawLine(sh, x1, y1, x2, y2);
        using (Pen p = new Pen(Color.FromArgb(235, 255, 255, 255), 3f))
            G.DrawLine(p, x1, y1, x2, y2);
        using (SolidBrush b = new SolidBrush(Color.White))
            G.FillEllipse(b, x2 - 7, y2 - 7, 14, 14);
        using (Pen p = new Pen(Color.FromArgb(160, 0, 0, 0), 2f))
            G.DrawEllipse(p, x2 - 7, y2 - 7, 14, 14);
    }

    public void Save(string path, long q)
    {
        ImageCodecInfo jpg = null;
        foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpg = c;
        EncoderParameters ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, q);
        B.Save(path, jpg, ep);
    }
}
