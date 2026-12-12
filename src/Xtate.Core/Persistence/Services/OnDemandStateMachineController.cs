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

using Xtate.Interpreter;

namespace Xtate.Persistence.Services;

/// <summary>
///     A state machine of a tree that suspends itself. The controller tells the tree when the machine is built, and
///     keeps a machine that is being destroyed from being suspended instead. Whether the machine has nothing to do its
///     queue and its scheduler tell the tree themselves.
/// </summary>
[InstantiatedByIoC]
public class OnDemandStateMachineController : PersistedStateMachineController, ISuspendReadiness
{
	private volatile bool _destroying;

	public required IStateMachineSessionId StateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>The tree the machine entered before it was built; it is the same for the whole stay of the machine in memory.</summary>
	public required StateMachineTree StateMachineTree { private get; [SetByIoC] init; }

#region Interface ISuspendReadiness

	/// <summary>A machine that is being destroyed is not suspended instead, though it still looks as if it waited.</summary>
	public bool CanSuspend() => !_destroying;

#endregion

	public override ValueTask Destroy(Exception? reason = null)
	{
		_destroying = true;
		StateMachineTree.NoteActivity();

		return base.Destroy(reason);
	}

	/// <summary>The machine is in its tree before it is built; once it is built, the tree may ask it.</summary>
	protected override async ValueTask Start()
	{
		var sessionId = StateMachineSessionId.SessionId;

		StateMachineTree.Join(sessionId, this);

		await base.Start().ConfigureAwait(false);

		StateMachineTree.MachineBuilt(sessionId);
	}
}
