using System;
using System.IO;
using System.Text;

namespace CoopHead.Core.Net
{
    /// <summary>
    /// Lightweight binary writer compatible with Unity 2017.4 Mono (.NET 3.5).
    /// </summary>
    public sealed class PacketWriter
    {
        private readonly MemoryStream _stream;
        private readonly BinaryWriter _writer;

        public PacketWriter(int initialCapacity = 128)
        {
            _stream = new MemoryStream(initialCapacity);
            _writer = new BinaryWriter(_stream);
        }

        public void WriteByte(byte value) => _writer.Write(value);
        public void WriteBool(bool value) => _writer.Write(value ? (byte)1 : (byte)0);
        public void WriteSByte(sbyte value) => _writer.Write(value);
        public void WriteInt16(short value) => _writer.Write(value);
        public void WriteUInt16(ushort value) => _writer.Write(value);
        public void WriteInt32(int value) => _writer.Write(value);
        public void WriteUInt32(uint value) => _writer.Write(value);
        public void WriteUInt64(ulong value) => _writer.Write(value);
        public void WriteSingle(float value) => _writer.Write(value);

        public void WriteString(string value)
        {
            if (value == null)
            {
                _writer.Write(-1);
                return;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            _writer.Write(bytes.Length);
            if (bytes.Length > 0)
            {
                _writer.Write(bytes);
            }
        }

        public void WriteBytes(byte[] bytes)
        {
            if (bytes == null)
            {
                _writer.Write(-1);
                return;
            }
            _writer.Write(bytes.Length);
            if (bytes.Length > 0)
            {
                _writer.Write(bytes);
            }
        }

        public byte[] ToArray()
        {
            _writer.Flush();
            return _stream.ToArray();
        }
    }

    /// <summary>
    /// Lightweight binary reader compatible with Unity 2017.4 Mono (.NET 3.5).
    /// </summary>
    public sealed class PacketReader
    {
        private readonly MemoryStream _stream;
        private readonly BinaryReader _reader;

        public PacketReader(byte[] buffer, int offset, int count)
        {
            _stream = new MemoryStream(buffer, offset, count, false);
            _reader = new BinaryReader(_stream);
        }

        public int Remaining => (int)(_stream.Length - _stream.Position);

        public byte ReadByte() => _reader.ReadByte();
        public bool ReadBool() => _reader.ReadByte() != 0;
        public sbyte ReadSByte() => _reader.ReadSByte();
        public short ReadInt16() => _reader.ReadInt16();
        public ushort ReadUInt16() => _reader.ReadUInt16();
        public int ReadInt32() => _reader.ReadInt32();
        public uint ReadUInt32() => _reader.ReadUInt32();
        public ulong ReadUInt64() => _reader.ReadUInt64();
        public float ReadSingle() => _reader.ReadSingle();

        public string ReadString()
        {
            int len = _reader.ReadInt32();
            if (len < 0)
            {
                return null;
            }
            if (len == 0)
            {
                return string.Empty;
            }
            if (len > Remaining)
            {
                throw new EndOfStreamException("String length exceeds packet payload.");
            }
            byte[] bytes = _reader.ReadBytes(len);
            return Encoding.UTF8.GetString(bytes);
        }

        public byte[] ReadBytes()
        {
            int len = _reader.ReadInt32();
            if (len < 0)
            {
                return null;
            }
            if (len == 0)
            {
                return new byte[0];
            }
            if (len > Remaining)
            {
                throw new EndOfStreamException("Byte array length exceeds packet payload.");
            }
            return _reader.ReadBytes(len);
        }
    }
}
