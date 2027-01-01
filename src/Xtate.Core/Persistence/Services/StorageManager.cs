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

using System.IO;
using Xtate.Interpreter;
using Xtate.StateMachine;

namespace Xtate.Persistence.Services;

public class StorageManager
{
	public required IStorageProvider StorageProvider { private get; [SetByIoC] init; }

	/// <summary>
	///     The state machine of the scope; <see langword="null" /> in a scope where no state machine runs, such as the
	///     one of the host.
	/// </summary>
	public required IStateMachineSessionId? StateMachineSessionId { private get; [SetByIoC] init; }

	/// <summary>
	///     The options of the scope: a state machine whose level is <see cref="PersistenceLevel.None" /> has storages in
	///     memory, which nobody finds after it.
	/// </summary>
	public required IPersistenceOptions? PersistenceOptions { private get; [SetByIoC] init; }

	public required Func<Stream, ValueTask<ITransactionalStorage>> StreamStorageFactory { private get; [SetByIoC] init; }

	/// <summary>A tree of state machines has one partition: what it keeps is removed as a whole when the root ends.</summary>
	private static string GetPartition(SessionId rootSessionId) => @"sm-" + rootSessionId;

	/// <summary>An invoked state machine has a section in the partition of its tree. What the root keeps is in none.</summary>
	private static string? GetSection(IStateMachineSessionId stateMachine) => stateMachine.SessionId == stateMachine.RootSessionId ? null : stateMachine.SessionId.Value;

	[CalledByIoC]
	public ValueTask<ITransactionalStorage> Factory(StorageType storageType) =>
		storageType switch
		{
			StorageType.StateMachineDefinition       => GetStateMachineStorage(key: @"smd"),
			StorageType.StateMachineContext          => GetStateMachineStorage(key: @"ctx"),
			StorageType.StateMachineIncomingEvents   => GetStateMachineStorage(key: @"evt"),
			StorageType.StateMachineScheduledEvents  => GetStateMachineStorage(key: @"sch"),
			StorageType.StateMachineExternalServices => GetStateMachineStorage(key: @"inv"),
			StorageType.StateMachineInvokeData       => GetStateMachineStorage(key: @"ivd"),
			StorageType.StateMachineRuntimeData      => GetStateMachineStorage(key: @"rtd"),
			StorageType.HostContext                  => StorageProvider.GetTransactionalStorage(partition: @"host", section: null, key: @"ctx"),
			StorageType.HostDirectory                => StorageProvider.GetTransactionalStorage(partition: @"host", section: null, key: @"dir"),
			StorageType.HostSuspendedEvents          => StorageProvider.GetTransactionalStorage(partition: @"host", section: null, key: @"sev"),
			_                                        => throw Infra.Unmatched(storageType)
		};

	/// <exception cref="InvalidOperationException">No state machine runs in the scope: it has no storage of one.</exception>
	private ValueTask<ITransactionalStorage> GetStateMachineStorage(string key)
	{
		if (StateMachineSessionId is not { SessionId: not null } stateMachine)
		{
			throw new InvalidOperationException(Resources.Exception_MissedSessionId);
		}

		return PersistenceOptions is { PersistenceLevel: PersistenceLevel.None }
			? StreamStorageFactory(new MemoryStream())
			: StorageProvider.GetTransactionalStorage(GetPartition(stateMachine.RootSessionId), GetSection(stateMachine), key);
	}

	/// <summary>
	///     The storage of what a root is started with again (<see cref="KeptRoot" />). It is opened by the host, not in the
	///     scope of the state machine: what the state machine may do is known only from it.
	/// </summary>
	public ValueTask<ITransactionalStorage> GetRootStorage(SessionId rootSessionId) => StorageProvider.GetTransactionalStorage(GetPartition(rootSessionId), section: null, key: @"sec");

	/// <summary>Removes what the state machine keeps, and with a root what all its tree keeps.</summary>
	public ValueTask RemoveStorage(IStateMachineSessionId stateMachine) => StorageProvider.RemoveAllTransactionalStorage(GetPartition(stateMachine.RootSessionId), GetSection(stateMachine));

	/// <summary>Removes what the tree of the root keeps.</summary>
	public ValueTask RemoveTree(SessionId rootSessionId) => StorageProvider.RemoveAllTransactionalStorage(GetPartition(rootSessionId), section: null);
}
