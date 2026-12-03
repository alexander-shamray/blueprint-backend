using System.Buffers;
using Grpc.Core;

namespace Platform.Composite;

/// <summary>A message taken from one host's generated type to another's, through each side's own marshaller.</summary>
/// <remarks>A caller compiles its own copy of a contract (§4.3), so its request is not the owner's type and
/// ADR-227's call cannot hand the object across.</remarks>
internal static class Payload
{
    public static ReadOnlyMemory<byte> Write<T>(Marshaller<T> marshaller, T message)
    {
        Writer writer = new();
        marshaller.ContextualSerializer(message, writer);

        return writer.Written;
    }

    public static T Read<T>(Marshaller<T> marshaller, ReadOnlyMemory<byte> payload) =>
        marshaller.ContextualDeserializer(new Reader(payload));

    private sealed class Writer : SerializationContext
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private byte[]? _whole;

        public ReadOnlyMemory<byte> Written => _whole ?? _buffer.WrittenMemory;

        public override void Complete(byte[] payload) => _whole = payload;

        public override IBufferWriter<byte> GetBufferWriter() => _buffer;

        public override void SetPayloadLength(int payloadLength)
        {
        }

        public override void Complete()
        {
        }
    }

    private sealed class Reader(ReadOnlyMemory<byte> payload) : DeserializationContext
    {
        public override int PayloadLength => payload.Length;

        public override byte[] PayloadAsNewBuffer() => payload.ToArray();

        public override ReadOnlySequence<byte> PayloadAsReadOnlySequence() => new(payload);
    }
}
