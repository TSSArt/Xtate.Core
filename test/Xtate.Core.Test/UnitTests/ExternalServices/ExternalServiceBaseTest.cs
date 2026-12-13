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

using System.Threading;
using Xtate.DataTypes;
using Xtate.ExternalServices;
using Xtate.IoC.Tools;
using Xtate.StateMachineHost;
using Xtate.StateMachineHost.Extensions;
using Xtate.StateMachineHost.Services;
using Xtate.TaskMonitor;

namespace Xtate.Core.Test.UnitTests.ExternalServices;

/// <summary>
///     What every external service gets from <see cref="ExternalServiceBase" />: its parameters read by type, a result
///     that a destroy cancels, a wait for the destroy, and what a run of its invoke recorded before.
/// </summary>
[TestClass]
public class ExternalServiceBaseTest
{
	[TestMethod]
	public void Parameters_AreReadByType()
	{
		var parameters = new DataModelList { ["name"] = "value", ["count"] = 3, ["flag"] = true, ["list"] = new DataModelList { 1, 2 } };
		var service = Create(() => default, parameters);

		Assert.AreEqual(expected: "value", service.String("name"));
		Assert.IsNull(service.String("missing"));
		Assert.AreEqual(expected: "value", service.RequiredString("name"));
		Assert.AreEqual(expected: 3, service.RequiredInt("count"));
		Assert.IsTrue(service.Bool("flag"));
		Assert.IsTrue(service.Bool(name: "missing", defaultValue: true));
		Assert.AreEqual(expected: "[1,2]", service.Json("list"));
		Assert.IsNull(service.Json("missing"));
		Assert.AreEqual(expected: "Parameter 'missing' is required.", Assert.ThrowsExactly<InvalidOperationException>(() => service.RequiredString("missing")).Message);
		Assert.AreEqual(expected: "Parameter 'name' is required and is a number.", Assert.ThrowsExactly<InvalidOperationException>(() => service.RequiredInt("name")).Message);
	}

	[TestMethod]
	public async Task AFailureAfterTheDestroy_IsACancellation()
	{
		using var destroy = new CancellationTokenSource();
		var failing = new TaskCompletionSource<DataModelValue>();
		var service = Create(() => new ValueTask<DataModelValue>(failing.Task), token: destroy.Token);

		var result = ((IExternalService)service).GetResult();
		destroy.Cancel();
		failing.SetException(new InvalidOperationException("thrown on the way out"));

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await result);
	}

	[TestMethod]
	public async Task AFailureWithoutADestroy_IsTheFailure()
	{
		var service = Create(() => throw new InvalidOperationException("failed"));

		var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await ((IExternalService)service).GetResult());

		Assert.AreEqual(expected: "failed", exception.Message);
	}

	[TestMethod]
	public async Task WaitForDestroy_CompletesWithNullWhenTheInvokeIsDestroyed()
	{
		using var destroy = new CancellationTokenSource();
		var service = Create(() => default, token: destroy.Token);
		var wait = service.Wait();

		Assert.IsFalse(wait.IsCompleted);
		destroy.Cancel();

		Assert.IsTrue((await wait).IsNull);
	}

	[TestMethod]
	public async Task Remember_GivesWhatTheFirstRunRecorded()
	{
		var state = new ExternalServiceState();
		var reads = 0;

		var first = await state.Remember(property: "start", () => new ValueTask<DataModelValue>(++reads));
		var second = await state.Remember(property: "start", () => new ValueTask<DataModelValue>(++reads));

		Assert.AreEqual(expected: 1, first.AsNumber().ToInt32());
		Assert.AreEqual(expected: 1, second.AsNumber().ToInt32(), message: "a run after a restart gets the value of the first run");
		Assert.AreEqual(expected: 1, reads);
	}

	[TestMethod]
	public async Task Remember_KeepsANullTheFirstRunRecorded()
	{
		var state = new ExternalServiceState();

		await state.Remember(property: "end", () => new ValueTask<DataModelValue>(DataModelValue.Null));
		var second = await state.Remember(property: "end", () => new ValueTask<DataModelValue>(5));

		Assert.IsTrue(second.IsNull);
	}

	private static ProbeService Create(Func<ValueTask<DataModelValue>> work, DataModelList? parameters = null, CancellationToken token = default) =>
		new(work)
		{
			ExternalServiceSourceBase = Mock.Of<IExternalServiceSource>(),
			ExternalServiceParametersBase = Mock.Of<IExternalServiceParameters>(source => source.Parameters == new DataModelValue(parameters ?? new DataModelList())),
			DisposeTokenBase = new DisposeToken(token),
			TaskMonitorBase = new ImmediateTaskMonitor()
		};

	private sealed class ProbeService(Func<ValueTask<DataModelValue>> work) : ExternalServiceBase
	{
		public string? String(string name) => GetString(name);

		public string RequiredString(string name) => GetRequiredString(name);

		public int RequiredInt(string name) => GetRequiredInt(name);

		public bool Bool(string name, bool defaultValue = false) => GetBool(name, defaultValue);

		public string? Json(string name) => GetJson(name);

		public ValueTask<DataModelValue> Wait() => WaitForDestroy();

		protected override ValueTask<DataModelValue> Execute() => work();
	}

	private sealed class ImmediateTaskMonitor : ITaskMonitor
	{
	#region Interface ITaskMonitor

		public Task WaitAsync(Task task, CancellationToken token) => task;

		public Task<TResult> WaitAsync<TResult>(Task<TResult> task, CancellationToken token) => task;

		public ValueTask WaitAsync(ValueTask valueTask, CancellationToken token) => valueTask;

		public ValueTask<TResult> WaitAsync<TResult>(ValueTask<TResult> valueTask, CancellationToken token) => valueTask;

		public void Forget(Task task, string? operation) { }

		public void Forget(ValueTask valueTask, string? operation) { }

		public void Forget<TResult>(ValueTask<TResult> valueTask, string? operation) { }

	#endregion
	}
}
