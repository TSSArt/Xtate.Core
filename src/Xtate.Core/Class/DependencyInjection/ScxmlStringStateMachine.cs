// Copyright © 2019-2027 Sergii Artemenko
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
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Xtate.Scxml;

namespace Xtate.Class;

public class ScxmlStringStateMachine(string scxml) : ScxmlStateMachine, IKeyableStateMachine
{
	// Random for each process: it makes it harder to prepare a document that has the key of another one.
	private static readonly long HashSeed = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), startIndex: 8);

#region Interface IKeyableStateMachine

	public object Key
	{
		get
		{
			Span<byte> hash = stackalloc byte[16];

			XxHash128.Hash(MemoryMarshal.AsBytes(scxml.AsSpan()), hash, HashSeed);

			return (BinaryPrimitives.ReadUInt64LittleEndian(hash), BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]));
		}
	}

#endregion

	protected override TextReader CreateTextReader() => new StringReader(scxml);
}
