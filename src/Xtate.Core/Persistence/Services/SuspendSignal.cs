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

namespace Xtate.Persistence.Services;

/// <summary>A suspend signal: the one of the host, and the one of each tree of state machines.</summary>
[InstantiatedByIoC]
public class SuspendSignal : IHostSuspendSignal, IHostSuspendControl
{
	/// <summary>Cancelled when the signal is given. Not disposed: a source without a timer holds nothing to release.</summary>
	private readonly CancellationTokenSource _signal = new();

#region Interface IHostSuspendControl

	/// <summary>Gives the signal; the registered actions are called once, the first time.</summary>
	public void Suspend() => _signal.Cancel();

#endregion

#region Interface ISuspendSignal

	public SuspendRegistration Register(Action action) => new(_signal.Token.Register(action));

	public bool IsSuspendRequested => _signal.IsCancellationRequested;

#endregion
}
