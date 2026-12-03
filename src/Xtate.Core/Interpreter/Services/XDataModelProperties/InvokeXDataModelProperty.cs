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

namespace Xtate.Interpreter.Services;

/// <summary>
///     <c>_x.invoke</c>: the invoke data of the machine (<see cref="IStateMachineInvokeData" />), read-only. Read anew at
///     every access: a service may change them while the machine runs.
/// </summary>
[InstantiatedByIoC]
public class InvokeXDataModelProperty : IXDataModelProperty
{
	public required IStateMachineInvokeData StateMachineInvokeData { private get; [SetByIoC] init; }

#region Interface IXDataModelProperty

	public string Name => @"invoke";

	public DataModelValue Value => new(new Current(StateMachineInvokeData));

#endregion

	private sealed class Current(IStateMachineInvokeData invokeData) : ILazyValue
	{
	#region Interface ILazyValue

		public DataModelValue Value => invokeData.InvokeData;

	#endregion
	}
}
