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

/// <summary>
///     MSTest blocks threads of the pool while it waits for a test: for a test with <see cref="TimeoutAttribute" /> one
///     thread that runs the test and one more that waits for it, and on .NET Framework one for every async test. The pool
///     starts with one thread per processor, the number of tests that run at once, and on a busy machine adds hardly any.
///     Without more threads the continuations of the tests wait until the tests time out.
/// </summary>
[TestClass]
public static class TestThreadPool
{
	private const int ThreadsPerWorker = 4;

	[AssemblyInitialize]
	public static void AssemblyInitialize(TestContext _)
	{
		ThreadPool.GetMinThreads(out var workerThreads, out var completionPortThreads);

		Assert.IsTrue(ThreadPool.SetMinThreads(Math.Max(workerThreads, Environment.ProcessorCount * ThreadsPerWorker), completionPortThreads));
	}
}
