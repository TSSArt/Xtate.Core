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

namespace Xtate.Security;

/// <summary>
///     The permissions of a state machine. Immutable. Every state machine runs in a service scope that holds its context:
///     the machine, its actions, its I/O processors, its resource loaders and everything it invokes get the same instance
///     from the scope. Outside any state machine the context is the one of the host: <see cref="FullAccess" />.
/// </summary>
public sealed class SecurityContext
{
	/// <summary>
	///     Every permission that exists: the named values of <see cref="SecurityPermissions" /> without
	///     <see cref="SecurityPermissions.All" />.
	/// </summary>
	private static readonly SecurityPermissions DefinedPermissions = GetDefinedPermissions();

	private SecurityContext(SecurityPermissions permissions) => Permissions = permissions;

	public SecurityPermissions Permissions { get; }

	/// <summary>Everything. The host itself and a state machine started as trusted.</summary>
	public static SecurityContext FullAccess { get; } = new(SecurityPermissions.All);

	/// <summary>
	///     A state machine that reaches outside the process (documents from files and the web, events out, the network
	///     services) but does not touch other state machines: it starts none, destroys none and sends to no other session.
	/// </summary>
	public static SecurityContext Standard { get; } =
		new(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.LoadExternalResources | SecurityPermissions.SendExternalEvents | SecurityPermissions.InvokeNetworkServices);

	/// <summary>
	///     A state machine that reaches nothing outside the process and no other state machine by itself: no document from a
	///     file or the web, no event out or to another session, no network service, no start and no destroy. The default.
	/// </summary>
	public static SecurityContext Restricted { get; } = new(SecurityPermissions.RunIoBoundTasks);

	/// <summary>Nothing.</summary>
	public static SecurityContext NoAccess { get; } = new(SecurityPermissions.None);

	/// <summary>
	///     The context with <paramref name="permissions" />, for example the one a persisted state machine was started
	///     with. Only <see cref="SecurityPermissions.All" /> grants a permission added later: a bit of any other value that
	///     is no permission is dropped.
	/// </summary>
	public static SecurityContext Create(SecurityPermissions permissions)
	{
		if (permissions == SecurityPermissions.All)
		{
			return FullAccess;
		}

		var defined = permissions & DefinedPermissions;

		return defined == SecurityPermissions.None ? NoAccess : new SecurityContext(defined);
	}

	/// <summary>The context has all of <paramref name="permissions" />.</summary>
	public bool IsGranted(SecurityPermissions permissions) => (Permissions & permissions) == permissions;

	/// <summary>Refuses an operation that needs <paramref name="permissions" /> when the context does not have all of them.</summary>
	/// <exception cref="StateMachineSecurityException">A permission is missing.</exception>
	public void Demand(SecurityPermissions permissions)
	{
		if (!IsGranted(permissions))
		{
			throw new StateMachineSecurityException(Res.Format(Resources.Exception_AccessDeniedPermissionRequired, permissions & ~Permissions));
		}
	}

	/// <summary>
	///     The context with the permissions that both this one and <paramref name="limit" /> have: never more than
	///     either.
	/// </summary>
	public SecurityContext Restrict(SecurityContext limit)
	{
		Infra.Requires(limit);

		return Create(Permissions & limit.Permissions);
	}

	/// <summary>
	///     The context of a state machine that a holder of this context starts: what is <paramref name="requested" />, but
	///     never more than the starter has itself.
	/// </summary>
	/// <exception cref="StateMachineSecurityException">
	///     The context has no
	///     <see cref="SecurityPermissions.StartStateMachines" />.
	/// </exception>
	public SecurityContext CreateForStartedStateMachine(SecurityContext requested)
	{
		Demand(SecurityPermissions.StartStateMachines);

		return Restrict(requested);
	}

	public override string ToString() => Permissions.ToString();

	private static SecurityPermissions GetDefinedPermissions()
	{
		var defined = SecurityPermissions.None;

		foreach (SecurityPermissions permission in Enum.GetValues(typeof(SecurityPermissions)))
		{
			if (permission != SecurityPermissions.All)
			{
				defined |= permission;
			}
		}

		return defined;
	}
}
