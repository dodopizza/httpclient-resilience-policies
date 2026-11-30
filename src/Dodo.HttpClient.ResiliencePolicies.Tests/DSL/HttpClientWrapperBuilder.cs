using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;

namespace Dodo.HttpClientResiliencePolicies.Tests.DSL
{
	public sealed class HttpClientWrapperBuilder
	{
		private const string ClientName = "TestClient";
		private readonly Uri _uri = new Uri("http://localhost");

		private readonly Dictionary<string, HttpStatusCode> _hostsResponseCodes =
			new Dictionary<string, HttpStatusCode>();

		private readonly bool _useSettingsFactory;
		private ResiliencePoliciesSettings _resiliencePoliciesSettings;
		private TimeSpan _responseLatency = TimeSpan.Zero;
		private TimeSpan? _retryAfterSpan;
		private DateTime? _retryAfterDate;

		public HttpClientWrapperBuilder(bool useSettingsFactory = false)
		{
			_useSettingsFactory = useSettingsFactory;
		}

		public HttpClientWrapperBuilder WithStatusCode(HttpStatusCode statusCode)
		{
			_hostsResponseCodes.Add(string.Empty, statusCode);
			return this;
		}

		public HttpClientWrapperBuilder WithHostAndStatusCode(string host, HttpStatusCode statusCode)
		{
			_hostsResponseCodes.Add(host, statusCode);
			return this;
		}

		public HttpClientWrapperBuilder WithResiliencePolicySettings(ResiliencePoliciesSettings resiliencePoliciesSettings)
		{
			_resiliencePoliciesSettings = resiliencePoliciesSettings;
			return this;
		}

		public HttpClientWrapperBuilder WithResponseLatency(TimeSpan responseLatency)
		{
			_responseLatency = responseLatency;
			return this;
		}

		public HttpClientWrapperBuilder WithRetryAfterHeader(TimeSpan delay)
		{
			_retryAfterSpan = delay;
			return this;
		}

		public HttpClientWrapperBuilder WithRetryAfterHeader(DateTime date)
		{
			_retryAfterDate = date;
			return this;
		}

		public HttpClientWrapper Please()
		{
			var handler = new MockHttpMessageHandler(_hostsResponseCodes, _responseLatency);

			if (_retryAfterDate.HasValue)
			{
				handler.SetRetryAfterResponseHeader(_retryAfterDate.Value);
			}

			if (_retryAfterSpan.HasValue)
			{
				handler.SetRetryAfterResponseHeader(_retryAfterSpan.Value);
			}

			var settings = _resiliencePoliciesSettings ?? new ResiliencePoliciesSettings();
			var services = new ServiceCollection();
			var builder = _useSettingsFactory
				// Same client as AddJsonClient, with the policies from the settings factory overload.
				? services
					.AddHttpClient<IMockJsonClient, MockJsonClient>(ClientName, client =>
					{
						client.BaseAddress = _uri;
						client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
						client.Timeout = settings.OverallTimeout + TimeSpan.FromMilliseconds(1000);
					})
					.AddResiliencePolicies(_ => settings)
				: services.AddJsonClient<IMockJsonClient, MockJsonClient>(_uri, settings, ClientName);
			builder.ConfigurePrimaryHttpMessageHandler(() => handler);

			var serviceProvider = services.BuildServiceProvider();
			var client = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
			return new HttpClientWrapper(serviceProvider, client, handler);
		}
	}
}
