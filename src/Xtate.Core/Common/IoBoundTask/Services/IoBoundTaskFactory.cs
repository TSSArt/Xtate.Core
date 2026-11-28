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

namespace Xtate.IoBoundTask.Services;

/// <summary>The task factory every <see cref="IIoBoundTask" /> gives out: the same options, whatever the scheduler.</summary>
public static class IoBoundTaskFactory
{
	/// <summary>
	///     <see cref="TaskCreationOptions.RunContinuationsAsynchronously" />: the code that awaits the task does not continue
	///     on
	///     the I/O-bound thread and does not hold its worker slot. <see cref="TaskCreationOptions.HideScheduler" />: a task
	///     started inside the work goes to the default scheduler, not to the I/O-bound one.
	///     <see cref="TaskCreationOptions.DenyChildAttach" />: no task attaches itself to the work as a child.
	/// </summary>
	private const TaskCreationOptions CreationOptions = TaskCreationOptions.DenyChildAttach | TaskCreationOptions.HideScheduler | TaskCreationOptions.RunContinuationsAsynchronously;

	public static TaskFactory Create(IoBoundTaskScheduler scheduler)
	{
		Infra.Requires(scheduler);

		return new TaskFactory(CancellationToken.None, CreationOptions, TaskContinuationOptions.None, scheduler);
	}
}
