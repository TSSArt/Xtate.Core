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

// ReSharper disable UseAwaitUsing

using Xtate.IoC.Options;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.Services;

namespace Xtate.Core.Test.UnitTests.IoProcessors;

/// <summary>
///     The start of a host returns before its listener listens. A client that sends earlier is refused, at once outside
///     Windows: a test waits for <see cref="Started" /> first.
/// </summary>
internal sealed class LoopbackHttpHost(IOptions<HttpIoProcessorOptions> options) : HttpIoProcessorHost(options)
{
	public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public bool IsListening => Listener.IsListening;

	protected override void StartListener()
	{
		base.StartListener();
		Started.SetResult();
	}
}
