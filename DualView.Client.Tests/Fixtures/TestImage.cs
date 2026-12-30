using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace DualView.Client.Tests.Fixtures;

/// <summary>
///   Creates media files for tests
/// </summary>
public static class TestImage
{
    /// <summary>
    ///   Creates a PNG image. Images with a different seed always have a different content, and ones with close seeds
    ///   look similar.
    /// </summary>
    public static byte[] CreatePng(int seed, int width = 64, int height = 48)
    {
        var rows = new byte[height * (width * 3 + 1)];
        var position = 0;

        for (var y = 0; y < height; ++y)
        {
            // Filter type of the row
            rows[position++] = 0;

            for (var x = 0; x < width; ++x)
            {
                rows[position++] = (byte)(x * 255 / width);
                rows[position++] = (byte)(y * 255 / height);
                rows[position++] = (byte)(seed * 7);
            }
        }

        // The seed is also stored exactly, as the colour repeats
        BinaryPrimitives.WriteInt32BigEndian(rows.AsSpan(1), seed);

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;

        using var compressed = new MemoryStream();
        using (var compressor = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            compressor.Write(rows);

        using var result = new MemoryStream();
        result.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        WriteChunk(result, "IHDR", header);
        WriteChunk(result, "IDAT", compressed.ToArray());
        WriteChunk(result, "IEND", []);
        return result.ToArray();
    }

    /// <summary>
    ///   Creates a short video with ffmpeg
    /// </summary>
    /// <param name="fileName">Name of the file, the extension selects the format</param>
    /// <param name="codec">Name of the ffmpeg encoder. The test browser can only play open formats.</param>
    public static async Task<byte[]> CreateVideoAsync(string fileName = "video.webm", string codec = "libvpx")
    {
        var path = Path.Join(Path.GetTempPath(), $"dualview-test-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");

        try
        {
            using var process = Process.Start(new ProcessStartInfo("ffmpeg",
            [
                "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=duration=1:size=160x120:rate=10",
                "-c:v", codec, path,
            ])) ?? throw new Exception("Failed to start ffmpeg");

            await process.WaitForExitAsync();

            if (process.ExitCode != 0)
                throw new Exception($"ffmpeg failed with {process.ExitCode}");

            return await File.ReadAllBytesAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var content = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        Span<byte> number = stackalloc byte[4];

        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(content);
        BinaryPrimitives.WriteUInt32BigEndian(number, CalculateCrc(content));
        stream.Write(number);
    }

    private static uint CalculateCrc(byte[] data)
    {
        var crc = uint.MaxValue;

        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; ++bit)
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }

        return ~crc;
    }
}
