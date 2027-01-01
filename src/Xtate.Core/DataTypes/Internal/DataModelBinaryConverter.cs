// Copyright © 2019-2026 Sergii Artemenko
// 
// This file is part of the Xtate project. <https://xtate.net/>
// 
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published
// by the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// 
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Xtate.DataTypes.Internal;

/// <summary>
///     Writes a whole value as bytes and reads it back.
///     <code>
///     document  = version value
///     value     = tag payload
///     list      = listFlags [metadata: value] count entry*
///     entry     = entryFlags [key: string] value [metadata: value]
///     reference = number of a list, in the order the lists begin in the document
///     string    = byte count, UTF-8
///     </code>
///     Counts and references are 7-bit encoded integers, the numbers of the data model are little-endian.
/// </summary>
internal static class DataModelBinaryConverter
{
	private const byte Version = 1;

	/// <summary>The same limit as for JSON. It keeps a hostile document from overflowing the stack.</summary>
	private const int MaxDepth = 64;

	private const byte EntryHasKey = 0x01;

	private const byte EntryHasMetadata = 0x02;

	private const byte ListIsCaseInsensitive = 0x01;

	private const byte ListHasMetadata = 0x02;

	/// <summary>Unlike <see cref="Encoding.UTF8" /> it refuses wrong bytes instead of replacing them.</summary>
	private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	public static byte[] ToBytes(in DataModelValue value)
	{
		using var stream = new MemoryStream();
		using var writer = new Writer(stream);

		writer.Write(Version);
		writer.WriteValue(value);
		writer.Flush();

		return stream.ToArray();
	}

	public static DataModelValue FromBytes(ReadOnlySpan<byte> bytes)
	{
		var reader = new Reader(bytes);

		if (reader.ReadByte() is var version and not Version)
		{
			throw new InvalidDataException(Res.Format(Resources.Exception_UnsupportedBinaryFormatVersion, version));
		}

		var value = reader.ReadValue();

		return reader.IsEnd ? value : throw IncorrectFormat();
	}

	private static InvalidDataException IncorrectFormat(Exception? innerException = null) => new(Resources.Exception_IncorrectDataFormat, innerException);

	/// <summary>The values are a part of the format.</summary>
	private enum Tag : byte
	{
		Undefined = 0,

		Null = 1,

		False = 2,

		True = 3,

		String = 4,

		Int32 = 5,

		Int64 = 6,

		Double = 7,

		Decimal = 8,

		DateTime = 9,

		List = 10,

		ListReference = 11
	}

	private sealed class Writer(Stream stream) : BinaryWriter(stream, Encoding.UTF8)
	{
		private readonly Dictionary<DataModelList, int> _references = [];

		private int _depth;

		public void WriteValue(in DataModelValue value)
		{
			switch (value.Type)
			{
				case DataModelValueType.Undefined:
					Write((byte)Tag.Undefined);

					break;

				case DataModelValueType.Null:
					Write((byte)Tag.Null);

					break;

				case DataModelValueType.Boolean:
					Write((byte)(value.AsBoolean() ? Tag.True : Tag.False));

					break;

				case DataModelValueType.String:
					Write((byte)Tag.String);
					Write(value.AsString());

					break;

				case DataModelValueType.Number:
					WriteNumber(value.AsNumber());

					break;

				case DataModelValueType.DateTime:
					var bytes = new byte[DataModelDateTime.WriteToSize()];
					value.AsDateTime().WriteTo(bytes);

					Write((byte)Tag.DateTime);
					Write(bytes);

					break;

				case DataModelValueType.List when _references.TryGetValue(value.AsList(), out var reference):
					Write((byte)Tag.ListReference);
					Write7BitEncodedInt(reference);

					break;

				case DataModelValueType.List:
					Write((byte)Tag.List);
					WriteList(value.AsList());

					break;

				default:
					throw Infra.Unmatched(value.Type);
			}
		}

		private void WriteNumber(DataModelNumber number)
		{
			switch (number.Type)
			{
				case DataModelNumberType.Int32:
					Write((byte)Tag.Int32);
					Write(number.ToInt32());

					break;

				case DataModelNumberType.Int64:
					Write((byte)Tag.Int64);
					Write(number.ToInt64());

					break;

				case DataModelNumberType.Double:
					Write((byte)Tag.Double);
					Write(number.ToDouble());

					break;

				case DataModelNumberType.Decimal:
					Write((byte)Tag.Decimal);
					Write(number.ToDecimal());

					break;

				default:
					throw Infra.Unmatched(number.Type);
			}
		}

		private void WriteList(DataModelList list)
		{
			if (++_depth > MaxDepth)
			{
				throw new InvalidOperationException(Res.Format(Resources.Exception_NestingExceedsLimit, MaxDepth));
			}

			// Before the content: the content may refer back to the list.
			_references.Add(list, _references.Count);

			var metadata = list.GetMetadata();

			Write((byte)((list.CaseInsensitive ? ListIsCaseInsensitive : 0) | (metadata is not null ? ListHasMetadata : 0)));

			if (metadata is not null)
			{
				WriteValue(metadata);
			}

			Write7BitEncodedInt(list.Count);

			foreach (var entry in list.Entries)
			{
				WriteEntry(entry);
			}

			_depth--;
		}

		private void WriteEntry(in DataModelList.Entry entry)
		{
			Write((byte)((entry.Key is not null ? EntryHasKey : 0) | (entry.Metadata is not null ? EntryHasMetadata : 0)));

			if (entry.Key is not null)
			{
				Write(entry.Key);
			}

			WriteValue(entry.Value);

			if (entry.Metadata is not null)
			{
				WriteValue(entry.Metadata);
			}
		}
	}

	/// <summary>
	///     Trusts nothing in the bytes: every length is checked against what is left before it is used, and every payload
	///     that has no valid value is refused.
	/// </summary>
	private ref struct Reader(ReadOnlySpan<byte> bytes)
	{
		private readonly List<DataModelList> _references = [];

		private ReadOnlySpan<byte> _bytes = bytes;

		private int _depth;

		public readonly bool IsEnd => _bytes.IsEmpty;

		public byte ReadByte() => ReadBytes(1)[0];

		public DataModelValue ReadValue() =>
			(Tag)ReadByte() switch
			{
				Tag.Undefined     => DataModelValue.Undefined,
				Tag.Null          => DataModelValue.Null,
				Tag.False         => false,
				Tag.True          => true,
				Tag.String        => ReadString(),
				Tag.Int32         => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(sizeof(int))),
				Tag.Int64         => BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(sizeof(long))),
				Tag.Double        => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(ReadBytes(sizeof(double)))),
				Tag.Decimal       => ReadDecimal(),
				Tag.DateTime      => ReadDateTime(),
				Tag.List          => ReadList(),
				Tag.ListReference => ReadListReference(),
				_                 => throw IncorrectFormat()
			};

		private ReadOnlySpan<byte> ReadBytes(int length)
		{
			if (length > _bytes.Length)
			{
				throw IncorrectFormat();
			}

			var result = _bytes[..length];
			_bytes = _bytes[length..];

			return result;
		}

		private int Read7BitEncodedInt()
		{
			var value = 0L;

			for (var shift = 0; shift < 35; shift += 7)
			{
				var current = ReadByte();
				value |= (long)(current & 0x7F) << shift;

				if ((current & 0x80) == 0)
				{
					return value <= int.MaxValue ? (int)value : throw IncorrectFormat();
				}
			}

			throw IncorrectFormat();
		}

		private string ReadString()
		{
			var bytes = ReadBytes(Read7BitEncodedInt());

			try
			{
#if NETCOREAPP2_1_OR_GREATER || NETSTANDARD2_1
				return StrictUtf8.GetString(bytes);
#else
				return StrictUtf8.GetString([.. bytes]);
#endif
			}
			catch (ArgumentException ex)
			{
				throw IncorrectFormat(ex);
			}
		}

		private decimal ReadDecimal()
		{
			var bytes = ReadBytes(sizeof(decimal));

			int[] bits =
			[
				BinaryPrimitives.ReadInt32LittleEndian(bytes),
				BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]),
				BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]),
				BinaryPrimitives.ReadInt32LittleEndian(bytes[12..])
			];

			try
			{
				return new decimal(bits);
			}
			catch (ArgumentException ex)
			{
				throw IncorrectFormat(ex);
			}
		}

		private DataModelValue ReadDateTime()
		{
			var bytes = ReadBytes(DataModelDateTime.WriteToSize());

			try
			{
				// Reading takes any ticks and offset, the conversion to a value checks them.
				return DataModelDateTime.ReadFrom(bytes);
			}
			catch (ArgumentException ex)
			{
				throw IncorrectFormat(ex);
			}
		}

		private DataModelList ReadList()
		{
			if (++_depth > MaxDepth)
			{
				throw IncorrectFormat();
			}

			var flags = ReadFlags(ListIsCaseInsensitive | ListHasMetadata);
			var list = new DataModelList((flags & ListIsCaseInsensitive) != 0);

			// Before the content: the content may refer back to the list.
			_references.Add(list);

			if ((flags & ListHasMetadata) != 0)
			{
				list.SetMetadata(ReadMetadata());
			}

			for (var count = Read7BitEncodedInt(); count > 0; count--)
			{
				ReadEntry(list);
			}

			_depth--;

			return list;
		}

		private void ReadEntry(DataModelList list)
		{
			var flags = ReadFlags(EntryHasKey | EntryHasMetadata);
			var key = (flags & EntryHasKey) != 0 ? ReadString() : null;
			var value = ReadValue();
			var metadata = (flags & EntryHasMetadata) != 0 ? ReadMetadata() : null;

			list.Add(key, value, metadata);
		}

		private byte ReadFlags(int known)
		{
			var flags = ReadByte();

			return (flags & ~known) == 0 ? flags : throw IncorrectFormat();
		}

		private DataModelList ReadMetadata() => ReadValue().AsListOrDefault() ?? throw IncorrectFormat();

		private DataModelList ReadListReference()
		{
			var reference = Read7BitEncodedInt();

			return reference < _references.Count ? _references[reference] : throw IncorrectFormat();
		}
	}
}
