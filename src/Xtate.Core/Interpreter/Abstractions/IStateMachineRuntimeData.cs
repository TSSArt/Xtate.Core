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

using System.ComponentModel;
using Xtate.DataTypes;

namespace Xtate.Interpreter;

/// <summary>
///     Key-values the runtime keeps for the C# code working for a tree of state machines: the services of its invokes. No
///     machine sees them: they are not in the <c>_x</c> data model. A machine started by the host or by
///     <c>&lt;start&gt;</c> gets a new, empty object; every machine it invokes, directly or below, works on that same
///     object, not on a copy. A persisted tree keeps them across a restart, and they are removed with the machine that
///     owns them.
/// </summary>
public interface IStateMachineRuntimeData
{
	/// <summary>
	///     An object (a constant <see cref="DataModelList" />) or <see cref="DataModelValue.Undefined" /> when nothing was
	///     set.
	/// </summary>
	DataModelValue RuntimeData { get; }

	/// <summary>
	///     Sets one property to <paramref name="value" />, keeping the others. The new value is seen once it is stored: for a
	///     persisted machine, after it was written.
	/// </summary>
	ValueTask SetProperty([Localizable(false)] string property, DataModelValue value);

	/// <summary>
	///     Replaces one property with the value <paramref name="update" /> makes of its current value (
	///     <see cref="DataModelValue.Undefined" /> when it was not set), keeping the others. Changes are applied one after the
	///     other, so no other change runs between the read and the write, and <paramref name="update" /> is called once. The
	///     new value is seen once it is stored: for a persisted machine, after it was written. When <paramref name="update" />
	///     throws, nothing changes.
	/// </summary>
	ValueTask UpdateProperty([Localizable(false)] string property, Func<DataModelValue, DataModelValue> update);
}
