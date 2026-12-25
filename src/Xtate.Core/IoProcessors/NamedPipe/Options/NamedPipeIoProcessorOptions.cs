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

namespace Xtate.IoProcessors.NamedPipe;

[InstantiatedByIoC]
public class NamedPipeIoProcessorOptions
{
	public string Host
	{
		get;
		set
		{
			if (Uri.CheckHostName(value) == UriHostNameType.Unknown)
			{
				throw new ArgumentException(Res.Format(Resources.Exception_IsNotValidHostName, value), nameof(value));
			}

			field = value;
		}
	} = @"localhost"; // Not ".", the local machine of the pipe API: the host is a part of the addresses, and "." is no host of a URI.

	public string? Name
	{
		get;
		set
		{
			if (value is null)
			{
				field = null;

				return;
			}

			if (value == string.Empty || value == @"." || value == @".." || Uri.EscapeDataString(value) != value)
			{
				throw new ArgumentException(Res.Format(Resources.Exception_IsNotValidNameItShouldContainOnlyAlphanumericCharacters, value), nameof(value));
			}

			field = value;
		}
	}

	public long MaxMessageSize
	{
		get;
		set
		{
			Infra.RequiresNonNegative(value);

			field = value;
		}
	} = 0;

	public TimeSpan Timeout
	{
		get;
		set
		{
			if (value < System.Threading.Timeout.InfiniteTimeSpan)
			{
				throw new ArgumentException(Res.Format(Resources.Exception_IsNotValidTimeoutValue, value), nameof(value));
			}

			field = value;
		}
	} = System.Threading.Timeout.InfiniteTimeSpan;
}
