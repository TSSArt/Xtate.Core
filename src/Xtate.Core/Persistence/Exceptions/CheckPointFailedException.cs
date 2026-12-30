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

namespace Xtate.Persistence;

/// <summary>
///     A check point of a running state machine is not written. The storage holds the check point written before: a root
///     is kept and resumed from it by the next start of the host, an invoked machine ends with this error in its parent.
///     In a host on demand the whole tree is suspended and resumed, whichever of its machines it was.
/// </summary>
[Serializable]
public class CheckPointFailedException : PersistenceException
{
	public CheckPointFailedException() { }

	public CheckPointFailedException(string? message) : base(message) { }

	public CheckPointFailedException(string? message, Exception? innerException) : base(message, innerException) { }
}
