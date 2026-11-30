using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.CircuitBreakerPolicy;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Polly.CircuitBreaker;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class SettingsFactoryTests
	{
		private const string ClientName = "TestClient";

		[Test]
		public async Task Should_create_settings_once_with_services_from_container()
		{
			var factoryCalls = 0;
			Marker resolved = null;
			var marker = new Marker();
			var client = CreateClient(
				HttpStatusCode.OK,
				services => services.AddSingleton(marker),
				provider =>
				{
					Interlocked.Increment(ref factoryCalls);
					resolved = provider.GetRequiredService<Marker>();
					return new ResiliencePoliciesSettings();
				});

			await Helper.InvokeMultipleHttpRequests(client, 4);
			await Helper.InvokeMultipleHttpRequests(client, 4);

			Assert.That(factoryCalls, Is.EqualTo(1));
			Assert.That(resolved, Is.SameAs(marker));
		}

		[Test]
		public void Should_not_create_settings_until_first_request()
		{
			var factoryCalls = 0;

			CreateClient(
				HttpStatusCode.OK,
				_ => { },
				_ =>
				{
					Interlocked.Increment(ref factoryCalls);
					return new ResiliencePoliciesSettings();
				});

			Assert.That(factoryCalls, Is.EqualTo(0));
		}

		[Test]
		public async Task Should_break_and_keep_circuit_open_between_requests()
		{
			var breaks = 0;
			var client = CreateClient(
				HttpStatusCode.ServiceUnavailable,
				_ => { },
				_ => BuildBreakingSettings(() => Interlocked.Increment(ref breaks)));

			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(client, 4));
			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(client, 1));

			Assert.That(breaks, Is.EqualTo(1));
		}

		[Test]
		public async Task Should_keep_circuit_open_after_handler_rotation()
		{
			var factoryCalls = 0;
			var handlersCreated = 0;
			var services = new ServiceCollection();
			services
				.AddHttpClient(ClientName)
				.AddResiliencePolicies(_ =>
				{
					Interlocked.Increment(ref factoryCalls);
					return BuildBreakingSettings(() => { });
				})
				.ConfigurePrimaryHttpMessageHandler(() =>
				{
					Interlocked.Increment(ref handlersCreated);
					return new MockHttpMessageHandler(HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);
				})
				.SetHandlerLifetime(TimeSpan.FromSeconds(1));
			var factory = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();

			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(factory.CreateClient(ClientName), 4));
			await Task.Delay(TimeSpan.FromSeconds(1.5));
			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(factory.CreateClient(ClientName), 1));

			Assert.That(handlersCreated, Is.EqualTo(2));
			Assert.That(factoryCalls, Is.EqualTo(1));
		}

		[Test]
		public async Task Should_fail_request_when_settings_factory_returns_null()
		{
			var client = CreateClient(HttpStatusCode.OK, _ => { }, _ => null);

			var exception = await Assert.CatchAsync<InvalidOperationException>(async () =>
				await client.GetAsync("http://localhost"));

			Assert.That(exception.Message, Does.Contain("returned null"));
		}

		[Test]
		public void Should_throw_when_settings_factory_is_null()
		{
			var builder = new ServiceCollection().AddHttpClient(ClientName);

			Assert.Throws<ArgumentNullException>(() =>
				builder.AddResiliencePolicies((Func<IServiceProvider, ResiliencePoliciesSettings>)null));
		}

		private static HttpClient CreateClient(
			HttpStatusCode statusCode,
			Action<IServiceCollection> configureServices,
			Func<IServiceProvider, ResiliencePoliciesSettings> settingsFactory)
		{
			var handler = new MockHttpMessageHandler(statusCode, TimeSpan.Zero);
			var services = new ServiceCollection();
			configureServices(services);
			services
				.AddHttpClient(ClientName)
				.AddResiliencePolicies(settingsFactory)
				.ConfigurePrimaryHttpMessageHandler(() => handler);

			return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
		}

		private static ResiliencePoliciesSettings BuildBreakingSettings(Action onBreak)
		{
			return new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(5),
				RetryPolicySettings = RetryPolicySettings.Constant(5, TimeSpan.FromMilliseconds(100)),
				CircuitBreakerPolicySettings = new CircuitBreakerPolicySettings(
					failureThreshold: 0.5,
					minimumThroughput: 2,
					durationOfBreak: TimeSpan.FromMinutes(1),
					samplingDuration: TimeSpan.FromMilliseconds(20)),
				OnBreak = (response, time) => onBreak(),
			};
		}

		private sealed class Marker
		{
		}
	}
}
