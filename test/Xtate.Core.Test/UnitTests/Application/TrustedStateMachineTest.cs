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

using System.IO;
using System.Xml;
using Xtate.Actions.System;
using Xtate.DataModel;
using Xtate.IoC;
using Xtate.Security;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Application;

/// <summary>
///     A machine the host starts as trusted may start other machines (<c>&lt;start&gt;</c>); one started restricted,
///     the default, may not. The child is loaded from a file and reports to the session that started it, so it is started
///     with those permissions (and the I/O-bound threads the file loader works on).
/// </summary>
[TestClass]
public class TrustedStateMachineTest
{
	private static string _directory = null!;

	private static string _parent = null!;

	private static Uri ParentLocation => new(Path.Combine(_directory, path2: "parent.scxml"));

	[ClassInitialize]
	public static void ClassInitialize(TestContext _)
	{
		_directory = Path.Combine(Path.GetTempPath(), "xtate-trusted-" + Guid.NewGuid().ToString("N"));

		Directory.CreateDirectory(_directory);

		// The child tells the session that started it that it runs.
		File.WriteAllText(
			Path.Combine(_directory, path2: "child.scxml"), contents: """
																	  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="done">
																	    <final id="done">
																	      <onentry><send event="child.up" target="#_scxml_parent" /></onentry>
																	    </final>
																	  </scxml>
																	  """);

		_parent = """
				  <scxml xmlns="http://www.w3.org/2005/07/scxml" xmlns:sys="http://xtate.net/scxml/system" version="1.0" datamodel="null" initial="starting">
				    <state id="starting">
				      <onentry><sys:start url="child.scxml" permissions="RunIoBoundTasks LoadExternalResources SendEventsToSessions" /></onentry>
				      <transition event="child.up" target="started" />
				      <transition event="error.execution" target="denied" />
				    </state>
				    <final id="started"><donedata><content>started</content></donedata></final>
				    <final id="denied"><donedata><content>denied</content></donedata></final>
				  </scxml>
				  """;
	}

	[ClassCleanup]
	public static void ClassCleanup() => Directory.Delete(_directory, recursive: true);

	private static XtateApplicationBuilder CreateBuilder() =>
		XtateApplication.CreateBuilder()
						.Configure<XtateApplicationOptions>(options => options.XIncludeAllowed = true)
						.AddServices(services =>
									 {
										 services.AddImplementationSync<StartAction.Provider>().For<IActionProvider>();
										 services.AddTypeSync<StartAction, XmlReader>();
									 });

	[TestMethod]
	public async Task Trusted_MayStartAnotherMachine()
	{
		await using var application = await CreateBuilder().Start();

		var result = await application.ExecuteStateMachine(_parent, sessionId: SessionId.FromString("parent"), location: ParentLocation, securityContext: SecurityContext.FullAccess);

		Assert.AreEqual(expected: "started", result.AsStringOrDefault());
	}

	[TestMethod]
	public async Task Untrusted_MayNotStartAnotherMachine()
	{
		await using var application = await CreateBuilder().Start();

		var result = await application.ExecuteStateMachine(_parent, sessionId: SessionId.FromString("parent"), location: ParentLocation);

		Assert.AreEqual(expected: "denied", result.AsStringOrDefault());
	}

	[TestMethod]
	public async Task Trusted_StartedByLocation()
	{
		File.WriteAllText(ParentLocation.LocalPath, _parent);

		await using var application = await CreateBuilder().Start();

		var result = await application.StartStateMachine(ParentLocation, sessionId: SessionId.FromString("parent"), securityContext: SecurityContext.FullAccess);

		Assert.AreEqual(expected: "started", (await result.GetResult()).AsStringOrDefault());
	}
}
