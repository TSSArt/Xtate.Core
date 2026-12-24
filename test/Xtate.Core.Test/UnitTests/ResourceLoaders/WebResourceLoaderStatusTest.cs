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

using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using Xtate.IoC.Tools;
using Xtate.Logging;
using Xtate.ResourceLoaders;
using Xtate.ResourceLoaders.Web.Services;
using Xtate.Security;

namespace Xtate.Core.Test.UnitTests.ResourceLoaders;

[TestClass]
public class WebResourceLoaderStatusTest
{
	[TestMethod]
	[DataRow(HttpStatusCode.NotFound)]
	[DataRow(HttpStatusCode.InternalServerError)]
	public async Task Request_AnswerIsNotASuccess_Fails(HttpStatusCode status)
	{
		var loader = new WebResourceLoader
					 {
						 Logger = Mock.Of<ILogger<WebResourceLoader>>(),
						 SecurityContext = SecurityContext.FullAccess,
						 DisposeToken = new DisposeToken(CancellationToken.None),
						 HttpClientFactory = () => new HttpClient(new StatusHandler(status), disposeHandler: true),
						 ResourceFactory = static (stream, contentType) => new Resource(stream, contentType)
					 };

		Resource? resource = null;

		try
		{
			await Assert.ThrowsAsync<Exception>(async () => resource = await loader.Request(new Uri("https://example.test/machine.scxml"), headers: null));
		}
		finally
		{
			if (resource is not null)
			{
				await resource.DisposeAsync();
			}
		}
	}

	[TestMethod]
	public async Task Request_AnswerIsNotASuccess_IsAWarningWithoutUserInfoAndQuery()
	{
		var log = new RecordingLog();
		var loader = new WebResourceLoader
					 {
						 Logger = log.CreateLogger<WebResourceLoader>(),
						 SecurityContext = SecurityContext.FullAccess,
						 DisposeToken = new DisposeToken(CancellationToken.None),
						 HttpClientFactory = () => new HttpClient(new StatusHandler(HttpStatusCode.NotFound), disposeHandler: true),
						 ResourceFactory = static (stream, contentType) => new Resource(stream, contentType)
					 };

		await Assert.ThrowsAsync<HttpRequestException>(async () => await loader.Request(new Uri("https://user:SECRET-VALUE@example.test/machine.scxml?token=SECRET-VALUE"), headers: null));

		var entry = log.Single(16101);

		Assert.AreEqual(Level.Warning, entry.Level);
		Assert.Contains(substring: "Uri: [https://example.test/machine.scxml]", entry.Message!);
		Assert.Contains(substring: "StatusCode: [404]", entry.Message!);
		Assert.DoesNotContain(substring: "SECRET-VALUE", entry.Message!);
	}

	[TestMethod]
	[DataRow(HttpStatusCode.Unauthorized)]
	[DataRow(HttpStatusCode.Forbidden)]
	public async Task AccessDeniedResponseDoesNotCreateAResource(HttpStatusCode status)
	{
		var factory = new Mock<Func<Stream, ContentType?, Resource>>(MockBehavior.Strict);
		var loader = new WebResourceLoader
					 {
						 Logger = Mock.Of<ILogger<WebResourceLoader>>(),
						 SecurityContext = SecurityContext.FullAccess,
						 DisposeToken = new DisposeToken(CancellationToken.None),
						 HttpClientFactory = () => new HttpClient(new StatusHandler(status), disposeHandler: true),
						 ResourceFactory = factory.Object
					 };

		await Assert.ThrowsAsync<HttpRequestException>(async () => await loader.Request(new Uri("https://example.test/machine.scxml"), headers: null));

		factory.VerifyNoOtherCalls();
	}

	private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("<html>error page</html>") });
	}
}
