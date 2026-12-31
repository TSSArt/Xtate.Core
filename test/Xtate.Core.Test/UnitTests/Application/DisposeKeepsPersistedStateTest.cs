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
using Xtate.Interpreter;
using Xtate.Persistence;
using Xtate.StateMachine;
using Xtate.StateMachineHost.Services;

namespace Xtate.Core.Test.UnitTests.Application;

/// <summary>An application that is disposed without a stop or a suspend leaves complete and closed files to the next one.</summary>
[TestClass]
public class DisposeKeepsPersistedStateTest
{
	private const int MachineCount = 20;

	private const string Waiting = """
								   <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="s">
								     <state id="s"><transition event="never" target="f" /></state>
								     <final id="f" />
								   </scxml>
								   """;

	[TestMethod]
	[Timeout(60000)]
	public async Task NextApplicationStartedAtOnce_ResumesTheStateMachines()
	{
		var directory = Path.Combine(Path.GetTempPath(), "xtate-dispose-" + Guid.NewGuid().ToString("N"));

		try
		{
			var first = await Start(directory);
			var results = new StateMachineResult[MachineCount];

			for (var i = 0; i < MachineCount; i++)
			{
				results[i] = await first.StartStateMachine(Waiting, sessionId: SessionId.FromString("machine-" + i));
			}

			await first.DisposeAsync();

			// The result is known at the end of the disposal: nothing of the application works after it.
			foreach (var result in results)
			{
				var task = result.GetResult().AsTask();

				Assert.IsTrue(task.IsCompleted, message: "A state machine is still in memory after the disposal.");
				await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => task);
			}

			await using var second = await Start(directory);

			for (var i = 0; i < MachineCount; i++)
			{
				// The session is taken: the state machine was resumed.
				var sessionId = SessionId.FromString("machine-" + i);
				await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await second.StartStateMachine(Waiting, sessionId: sessionId));
			}

			await second.Stop();
		}
		finally
		{
			if (Directory.Exists(directory))
			{
				Directory.Delete(directory, recursive: true);
			}
		}
	}

	/// <summary>Options of the machine alone: persistence is off for it, while the application keeps the others.</summary>
	[TestMethod]
	[Timeout(60000)]
	public async Task MachineStartedWithoutPersistence_IsDestroyedByTheDisposal_AndTheOthersAreKept()
	{
		var directory = Path.Combine(Path.GetTempPath(), "xtate-machine-options-" + Guid.NewGuid().ToString("N"));

		try
		{
			var first = await Start(directory);
			var kept = await first.StartStateMachine(Waiting, sessionId: SessionId.FromString("kept"));
			var notKept = await first.StartStateMachine(Waiting, sessionId: SessionId.FromString("not-kept"), configureOptions: static options => options.PersistenceLevel = PersistenceLevel.None);

			Assert.IsTrue(Directory.Exists(Path.Combine(directory, path2: "sm-kept")));
			Assert.IsFalse(Directory.Exists(Path.Combine(directory, path2: "sm-not-kept")));

			await first.DisposeAsync();

			await Assert.ThrowsExactlyAsync<StateMachineSuspendedException>(() => kept.GetResult().AsTask());
			await Assert.ThrowsAsync<StateMachineDestroyedException>(() => notKept.GetResult().AsTask());

			await using var second = await Start(directory);

			await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await second.StartStateMachine(Waiting, sessionId: SessionId.FromString("kept")));
			await second.StartStateMachine(Waiting, sessionId: SessionId.FromString("not-kept"));

			await second.Stop();
		}
		finally
		{
			if (Directory.Exists(directory))
			{
				Directory.Delete(directory, recursive: true);
			}
		}
	}

	private static ValueTask<XtateApplication> Start(string directory) =>
		XtateApplication.CreateBuilder()
						.Configure<XtateApplicationOptions>(options =>
															{
																options.PersistenceLevel = PersistenceLevel.StableState;
																options.PersistenceDirectory = directory;
															})
						.Start();
}
