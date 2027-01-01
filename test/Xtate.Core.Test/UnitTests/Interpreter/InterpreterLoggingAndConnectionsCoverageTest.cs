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

using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Interpreter.Internal;
using Xtate.Interpreter.Model;
using Xtate.Interpreter.Services;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.Logging.Provider;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Interpreter;

[TestClass]
public class InterpreterLoggingAndConnectionsCoverageTest
{
	[TestMethod]
	public async Task NoExternalConnectionsRejectsEveryCommunicationAndServiceOperation()
	{
		var noConnections = new NoExternalConnections { StateMachineRuntimeError = new StateMachineRuntimeError(new ScopeObject()) };
		IExternalCommunication communication = noConnections;
		IExternalServiceManager services = noConnections;
		var outgoingEvent = Mock.Of<IOutgoingEvent>();
		var incomingEvent = Mock.Of<IIncomingEvent>();
		var sendId = SendId.FromString("send");
		var invokeId = InvokeId.FromString("invoke");
		var invokeData = new InvokeData(invokeId, new FullUri("service"), Source: null, RawContent: null, DataModelValue.Undefined, DataModelValue.Undefined);

		await Assert.ThrowsExactlyAsync<CommunicationException>([ExcludeFromCodeCoverage] async () => await communication.TrySend(outgoingEvent));
		await Assert.ThrowsExactlyAsync<CommunicationException>([ExcludeFromCodeCoverage] async () => await communication.Cancel(sendId));
		await Assert.ThrowsExactlyAsync<CommunicationException>([ExcludeFromCodeCoverage] async () => await services.Start(invokeData));
		await Assert.ThrowsExactlyAsync<CommunicationException>([ExcludeFromCodeCoverage] async () => await services.Forward(invokeId, incomingEvent));
		await Assert.ThrowsExactlyAsync<CommunicationException>([ExcludeFromCodeCoverage] async () => await services.Cancel(invokeId, reason: null));
	}

	[TestMethod]
	public void EventVerboseParserHandlesUndefinedFallbackAndDataModelTextConversion()
	{
		var handler = new Mock<IDataModelHandler>();
		handler.Setup(static h => h.ConvertToText(It.IsAny<DataModelValue>())).Returns("converted");
		var parser = new EventVerboseEntityParser { DataModelHandler = () => handler.Object };
		IEntityParserHandler parserHandler = parser;

		Assert.AreEqual(Level.Verbose, parserHandler.Level);
		Assert.IsEmpty(parserHandler.EnumerateProperties(new IncomingEvent { Data = DataModelValue.Undefined })!);
		var parameters = parserHandler.EnumerateProperties(new IncomingEvent { Data = new DataModelValue(12D) })!.ToArray();

		Assert.HasCount(expected: 2, parameters);
		Assert.AreEqual(expected: "Data", parameters[0].Name);
		Assert.AreEqual(expected: "DataText", parameters[1].Name);
		Assert.AreEqual(expected: "converted", parameters[1].Value);

		var fallbackParser = new EventVerboseEntityParser { DataModelHandler = static () => null };
		var fallback = ((IEntityParserHandler)fallbackParser).EnumerateProperties(new IncomingEvent { Data = new DataModelValue(true) })!.ToArray();
		Assert.AreEqual(expected: "true", fallback[1].Value);
	}

	/// <summary>The data model cannot write such a list: the record gets another text and keeps the other properties.</summary>
	[TestMethod]
	public void InvokeVerboseParserWritesAListThatContainsItself()
	{
		var handler = new Mock<IDataModelHandler>();
		handler.Setup(static h => h.ConvertToText(It.IsAny<DataModelValue>())).Returns(static (DataModelValue value) => DataModelConverter.ToXml(value));
		var content = new DataModelList { { "a", "1" } };
		content.Add(key: "self", content);
		var invokeData = new InvokeData(InvokeId.FromString("invoke"), new FullUri("urn:service"), Source: null, RawContent: null, content, new DataModelList { { "b", "2" } });

		var parameters = ((IEntityParserHandler)new InvokeDataVerboseEntityParser { DataModelHandler = () => handler.Object }).EnumerateProperties(invokeData)!.ToArray();

		CollectionAssert.AreEqual(new[] { "Content", "ContentText", "Parameters", "ParametersText" }, parameters.Select(static parameter => parameter.Name).ToArray());
		Assert.AreEqual(expected: "{a=1,self={...}}", parameters[1].Value);
		Assert.AreEqual(expected: "<b>2</b>", parameters[3].Value);
	}

	[TestMethod]
	public void InterpreterInfoEnricherReportsOnlyNonemptySessionIds()
	{
		var empty = new InterpreterInfoLogEnricher<object> { StateMachineSessionId = null };
		var session = Mock.Of<IStateMachineSessionId>(static value => value.SessionId == SessionId.FromString("session"));
		var populated = new InterpreterInfoLogEnricher<object> { StateMachineSessionId = session };

		Assert.AreEqual(Level.Info, populated.Level);
		Assert.AreEqual(expected: "ctx", populated.Namespace);
		Assert.IsEmpty(empty.EnumerateProperties());
		var parameter = populated.EnumerateProperties().Single();
		Assert.AreEqual(expected: "SessionId", parameter.Name);
		Assert.AreEqual(expected: "session", parameter.Value!.ToString());
	}

	[TestMethod]
	public void InterpreterDebugEnricherReportsActiveStates()
	{
		var configuration = new OrderedSet<StateEntityNode>
							{
								new TestStateNode(Identifier.FromString("first")),
								new TestStateNode(Identifier.FromString("second"))
							};
		var context = new Mock<IStateMachineContext>();
		context.SetupGet(static value => value.Configuration).Returns(configuration);
		var enricher = new InterpreterDebugLogEnricher<object> { StateMachineContext = () => context.Object };

		Assert.AreEqual(Level.Debug, enricher.Level);
		Assert.AreEqual(expected: "ctx", enricher.Namespace);
		var parameters = enricher.EnumerateProperties().ToArray();
		Assert.HasCount(expected: 1, parameters);
		Assert.AreEqual(expected: "ActiveStates", parameters[0].Name);

		var empty = new InterpreterDebugLogEnricher<object> { StateMachineContext = static () => null };
		Assert.IsEmpty(empty.EnumerateProperties());
	}

	[TestMethod]
	public void StateMachineNameEnricherReportsTheName()
	{
		var stateMachine = Mock.Of<IStateMachine>(static machine => machine.Name == "machine");
		var enricher = new StateMachineNameLogEnricher<object> { StateMachine = () => stateMachine };

		Assert.AreEqual(Level.Debug, enricher.Level);
		Assert.AreEqual(expected: "ctx", enricher.Namespace);
		var parameter = enricher.EnumerateProperties().Single();
		Assert.AreEqual(expected: "StateMachineName", parameter.Name);
		Assert.AreEqual(expected: "machine", parameter.Value);

		var empty = new StateMachineNameLogEnricher<object> { StateMachine = static () => null };
		Assert.IsEmpty(empty.EnumerateProperties());
	}

	private sealed class TestStateNode(IIdentifier id) : StateEntityNode(new DocumentIdNode(list: null))
	{
		public override IIdentifier Id => id;
	}
}
