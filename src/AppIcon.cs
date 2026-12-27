using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace SpotifyHostsTray
{
    // build.ps1 uses the same artwork as the window and notification area.
    public static class AppIcon
    {
        internal static readonly Color Green = Color.FromArgb(74,222,128);

        public static void Save(string path)
        {
            File.WriteAllBytes(path, Encode(Green,16,20,24,28,32,36,40,48,56,60,64,72,80,96,128,256));
        }

        internal static Icon Window(int dpi)
        {
            int small = (16*dpi+48)/96, large = (32*dpi+48)/96;
            using (var data = new MemoryStream(Encode(Green,small,large)))
                return new Icon(data,large,large);
        }

        internal static Icon Tray(Color color,int size)
        {
            using (var data = new MemoryStream(Encode(color,size)))
                return new Icon(data,size,size);
        }

        // Store the alpha channel directly. A single HICON converted back to an
        // ICO loses the other sizes and can leave a jagged one-bit mask.
        static byte[] Encode(Color color,params int[] sizes)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream)) {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)sizes.Length);
                int offset = 6 + sizes.Length*16;
                foreach (int size in sizes) {
                    writer.Write((byte)size);
                    writer.Write((byte)size);
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)32);
                    long entry = stream.Position;
                    stream.Position = offset;
                    using (var image = Render(color,size)) {
                        if (size >= 128) image.Save(stream,ImageFormat.Png);
                        else WriteBitmap(writer,image);
                    }
                    int end = (int)stream.Position;
                    stream.Position = entry;
                    writer.Write(end-offset);
                    writer.Write(offset);
                    offset = end;
                }
                return stream.ToArray();
            }
        }

        // .NET Framework reads small icon frames as bottom-up DIBs. The alpha
        // channel defines the smooth edge, the AND mask covers empty pixels.
        static void WriteBitmap(BinaryWriter writer,Bitmap image)
        {
            int size = image.Width;
            int stride = ((size+31)/32)*4;
            byte[] mask = new byte[stride*size];
            writer.Write(40); // BITMAPINFOHEADER
            writer.Write(size);
            writer.Write(2*size); // color and mask
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(size*size*4);
            writer.Write(new byte[16]);
            for (int y=0; y<size; y++) {
                for (int x=0; x<size; x++) {
                    Color pixel = image.GetPixel(x,size-1-y);
                    if (pixel.A == 0) mask[y*stride + x/8] |= (byte)(128 >> (x%8));
                    writer.Write(pixel.ToArgb());
                }
            }
            writer.Write(mask);
        }

        // A quarter circle with rounded tips. Reflect across the vertical
        // axis so the two sides remain identical even on a 16-pixel grid.
        static bool Arc(double x,double y,double radius,double halfWidth)
        {
            if (y >= x)
                return Math.Abs(Math.Sqrt(x*x+y*y)-radius) <= halfWidth;
            double tip = radius / Math.Sqrt(2);
            x -= tip;
            y -= tip;
            return x*x+y*y <= halfWidth*halfWidth;
        }

        static Bitmap Render(Color color,int size)
        {
            // Integrate each pixel independently. Only the edge of the dark
            // disk has partial alpha. The colored symbol stays on solid pixels.
            const int samples = 8, count = samples*samples;
            double scale = 32.0/(size*samples);
            double stroke = size <= 24 ? 1.55 : 1.425;
            var image = new Bitmap(size,size,PixelFormat.Format32bppArgb);
            for (int row=0; row<size; row++) {
                for (int col=0; col<(size+1)/2; col++) {
                    int disk=0, ink=0;
                    for (int v=0; v<samples; v++) {
                        double y=(row*samples+v+0.5)*scale-16;
                        for (int u=0; u<samples; u++) {
                            double x=Math.Abs((col*samples+u+0.5)*scale-16);
                            if (x*x+y*y > 15.25*15.25) continue;
                            disk++;
                            double up=6-y;
                            if (x*x+up*up <= 2.3*2.3 || Arc(x,up,14,stroke) || Arc(x,up,8,stroke))
                                ink++;
                        }
                    }
                    if (disk==0) continue;
                    var pixel=Color.FromArgb((255*disk+count/2)/count,
                        24+((color.R-24)*ink+count/2)/count,
                        29+((color.G-29)*ink+count/2)/count,
                        35+((color.B-35)*ink+count/2)/count);
                    image.SetPixel(col,row,pixel);
                    image.SetPixel(size-1-col,row,pixel);
                }
            }
            return image;
        }
    }
}
