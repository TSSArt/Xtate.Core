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

using System.Xml;
using Xtate.Logging.Extensions;

namespace Xtate.Scxml;

public class XIncludeException : XtateException
{
	public XIncludeException() { }

	public XIncludeException(string? message) : base(message) { }

	public XIncludeException(string? message, XmlReader? xmlReader) : base(AddLocationInfo(message, xmlReader)) => Init(xmlReader);

	public XIncludeException(string? message, XmlReader? xmlReader, Exception? innerException) : base(AddLocationInfo(message, xmlReader), innerException) => Init(xmlReader);

	public XIncludeException(string? message, Exception? innerException) : base(message, innerException) { }

	public int? LineNumber { get; private set; }

	public int? LinePosition { get; private set; }

	public string? Location { get; private set; }

	private static string? AddLocationInfo(string? message, XmlReader? xmlReader)
	{
		if (xmlReader is null)
		{
			return message;
		}

		if (GetLocation(xmlReader) is { Length: > 0 } baseURI)
		{
			if (xmlReader is IXmlLineInfo xmlLineInfo && xmlLineInfo.HasLineInfo())
			{
				return Res.Format(Resources.Exception_XIncludeExceptionLocationLinePosition, message, baseURI, xmlLineInfo.LineNumber, xmlLineInfo.LinePosition);
			}

			return Res.Format(Resources.Exception_XIncludeExceptionLocation, message, baseURI);
		}
		else
		{
			if (xmlReader is IXmlLineInfo xmlLineInfo && xmlLineInfo.HasLineInfo())
			{
				return Res.Format(Resources.Exception_XIncludeExceptionLinePosition, message, xmlLineInfo.LineNumber, xmlLineInfo.LinePosition);
			}

			return message;
		}
	}

	// The address of a document often carries credentials in the user info or the query: they stay out of the message.
	private static string? GetLocation(XmlReader? xmlReader) =>
		xmlReader?.BaseURI is { } baseURI && Uri.TryCreate(baseURI, UriKind.RelativeOrAbsolute, out var uri) ? uri.ToLogString() : xmlReader?.BaseURI;

	private void Init(XmlReader? xmlReader)
	{
		if (GetLocation(xmlReader) is { } baseURI)
		{
			Location = baseURI;
		}

		if (xmlReader is IXmlLineInfo xmlLineInfo && xmlLineInfo.HasLineInfo())
		{
			LineNumber = xmlLineInfo.LineNumber;
			LinePosition = xmlLineInfo.LinePosition;
		}
	}
}
