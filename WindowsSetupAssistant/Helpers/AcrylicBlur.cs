// =============================================================
// Windows Setup Assistant
// Author: Sebastian Santos
// =============================================================
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WindowsSetupAssistant.Helpers
{
    internal static class DesktopBlur
    {
        /// <summary>
        /// Captures the entire screen, applies a gaussian blur, and overlays a dark tint.
        /// Returns an ImageBrush suitable for a WPF background.
        /// </summary>
        internal static ImageBrush CaptureAndBlur(int blurRadius = 25, byte tintAlpha = 210, System.Drawing.Color? tintColor = null)
        {
            // Capture screen
            int width = (int)SystemParameters.VirtualScreenWidth;
            int height = (int)SystemParameters.VirtualScreenHeight;
            int left = (int)SystemParameters.VirtualScreenLeft;
            int top = (int)SystemParameters.VirtualScreenTop;

            using var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height));
            }

            // Apply box blur 3 times (approximates gaussian blur)
            ApplyBoxBlur(bmp, blurRadius / 3);
            ApplyBoxBlur(bmp, blurRadius / 3);
            ApplyBoxBlur(bmp, blurRadius / 3);

            // Apply dark Forcepoint tint overlay (default #071926)
            var baseColor = tintColor ?? System.Drawing.Color.FromArgb(7, 25, 38);
            using (var g = Graphics.FromImage(bmp))
            {
                using var tintBrush = new SolidBrush(System.Drawing.Color.FromArgb(tintAlpha, baseColor.R, baseColor.G, baseColor.B));
                g.FillRectangle(tintBrush, 0, 0, width, height);
            }

            // Convert to WPF ImageSource
            var bitmapImage = BitmapToImageSource(bmp);

            return new ImageBrush(bitmapImage)
            {
                Stretch = Stretch.UniformToFill
            };
        }

        private static void ApplyBoxBlur(Bitmap bmp, int radius)
        {
            if (radius < 1) return;

            // Two-pass box blur for speed
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, bmp.PixelFormat);

            int stride = data.Stride;
            int bytesPerPixel = 4;
            int w = bmp.Width;
            int h = bmp.Height;
            byte[] pixels = new byte[stride * h];
            byte[] buffer = new byte[stride * h];

            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

            // Horizontal pass
            for (int y = 0; y < h; y++)
            {
                int rowOffset = y * stride;
                long rSum = 0, gSum = 0, bSum = 0;
                int count = 0;

                // Initialize window
                for (int x = 0; x <= radius && x < w; x++)
                {
                    int idx = rowOffset + x * bytesPerPixel;
                    bSum += pixels[idx];
                    gSum += pixels[idx + 1];
                    rSum += pixels[idx + 2];
                    count++;
                }

                for (int x = 0; x < w; x++)
                {
                    int idx = rowOffset + x * bytesPerPixel;
                    buffer[idx] = (byte)(bSum / count);
                    buffer[idx + 1] = (byte)(gSum / count);
                    buffer[idx + 2] = (byte)(rSum / count);
                    buffer[idx + 3] = 255;

                    // Add right pixel
                    int right = x + radius + 1;
                    if (right < w)
                    {
                        int rIdx = rowOffset + right * bytesPerPixel;
                        bSum += pixels[rIdx];
                        gSum += pixels[rIdx + 1];
                        rSum += pixels[rIdx + 2];
                        count++;
                    }

                    // Remove left pixel
                    int left2 = x - radius;
                    if (left2 >= 0)
                    {
                        int lIdx = rowOffset + left2 * bytesPerPixel;
                        bSum -= pixels[lIdx];
                        gSum -= pixels[lIdx + 1];
                        rSum -= pixels[lIdx + 2];
                        count--;
                    }
                }
            }

            // Vertical pass
            for (int x = 0; x < w; x++)
            {
                long rSum = 0, gSum = 0, bSum2 = 0;
                int count = 0;

                for (int y = 0; y <= radius && y < h; y++)
                {
                    int idx = y * stride + x * bytesPerPixel;
                    bSum2 += buffer[idx];
                    gSum += buffer[idx + 1];
                    rSum += buffer[idx + 2];
                    count++;
                }

                for (int y = 0; y < h; y++)
                {
                    int idx = y * stride + x * bytesPerPixel;
                    pixels[idx] = (byte)(bSum2 / count);
                    pixels[idx + 1] = (byte)(gSum / count);
                    pixels[idx + 2] = (byte)(rSum / count);
                    pixels[idx + 3] = 255;

                    int bottom = y + radius + 1;
                    if (bottom < h)
                    {
                        int bIdx = bottom * stride + x * bytesPerPixel;
                        bSum2 += buffer[bIdx];
                        gSum += buffer[bIdx + 1];
                        rSum += buffer[bIdx + 2];
                        count++;
                    }

                    int top2 = y - radius;
                    if (top2 >= 0)
                    {
                        int tIdx = top2 * stride + x * bytesPerPixel;
                        bSum2 -= buffer[tIdx];
                        gSum -= buffer[tIdx + 1];
                        rSum -= buffer[tIdx + 2];
                        count--;
                    }
                }
            }

            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            bmp.UnlockBits(data);
        }

        private static BitmapImage BitmapToImageSource(Bitmap bitmap)
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            var bitmapImage = new BitmapImage();
            bitmapImage.BeginInit();
            bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
            bitmapImage.StreamSource = ms;
            bitmapImage.EndInit();
            bitmapImage.Freeze();

            return bitmapImage;
        }
    }
}
