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

namespace Xtate.StateMachineHost.Services;

/// <summary>
///     The request of the environment to stop the application, one for the whole application. An I/O processor host that
///     runs
///     inside a server it does not control, such as IIS, raises it; the program waits for it and stops or suspends the
///     application.
/// </summary>
[InstantiatedByIoC]
public sealed class StopRequest
{
	// Whoever raises the request must not run the program that waits for it.
	private readonly TaskCompletionSource _raised = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>Asks the program to stop the application. Only the first call has an effect.</summary>
	public void Raise() => _raised.TrySetResult();

	/// <summary>Completes when the request is raised, at once when it already was.</summary>
	public Task Wait() => _raised.Task;
}
