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
using Xtate.Interpreter.Services;
using Xtate.IoC;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;

namespace Xtate.Persistence.Services;

/// <summary>
///     The runtime data of a persisted tree of state machines, stored with the machine that owns it: every change is
///     written
///     before it can be read, and the resumed owner reads them back before the machines it invoked resume.
/// </summary>
[InstantiatedByIoC]
public class PersistedStateMachineRuntimeData : StateMachineRuntimeData, IAsyncInitialization
{
	private readonly Bucket _bucket;

	private readonly AsyncInit<PersistedStateMachineRuntimeData> _init = new(runtimeData => runtimeData.Init());

	public required ITransactionalStorage Storage
	{
		private get;
		[SetByIoC]
		init
		{
			_bucket = new Bucket(value);
			field = value;
		}
	}

#region Interface IAsyncInitialization

	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

	private async ValueTask Init()
	{
		if (_bucket.GetDataModelValue(Key.RuntimeData) is { Type: DataModelValueType.List } stored)
		{
			Restore(stored);

			await Storage.Shrink().ConfigureAwait(false);
		}
	}

	protected override async ValueTask Store(DataModelList runtimeData)
	{
		_bucket.RemoveSubtree(Bucket.RootKey);
		_bucket.AddDataModelValue(Key.RuntimeData, new DataModelValue(runtimeData));

		await Storage.CheckPoint(level: 0).ConfigureAwait(false);
	}
}
