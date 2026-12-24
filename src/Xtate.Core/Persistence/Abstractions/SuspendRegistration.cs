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
///     An action registered with <see cref="ISuspendSignal.Register" />. Disposing it ends the registration: the action is
///     not called any more, and a call that is under way on another thread is waited for.
/// </summary>
public readonly struct SuspendRegistration(CancellationTokenRegistration registration) : IDisposable
{
#region Interface IDisposable

	// ReSharper disable once PossiblyImpureMethodCallOnReadonlyVariable
	public void Dispose() => registration.Dispose();

#endregion
}
