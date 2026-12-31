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

using System.Globalization;
using Xtate.DataModel;
using Xtate.DataTypes;

namespace Xtate.Interpreter.Extensions;

internal static class DataModelHandlerExtensions
{
	extension(IDataModelHandler? dataModelHandler)
	{
		/// <summary>
		///     The value as text for a log record: in the language of the data model when it can be written there. JSON and XML
		///     cannot express every value, such as a list that contains itself.
		/// </summary>
		public string ToLogText(DataModelValue value)
		{
			if (dataModelHandler is not null)
			{
				try
				{
					return dataModelHandler.ConvertToText(value);
				}
				catch (Exception)
				{
					// The record gets the text below instead of losing this property and those after it.
				}
			}

			return value.ToString(CultureInfo.InvariantCulture);
		}
	}
}
