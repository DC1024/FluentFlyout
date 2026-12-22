using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FluentFlyout.Classes.Utils;
using Windows.Foundation;
using Windows.Storage.Streams;
using Xunit;

namespace FluentFlyout.Lyrics.Tests;

public sealed class ThumbnailReuseTests
{
    [Fact]
    public async Task PrecomputedHashOnlyOpensForDecodeAndCacheHitDoesNotReopen()
    {
        var source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 13, 37, 42, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        var png = buffer.ToArray();

        // WinRT opens a separate reader for hashing and decoding. The managed
        // MemoryStream adapter does not support CloneStream.
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        var thumbnail = new CountingThumbnail(RandomAccessStreamReference.CreateFromStream(stream));

        var hash = BitmapHelper.GetStableThumbnailHash(thumbnail);
        Assert.Equal(BitConverter.ToInt32(SHA256.HashData(png), 0), hash);
        Assert.NotEqual(0, hash);
        Assert.Equal(1, thumbnail.Reads);
        var image = BitmapHelper.GetThumbnailWithHash(thumbnail, hash);
        Assert.NotNull(image);
        Assert.True(image.IsFrozen);
        Assert.Equal(2, thumbnail.Reads);
        Assert.Same(image, BitmapHelper.GetThumbnailWithHash(thumbnail, hash));
        Assert.Equal(2, thumbnail.Reads);
        Assert.Same(image, BitmapHelper.GetThumbnail(thumbnail));
        Assert.Equal(3, thumbnail.Reads);
    }

    [Fact]
    public void MissingCoverDoesNotReuseThePreviousImage()
    {
        Assert.Null(BitmapHelper.GetThumbnail(null));
        Assert.Null(BitmapHelper.GetThumbnailWithHash(null, 123));
    }

    private sealed class CountingThumbnail(IRandomAccessStreamReference inner) : IRandomAccessStreamReference
    {
        public int Reads { get; private set; }

        public IAsyncOperation<IRandomAccessStreamWithContentType> OpenReadAsync()
        {
            Reads++;
            return inner.OpenReadAsync();
        }
    }
}
