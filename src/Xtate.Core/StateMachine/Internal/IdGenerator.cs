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

using System.ComponentModel;
#if NET6_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Security.Cryptography;

#else
using System.Text;
#endif

namespace Xtate.StateMachine.Internal;

internal static class IdGenerator
{
	public static string NewSendId(int hash) => NewGuidWithHash(hash);

	public static string NewSessionId(int hash) => NewGuidWithHash(hash);

	public static string NewInvokeUniqueId(int hash) => NewGuidWithHash(hash);

	public static string NewId(int hash) => NewGuidWithHash(hash);

#if NET6_0_OR_GREATER
	private static readonly byte[] ProcessFingerprint = RandomNumberGenerator.GetBytes(24);

	private static long _counter;

	[ThreadStatic]
	private static IncrementalHash? _hasher;

	public static string NewInvokeId([Localizable(false)] string id, int hash) =>
		string.Create(
			id.Length + 33, (id, hash), static (span, p) =>
										{
											p.id.AsSpan().CopyTo(span);
											span[p.id.Length] = '.';
											WriteNewGuidWithHash(span[(p.id.Length + 1)..], p.hash);
										});

	private static string NewGuidWithHash(int hash) => string.Create(length: 32, hash, WriteNewGuidWithHash);

	private static void WriteNewGuidWithHash(Span<char> span, int hash)
	{
		Span<byte> input = stackalloc byte[64];
		Span<byte> digest = stackalloc byte[64];

		MemoryMarshal.Write(input, DateTime.UtcNow.Ticks);
		MemoryMarshal.Write(input[8..], Interlocked.Increment(ref _counter));

		ProcessFingerprint.CopyTo(input[16..]);
		RandomNumberGenerator.Fill(input[40..]);

		var hasher = _hasher ??= IncrementalHash.CreateHash(HashAlgorithmName.SHA3_512);

		try
		{
			hasher.AppendData(input);
			hasher.GetHashAndReset(digest);
		}
		catch (CryptographicException)
		{
			_hasher = null;
			hasher.Dispose();

			throw;
		}

		const string alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

		span[0] = alphabet[digest[0] % 26];

		for (var i = 1; i < 24; i++)
		{
			span[i] = alphabet[digest[i] % 36];
		}

		hash.TryFormat(span[24..], out _, format: @"x8");
	}

#else
	public static string NewInvokeId([Localizable(false)] string id, int hash) =>
		new StringBuilder(id.Length + 33)
			.Append(id)
			.Append('.')
			.Append(Guid.NewGuid().ToString("N"), startIndex: 0, count: 24)
			.Append(hash.ToString(@"x8"))
			.ToString();

	private static string NewGuidWithHash(int hash) =>
		new StringBuilder(32)
			.Append(Guid.NewGuid().ToString("N"), startIndex: 0, count: 24)
			.Append(hash.ToString(@"x8"))
			.ToString();
#endif
}
