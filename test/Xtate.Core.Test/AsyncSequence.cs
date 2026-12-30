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

using System.Threading;

namespace Xtate.Core.Test;

/// <summary>What the tests need of LINQ for asynchronous sequences: .NET Framework has none.</summary>
internal static class AsyncSequence
{
	public static async IAsyncEnumerable<T> Of<T>(params T[] items)
	{
		await Task.CompletedTask;

		foreach (var item in items)
		{
			yield return item;
		}
	}

	extension<T>(IAsyncEnumerable<T> sequence)
	{
		public async IAsyncEnumerable<T> Then(IAsyncEnumerable<T> next)
		{
			await foreach (var item in sequence)
			{
				yield return item;
			}

			await foreach (var item in next)
			{
				yield return item;
			}
		}

		/// <summary>Reads the sequence to its end.</summary>
		public async Task<T[]> ReadAll()
		{
			var items = new List<T>();

			await foreach (var item in sequence)
			{
				items.Add(item);
			}

			return [.. items];
		}
	}
}
