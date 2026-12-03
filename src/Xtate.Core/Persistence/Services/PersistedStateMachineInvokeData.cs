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
///     The invoke data of a persisted state machine: every change is written before it can be read, and a resumed machine
///     reads them back. The invoke data a machine inherited are stored with its definition, so this storage holds only
///     changes.
/// </summary>
[InstantiatedByIoC]
public class PersistedStateMachineInvokeData : StateMachineInvokeData, IAsyncInitialization
{
	private readonly Bucket _bucket;

	private readonly AsyncInit<PersistedStateMachineInvokeData> _init = new(invokeData => invokeData.Init());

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
		if (_bucket.GetDataModelValue(Key.InvokeData) is { Type: DataModelValueType.List } stored)
		{
			Restore(stored.AsConstant().AsList());

			await Storage.Shrink().ConfigureAwait(false);
		}
	}

	protected override async ValueTask Store(DataModelList invokeData)
	{
		_bucket.RemoveSubtree(Bucket.RootKey);
		_bucket.AddDataModelValue(Key.InvokeData, new DataModelValue(invokeData));

		await Storage.CheckPoint(level: 0).ConfigureAwait(false);
	}
}
