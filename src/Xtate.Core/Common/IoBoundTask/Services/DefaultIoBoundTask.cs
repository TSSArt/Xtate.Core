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

using Xtate.Logging;

namespace Xtate.IoBoundTask.Services;

[InstantiatedByIoC]
public class DefaultIoBoundTask : IIoBoundTask
{
	/// <summary>Passed to the scheduler, which is not made by the container and writes its failures with it.</summary>
	public required ILogger<IoBoundTaskScheduler> SchedulerLogger { private get; [SetByIoC] init; }

#region Interface IIoBoundTask

	public TaskFactory Factory => field ??= IoBoundTaskFactory.Create(new IoBoundTaskScheduler(logger: SchedulerLogger));

#endregion
}
