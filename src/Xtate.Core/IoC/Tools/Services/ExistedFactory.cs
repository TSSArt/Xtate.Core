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

namespace Xtate.IoC.Tools.Services;

/// <summary>
///     Makes <see cref="Existed{T}" />. Each call asks the scope that asked for the delegate, until that scope has created
///     the
///     service; then the service is kept. It never creates the service and never waits: a log record written while the
///     service is
///     being created or initialized gets <see langword="null" />, and a later record gets the service.
/// </summary>
/// <remarks>
///     Within a state machine the calls come one after another. The delegate of a service shared by the container can be
///     called
///     from several threads: nothing is locked, because the worst such calls do is ask the scope twice for the same
///     instance.
/// </remarks>
[InstantiatedByIoC]
public sealed class ExistedFactory<T> where T : class
{
	private Task<T?>? _initializing;

	private T? _service;

	public required IServiceProvider ServiceProvider { private get; [SetByIoC] init; }

	[CalledByIoC]
	public Existed<T> GetValueFunc() => GetValue;

	private T? GetValue()
	{
		if (_service is { } service)
		{
			return service;
		}

		// The service existed at an earlier call, but its initialization was still running.
		if (_initializing is { } initializing)
		{
			if (!initializing.IsCompleted)
			{
				return null;
			}

			_initializing = null;

			return initializing.Status == TaskStatus.RanToCompletion ? _service = initializing.Result : null;
		}

		var valueTask = ServiceProvider.GetServiceIfCreated<T>();

		if (valueTask.IsCompletedSuccessfully)
		{
			return _service = valueTask.Result;
		}

		_initializing = valueTask.AsTask();

		return null;
	}
}
