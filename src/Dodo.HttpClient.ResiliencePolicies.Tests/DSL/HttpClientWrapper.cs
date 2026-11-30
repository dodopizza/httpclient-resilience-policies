using System;
using System.Net.Http;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Dodo.HttpClientResiliencePolicies.Tests.DSL
{
	public sealed class HttpClientWrapper(
		ServiceProvider services,
		HttpClient client,
		MockHttpMessageHandler handler) : IDisposable
	{
		public HttpClient Client { get; } = client;
		public long NumberOfCalls => handler.NumberOfCalls;

		public void Dispose()
		{
			Client.Dispose();
			services.Dispose();
		}
	}
}
