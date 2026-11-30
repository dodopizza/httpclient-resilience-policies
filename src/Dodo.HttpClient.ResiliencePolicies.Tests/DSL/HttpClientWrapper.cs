using System;
using System.Net.Http;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Dodo.HttpClientResiliencePolicies.Tests.DSL
{
	public sealed class HttpClientWrapper : IDisposable
	{
		private readonly ServiceProvider _services;
		private readonly MockHttpMessageHandler _handler;

		public HttpClient Client { get; }
		public long NumberOfCalls => _handler.NumberOfCalls;

		public HttpClientWrapper(ServiceProvider services, HttpClient client, MockHttpMessageHandler handler)
		{
			_services = services;
			Client = client;
			_handler = handler;
		}

		public void Dispose()
		{
			Client.Dispose();
			_services.Dispose();
		}
	}
}
