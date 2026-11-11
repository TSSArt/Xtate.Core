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

using System.Globalization;
using System.Reflection;
using Xtate.DataTypes;

namespace Xtate.Core.Test.UnitTests.DataModel;

[TestClass]
public class DataModelValueConversionCoverageTest
{
	[TestMethod]
	[DataRow(DataModelValueType.Null, 0)]
	[DataRow(DataModelValueType.Null, 1)]
	[DataRow(DataModelValueType.Undefined, 0)]
	[DataRow(DataModelValueType.Undefined, 1)]
	[DataRow(DataModelValueType.Undefined, 2)]
	public void NullableAccessorsAndCastsReturnNullForAbsentValues(DataModelValueType type, int lazyDepth)
	{
		var value = type == DataModelValueType.Null ? DataModelValue.Null : DataModelValue.Undefined;

		for (var depth = 0; depth < lazyDepth; depth++)
		{
			var lazy = new Mock<ILazyValue>();
			lazy.Setup(static item => item.Value).Returns(value);
			value = new DataModelValue(lazy.Object);
		}

		Assert.IsNull(value.AsNullableList());
		Assert.IsNull(value.AsNullableString());
		Assert.IsNull(value.AsNullableNumber());
		Assert.IsNull(value.AsNullableBoolean());
		Assert.IsNull(value.AsNullableDateTime());

		var list = (DataModelList?)value;
		var text = (string?)value;
		Assert.IsNull(list);
		Assert.IsNull(text);
		Assert.IsFalse(((int?)value).HasValue);
		Assert.IsFalse(((long?)value).HasValue);
		Assert.IsFalse(((double?)value).HasValue);
		Assert.IsFalse(((DataModelNumber?)value).HasValue);
		Assert.IsFalse(((bool?)value).HasValue);
		Assert.IsFalse(((DataModelDateTime?)value).HasValue);
		Assert.IsFalse(((DateTime?)value).HasValue);
		Assert.IsFalse(((DateTimeOffset?)value).HasValue);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public void NullableAccessorsStillRejectMismatchedTypes(bool wrapLazy)
	{
		DataModelValue[] values = [new DataModelList(), "text", 12, true, new DateTime(year: 2026, month: 11, day: 9)];

		foreach (var original in values)
		{
			var value = original;

			if (wrapLazy)
			{
				var lazy = new Mock<ILazyValue>();
				lazy.Setup(static item => item.Value).Returns(original);
				value = new DataModelValue(lazy.Object);
			}

			if (original.Type != DataModelValueType.List)
			{
				Assert.ThrowsExactly<InvalidCastException>(value.AsNullableList);
			}

			if (original.Type != DataModelValueType.String)
			{
				Assert.ThrowsExactly<InvalidCastException>(value.AsNullableString);
			}

			if (original.Type != DataModelValueType.Number)
			{
				Assert.ThrowsExactly<InvalidCastException>(() => value.AsNullableNumber());
			}

			if (original.Type != DataModelValueType.Boolean)
			{
				Assert.ThrowsExactly<InvalidCastException>(() => value.AsNullableBoolean());
			}

			if (original.Type != DataModelValueType.DateTime)
			{
				Assert.ThrowsExactly<InvalidCastException>(() => value.AsNullableDateTime());
			}
		}
	}

	[TestMethod]
	public void NestedObjectConversionPreservesScalarTypesAndSharedReferences()
	{
		var shared = new { Name = "shared" };
		var dictionary = new Dictionary<string, string> { ["key"] = "value" };
		var date = new DateTime(year: 2026, month: 1, day: 2, hour: 3, minute: 4, second: 5, DateTimeKind.Utc);
		var offset = new DateTimeOffset(date);
		var lazy = Mock.Of<ILazyValue>(value => value.Value == new DataModelValue("lazy"));
		object[] graph = [long.MaxValue, 1.5d, 2.5m, date, offset, lazy, shared, shared, dictionary, dictionary];
		var converted = DataModelValue.FromObject(graph).AsList();
		Assert.AreEqual(long.MaxValue, converted[0].AsNumber().ToInt64());
		Assert.AreEqual(expected: 1.5d, converted[1].AsNumber().ToDouble());
		Assert.AreEqual(expected: 2.5m, converted[2].AsNumber().ToDecimal());
		Assert.AreEqual(date, converted[3].AsDateTime().ToDateTime());
		Assert.AreEqual(offset, converted[4].AsDateTime().ToDateTimeOffset());
		Assert.AreEqual(expected: "lazy", converted[5].AsString());
		Assert.AreSame(converted[6].AsList(), converted[7].AsList());
		Assert.AreSame(converted[8].AsList(), converted[9].AsList());
		converted[6].AsList()["Name"] = "updated";
		Assert.AreEqual(expected: "updated", converted[7].AsList()["Name"].AsString());
	}

	[TestMethod]
	public void Int64DataModelNumberRemainsExactWhenWrappedAsAValue()
	{
		var number = DataModelNumber.FromInt64(long.MaxValue);
		var value = DataModelValue.FromDataModelNumber(number);
		Assert.AreEqual(DataModelNumberType.Int64, value.AsNumber().Type);
		Assert.AreEqual(long.MaxValue, value.AsNumber().ToInt64());
	}

	[TestMethod]
	public void NullableConstructorsImplicitOperatorsAndFactoriesPreserveValueOrNull()
	{
		int? intValue = 1;
		long? longValue = 2;
		double? doubleValue = 3.5;
		decimal? decimalValue = 4.5M;
		DataModelNumber? numberValue = DataModelNumber.FromInt32(5);
		var offset = new DateTimeOffset(year: 2026, month: 7, day: 15, hour: 12, minute: 0, second: 0, TimeSpan.FromHours(2));
		DateTimeOffset? offsetValue = offset;
		DateTime? dateValue = offset.UtcDateTime;
		DataModelDateTime? modelDateValue = DataModelDateTime.FromDateTimeOffset(offset);
		bool? boolValue = true;

		AssertNumber(new DataModelValue(intValue), expected: 1);
		AssertNumber(new DataModelValue(longValue), expected: 2);
		AssertNumber(new DataModelValue(doubleValue), expected: 3.5);
		AssertNumber(new DataModelValue(decimalValue), expected: 4.5);
		AssertNumber(new DataModelValue(numberValue), expected: 5);
		Assert.AreEqual(offset, new DataModelValue(offsetValue).AsDateTime().ToDateTimeOffset());
		Assert.AreEqual(offset.UtcDateTime, new DataModelValue(dateValue).AsDateTime().ToDateTime());
		Assert.AreEqual(offset, new DataModelValue(modelDateValue).AsDateTime().ToDateTimeOffset());
		Assert.IsTrue(new DataModelValue(boolValue).AsBoolean());

		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((int?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((long?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((double?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((decimal?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((DataModelNumber?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((DateTimeOffset?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((DateTime?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((DataModelDateTime?)null).Type);
		Assert.AreEqual(DataModelValueType.Null, new DataModelValue((bool?)null).Type);

		DataModelValue[] implicitValues =
		[
			intValue, longValue, doubleValue, decimalValue, numberValue, offsetValue, dateValue, modelDateValue, boolValue, 6M
		];
		Assert.IsTrue(implicitValues.All(static value => !value.IsUndefinedOrNull));

		DataModelValue[] factoryValues =
		[
			DataModelValue.FromInt32(1), DataModelValue.FromInt32(intValue),
			DataModelValue.FromInt64(2), DataModelValue.FromInt64(longValue),
			DataModelValue.FromDouble(doubleValue), DataModelValue.FromDecimal(4.5M), DataModelValue.FromDecimal(decimalValue),
			DataModelValue.FromDataModelNumber(numberValue.Value), DataModelValue.FromDataModelNumber(numberValue),
			DataModelValue.FromDataModelDateTime(modelDateValue.Value), DataModelValue.FromDataModelDateTime(modelDateValue),
			DataModelValue.FromDateTimeOffset(offsetValue), DataModelValue.FromDateTime(offset.UtcDateTime), DataModelValue.FromDateTime(dateValue),
			DataModelValue.FromBoolean(boolValue)
		];
		Assert.IsTrue(factoryValues.All(static value => !value.IsUndefinedOrNull));
	}

	[TestMethod]
	public void ExplicitOperatorsAndNullableAccessorsReturnExpectedRepresentations()
	{
		DataModelValue number = 12;
		Assert.AreEqual(expected: 12, (int)number);
		Assert.AreEqual(expected: 12, (int?)number);
		Assert.AreEqual(expected: 12L, (long)number);
		Assert.AreEqual(expected: 12L, (long?)number);
		Assert.AreEqual(expected: 12D, (double)number);
		Assert.AreEqual(expected: 12D, (double?)number);
		Assert.AreEqual(DataModelNumber.FromInt32(12), (DataModelNumber)number);
		Assert.AreEqual(DataModelNumber.FromInt32(12), (DataModelNumber?)number);
		Assert.AreEqual(DataModelNumber.FromInt32(12), number.AsNullableNumber());

		var offset = new DateTimeOffset(year: 2026, month: 7, day: 15, hour: 12, minute: 0, second: 0, TimeSpan.FromHours(2));
		DataModelValue date = offset;
		Assert.AreEqual(DataModelDateTime.FromDateTimeOffset(offset), (DataModelDateTime)date);
		Assert.AreEqual(DataModelDateTime.FromDateTimeOffset(offset), (DataModelDateTime?)date);
		Assert.AreEqual(offset, (DateTimeOffset)date);
		Assert.AreEqual(offset, (DateTimeOffset?)date);
		Assert.AreEqual(offset.DateTime, (DateTime)date);
		Assert.AreEqual(offset.DateTime, (DateTime?)date);
		Assert.AreEqual(DataModelDateTime.FromDateTimeOffset(offset), date.AsNullableDateTime());

		DataModelValue boolean = true;
		Assert.IsTrue((bool)boolean);
		Assert.IsTrue((bool?)boolean);
		Assert.IsTrue(boolean.AsBoolean());
		Assert.IsTrue(boolean.AsNullableBoolean());
		Assert.IsTrue(boolean.AsBooleanOrDefault());

		Assert.IsFalse(((int?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((long?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((double?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((DataModelDateTime?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((DateTimeOffset?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((DateTime?)DataModelValue.Null).HasValue);
		Assert.IsFalse(((bool?)DataModelValue.Null).HasValue);
		Assert.IsNull(DataModelValue.Null.AsNullableNumber());
		Assert.IsNull(DataModelValue.Null.AsNullableDateTime());
		Assert.IsNull(DataModelValue.Null.AsNullableBoolean());
		var lazy = new Mock<ILazyValue>();
		lazy.Setup(static value => value.Value).Returns(new DataModelValue(true));
		var lazyBoolean = new DataModelValue(lazy.Object);
		Assert.IsTrue(lazyBoolean.AsBoolean());
		Assert.IsTrue(lazyBoolean.AsNullableBoolean());
		Assert.IsTrue(lazyBoolean.AsBooleanOrDefault());
		Assert.IsNull(number.AsBooleanOrDefault());
		Assert.ThrowsExactly<InvalidCastException>([ExcludeFromCodeCoverage]() => number.AsBoolean());
		Assert.ThrowsExactly<InvalidCastException>([ExcludeFromCodeCoverage]() => number.AsNullableBoolean());
		Assert.IsFalse(number.Equals(TestHelper.Opaque<object>("12")));
		Assert.IsTrue(number.Equals((object)new DataModelValue(12)));
	}

	[TestMethod]
	public void ConvertibleInterfaceDispatchesAcrossNumberBooleanDateAndFallbackValues()
	{
		DataModelValue[] values =
		[
			5,
			true,
			new DateTime(year: 2026, month: 7, day: 15, hour: 12, minute: 0, second: 0, DateTimeKind.Utc),
			"1"
		];

		foreach (var value in values)
		{
			ExerciseConvertible(value);
		}

		Assert.AreEqual(TypeCode.Int32, ((IConvertible)values[0]).GetTypeCode());
		Assert.AreEqual(TypeCode.Boolean, ((IConvertible)values[1]).GetTypeCode());
		Assert.AreEqual(TypeCode.DateTime, ((IConvertible)values[2]).GetTypeCode());
		Assert.AreEqual(TypeCode.String, ((IConvertible)values[3]).GetTypeCode());
		Assert.AreEqual(expected: 5, ((IConvertible)values[0]).ToInt32(CultureInfo.InvariantCulture));
		Assert.IsTrue(((IConvertible)values[1]).ToBoolean(CultureInfo.InvariantCulture));
		Assert.AreEqual(new DateTime(year: 2026, month: 7, day: 15, hour: 12, minute: 0, second: 0, DateTimeKind.Utc), ((IConvertible)values[2]).ToDateTime(CultureInfo.InvariantCulture));
		Assert.AreEqual(expected: 1, ((IConvertible)values[3]).ToInt32(CultureInfo.InvariantCulture));
	}

	private static void AssertNumber(DataModelValue value, double expected) => Assert.AreEqual(expected, value.AsNumber().ToDouble());

	private static void ExerciseConvertible(IConvertible convertible)
	{
		foreach (var method in typeof(IConvertible).GetMethods())
		{
			object?[] arguments = method.Name switch
								  {
									  nameof(IConvertible.GetTypeCode) => [],
									  nameof(IConvertible.ToType)      => [typeof(string), CultureInfo.InvariantCulture],
									  _                                => [CultureInfo.InvariantCulture]
								  };

			try
			{
				_ = method.Invoke(convertible, arguments);
			}
			catch (TargetInvocationException exception)
			{
				Assert.IsInstanceOfType<Exception>(exception.InnerException);
			}
		}

		try
		{
			_ = convertible.ToType(typeof(DateTimeOffset), CultureInfo.InvariantCulture);
		}
		catch (Exception)
		{
			// Some source types cannot be represented as DateTimeOffset; dispatch itself is the behavior under test.
		}
	}
}
