using System;
using System.IO;
using System.IO.Compression;

namespace WiresAcoustics
{
    // Storage compression only; resources retain their exact original bytes.
    // Called at initialization, never from a sound start or DSP callback.
    internal static class PackedResources
    {
        internal static byte[] Read(string name)
        {
            using (var stream = typeof(PackedResources).Assembly.GetManifestResourceStream(name + ".deflate"))
            {
                if (stream == null) return null;
                using (var reader = new BinaryReader(stream))
                {
                    int length = reader.ReadInt32();
                    if (length <= 0 || length > 64 * 1024 * 1024)
                        throw new InvalidDataException("Packed resource length: " + name);
                    byte[] data = new byte[length];
                    using (var deflate = new DeflateStream(stream, CompressionMode.Decompress))
                    {
                        int offset = 0;
                        while (offset < length)
                        {
                            int n = deflate.Read(data, offset, length - offset);
                            if (n == 0) throw new EndOfStreamException(name);
                            offset += n;
                        }
                        if (deflate.ReadByte() != -1) throw new InvalidDataException("Packed resource overflow: " + name);
                    }
                    return data;
                }
            }
        }

        internal static Stream Open(string name)
        {
            byte[] data = Read(name);
            return data == null ? null : new MemoryStream(data, false);
        }
    }
}
