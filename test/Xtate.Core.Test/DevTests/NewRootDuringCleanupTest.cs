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

using System.IO;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.IoC;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     A session is started again while the state machine that had it is being cleaned up. The new start looks
///     whether the session is kept and has the storage open then, which a file allows to one only: were the removal
///     to fail, the session of a state machine that ended would be refused for ever.
/// </summary>
[TestClass]
public class NewRootDuringCleanupTest
{
	private const string Ends = """
								<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null"><final /></scxml>
								""";

	[TestMethod]
	[Timeout(30000)]
	public async Task StartDuringTheCleanup_DoesNotKeepTheSessionForEver()
	{
		var sessionId = SessionId.FromString(@"started-during-cleanup");
		var storage = new ExclusiveStorage();

		await using var container = Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																									 {
																										 services.AddConstant<IStorageProvider>(storage);
																										 services.AddConstant(
																											 Mock.Of<IPersistenceOptions>(options =>
																												 options.PersistenceLevel == PersistenceLevel.StableState));
																										 services.AddConstant<ILogController>(new Labels());
																									 });
		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		Task? during = null;
		storage.OnRemove = () => during = Start().AsTask();

		try
		{
			await (await Start()).GetResult();
		}
		catch (IOException)
		{
			// The cleanup failed: whether the session is free is asked next.
		}

		try
		{
			await during!;
		}
		catch (InvalidOperationException)
		{
			// Refused, as the session was still kept.
		}

		// Whatever came of the start in between, the session is free once its state machine has ended.
		await scopeManager.WaitAll();
		await Start();

		ValueTask<StateMachineResult> Start() => scopeManager.Start(new ScxmlStringStateMachine(Ends) { SessionId = sessionId }, SecurityContext.Standard);
	}

	/// <summary>As the files: a partition is not removed while one of its storages that the host looks into is open.</summary>
	private sealed class ExclusiveStorage : IStorageProvider
	{
		private readonly StateMachinePersistenceTest.TestStorage _storage = new();

		private bool _isOpen;

		private TaskCompletionSource? _removing;

		/// <summary>Called once, when a partition is about to be removed.</summary>
		public Action? OnRemove { get; set; }

	#region Interface IStorageProvider

		public async ValueTask<ITransactionalStorage> GetTransactionalStorage(string? partition, string? section, string key)
		{
			if (key == @"sec" && _removing is { } removing)
			{
				_isOpen = true;

				await removing.Task;
			}

			return await _storage.GetTransactionalStorage(partition, section, key);
		}

		public ValueTask RemoveTransactionalStorage(string? partition, string? section, string key) => _storage.RemoveTransactionalStorage(partition, section, key);

		public async ValueTask RemoveAllTransactionalStorage(string? partition, string? section)
		{
			if (OnRemove is { } onRemove)
			{
				OnRemove = null;

				_removing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

				onRemove();

				var removing = _removing;
				_removing = null;

				try
				{
					if (_isOpen)
					{
						throw new IOException("The storage is open.");
					}
				}
				finally
				{
					removing.SetResult();
				}
			}

			await _storage.RemoveAllTransactionalStorage(partition, section);
		}

	#endregion
	}
}
