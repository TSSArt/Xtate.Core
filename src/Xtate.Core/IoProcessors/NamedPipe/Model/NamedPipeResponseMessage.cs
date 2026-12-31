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

namespace Xtate.IoProcessors.NamedPipe;

public readonly struct NamedPipeResponseMessage
{
	private const string TimestampKey = @"timestamp";

	private const string ErrorTypeKey = @"errorType";

	private const string ExceptionMessageKey = @"exceptionMessage";

	private const string ExceptionTextKey = @"exceptionText";

	private const string HostUriKey = @"hostUri";

	public readonly NamedPipeErrorType ErrorType;

	public readonly string? ExceptionMessage;

	public readonly string? ExceptionText;

	/// <summary>The address of the host that takes the event, when the answer is a redirect.</summary>
	public readonly Uri? HostUri;

	public NamedPipeResponseMessage(DateTime timestamp) => Timestamp = timestamp;

	public NamedPipeResponseMessage(DateTime? timestamp, Uri hostUri)
	{
		Timestamp = timestamp;
		ErrorType = NamedPipeErrorType.Redirect;
		HostUri = hostUri;
	}

	public NamedPipeResponseMessage(DateTime? timestamp, Exception exception)
	{
		Timestamp = timestamp;
		ErrorType = NamedPipeErrorType.Exception;
		ExceptionMessage = exception.Message;

#if DEBUG

		ExceptionText = exception.ToString();

#endif
	}

	/// <param name="message">What <see cref="ToDataModel" /> of the sender returned.</param>
	public NamedPipeResponseMessage(DataModelList message)
	{
		Timestamp = message[TimestampKey].AsDateTimeOrDefault()?.ToDateTime();
		ErrorType = (NamedPipeErrorType)message[ErrorTypeKey].AsNumber().ToInt32();
		ExceptionMessage = message[ExceptionMessageKey].AsStringOrDefault();
		ExceptionText = message[ExceptionTextKey].AsStringOrDefault();
		HostUri = message[HostUriKey].AsStringOrDefault() is { } hostUri ? new Uri(hostUri, UriKind.RelativeOrAbsolute) : null;
	}

	public DateTime? Timestamp { get; }

	public DataModelList ToDataModel() =>
		new()
		{
			{ TimestampKey, Timestamp },
			{ ErrorTypeKey, (int)ErrorType },
			{ ExceptionMessageKey, ExceptionMessage },
			{ ExceptionTextKey, ExceptionText },
			{ HostUriKey, HostUri?.ToString() }
		};
}
