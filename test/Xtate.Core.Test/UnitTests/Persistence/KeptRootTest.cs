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

using System.Reflection;
using Xtate.Core.Test.DevTests;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.Persistence;
using Xtate.Persistence.Services;
using Xtate.Security;
using Xtate.StateMachine;
using Options = Xtate.StateMachineOptions.StateMachineOptions;
using HostOptions = Xtate.IoC.Options.IOptions<Xtate.StateMachineOptions.StateMachineOptions>;

namespace Xtate.Core.Test.UnitTests.Persistence;

[TestClass]
public class KeptRootTest
{
	/// <summary>An option that is added and not kept would be lost at a resume, and nothing would tell it.</summary>
	[TestMethod]
	public async Task EveryOptionOfARoot_IsGivenBackToTheResumedOne()
	{
		var own = new Options
				  {
					  PersistenceLevel = PersistenceLevel.Transition,
					  UnhandledErrorBehaviour = UnhandledErrorBehaviour.IgnoreError,
					  DestroyOnIdleTimeout = TimeSpan.FromMinutes(5),
					  SuspendOnIdleTimeout = TimeSpan.FromSeconds(7),
					  XIncludeAllowed = true,
					  XIncludeMaxNestingLevel = 3
				  };
		var host = new Options();
		var sessionId = SessionId.FromString("kept-root-options");
		var keptRoot = new KeptRoot
					   {
						   StorageManager = new StorageManager
											{
												StorageProvider = new StateMachinePersistenceTest.TestStorage(),
												StateMachineSessionId = null,
												PersistenceOptions = null,
												StreamStorageFactory = _ => throw new NotSupportedException()
											},
						   HostOptions = Mock.Of<HostOptions>(options => options.Value == host)
					   };

		await keptRoot.Keep(sessionId, SecurityContext.Standard, own);

		var resumedRoot = new ResumedStateMachine(sessionId);
		await keptRoot.Restore(resumedRoot);

		await using var container = Container.Create(services =>
													 {
														 services.AddModule<OptionsModule>();
														 resumedRoot.AddServices(services);
													 });
		var restored = (await container.GetRequiredService<HostOptions>()).Value;

		foreach (var property in typeof(Options).GetProperties(BindingFlags.Public | BindingFlags.Instance))
		{
			// A new option needs a value here that differs from the default.
			Assert.AreNotEqual(property.GetValue(host), property.GetValue(own), property.Name);
			Assert.AreEqual(property.GetValue(own), property.GetValue(restored), property.Name);
		}
	}
}
