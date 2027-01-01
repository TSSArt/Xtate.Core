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

using System.Diagnostics;
using Xtate.Class;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Services;

namespace Xtate.Persistence.Services;

/// <summary>
///     What the scope managers of persisted state machines have in common: how the host is suspended, and which
///     machine they start.
/// </summary>
public abstract class PersistedStateMachineScopeManagerBase : StateMachineScopeManager, IPersistedStateMachineScopeManager
{
	private const int SuspendRequestedEventId = 15501;

	private const int SuspendFailedEventId = 15502;

	private const int SuspendedEventId = 15503;

	private const int RootNotKeptEventId = 15504;

	public required IHostSuspendControl HostSuspendControl { private get; [SetByIoC] init; }

	public required StateMachineTreeCollection StateMachineTreeCollection { protected get; [SetByIoC] init; }

	public required KeptRoot KeptRoot { protected get; [SetByIoC] init; }

	public required ILogger<PersistedStateMachineScopeManagerBase> LoggerPersistence { private get; [SetByIoC] init; }

#region Interface IPersistedStateMachineScopeManager

	public abstract ValueTask ResumeAll();

	public virtual async ValueTask SuspendAll()
	{
		var started = Stopwatch.GetTimestamp();
		var count = CountInMemory;

		HostSuspendControl.Suspend();

		// Directly after the suspend: a machine that ends during the write must be in the wait.
		var waitAll = WaitAll().AsTask();

		if (LoggerPersistence.IsEnabled(Level.Info))
		{
			await LoggerPersistence.Write(Level.Info, SuspendRequestedEventId, $@"Suspend of the state machines of the host is requested. Count: [{count:@count}].").ConfigureAwait(false);
		}

		try
		{
			await waitAll.ConfigureAwait(false);
		}
		catch when (waitAll.Exception is { } ex)
		{
			// Each machine that failed is reported by its own record; this one tells that the suspend of the host was not clean.
			if (LoggerPersistence.IsEnabled(Level.Error))
			{
				var failed = ex.Flatten().InnerExceptions.Count(static e => !IsEndBySuspend(e));

				if (failed > 0)
				{
					await LoggerPersistence.Write(Level.Error, SuspendFailedEventId, $@"State machines failed instead of suspending. Failed: [{failed:@failed}].", ex).ConfigureAwait(false);
				}
			}

			ex.Handle(IsEndBySuspend);
		}

		if (LoggerPersistence.IsEnabled(Level.Info))
		{
			var duration = ElapsedSince(started);

			await LoggerPersistence.Write(Level.Info, SuspendedEventId, $@"State machines of the host are suspended. Duration: [{duration:@duration}].").ConfigureAwait(false);
		}
	}

#endregion

	/// <summary>
	///     How a state machine ends when the host is suspended: it is suspended, or destroyed when it is not kept. One that
	///     another host has needs nothing of this host.
	/// </summary>
	private static bool IsEndBySuspend(Exception exception) =>
		exception is StateMachineSuspendedException or StateMachineDestroyedException { IsRequested: true } || StorageLockedException.IsCauseOf(exception);

	/// <summary>
	///     The state machines are suspended, not ended, so nothing of them is deleted. Nobody waits for them here: the
	///     owner of the host calls <see cref="SuspendAll" /> before it disposes the host, to have their storages closed.
	/// </summary>
	protected override void EndAll() => HostSuspendControl.Suspend();

	/// <summary>
	///     The new root keeps what it starts with, unless its own options turn persistence off
	///     (<see cref="PersistenceLevel.None" />): nothing resumes it then.
	/// </summary>
	/// <returns>Whether the root is kept.</returns>
	protected async ValueTask<bool> TryKeep(IServiceProvider serviceProvider, SessionId sessionId)
	{
		if (await serviceProvider.GetService<IPersistenceOptions>().ConfigureAwait(false) is { PersistenceLevel: PersistenceLevel.None })
		{
			await KeptRoot.Discard(sessionId).ConfigureAwait(false);

			await LoggerPersistence.Write(
									   Level.Info, RootNotKeptEventId,
									   $@"State machine is not kept: persistence is off for it. It ends with a suspend of the host. SessionId: [{sessionId:@sessionId}].")
								   .ConfigureAwait(false);

			return false;
		}

		var securityContext = await serviceProvider.GetRequiredService<SecurityContext>().ConfigureAwait(false);
		var options = await serviceProvider.GetRequiredService<IOptions<StateMachineOptions.StateMachineOptions>>().ConfigureAwait(false);

		await KeptRoot.Keep(sessionId, securityContext, options.Value).ConfigureAwait(false);

		return true;
	}

	/// <summary>
	///     Gives a resumed root what it keeps: its options, and the permissions it runs with, which are not those of whoever
	///     resumes it. Nothing is kept for a root that ended, never was, or lost its storage: it is not resumed
	///     (<see cref="Forget" />).
	/// </summary>
	/// <returns><see langword="null" /> when nothing is kept for the root: it is not to be resumed.</returns>
	protected async ValueTask<SecurityContext?> Restore(ResumedStateMachine resumedRoot)
	{
		if (await KeptRoot.Restore(resumedRoot).ConfigureAwait(false) is { } securityContext)
		{
			return securityContext;
		}

		await Forget(resumedRoot.SessionId).ConfigureAwait(false);

		return null;
	}

	/// <summary>Waits until the tree the session belongs to ended. One whose machine is in memory is not waited for.</summary>
	protected async ValueTask WaitForPreviousStay(SessionId sessionId)
	{
		while (!IsInMemory(sessionId) && StateMachineTreeCollection.Find(sessionId) is { } previousStay)
		{
			await previousStay.Ended.ConfigureAwait(false);
		}
	}

	protected override string GetOutcome(Exception? exception) => exception is StateMachineSuspendedException ? @"suspended" : base.GetOutcome(exception);

	/// <summary>The level of the machine is applied here.</summary>
	protected override ValueTask WarnOfUnusedPersistence(IServiceProvider serviceProvider, SessionId sessionId) => default;

	/// <summary>Nothing is kept for the root: whoever lists it as one to resume is told so, and the log tells it.</summary>
	protected abstract ValueTask Forget(SessionId sessionId);

	/// <summary>The time since a <see cref="Stopwatch.GetTimestamp" /> reading.</summary>
	protected static TimeSpan ElapsedSince(long timestamp) => TimeSpan.FromSeconds((double)(Stopwatch.GetTimestamp() - timestamp) / Stopwatch.Frequency);

	/// <summary>Whether no state machine invoked this one: it is the root of its tree of state machines.</summary>
	protected static bool IsRoot(StateMachineClass stateMachineClass) => stateMachineClass is not IInvokedStateMachine;

	/// <summary>Whether the machine goes on from what was kept of it, rather than starting anew.</summary>
	protected static bool IsResumed(StateMachineClass stateMachineClass) => stateMachineClass is ResumedStateMachine;
}
