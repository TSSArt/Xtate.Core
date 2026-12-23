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

namespace Xtate.Persistence;

[Serializable]
public class ExternalServiceSuspendedException : OwnedXtateException
{
	public ExternalServiceSuspendedException() { }

	public ExternalServiceSuspendedException(string? message) : base(message) { }

	public ExternalServiceSuspendedException(string? message, Exception? innerException) : base(message, innerException) { }

	/// <summary>
	///     The result of a service that has ended, which its suspended state machine did not take any more: it gets the
	///     result after the resume. <see langword="null" /> when the service has not ended: it runs again.
	/// </summary>
	public DataModelValue? Result { get; init; }
}
