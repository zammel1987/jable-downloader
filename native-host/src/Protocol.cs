using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace JableDownload.NativeHost
{
    internal static class NativeMessageReader
    {
        internal const int MaximumRequestBytes = 16 * 1024;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static string Read(Stream input)
        {
            int first = input.ReadByte();
            if (first < 0)
            {
                return null;
            }

            byte[] header = new byte[4];
            header[0] = (byte)first;
            ReadExact(input, header, 1, 3);
            int length = header[0]
                | (header[1] << 8)
                | (header[2] << 16)
                | (header[3] << 24);
            if (length <= 0 || length > MaximumRequestBytes)
            {
                throw new InvalidDataException("Native message length is outside the accepted range.");
            }

            byte[] payload = new byte[length];
            ReadExact(input, payload, 0, payload.Length);
            return StrictUtf8.GetString(payload);
        }

        private static void ReadExact(Stream input, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = input.Read(buffer, offset + total, count - total);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Native message ended before the declared length.");
                }
                total += read;
            }
        }
    }

    internal sealed class NativeMessageWriter
    {
        private const int MaximumResponseBytes = 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private readonly Stream output;
        private readonly JavaScriptSerializer serializer;
        private readonly object syncRoot = new object();

        public NativeMessageWriter(Stream output)
        {
            this.output = output;
            serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = MaximumResponseBytes;
            serializer.RecursionLimit = 12;
        }

        public void Write(object value)
        {
            byte[] payload = Utf8.GetBytes(serializer.Serialize(value));
            if (payload.Length > MaximumResponseBytes)
            {
                throw new InvalidDataException("Native response is too large.");
            }

            byte[] header = new byte[]
            {
                (byte)(payload.Length & 0xff),
                (byte)((payload.Length >> 8) & 0xff),
                (byte)((payload.Length >> 16) & 0xff),
                (byte)((payload.Length >> 24) & 0xff),
            };

            lock (syncRoot)
            {
                output.Write(header, 0, header.Length);
                output.Write(payload, 0, payload.Length);
                output.Flush();
            }
        }
    }
}
