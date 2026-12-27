using System.Buffers.Binary;
using System.Text;
using ZstdSharp;

namespace ValorantPorting.Tests.Streaming;

/// <summary>Writes "RMAN" manifests with the FlatBuffer layout RiotManifest reads, from plain descriptions.</summary>
internal static class TestManifest
{
    public sealed record Chunk(ulong Id, int CompressedSize, int UncompressedSize);
    public sealed record Bundle(ulong Id, params Chunk[] Chunks);
    public sealed record Language(byte Id, string Name);
    public sealed record Directory(ulong Id, ulong Parent, string Name);
    public sealed record File(string Name, ulong Directory, long Size, ulong Locales, params ulong[] Chunks);

    /// <summary>A FlatBuffer table: field number and value (byte, uint, ulong, string, Table, Table[] or ulong[]).</summary>
    public sealed record Table(params (int Field, object Value)[] Fields);

    public static byte[] Body(Bundle[] bundles, File[] files, Language[]? languages = null, Directory[]? directories = null) =>
        new Writer().Build(new Table(
            (0, bundles.Select(b => new Table((0, b.Id),
                (1, b.Chunks.Select(c => new Table((0, c.Id), (1, (uint)c.CompressedSize), (2, (uint)c.UncompressedSize))).ToArray())))
                .ToArray()),
            (1, (languages ?? []).Select(l => new Table((0, l.Id), (1, l.Name))).ToArray()),
            (2, files.Select(f => new Table((1, f.Directory), (2, (ulong)f.Size), (3, f.Name), (4, f.Locales), (7, f.Chunks))).ToArray()),
            (3, (directories ?? []).Select(d => new Table((0, d.Id), (1, d.Parent), (2, d.Name))).ToArray())));

    /// <summary>Header and zstd body, as served by Riot.</summary>
    public static byte[] Wrap(ulong id, byte[] body, byte version = 2)
    {
        using var zstd = new Compressor();
        var compressed = zstd.Wrap(body).ToArray();
        var data = new byte[28 + compressed.Length];
        "RMAN"u8.CopyTo(data);
        data[4] = version;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 28);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), compressed.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), id);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(24), body.Length);
        compressed.CopyTo(data, 28);
        return data;
    }

    private sealed class Writer
    {
        private readonly List<byte> _data = [];

        public byte[] Build(Table root)
        {
            Int32(0);
            var table = WriteTable(root);
            SetInt32(0, table);
            return _data.ToArray();
        }

        private int WriteTable(Table table)
        {
            var vtableSize = 4 + 2 * (table.Fields.Max(f => f.Field) + 1);
            var vtable = _data.Count;
            _data.AddRange(new byte[vtableSize]);
            var start = _data.Count;
            Int32(start - vtable);
            var references = new List<(int Position, object Value)>();
            foreach (var (field, value) in table.Fields)
            {
                SetUInt16(vtable + 4 + 2 * field, (ushort)(_data.Count - start));
                switch (value)
                {
                    case byte b: _data.Add(b); break;
                    case uint u: _data.AddRange(BitConverter.GetBytes(u)); break;
                    case ulong l: _data.AddRange(BitConverter.GetBytes(l)); break;
                    default:
                        references.Add((_data.Count, value));
                        Int32(0);
                        break;
                }
            }
            SetUInt16(vtable, (ushort)vtableSize);
            SetUInt16(vtable + 2, (ushort)(_data.Count - start));
            foreach (var (position, value) in references)
                SetInt32(position, WriteObject(value) - position);
            return start;
        }

        private int WriteObject(object value)
        {
            var start = _data.Count;
            switch (value)
            {
                case string text:
                    var bytes = Encoding.UTF8.GetBytes(text);
                    Int32(bytes.Length);
                    _data.AddRange(bytes);
                    _data.Add(0);
                    return start;
                case ulong[] numbers:
                    Int32(numbers.Length);
                    foreach (var number in numbers) _data.AddRange(BitConverter.GetBytes(number));
                    return start;
                case Table[] tables:
                    Int32(tables.Length);
                    var slots = _data.Count;
                    _data.AddRange(new byte[4 * tables.Length]);
                    for (var i = 0; i < tables.Length; i++)
                        SetInt32(slots + 4 * i, WriteTable(tables[i]) - (slots + 4 * i));
                    return start;
                case Table table:
                    return WriteTable(table);
                default:
                    throw new ArgumentException($"Unsupported value {value.GetType()}");
            }
        }

        private void Int32(int value) => _data.AddRange(BitConverter.GetBytes(value));

        private void SetInt32(int position, int value)
        {
            var bytes = BitConverter.GetBytes(value);
            for (var i = 0; i < 4; i++) _data[position + i] = bytes[i];
        }

        private void SetUInt16(int position, ushort value)
        {
            _data[position] = (byte)value;
            _data[position + 1] = (byte)(value >> 8);
        }
    }
}
