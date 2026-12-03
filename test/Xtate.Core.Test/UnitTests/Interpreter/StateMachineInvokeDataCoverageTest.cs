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

using Xtate.DataTypes;
using Xtate.Interpreter;
using Xtate.Interpreter.Services;

namespace Xtate.Core.Test.UnitTests.Interpreter;

[TestClass]
public class StateMachineInvokeDataCoverageTest
{
	[TestMethod]
	public void WithoutInheritedData_ThereAreNone()
	{
		var invokeData = new StateMachineInvokeData { StateMachineInheritedInvokeData = null };

		Assert.IsTrue(invokeData.InvokeData.IsUndefined);
	}

	[TestMethod]
	public async Task SettingAProperty_KeepsTheOthersAndReplacesItsOwn()
	{
		var invokeData = Create(new DataModelList { { "a", "1" }, { "b", "2" } });

		await invokeData.SetInvokeDataProperty(property: "b", value: "3");
		await invokeData.SetInvokeDataProperty(property: "c", value: "4");

		var list = invokeData.InvokeData.AsList();
		Assert.AreEqual(expected: "1", list["a"].AsString());
		Assert.AreEqual(expected: "3", list["b"].AsString());
		Assert.AreEqual(expected: "4", list["c"].AsString());
		Assert.AreEqual(expected: 3, list.Count);
	}

	[TestMethod]
	public async Task TheStoredValueIsAConstantCopy()
	{
		var inherited = new DataModelList { { "a", "1" } };
		var invokeData = Create(inherited);
		var value = new DataModelList { { "x", "before" } };

		await invokeData.SetInvokeDataProperty(property: "v", value);
		inherited["a"] = "changed";
		value["x"] = "after";

		var list = invokeData.InvokeData.AsList();
		Assert.AreEqual(expected: "1", list["a"].AsString(), message: "the inherited data are copied");
		Assert.AreEqual(expected: "before", list["v"].AsList()["x"].AsString(), message: "the value is copied");
		Assert.ThrowsExactly<InvalidOperationException>(() => list["a"] = "x");
	}

	[TestMethod]
	public async Task XInvoke_IsReadAnewAtEveryAccess()
	{
		var invokeData = Create(new DataModelList());
		var property = new InvokeXDataModelProperty { StateMachineInvokeData = invokeData };
		var value = property.Value;

		await invokeData.SetInvokeDataProperty(property: "k", value: "v");

		Assert.AreEqual(expected: "invoke", property.Name);
		Assert.AreEqual(expected: "v", value.AsList()["k"].AsString());
	}

	private static StateMachineInvokeData Create(DataModelList inherited) =>
		new() { StateMachineInheritedInvokeData = Mock.Of<IStateMachineInheritedInvokeData>(data => data.InheritedInvokeData == new DataModelValue(inherited)) };
}
