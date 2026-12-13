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

using Xtate.Ancestor.Extensions;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.StateMachine;

namespace Xtate.DataModel.Services;

[InstantiatedByIoC]
public class DefaultCustomActionEvaluator : CustomActionEvaluator
{
	private const int NoHandlerEventId = 12201;

	private readonly CustomActionContainer? _customActionContainer;

	public DefaultCustomActionEvaluator(ICustomAction customAction) : base(customAction)
	{
		if (customAction.UseAncestor.Is(out _customActionContainer))
		{
			_customActionContainer.SetEvaluators(base.Values, base.Locations);
		}
	}

	public required Deferred<ILogger<DefaultCustomActionEvaluator>> Logger { private get; [SetByIoC] init; }

	public override async ValueTask Execute()
	{
		if (_customActionContainer is null)
		{
			var logger = await Logger().ConfigureAwait(false);
			await logger.Write(Level.Warning, NoHandlerEventId, $@"Custom action has no handler and is not executed. Namespace: [{XmlNamespace:@xmlNamespace}], Name: [{XmlName:@xmlName}]")
						.ConfigureAwait(false);

			return;
		}

		await _customActionContainer.Execute().ConfigureAwait(false);
	}
}
