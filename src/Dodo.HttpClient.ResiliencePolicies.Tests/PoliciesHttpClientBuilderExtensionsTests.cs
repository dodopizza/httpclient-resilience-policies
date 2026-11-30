using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class PoliciesHttpClientBuilderExtensionsTests
	{
		[Test]
		public async Task Should_retry_with_default_settings()
		{
			var handler = new MockHttpMessageHandler(HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);
			// Retry-After of zero skips the default jitter delays, which are about two seconds.
			handler.SetRetryAfterResponseHeader(TimeSpan.Zero);
			var services = new ServiceCollection();
			services
				.AddHttpClient("TestClient")
				.AddResiliencePolicies()
				.ConfigurePrimaryHttpMessageHandler(() => handler);
			await using var provider = services.BuildServiceProvider();
			using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("TestClient");

			var response = await client.GetAsync("http://localhost");

			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
			Assert.That(handler.NumberOfCalls, Is.EqualTo(Defaults.Retry.RetryCount + 1));
		}
	}
}
