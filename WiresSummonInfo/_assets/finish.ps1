# shell.png (the skull with its magenta rim, from Skull.cs) on panel.png, with a bloom from Valheim's
# own settings (posteffect_presets/ingame: intensity 0.3, threshold 0.7, soft knee 0.7).
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging;
public static class Icon {
  static double Lin(int v) { return Math.Pow(v / 255.0, 2.2); }
  static int Gam(double v) { return (int)Math.Round(255 * Math.Pow(Math.Max(0, Math.Min(1, v)), 1 / 2.2)); }
  static double[] Blur(double[] a, double sigma) {
    int w = 256, r = (int)Math.Ceiling(sigma * 3); var k = new double[2*r+1]; double s = 0;
    for (int i = -r; i <= r; i++) s += k[i+r] = Math.Exp(-i*i / (2*sigma*sigma));
    var t = new double[w*w]; var o = new double[w*w];
    for (int y = 0; y < w; y++) for (int x = 0; x < w; x++) for (int i = -r; i <= r; i++) t[y*w+x] += k[i+r]/s * a[y*w + Math.Max(0, Math.Min(w-1, x+i))];
    for (int y = 0; y < w; y++) for (int x = 0; x < w; x++) for (int i = -r; i <= r; i++) o[y*w+x] += k[i+r]/s * t[Math.Max(0, Math.Min(w-1, y+i))*w + x];
    return o; }
  public static void Make(string panel, string render, string into, int height) {
    var src = new Bitmap(render); int x0 = src.Width, y0 = src.Height, x1 = 0, y1 = 0;
    for (int y = 0; y < src.Height; y++) for (int x = 0; x < src.Width; x++) if (src.GetPixel(x, y).A > 127) { x0 = Math.Min(x0,x); y0 = Math.Min(y0,y); x1 = Math.Max(x1,x); y1 = Math.Max(y1,y); }
    var box = Rectangle.FromLTRB(x0, y0, x1+1, y1+1);
    var skull = new Bitmap(256, 256); float z = (float)height / box.Height;
    using (var g = Graphics.FromImage(skull)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
      g.DrawImage(src, new RectangleF(128 - box.Width*z/2, 128 - height/2f, box.Width*z, height), box, GraphicsUnit.Pixel); }
    // what is bright enough to bloom
    var glow = new double[3][]; for (int c = 0; c < 3; c++) glow[c] = new double[256*256];
    double threshold = Math.Pow(.7, 2.2), knee = threshold * .7;
    for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++) {
      var p = skull.GetPixel(x, y); double a = p.A / 255.0;
      double[] v = { Lin(p.R)*a, Lin(p.G)*a, Lin(p.B)*a };
      double br = Math.Max(v[0], Math.Max(v[1], v[2])), q = Math.Max(0, Math.Min(2*knee, br - threshold + knee));
      double keep = Math.Max(q*q / (4*knee), br - threshold) / Math.Max(br, 1e-5);
      for (int c = 0; c < 3; c++) glow[c][y*256+x] = v[c] * keep; }
    for (int c = 0; c < 3; c++) { var a = Blur(glow[c], 2); var b = Blur(glow[c], 6); var d = Blur(glow[c], 14);
      for (int i = 0; i < a.Length; i++) glow[c][i] = .3 * (a[i] + b[i] + d[i]); }
    var back = new Bitmap(panel); var res = new Bitmap(256, 256);
    for (int y = 0; y < 256; y++) for (int x = 0; x < 256; x++) {
      var p = skull.GetPixel(x, y); var w = back.GetPixel(x, y); double a = p.A / 255.0; int i = y*256+x;
      res.SetPixel(x, y, Color.FromArgb(w.A,
        Gam(Lin(w.R)*(1-a) + Lin(p.R)*a + glow[0][i]), Gam(Lin(w.G)*(1-a) + Lin(p.G)*a + glow[1][i]), Gam(Lin(w.B)*(1-a) + Lin(p.B)*a + glow[2][i]))); }
    res.Save(into, ImageFormat.Png); src.Dispose(); back.Dispose(); }
}
'@
[Icon]::Make("$PSScriptRoot\panel.png", "$PSScriptRoot\shell.png", "$PSScriptRoot\..\package\icon.png", 162)
