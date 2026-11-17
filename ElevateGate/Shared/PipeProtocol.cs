using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ElevateGate.Shared
{
    public static class PipeProtocol
    {
        public const int MaxMessageBytes = 1024 * 1024;

        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        public static async Task WriteMessageAsync<T>(Stream stream, T message, CancellationToken ct)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
            if (payload.Length > MaxMessageBytes) throw new InvalidOperationException("Message too large");

            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, payload.Length);

            await stream.WriteAsync(prefix, 0, 4, ct);
            await stream.WriteAsync(payload, 0, payload.Length, ct);
            await stream.FlushAsync(ct);
        }

        public static async Task<T> ReadMessageAsync<T>(Stream stream, CancellationToken ct)
        {
            var prefix = new byte[4];
            await ReadExactAsync(stream, prefix, 4, ct);

            var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            if (length <= 0 || length > MaxMessageBytes) throw new InvalidDataException($"Invalid length: {length}");

            var payload = new byte[length];
            await ReadExactAsync(stream, payload, length, ct);

            return JsonSerializer.Deserialize<T>(payload, JsonOptions);
        }

        // Хелпер, так как в .NET Framework 4.7.2 нет ReadExactlyAsync
        private static async Task ReadExactAsync(Stream stream, byte[] buffer, int count, CancellationToken ct)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(buffer, offset, count - offset, ct);
                if (read == 0) throw new EndOfStreamException("Connection closed prematurely.");
                offset += read;
            }
        }
    }
}