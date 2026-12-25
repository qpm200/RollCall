using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace IconGen
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string repoRoot = FindRepoRoot();
            string pngPath = args.Length >= 1
                ? args[0]
                : ResolveDefaultInputPath(repoRoot, Path.Combine("src", "RollCallApp", "Resources", "app_icon.png"));
            string icoPath = args.Length >= 2
                ? args[1]
                : ResolveDefaultOutputPath(repoRoot, Path.Combine("src", "RollCallApp", "app.ico"));

            if (!File.Exists(pngPath))
            {
                Console.Error.WriteLine($"Error: Input PNG file not found: {pngPath}");
                return 1;
            }

            string outputDir = Path.GetDirectoryName(Path.GetFullPath(icoPath));
            if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            // Generate standard ICO file with PNG-encoded frames
            int[] sizes = { 16, 32, 48, 64, 128, 256 };
            var frames = new List<(int Size, byte[] Data)>(sizes.Length);

            using (var originalBitmap = new Bitmap(pngPath))
            {
                foreach (int size in sizes)
                {
                    using (var resized = new Bitmap(originalBitmap, new Size(size, size)))
                    using (var memStream = new MemoryStream())
                    {
                        resized.Save(memStream, ImageFormat.Png);
                        frames.Add((size, memStream.ToArray()));
                    }
                }
            }

            using (var stream = File.Create(icoPath))
            using (var writer = new BinaryWriter(stream))
            {
                // ICO header
                writer.Write((short)0);              // Reserved
                writer.Write((short)1);              // Type: 1 = ICO
                writer.Write((short)frames.Count);   // Image count

                int iconDirSize = 6 + frames.Count * 16;
                int currentOffset = iconDirSize;

                // Write directory entries
                foreach (var (size, imgData) in frames)
                {
                    byte width = size >= 256 ? (byte)0 : (byte)size;
                    byte height = size >= 256 ? (byte)0 : (byte)size;

                    writer.Write(width);             // Width (0 means 256)
                    writer.Write(height);            // Height (0 means 256)
                    writer.Write((byte)0);           // Palette color count
                    writer.Write((byte)0);           // Reserved
                    writer.Write((short)1);          // Color planes
                    writer.Write((short)32);         // Bits per pixel
                    writer.Write(imgData.Length);    // Image data size
                    writer.Write(currentOffset);     // Image data offset
                    currentOffset += imgData.Length;
                }

                // Write cached image data
                foreach (var (_, imgData) in frames)
                {
                    writer.Write(imgData);
                }
            }

            Console.WriteLine($"Icon created successfully: {icoPath}");
            return 0;
        }

        private static string FindRepoRoot()
        {
            string[] starts = { Environment.CurrentDirectory, AppContext.BaseDirectory };
            foreach (string start in starts)
            {
                if (string.IsNullOrEmpty(start))
                {
                    continue;
                }

                var dir = new DirectoryInfo(start);
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "QQ20260320-214038.png")) ||
                        Directory.Exists(Path.Combine(dir.FullName, "RollCallApp")))
                    {
                        return dir.FullName;
                    }

                    dir = dir.Parent;
                }
            }

            return Environment.CurrentDirectory;
        }

        private static string ResolveDefaultInputPath(string repoRoot, string fileName)
        {
            if (File.Exists(fileName))
            {
                return fileName;
            }

            return Path.Combine(repoRoot, fileName);
        }

        private static string ResolveDefaultOutputPath(string repoRoot, string relativePath)
        {
            if (File.Exists(Path.Combine(Environment.CurrentDirectory, "QQ20260320-214038.png")) ||
                Directory.Exists(Path.Combine(Environment.CurrentDirectory, "RollCallApp")))
            {
                return relativePath;
            }

            return Path.Combine(repoRoot, relativePath);
        }
    }
}
