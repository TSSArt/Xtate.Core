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

namespace Xtate.StateMachineHost.Extensions;

public static class ExternalServiceStateExtensions
{
	extension(IExternalServiceState externalServiceState)
	{
		/// <summary>
		///     The value of <paramref name="property" /> that a run of this invoke recorded before; the first run records what
		///     <paramref name="read" /> returns. Called before the service changes anything, so a run after a restart knows
		///     where the earlier run began.
		/// </summary>
		public async ValueTask<DataModelValue> Remember([Localizable(false)] string property, Func<ValueTask<DataModelValue>> read)
		{
			Infra.Requires(read);

			if (externalServiceState.State[property] is { IsUndefined: false } recorded)
			{
				return recorded;
			}

			var value = await read().ConfigureAwait(false);

			await externalServiceState.SetStateProperty(property, value).ConfigureAwait(false);

			return value;
		}
	}
}
