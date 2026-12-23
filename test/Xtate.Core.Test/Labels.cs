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

using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Logging;

namespace Xtate.Core.Test;

/// <summary>
///     The labels of the &lt;log&gt; elements the machines of a test got to. A label can be held: its &lt;log&gt;
///     then waits.
/// </summary>
internal sealed class Labels : ILogController
{
	private readonly Signal _changed = new();

	private readonly List<string> _labels = [];

	private TaskCompletionSource? _gate;

	private string? _held;

#region Interface ILogController

	public async ValueTask Log(Level level, string? message, DataModelValue arguments)
	{
		Task? wait;

		lock (_labels)
		{
			_labels.Add(message ?? "");

			wait = message == _held ? _gate?.Task : null;
		}

		_changed.Raise();

		if (wait is not null)
		{
			await wait;
		}
	}

	public bool IsEnabled(Level level) => true;

#endregion

	public void Hold(string label)
	{
		lock (_labels)
		{
			_held = label;
			_gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		}
	}

	public void Release()
	{
		lock (_labels)
		{
			_held = null;
			_gate?.TrySetResult();
			_gate = null;
		}
	}

	public int Count(string label)
	{
		lock (_labels)
		{
			return _labels.Count(item => item == label);
		}
	}

	public override string ToString()
	{
		lock (_labels)
		{
			return string.Join(separator: ", ", _labels);
		}
	}

	public Task WaitForAny(params string[] labels) => _changed.WaitFor(() => labels.Any(label => Count(label) > 0), () => $"any of '{string.Join(separator: "', '", labels)}'. Labels: {this}");

	public Task WaitFor(string label, int count) => _changed.WaitFor(() => Count(label) >= count, () => $"'{label}' #{count}. Labels: {this}");
}
