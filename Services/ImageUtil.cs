using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Storage.Streams;

namespace TopIsland.Services;

public static class ImageUtil
{
    public static ImageSource? FromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public static async System.Threading.Tasks.Task<ImageSource?> LoadAsync(IRandomAccessStreamReference? reference, int maxBytes = 8_000_000)
    {
        if (reference == null) return null;
        try
        {
            using var stream = await reference.OpenReadAsync();
            ulong size = stream.Size;
            if (size == 0 || size > (ulong)maxBytes) return null;
            var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)size);
            var bytes = new byte[(int)size];
            reader.ReadBytes(bytes);
            reader.Dispose();
            return FromBytes(bytes);
        }
        catch { return null; }
    }
}
