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

#if NETFRAMEWORK

using System.Threading;

namespace Xtate.Core.Test;

/// <summary>
///     On .NET Framework, MSTest waits for an async test synchronously: each of its workers (one per processor) blocks a
///     thread of the pool, and a test with a timeout blocks one more. The pool starts with one thread per processor and
///     adds about one a second, so without more threads the continuations of the tests wait until the tests time out.
/// </summary>
[TestClass]
public static class NetFrameworkThreadPool
{
	private const int ThreadsPerWorker = 4;

	[AssemblyInitialize]
	public static void AssemblyInitialize(TestContext _)
	{
		ThreadPool.GetMinThreads(out var workerThreads, out var completionPortThreads);

		Assert.IsTrue(ThreadPool.SetMinThreads(Math.Max(workerThreads, Environment.ProcessorCount * ThreadsPerWorker), completionPortThreads));
	}
}

#endif
