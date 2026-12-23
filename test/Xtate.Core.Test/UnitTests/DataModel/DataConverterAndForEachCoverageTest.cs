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
using Xtate.Ancestor;
using Xtate.DataModel;
using Xtate.DataModel.Services;
using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.IoC;
using Xtate.ResourceLoaders;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataConverterAndForEachCoverageTest
{
	[TestMethod]
	public async Task DataConverterPrefersExpressionContentThenObjectBodyThenStringBody()
	{
		var converter = new DataConverter(caseSensitivity: null);
		var body = new ValueExpressionSource
				   {
					   StringValue = "body string",
					   ObjectValue = new DataModelValue("body object")
				   };

		var expressionResult = await converter.GetContent(body, new ValueExpressionSource { ObjectValue = new DataModelValue("expression object") });
		var objectBodyResult = await converter.GetContent(body, contentExpressionEvaluator: null);
		var stringBodyResult = await converter.GetContent(new StringOnlyEvaluator("plain text"), contentExpressionEvaluator: null);
		var undefinedResult = await converter.GetContent(contentBodyEvaluator: null, contentExpressionEvaluator: null);

		Assert.AreEqual(expected: "expression object", expressionResult.AsString());
		Assert.AreEqual(expected: "body object", objectBodyResult.AsString());
		Assert.AreEqual(expected: "plain text", stringBodyResult.AsString());
		Assert.IsTrue(undefinedResult.IsUndefined);
	}

	/// <summary>
	///     The error event of a service whose factory failed (a state machine that cannot be built) says why: the message of
	///     <see cref="Xtate.IoC.DependencyInjectionException" /> names only the type, so the cause follows it. Other
	///     exceptions keep their message.
	/// </summary>
	[TestMethod]
	public void DataConverterGivesTheCauseOfAFailedFactoryInTheMessage()
	{
		var converter = new DataConverter(caseSensitivity: null);

		var wrapped = converter.FromException(new DependencyInjectionException(message: "[Controller] factory exception", new InvalidOperationException("Target Id does not exist.")));
		var plain = converter.FromException(new InvalidOperationException(message: "outer", new IOException("inner")));

		Assert.AreEqual(expected: "[Controller] factory exception", wrapped.AsList()["message"].AsString());
		Assert.AreEqual(expected: "Target Id does not exist.", wrapped["innerException"]["message"].AsString());
		Assert.AreEqual(expected: "outer", plain.AsList()["message"].AsString());
	}

	[TestMethod]
	public async Task DataConverterBuildsParameterObjectFromNameEvaluatorsAndParamAncestors()
	{
		var converter = new DataConverter(new CaseSensitivitySource(caseInsensitive: true));
		var nameEvaluator = new LocationExpressionSource(name: "DirectName", new DataModelValue("direct value"));
		var expression = new ValueExpressionSource { Expression = "expression", ObjectValue = new DataModelValue("expression value") };
		var location = new LocationExpressionSource(name: "location-source", new DataModelValue("location value"));
		var parameters = DataConverter.AsParamArray(
		[
			new ParamSource(name: "ExpressionParam", expression, location: null),
			new ParamSource(name: "LocationParam", expression: null, location)
		]);

		var value = await converter.GetData(
			contentBodyEvaluator: null,
			contentExpressionEvaluator: null,
			[nameEvaluator],
			parameters);
		var list = value.AsList();

		Assert.IsTrue(list.CaseInsensitive);
		Assert.AreEqual(expected: "direct value", list["directname"].AsString());
		Assert.AreEqual(expected: "expression value", list["expressionparam"].AsString());
		Assert.AreEqual(expected: "location value", list["locationparam"].AsString());
		Assert.IsTrue(DataConverter.AsParamArray(default).IsDefault);
	}

	[TestMethod]
	public void FromEventTakesAReadOnlySnapshotOfNestedData()
	{
		var converter = new DataConverter(caseSensitivity: null);
		var nested = new DataModelList { { "value", "original" } };
		var data = new DataModelList { { "nested", nested } };
		var incoming = new Mock<IIncomingEvent>();
		incoming.SetupGet(evt => evt.Name).Returns((EventName)"sample");
		incoming.SetupGet(evt => evt.Type).Returns(EventType.External);
		incoming.SetupGet(evt => evt.Data).Returns(new DataModelValue(data));

		var snapshot = converter.FromEvent(incoming.Object);
		nested["value"] = "changed";

		var captured = snapshot["data"]["nested"].AsList();
		Assert.IsTrue(captured.IsReadOnly);
		Assert.AreEqual(expected: "original", captured["value"].AsString());
		Assert.AreEqual(expected: "changed", converter.FromEvent(incoming.Object)["data"]["nested"]["value"].AsString());
	}

	[TestMethod]
	public async Task DataConverterConvertsResourceEventAndExceptionObjects()
	{
		var converter = new DataConverter(new CaseSensitivitySource(caseInsensitive: true));
		await using var resource = new Resource(new MemoryStream([.. "resource text"u8]), contentType: null);

		Assert.AreEqual(expected: "resource text", (await converter.FromContent(resource)).AsString());

		var eventData = new DataModelList { { "payload", "value" } };
		var eventValue = converter.FromEvent(
			new IncomingEvent
			{
				Name = (EventName)"event.name",
				Type = EventType.External,
				SendId = SendId.FromString("send-1"),
				Origin = new FullUri("https://origin.test/"),
				OriginType = new FullUri("https://type.test/"),
				InvokeId = InvokeId.FromString("invoke-1"),
				Data = eventData
			});
		var eventList = eventValue.AsList();

		Assert.AreEqual(expected: "event.name", eventList["NAME"].AsString());
		Assert.AreEqual(expected: "external", eventList["type"].AsString());
		Assert.AreEqual(expected: "send-1", eventList["sendid"].AsString());
		Assert.AreEqual(expected: "https://origin.test/", eventList["origin"].AsString());
		Assert.AreEqual(expected: "https://type.test/", eventList["origintype"].AsString());
		Assert.AreEqual(expected: "invoke-1", eventList["invokeid"].AsString());
		Assert.AreEqual(expected: "value", eventList["data"].AsList()["payload"].AsString());
		Assert.AreEqual(expected: "platform", converter.FromEvent(new IncomingEvent { Name = (EventName)"platform", Type = EventType.Platform }).AsList()["type"].AsString());
		Assert.AreEqual(expected: "internal", converter.FromEvent(new IncomingEvent { Name = (EventName)"internal", Type = EventType.Internal }).AsList()["type"].AsString());

		var exceptionList = converter.FromException(new InvalidOperationException(message: "boom", new ApplicationException("inner"))).AsList();

		Assert.AreEqual(expected: "boom", exceptionList["MESSAGE"].AsString());
		Assert.AreEqual(nameof(InvalidOperationException), exceptionList["typename"].AsString());
		Assert.IsTrue(exceptionList.ContainsKey("TYPEFULLNAME"));
		Assert.IsTrue(exceptionList.ContainsKey("innerException"));
		Assert.AreEqual(expected: "inner", exceptionList["innerException"]["MESSAGE"].AsString());
	}

	[TestMethod]
	public async Task DefaultForEachEvaluatorSetsItemIndexAndRunsActionsForEachArrayEntry()
	{
		var arrayExpression = new ValueExpressionSource
							  {
								  ArrayValue =
								  [
									  .. Enumerable.Range(start: 0, count: 257)
												   .Select(static index => (IObject)new DataModelValue($"item-{index}"))
								  ]
							  };
		var itemLocation = new LocationExpressionSource(name: "item", DataModelValue.Undefined);
		var indexLocation = new LocationExpressionSource(name: "index", DataModelValue.Undefined);
		var action = new ExecutableEntitySource();
		var forEach = new ForEachSource(arrayExpression, itemLocation, indexLocation, [action]);
		var evaluator = new TrackingForEachEvaluator(forEach);

		Assert.AreSame(forEach, ((IAncestorProvider)evaluator).Ancestor);
		Assert.AreSame(arrayExpression, evaluator.Array);
		Assert.AreSame(itemLocation, evaluator.Item);
		Assert.AreSame(indexLocation, evaluator.Index);
		Assert.AreSame(action, evaluator.Action.Single());

		await evaluator.Execute();

		Assert.AreEqual(expected: 257, action.ExecuteCount);
		Assert.AreEqual(expected: 257, evaluator.ProcessItemCount);
		Assert.AreEqual(expected: 257, evaluator.DoItemActionsCount);
		Assert.AreEqual(expected: 257, itemLocation.SetValues.Count);
		Assert.AreEqual(expected: 257, indexLocation.SetValues.Count);
		Assert.AreEqual(expected: "item-0", DataModelValue.FromObject(itemLocation.SetValues[0].ToObject()).AsString());
		Assert.AreEqual(expected: "item-256", DataModelValue.FromObject(itemLocation.SetValues[256].ToObject()).AsString());
		Assert.AreEqual(expected: 0, indexLocation.SetValues[0].ToObject());
		Assert.AreEqual(expected: 255, indexLocation.SetValues[255].ToObject());
		Assert.AreEqual(expected: 256, indexLocation.SetValues[256].ToObject());
	}

	[TestMethod]
	public async Task DefaultForEachEvaluatorAllowsMissingIndexAndEmptyActions()
	{
		var arrayExpression = new ValueExpressionSource { ArrayValue = [new DataModelValue("only item")] };
		var itemLocation = new LocationExpressionSource(name: "item", DataModelValue.Undefined);
		var forEach = new ForEachSource(arrayExpression, itemLocation, index: null, []);
		var evaluator = new DefaultForEachEvaluator(forEach);

		await evaluator.Execute();

		Assert.IsNull(evaluator.Index);
		Assert.AreEqual(expected: 1, itemLocation.SetValues.Count);
		Assert.AreEqual(expected: "only item", DataModelValue.FromObject(itemLocation.SetValues.Single().ToObject()).AsString());
	}

	private sealed class CaseSensitivitySource(bool caseInsensitive) : ICaseSensitivity
	{
	#region Interface ICaseSensitivity

		public bool CaseInsensitive => caseInsensitive;

	#endregion
	}

	private sealed class TrackingForEachEvaluator(IForEach forEach) : DefaultForEachEvaluator(forEach)
	{
		public int ProcessItemCount { get; private set; }

		public int DoItemActionsCount { get; private set; }

		protected override ValueTask ProcessItem(IObject instance, int index)
		{
			ProcessItemCount++;

			return base.ProcessItem(instance, index);
		}

		protected override ValueTask DoItemActions()
		{
			DoItemActionsCount++;

			return base.DoItemActions();
		}
	}

	private sealed class ValueExpressionSource : IValueExpression, IObjectEvaluator, IArrayEvaluator, IStringEvaluator
	{
		public DataModelValue ObjectValue { get; init; } = DataModelValue.Undefined;

		public IObject[] ArrayValue { get; init; } = [];

		public string StringValue { get; init; } = string.Empty;

	#region Interface IArrayEvaluator

		public ValueTask<IObject[]> EvaluateArray() => new(ArrayValue);

	#endregion

	#region Interface IObjectEvaluator

		public ValueTask<IObject> EvaluateObject() => new(ObjectValue);

	#endregion

	#region Interface IStringEvaluator

		public ValueTask<string> EvaluateString() => new(StringValue);

	#endregion

	#region Interface IValueExpression

		public string? Expression { get; init; }

	#endregion
	}

	private sealed class StringOnlyEvaluator(string value) : IStringEvaluator
	{
	#region Interface IStringEvaluator

		public ValueTask<string> EvaluateString() => new(value);

	#endregion
	}

	private sealed class LocationExpressionSource(string name, IObject value) : ILocationExpression, ILocationEvaluator
	{
		private IObject _value = value;

		public List<IObject> SetValues { get; } = [];

	#region Interface ILocationEvaluator

		public ValueTask SetValue(IObject value)
		{
			_value = value;
			SetValues.Add(value);

			return ValueTask.CompletedTask;
		}

		public ValueTask<IObject> GetValue() => new(_value);

		public ValueTask<string> GetName() => new(name);

	#endregion

	#region Interface ILocationExpression

		public string Expression => name;

	#endregion
	}

	private sealed class ExecutableEntitySource : IExecutableEntity, IExecEvaluator
	{
		public int ExecuteCount { get; private set; }

	#region Interface IExecEvaluator

		public ValueTask Execute()
		{
			ExecuteCount++;

			return ValueTask.CompletedTask;
		}

	#endregion
	}

	private sealed class ParamSource(string name, IValueExpression? expression, ILocationExpression? location) : IParam
	{
	#region Interface IParam

		public string Name => name;

		public IValueExpression? Expression => expression;

		public ILocationExpression? Location => location;

	#endregion
	}

	private sealed class ForEachSource(
		IValueExpression array,
		ILocationExpression item,
		ILocationExpression? index,
		ImmutableArray<IExecutableEntity> action) : IForEach
	{
	#region Interface IForEach

		public IValueExpression Array => array;

		public ILocationExpression Item => item;

		public ILocationExpression? Index => index;

		public ImmutableArray<IExecutableEntity> Action => action;

	#endregion
	}
}
