// Copyright © 2019-2027 Sergii Artemenko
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

using Xtate.Interpreter;
using Xtate.IoC.Options;
using Xtate.Security;
using Xtate.StateMachine;

namespace Xtate.Persistence.Services;

/// <summary>
///     What a root state machine was started with, kept in its storage: its permissions and the options it has of its
///     own. It is resumed with the same, whoever resumes it. A new root keeps them when it starts; a resumed root is
///     started with what is kept. The host reads and writes them, not the scope of the state machine: what the state
///     machine may do is known only from them. A state machine whose permissions are not kept is not resumed: nothing of
///     it is kept.
/// </summary>
[InstantiatedByIoC]
public class KeptRoot
{
	private const int PermissionsKey = 1;

	private const int PersistenceLevelKey = 2;

	private const int UnhandledErrorBehaviourKey = 3;

	private const int DestroyOnIdleTimeoutKey = 4;

	private const int SuspendOnIdleTimeoutKey = 5;

	private const int XIncludeAllowedKey = 6;

	private const int XIncludeMaxNestingLevelKey = 7;

	public required StorageManager StorageManager { private get; [SetByIoC] init; }

	/// <summary>The options of the host. A root that has the same does not keep them: it follows the host when it is resumed.</summary>
	public required IOptions<StateMachineOptions.StateMachineOptions> HostOptions { private get; [SetByIoC] init; }

	/// <summary>Whether a root of the session is kept: it was started and did not end.</summary>
	public async ValueTask<bool> IsKept(SessionId sessionId)
	{
		var storage = await StorageManager.GetRootStorage(sessionId).ConfigureAwait(false);

		await using (storage.ConfigureAwait(false))
		{
			return new Bucket(storage).TryGet(PermissionsKey, out int _);
		}
	}

	/// <summary>The new root of the session keeps what it starts with. Nothing is kept with the session yet.</summary>
	public async ValueTask Keep(SessionId sessionId, SecurityContext securityContext, StateMachineOptions.StateMachineOptions options)
	{
		var storage = await StorageManager.GetRootStorage(sessionId).ConfigureAwait(false);

		await using (storage.ConfigureAwait(false))
		{
			var bucket = new Bucket(storage);
			var host = HostOptions.Value;

			bucket.Add(PermissionsKey, (int)securityContext.Permissions);

			AddOwn(bucket, PersistenceLevelKey, options.PersistenceLevel, host.PersistenceLevel);
			AddOwn(bucket, UnhandledErrorBehaviourKey, options.UnhandledErrorBehaviour, host.UnhandledErrorBehaviour);
			AddOwn(bucket, DestroyOnIdleTimeoutKey, options.DestroyOnIdleTimeout.TotalMilliseconds, host.DestroyOnIdleTimeout.TotalMilliseconds);
			AddOwn(bucket, SuspendOnIdleTimeoutKey, options.SuspendOnIdleTimeout.TotalMilliseconds, host.SuspendOnIdleTimeout.TotalMilliseconds);
			AddOwn(bucket, XIncludeAllowedKey, options.XIncludeAllowed, host.XIncludeAllowed);
			AddOwn(bucket, XIncludeMaxNestingLevelKey, options.XIncludeMaxNestingLevel, host.XIncludeMaxNestingLevel);

			await storage.CheckPoint(level: 0).ConfigureAwait(false);
		}
	}

	/// <summary>The new root of the session is not kept: also the storage in which it was looked for is removed.</summary>
	public ValueTask Discard(SessionId sessionId) => StorageManager.RemoveTree(sessionId);

	private static void AddOwn<T>(Bucket bucket,
								  int key,
								  T own,
								  T host) where T : struct
	{
		if (!own.Equals(host))
		{
			bucket.Add(key, own);
		}
	}

	/// <summary>
	///     Gives the resumed root the options it keeps and returns the security context it is resumed with: the permissions
	///     it was started with; <see langword="null" /> when nothing is kept, because the state machine ended or never was.
	/// </summary>
	public async ValueTask<SecurityContext?> Restore(ResumedStateMachine resumedRoot)
	{
		var storage = await StorageManager.GetRootStorage(resumedRoot.SessionId).ConfigureAwait(false);

		await using (storage.ConfigureAwait(false))
		{
			var bucket = new Bucket(storage);

			if (!bucket.TryGet(PermissionsKey, out int permissions))
			{
				return null;
			}

			if (bucket.TryGet(PersistenceLevelKey, out PersistenceLevel persistenceLevel))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.PersistenceLevel = persistenceLevel);
			}

			if (bucket.TryGet(UnhandledErrorBehaviourKey, out UnhandledErrorBehaviour unhandledErrorBehaviour))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.UnhandledErrorBehaviour = unhandledErrorBehaviour);
			}

			if (bucket.TryGet(DestroyOnIdleTimeoutKey, out double destroyOnIdleTimeout))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.DestroyOnIdleTimeout = TimeSpan.FromMilliseconds(destroyOnIdleTimeout));
			}

			if (bucket.TryGet(SuspendOnIdleTimeoutKey, out double suspendOnIdleTimeout))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.SuspendOnIdleTimeout = TimeSpan.FromMilliseconds(suspendOnIdleTimeout));
			}

			if (bucket.TryGet(XIncludeAllowedKey, out bool xIncludeAllowed))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.XIncludeAllowed = xIncludeAllowed);
			}

			if (bucket.TryGet(XIncludeMaxNestingLevelKey, out int xIncludeMaxNestingLevel))
			{
				resumedRoot.Configure<StateMachineOptions.StateMachineOptions>(options => options.XIncludeMaxNestingLevel = xIncludeMaxNestingLevel);
			}

			return SecurityContext.Create((SecurityPermissions)permissions);
		}
	}
}
