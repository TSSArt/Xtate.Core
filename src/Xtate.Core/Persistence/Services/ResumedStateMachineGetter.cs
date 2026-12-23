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

using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.StateMachine;

namespace Xtate.Persistence.Services;

public class ResumedStateMachineGetter
{
	/// <summary>The kept definition, read only when the machine is asked for: a container that has the machine does not ask.</summary>
	private readonly byte[]? _definition;

	private readonly Func<ReadOnlyMemory<byte>, InMemoryStorage> _storageFactory;

	private readonly IStateMachineArguments _stateMachineArguments;

	private readonly IStateMachineLocation _stateMachineLocation;

	public ResumedStateMachineGetter(IStateMachineSessionId sessionId,
									 IStorage storage,
									 Func<ReadOnlyMemory<byte>, InMemoryStorage> storageFactory,
									 ResumedStateMachineData data)
	{
		_storageFactory = storageFactory;

		try
		{
			var bucket = new Bucket(storage);

			// What a state machine kept always has its version and session: a storage without them is not one of its.
			if (!bucket.TryGet(Key.Version, out int version))
			{
				throw new PersistenceException(Resources.Exception_IncorrectDataFormat);
			}

			if (version != 1)
			{
				throw new PersistenceException(Resources.Exception_PersistedStateCantBeReadUnsupportedVersion);
			}

			var storedSessionId = bucket.GetSessionId(Key.SessionId) ?? throw new PersistenceException(Resources.Exception_IncorrectDataFormat);

			if (storedSessionId != sessionId.SessionId)
			{
				throw new PersistenceException(Resources.Exception_PersistedStateCantBeReadStoredAndProvidedSessionIdsDoesNotMatch);
			}

			_stateMachineLocation = new Location(bucket.GetUri(Key.Location));

			_stateMachineArguments = new Arguments(bucket.GetDataModelValue(Key.Arguments));

			data.HostData = StateMachineHostData.Combine(bucket.GetDataModelValue(Key.HostData), DataModelValue.Undefined);

			data.InheritedInvokeData = bucket.GetDataModelValue(Key.InvokeData);

			_definition = bucket.TryGet(Key.StateMachineDefinition, out var memory) ? memory.ToArray() : null;
		}
		finally
		{
			storage.Dispose();
		}
	}

	[CalledByIoC]
	public IStateMachine GetStateMachine() =>
		_definition is not null
			? new StateMachineReader().Build(new Bucket(_storageFactory(_definition)))
			: throw new PersistenceException(Resources.Exception_StateMachineDefinitionIsMissing);

	[CalledByIoC]
	public IStateMachineLocation GetStateMachineLocation() => _stateMachineLocation;

	[CalledByIoC]
	public IStateMachineArguments GetStateMachineArguments() => _stateMachineArguments;

	private class Location(Uri? location) : IStateMachineLocation
	{
	#region Interface IStateMachineLocation

		Uri? IStateMachineLocation.Location => location;

	#endregion
	}

	private class Arguments(DataModelValue arguments) : IStateMachineArguments
	{
	#region Interface IStateMachineArguments

		DataModelValue IStateMachineArguments.Arguments => arguments;

	#endregion
	}
}
