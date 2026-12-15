using System.Windows.Media;
using System.Windows.Media.Imaging;
using AiroSharePlay.Core;

namespace AiroSharePlay.DynamicIsland;

public static class QrWpfHelper
{
    public static BitmapSource Render(string url, int scale = 6)
    {
        var matrix = QrCodeGenerator.Encode(url);
        int n = matrix.GetLength(0);
        const int quiet = 4;
        int side = (n + quiet * 2) * scale;
        var pixels = new byte[side * side];
        Array.Fill(pixels, (byte)255);
        for (int my = 0; my < n; my++)
        {
            for (int mx = 0; mx < n; mx++)
            {
                if (!matrix[my, mx]) continue;
                int y0 = (my + quiet) * scale;
                int x0 = (mx + quiet) * scale;
                for (int dy = 0; dy < scale; dy++)
                {
                    int row = (y0 + dy) * side + x0;
                    for (int dx = 0; dx < scale; dx++)
                        pixels[row + dx] = 0;
                }
            }
        }
        var bmp = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, pixels, side);
        bmp.Freeze();
        return bmp;
    }
}
