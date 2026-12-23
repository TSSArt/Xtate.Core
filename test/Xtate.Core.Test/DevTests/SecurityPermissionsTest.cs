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
using System.Net;
using System.Text;
using System.Threading;
using Xtate.Class;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.IoC.Options.DependencyInjection;
using Xtate.IoProcessors.Http;
using Xtate.IoProcessors.Http.DependencyInjection;
using Xtate.Persistence;
using Xtate.Persistence.DependencyInjection;
using Xtate.Security;
using Xtate.StateMachine;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.DependencyInjection;

namespace Xtate.Core.Test.DevTests;

/// <summary>
///     The permissions <see cref="SecurityPermissions.LoadExternalResources" /> and
///     <see cref="SecurityPermissions.SendExternalEvents" />:
///     a machine started with <see cref="SecurityContext.Standard" /> or <see cref="SecurityContext.FullAccess" /> has
///     them; one
///     started with <see cref="SecurityContext.Restricted" /> has neither, and what it invokes has neither, also after a
///     resume.
///     A refusal reaches the machine as an error event.
/// </summary>
[TestClass]
public class SecurityPermissionsTest
{
	/// <summary>
	///     Tries to load a document from a file and from the web, then to send an event through the HTTP processor; logs
	///     what happened.
	/// </summary>
	private static string Probe(string file, string url, string go = "") =>
		$$"""
		  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="{{(go.Length > 0 ? "waiting" : "file")}}">
		    <state id="waiting"><onentry><log label="waiting" /></onentry><transition event="{{(go.Length > 0 ? go : "never")}}" target="file" /></state>
		    <state id="file">
		      <invoke type="scxml" src="{{file}}" />
		      <transition event="done.invoke" target="web"><log label="file:read" /></transition>
		      <transition event="error" target="web"><log label="file:refused" /></transition>
		    </state>
		    <state id="web">
		      <invoke type="scxml" src="{{url}}.scxml" />
		      <transition event="done.invoke" target="net"><log label="web:read" /></transition>
		      <transition event="error" target="net"><log label="web:refused" /></transition>
		    </state>
		    <state id="net">
		      <onentry>
		        <send event="probe" type="http://www.w3.org/TR/scxml/#BasicHTTPEventProcessor" target="{{url}}" />
		        <raise event="sent" />
		      </onentry>
		      <transition event="sent" target="fin"><log label="net:sent" /></transition>
		      <transition event="error.communication" target="fin"><log label="net:refused" /></transition>
		      <transition event="error" target="fin"><log label="net:error" /></transition>
		    </state>
		    <final id="fin"><onentry><log label="fin" /></onentry></final>
		  </scxml>
		  """;

	/// <summary>A machine that invokes <paramref name="child" /> (inline) and ends when it ends.</summary>
	private static string Parent(string child, string type = "scxml") =>
		$$"""
		  <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="p">
		    <state id="p">
		      <invoke type="{{type}}"><content>{{child}}</content></invoke>
		      <transition event="done.invoke" target="end" />
		    </state>
		    <final id="end" />
		  </scxml>
		  """;

	private static string ChildFile()
	{
		var path = Path.Combine(Path.GetTempPath(), "xtate-permissions-" + Guid.NewGuid().ToString("N") + ".scxml");

		File.WriteAllText(path, contents: """<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="f"><final id="f" /></scxml>""");

		return new Uri(path).AbsoluteUri;
	}

	private static SecurityContext Context(string name) =>
		name switch
		{
			nameof(SecurityContext.FullAccess) => SecurityContext.FullAccess,
			nameof(SecurityContext.Standard)   => SecurityContext.Standard,
			nameof(SecurityContext.Restricted) => SecurityContext.Restricted,
			_                                  => throw new ArgumentOutOfRangeException(nameof(name), name, message: null)
		};

	private static async Task<(Labels Labels, int Requests)> Run(Func<string, string, string> machine, SecurityContext securityContext)
	{
		using var endpoint = new Endpoint();

		var labels = new Labels();

		await using var container = CreateContainer(labels);

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		await scopeManager.Execute(new ScxmlStringStateMachine(machine(ChildFile(), endpoint.Url)), securityContext);

		await labels.WaitFor(label: "fin", count: 1);

		return (labels, endpoint.Requests);
	}

	private static Container CreateContainer(Labels labels)
	{
		var ownPort = TestPort.Next();

		return Container.Create<StateMachineProcessorModule, HttpIoProcessorModule>(services =>
																					{
																						services.AddConstant<ILogController>(labels);
																						services.Configure<HttpIoProcessorOptions>(options => options.Binding = $"http://localhost:{ownPort}/");
																						services.Configure<HttpIoProcessorOptions>(options => options.PublicBaseUrl = $"http://localhost:{ownPort}/");
																					});
	}

	[TestMethod]
	[DataRow(nameof(SecurityContext.Standard))]
	[DataRow(nameof(SecurityContext.FullAccess))]
	public async Task StandardAndFullAccessStarts_HaveBothPermissions(string context)
	{
		var (labels, requests) = await Run((file, url) => Probe(file, url), Context(context));

		Assert.AreEqual(expected: 1, labels.Count("file:read"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("web:read"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:sent"), labels.ToString());
		Assert.AreEqual(expected: 2, requests, message: "the load and the event");
	}

	[TestMethod]
	public async Task RestrictedStart_ReadsNoFileAndSendsNothingOut_AndGetsErrorEvents()
	{
		var (labels, requests) = await Run((file, url) => Probe(file, url), SecurityContext.Restricted);

		Assert.AreEqual(expected: 1, labels.Count("file:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("web:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:refused"), "error.communication: " + labels);
		Assert.AreEqual(expected: 0, requests);
	}

	[TestMethod]
	public async Task RestrictedStart_IsInheritedByWhatItInvokes()
	{
		var (labels, requests) = await Run((file, url) => Parent(Probe(file, url)), SecurityContext.Restricted);

		Assert.AreEqual(expected: 1, labels.Count("file:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:refused"), labels.ToString());
		Assert.AreEqual(expected: 0, requests);

		// The same parent started with the standard context: the child has both.
		var (open, sent) = await Run((file, url) => Parent(Probe(file, url)), SecurityContext.Standard);

		Assert.AreEqual(expected: 1, open.Count("file:read"), open.ToString());
		Assert.AreEqual(expected: 2, sent);
	}

	/// <summary>
	///     A machine invokes a document it trusts less than itself with the type <c>scxml.restricted</c>: the invoked machine
	///     is
	///     restricted although the invoking one is not. With <c>scxml</c> it has what the invoking one has.
	/// </summary>
	[TestMethod]
	[DataRow("scxml.restricted")]
	[DataRow("http://xtate.net/scxml/service/#RestrictedStateMachine")]
	public async Task RestrictedInvoke_GivesTheInvokedMachineLessThanTheInvokingOne(string type)
	{
		var (labels, requests) = await Run((file, url) => Parent(Probe(file, url), type), SecurityContext.FullAccess);

		Assert.AreEqual(expected: 1, labels.Count("file:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("web:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:refused"), labels.ToString());
		Assert.AreEqual(expected: 0, requests);

		var (open, sent) = await Run((file, url) => Parent(Probe(file, url)), SecurityContext.FullAccess);

		Assert.AreEqual(expected: 1, open.Count("file:read"), open.ToString());
		Assert.AreEqual(expected: 2, sent);
	}

	/// <summary>
	///     The context belongs to the state machine, not to the host or to whatever ran first: machines of one host that are
	///     started with different contexts, one after another and at the same time, each get their own.
	/// </summary>
	[TestMethod]
	public async Task MachinesOfOneHost_EachRunWithTheirOwnContext()
	{
		using var endpoint = new Endpoint();

		var labels = new Labels();

		await using var container = CreateContainer(labels);

		var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

		ValueTask<DataModelValue> Execute(SecurityContext securityContext) => scopeManager.Execute(new ScxmlStringStateMachine(Parent(Probe(ChildFile(), endpoint.Url))), securityContext);

		await Execute(SecurityContext.Restricted);

		Assert.AreEqual(expected: 1, labels.Count("file:refused"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:refused"), labels.ToString());
		Assert.AreEqual(expected: 0, endpoint.Requests);

		await Execute(SecurityContext.Standard);

		Assert.AreEqual(expected: 1, labels.Count("file:read"), labels.ToString());
		Assert.AreEqual(expected: 1, labels.Count("net:sent"), labels.ToString());
		Assert.AreEqual(expected: 2, endpoint.Requests);

		await Task.WhenAll(Execute(SecurityContext.Restricted).AsTask(), Execute(SecurityContext.Standard).AsTask(), Execute(SecurityContext.Restricted).AsTask());

		Assert.AreEqual(expected: 3, labels.Count("file:refused"), labels.ToString());
		Assert.AreEqual(expected: 3, labels.Count("net:refused"), labels.ToString());
		Assert.AreEqual(expected: 2, labels.Count("file:read"), labels.ToString());
		Assert.AreEqual(expected: 2, labels.Count("net:sent"), labels.ToString());
		Assert.AreEqual(expected: 4, endpoint.Requests);
	}

	/// <summary>
	///     A machine has the same permissions after a suspend and a resume as it was started with: the registry of the
	///     persisted machines records them.
	/// </summary>
	[TestMethod]
	[DoNotParallelize]
	[DataRow(nameof(SecurityContext.Restricted), "file:refused", "file:read")]
	[DataRow(nameof(SecurityContext.Standard), "file:read", "file:refused")]
	public async Task AfterAResume_TheSecurityContextIsTheOneOfTheStart(string context, string expected, string unexpected)
	{
		var securityContext = Context(context);
		var storageProvider = new StateMachinePersistenceTest.TestStorage();
		var persistenceOptions = Mock.Of<IPersistenceOptions>(options => options.PersistenceLevel == PersistenceLevel.StableState);
		var sessionId = SessionId.FromString("permissions-after-resume-" + context);
		var labels = new Labels();
		using var endpoint = new Endpoint();

		var machine = Probe(ChildFile(), endpoint.Url, go: "go");

		await using (var first = CreatePersistentContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await first.GetRequiredService<IPersistedStateMachineHost>();
			await host.Start();

			var scopeManager = await first.GetRequiredService<IStateMachineScopeManager>();
			await scopeManager.Start(new ScxmlStringStateMachine(machine) { SessionId = sessionId }, securityContext);

			await labels.WaitFor(label: "waiting", count: 1);

			await host.Suspend();
		}

		await using (var second = CreatePersistentContainer(storageProvider, persistenceOptions, labels))
		{
			var host = await second.GetRequiredService<IStateMachineHost>();
			await host.Start();

			var dispatcher = await second.GetRequiredService<IStateMachineDispatcher>();
			await dispatcher.Dispatch(sessionId, new IncomingEvent(new EventEntity("go")) { Type = EventType.External }, CancellationToken.None);

			await labels.WaitFor(label: "fin", count: 1);

			Assert.AreEqual(expected: 1, labels.Count(expected), labels.ToString());
			Assert.AreEqual(expected: 0, labels.Count(unexpected), labels.ToString());
			Assert.AreEqual(expected: 1, labels.Count("waiting"), labels.ToString());

			await host.Stop();
		}
	}

	[TestMethod]
	[DataRow(nameof(SecurityContext.Standard), "file:read", "file:refused")]
	[DataRow(nameof(SecurityContext.Restricted), "file:refused", "file:read")]
	public async Task RestrictedChildCompletes_ParentKeepsItsOwnFilePermissions(string context, string expected, string unexpected)
	{
		var file = ChildFile();

		try
		{
			var machine = $$"""
			                <scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="parent">
			                  <state id="parent">
			                    <invoke type="scxml.restricted"><content>
			                      <scxml version="1.0" datamodel="null" initial="done"><final id="done" /></scxml>
			                    </content></invoke>
			                    <transition event="done.invoke" target="load" />
			                    <transition event="error" target="end" />
			                  </state>
			                  <state id="load">
			                    <invoke type="scxml" src="{{file}}" />
			                    <transition event="done.invoke" target="end"><log label="file:read" /></transition>
			                    <transition event="error" target="end"><log label="file:refused" /></transition>
			                  </state>
			                  <final id="end" />
			                </scxml>
			                """;
			var labels = new Labels();
			await using var container = Container.Create<StateMachineProcessorModule>(services => services.AddConstant<ILogController>(labels));
			var scopeManager = await container.GetRequiredService<IStateMachineScopeManager>();

			await scopeManager.Execute(new ScxmlStringStateMachine(machine), Context(context));

			Assert.AreEqual(expected: 1, labels.Count(expected), labels.ToString());
			Assert.AreEqual(expected: 0, labels.Count(unexpected), labels.ToString());
		}
		finally
		{
			File.Delete(new Uri(file).LocalPath);
		}
	}

	private static Container CreatePersistentContainer(IStorageProvider storageProvider, IPersistenceOptions persistenceOptions, Labels labels) =>
		Container.Create<StateMachineProcessorModule, PersistenceModule>(services =>
																		 {
																			 services.AddConstant(storageProvider);
																			 services.AddConstant(persistenceOptions);
																			 services.AddConstant<ILogController>(labels);
																		 });

	/// <summary>A web server on this machine: a load (GET) gets a document, an event (POST) nothing; counts both.</summary>
	private sealed class Endpoint : IDisposable
	{
		private readonly HttpListener _listener = new();

		private int _requests;

		public Endpoint()
		{
			var port = TestPort.Next();

			Url = $"http://localhost:{port}/probe";
			_listener.Prefixes.Add($"http://localhost:{port}/");
			_listener.Start();

			_ = Task.Run(Serve);
		}

		public string Url { get; }

		public int Requests => Volatile.Read(ref _requests);

	#region Interface IDisposable

		public void Dispose() => _listener.Close();

	#endregion

		private async Task Serve()
		{
			while (_listener.IsListening)
			{
				try
				{
					var context = await _listener.GetContextAsync();

					Interlocked.Increment(ref _requests);

					if (context.Request.HttpMethod == "GET")
					{
						var bytes = Encoding.UTF8.GetBytes("""<scxml xmlns="http://www.w3.org/2005/07/scxml" version="1.0" datamodel="null" initial="f"><final id="f" /></scxml>""");

						context.Response.ContentType = "application/scxml+xml";
						await context.Response.OutputStream.WriteAsync(bytes, offset: 0, bytes.Length);
					}

					context.Response.Close();
				}
				catch (Exception)
				{
					return;
				}
			}
		}
	}
}
