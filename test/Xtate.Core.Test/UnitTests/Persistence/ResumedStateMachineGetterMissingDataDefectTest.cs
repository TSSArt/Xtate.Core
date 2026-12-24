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

using Xtate.Interpreter;
using Xtate.Persistence;
using Xtate.Persistence.Extensions;
using Xtate.Persistence.Internal;
using Xtate.Persistence.Services;
using Xtate.StateMachine;

namespace Xtate.Core.Test.UnitTests.Persistence;

/// <summary>
///     A stored state machine definition must identify its format version and session.
/// </summary>
[TestClass]
public class ResumedStateMachineGetterMissingDataDefectTest
{
	[TestMethod]
	public void StorageWithoutVersion_IsRefused()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		new Bucket(storage).AddId(Key.SessionId, SessionId.FromString("session"));

		// ReSharper disable once AccessToDisposedClosure
		Assert.ThrowsExactly<PersistenceException>(() => CreateGetter(storage, SessionId.FromString("session")));
	}

	[TestMethod]
	public void StorageWithoutSessionId_IsRefused()
	{
		using var storage = new InMemoryStorage(writeOnly: false);
		new Bucket(storage).Add(Key.Version, value: 1);

		// ReSharper disable once AccessToDisposedClosure
		Assert.ThrowsExactly<PersistenceException>(() => CreateGetter(storage, SessionId.FromString("session")));
	}

	[TestMethod]
	public void EmptyStorage_IsRefused()
	{
		using var storage = new InMemoryStorage(writeOnly: false);

		// ReSharper disable once AccessToDisposedClosure
		Assert.ThrowsExactly<PersistenceException>(() => CreateGetter(storage, SessionId.FromString("session")));
	}

	private static ResumedStateMachineGetter CreateGetter(IStorage storage, SessionId sessionId) =>
		new(Mock.Of<IStateMachineSessionId>(value => value.SessionId == sessionId), storage, static memory => new InMemoryStorage(memory.Span), new ResumedStateMachineData());
}
