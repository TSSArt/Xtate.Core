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

using Xtate.StateMachine;
using Xtate.StateMachine.Validator;

namespace Xtate.Scxml.Services;

/// <summary>
///     The state machines of the valid documents, so that a document is not parsed again. An invalid one is parsed every
///     time.
/// </summary>
[InstantiatedByIoC]
public class StateMachineCache(TimeProvider timeProvider)
{
	private static readonly TimeSpan MinLifetime = TimeSpan.FromSeconds(30);

	private readonly WeakReferenceCache<object, IStateMachine> _cache = new(MinLifetime, timeProvider);

	/// <summary>
	///     Returns the state machine of the document <paramref name="key" /> stands for, and parses the document only when
	///     its state machine is not in the cache. Sessions that ask for a new document at the same time may each parse it.
	/// </summary>
	/// <param name="key">
	///     Identifies the document, compared with <see cref="object.Equals(object)" />. It holds everything the result
	///     depends on: two documents, or two sessions that must not share one, need different keys.
	/// </param>
	/// <param name="errorProcessor">
	///     The one of the calling session, which <paramref name="stateMachineFactory" /> gives the errors to. A document
	///     with errors is not cached.
	/// </param>
	/// <param name="stateMachineFactory">
	///     Loads, parses and validates the document. What it throws goes to the caller, and nothing is cached.
	/// </param>
	/// <param name="arg">Passed to <paramref name="stateMachineFactory" />, which so needs no closure.</param>
	/// <typeparam name="TArg">The type of <paramref name="arg" />.</typeparam>
	/// <returns>
	///     The state machine, shared with other sessions. One of an invalid document is returned too when
	///     <paramref name="errorProcessor" /> only collects the errors.
	/// </returns>
	/// <exception cref="StateMachineValidationException">
	///     The document is invalid, and <paramref name="errorProcessor" /> throws at the first error.
	/// </exception>
	public async ValueTask<IStateMachine> GetOrAdd<TArg>(object key,
														 IErrorProcessor errorProcessor,
														 Func<TArg, ValueTask<IStateMachine>> stateMachineFactory,
														 TArg arg)
	{
		if (!_cache.TryGetValue(key, out var stateMachine))
		{
			stateMachine = await stateMachineFactory(arg).ConfigureAwait(false);

			// The processor may only have collected the errors: its session throws them later, another one would not know of them.
			if (!errorProcessor.HasErrors)
			{
				_cache.Set(key, stateMachine);
			}
		}

		return stateMachine;
	}
}
