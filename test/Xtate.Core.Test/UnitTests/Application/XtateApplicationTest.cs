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

using Xtate.Security;

namespace Xtate.Core.Test.UnitTests.Application;

[TestClass]
public class XtateApplicationTest
{
	/// <summary>
	///     Restricted, plus sending to a session that is not the parent: the machines of these tests talk to each other
	///     by session id.
	/// </summary>
	private static readonly SecurityContext Peers = SecurityContext.Create(SecurityPermissions.RunIoBoundTasks | SecurityPermissions.SendEventsToSessions);

	[TestMethod]
	public async Task TestInterStateMachineCommunication()
	{
		// Arrange
		const string scxml1 =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			         <state id='state1'>
			             <onentry>
			                 <send event='event1' target='#_scxml_Session2'/>
			             </onentry>
			             <transition event='event2' target='state2'/>
			         </state>
			         <final id='state2'>
			             <donedata><content>FIN1</content></donedata>
			         </final>
			</scxml>
			""";

		const string scxml2 =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			    <state id='state1'>
			        <transition event='event1' target='state2'/>
			    </state>
			    <final id='state2'>
			        <onentry>
			            <send event='event2' target='#_scxml_Session1'/>
			        </onentry>
			        <donedata><content>FIN2</content></donedata>
			    </final>
			</scxml>
			""";

		await using var xtateApplication = await XtateApplication.CreateBuilder().Start();

		// Act
		var sm2Task = xtateApplication.ExecuteStateMachine(scxml2, sessionId: "Session2", securityContext: Peers).AsTask();
		var sm1Task = xtateApplication.ExecuteStateMachine(scxml1, sessionId: "Session1", securityContext: Peers).AsTask();
		var results = await Task.WhenAll(sm1Task, sm2Task);

		// Assert
		Assert.AreEqual(expected: "FIN1", results[0]);
		Assert.AreEqual(expected: "FIN2", results[1]);
	}

	/// <summary>
	///     A machine started with the default of the application is restricted: its event to another session is not sent
	///     and it gets error.communication.
	/// </summary>
	[TestMethod]
	public async Task RestrictedByDefault_MayNotSendToAnotherSession()
	{
		const string sender =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			         <state id='state1'>
			             <onentry>
			                 <send event='event1' target='#_scxml_Victim'/>
			                 <raise event='sent'/>
			             </onentry>
			             <transition event='error.communication' target='refused'/>
			             <transition event='sent' target='delivered'/>
			         </state>
			         <final id='refused'><donedata><content>refused</content></donedata></final>
			         <final id='delivered'><donedata><content>delivered</content></donedata></final>
			</scxml>
			""";

		const string victim =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			    <state id='waiting'>
			        <transition event='event1' target='got'/>
			        <transition event='stop' target='untouched'/>
			    </state>
			    <final id='got'><donedata><content>got</content></donedata></final>
			    <final id='untouched'><donedata><content>untouched</content></donedata></final>
			</scxml>
			""";

		await using var xtateApplication = await XtateApplication.CreateBuilder().Start();

		var victimTask = xtateApplication.ExecuteStateMachine(victim, sessionId: "Victim").AsTask();

		Assert.AreEqual(expected: "refused", await xtateApplication.ExecuteStateMachine(sender, sessionId: "Sender"));
		Assert.AreEqual(expected: "delivered", await xtateApplication.ExecuteStateMachine(sender, sessionId: "Sender2", securityContext: Peers));
		Assert.AreEqual(expected: "got", await victimTask, message: "only the event of the machine with the permission arrived");
	}

	[TestMethod]
	public async Task DestroyTest()
	{
		// Arrange
		const string scxml1 =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			         <state id='state1'>
			             <onexit>
			                 <send event='event1' target='#_scxml_Session2'/>
			             </onexit>
			         </state>
			</scxml>
			""";

		const string scxml2 =
			"""
			<scxml xmlns='http://www.w3.org/2005/07/scxml' version='1.0'>
			    <state id='state1'>
			        <transition event='event1' target='state2'/>
			    </state>
			    <final id='state2'>
			        <donedata><content>FIN2</content></donedata>
			    </final>
			</scxml>
			""";

		await using var xtateApplication = await XtateApplication.CreateBuilder().Start();

		// Act
		var sm2Task = xtateApplication.ExecuteStateMachine(scxml2, sessionId: "Session2", securityContext: Peers).AsTask();
		await xtateApplication.StartStateMachine(scxml1, sessionId: "Session1", securityContext: Peers);

		await xtateApplication.DestroyStateMachine("Session1");

		// Assert
		Assert.AreEqual(expected: "FIN2", await sm2Task);
	}
}
