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

using System.Runtime.CompilerServices;

namespace Xtate.TaskMonitor;

public interface ITaskMonitor
{
	Task WaitAsync(Task task, CancellationToken token);

	Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token);

	ValueTask WaitAsync(ValueTask valueTask, CancellationToken token);

	ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token);

	void Forget(Task task, [CallerArgumentExpression(nameof(task))] string? operation = null);

	void Forget(ValueTask valueTask, [CallerArgumentExpression(nameof(valueTask))] string? operation = null);

	void Forget<TResult>(ValueTask<TResult> valueTask, [CallerArgumentExpression(nameof(valueTask))] string? operation = null);
}
