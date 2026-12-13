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

using System.Diagnostics;
using System.Net;
using System.Net.Mail;
using System.Text;
using Xtate.Logging.Extensions;
using Xtate.DataTypes;
using Xtate.Logging;
using Xtate.Security;
using Xtate.StateMachineHost;

namespace Xtate.ExternalServices.SmtpClient.Services;

[InstantiatedByIoC]
public class SmtpClientService : ExternalServiceBase
{
	private const int CredentialsWithoutTlsEventId = 17101;

	private const int SentEventId = 17102;

	public class Provider() : ExternalServiceProviderBase<SmtpClientService>(type: @"http://xtate.net/scxml/service/#SMTPClient", alias: @"smtp");

	public required ILogger<SmtpClientService> Logger { private get; [SetByIoC] init; }

	/// <summary>The invoke of the service: the session of the logger is the one of the machine that invokes.</summary>
	public required IExternalServiceInvokeId ExternalServiceInvokeId { private get; [SetByIoC] init; }

	/// <summary>The security context of the state machine that invokes the service.</summary>
	public required SecurityContext SecurityContext { private get; [SetByIoC] init; }

	protected override async ValueTask<DataModelValue> Execute()
	{
		SecurityContext.Demand(SecurityPermissions.InvokeNetworkServices);

		var parameters = Parameters.AsListOrEmpty();
		var host = parameters["server"].AsString();
		var port = parameters["port"].AsNumberOrDefault();
		using var client = new System.Net.Mail.SmtpClient(host, port is { } portValue ? (int)portValue : 25);
		var hasCredentials = false;

		if (parameters["userName"].AsStringOrDefault() is { Length: > 0 } userName)
		{
			var password = parameters["password"].AsStringOrDefault();
			client.Credentials = new NetworkCredential(userName, password);
			hasCredentials = true;
		}

		if (parameters["deliveryFormat"].AsStringOrDefault() is { Length: > 0 } deliveryFormatString)
		{
			client.DeliveryFormat = (SmtpDeliveryFormat)Enum.Parse(typeof(SmtpDeliveryFormat), deliveryFormatString, parameters.CaseInsensitive);
		}

		client.EnableSsl = parameters["enableSsl"].AsBooleanOrDefault() ?? false;

		if (hasCredentials && !client.EnableSsl)
		{
			// Never the user name or the password.
			await Logger.Write(Level.Warning,
							   CredentialsWithoutTlsEventId,
							   $@"SMTP credentials are sent without TLS: set enableSsl. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Server: [{client.Host:@server}], Port: [{client.Port:@port}]").ConfigureAwait(false);
		}

		if (parameters["timeout"].AsStringOrDefault() is { Length: > 0 } timeoutString)
		{
			client.Timeout = int.Parse(timeoutString);
		}

		var textBody = parameters["body"].AsStringOrDefault();
		var htmlBody = parameters["htmlBody"].AsStringOrDefault();

		using var message = new MailMessage(parameters["from"].AsString(), parameters["to"].AsString());

		message.Body = htmlBody ?? textBody ?? string.Empty;
		message.IsBodyHtml = htmlBody is not null;
		message.BodyEncoding = Encoding.UTF8;
		message.Subject = parameters["subject"].AsStringOrDefault() ?? string.Empty;
		message.SubjectEncoding = Encoding.UTF8;

		var stopwatch = Stopwatch.StartNew();

		// SendMailAsync takes no token on every target: the cancel of the invoke stops the send, which ends with a cancelled task.
		DestroyToken.ThrowIfCancellationRequested();

		// Registered after the start of the send: SendAsyncCancel does nothing before it, and a cancel in between would be lost.
		var send = client.SendMailAsync(message);

		using (DestroyToken.Register(static state => ((System.Net.Mail.SmtpClient)state!).SendAsyncCancel(), client))
		{
			await send.ConfigureAwait(false);
		}

		// Not the addresses, the subject, the body or the credentials.
		await LogSafely.Write(() => Logger.Write(Level.Info,
						   SentEventId,
						   $@"Mail is sent. InvokeId: [{ExternalServiceInvokeId.InvokeId:@invokeId}], Server: [{client.Host:@server}], Port: [{client.Port:@port}], Tls: [{client.EnableSsl:@tls}], Html: [{message.IsBodyHtml:@html}], Duration: [{stopwatch.Elapsed.TotalMilliseconds:@durationMs|F0}]")).ConfigureAwait(false);

		return default;
	}
}
