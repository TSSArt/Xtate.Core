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
using Xtate.IoC.Tools;
using Xtate.Security;
using Xtate.StateMachine;

namespace Xtate.Persistence.Services;

/// <summary>
///     The permissions a root state machine was started with, kept in its storage: it is resumed with the same, whoever
///     resumes it. A new root keeps them when it starts; a resumed root is started with what is kept. The host reads and
///     writes them, not the scope of the state machine: what the state machine may do is known only from them. A state
///     machine whose permissions are not kept is not resumed: nothing of it is kept.
/// </summary>
[InstantiatedByIoC]
public class KeptPermissions
{
	private const int PermissionsKey = 1;

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	/// <summary>Whether a root of the session keeps its permissions: it was started and did not end.</summary>
	public async ValueTask<bool> AreKept(SessionId sessionId) => await Restore(sessionId).ConfigureAwait(false) is not null;

	/// <summary>The new root of the session keeps the permissions it starts with, in place of any kept with the session.</summary>
	public async ValueTask Keep(SessionId sessionId, SecurityContext securityContext)
	{
		var storage = await StorageManager.GetPermissionsStorage(sessionId).ConfigureAwait(false);

		await using (storage.ConfigureAwait(false))
		{
			new Bucket(storage).Add(PermissionsKey, (int)securityContext.Permissions);

			await storage.CheckPoint(level: 0).ConfigureAwait(false);
		}
	}

	/// <summary>
	///     The security context the root of the session is resumed with: the permissions it was started with;
	///     <see langword="null" /> when nothing is kept, because the state machine ended or never was.
	/// </summary>
	public async ValueTask<SecurityContext?> Restore(SessionId sessionId)
	{
		var storage = await StorageManager.GetPermissionsStorage(sessionId).ConfigureAwait(false);

		await using (storage.ConfigureAwait(false))
		{
			return new Bucket(storage).TryGet(PermissionsKey, out int permissions) ? SecurityContext.Create((SecurityPermissions)permissions) : null;
		}
	}
}
