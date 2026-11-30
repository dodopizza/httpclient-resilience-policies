using System;
using System.Collections.Generic;
using System.Linq;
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

		private readonly List<ServiceProvider> _providers = new List<ServiceProvider>();

		[TearDown]
		public void DisposeProviders()
		{
			_providers.ForEach(provider => provider.Dispose());
			_providers.Clear();
		}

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
		public async Task Should_give_factory_the_root_provider()
		{
			Exception scopedResolution = null;
			var services = new ServiceCollection();
			services.AddScoped<Marker>();
			services
				.AddHttpClient(ClientName)
				.AddResiliencePolicies(provider =>
				{
					// Scope validation rejects scoped services only on the root provider.
					scopedResolution = Assert.Catch(() => provider.GetRequiredService<Marker>());
					return new ResiliencePoliciesSettings();
				})
				.ConfigurePrimaryHttpMessageHandler(() => new MockHttpMessageHandler(HttpStatusCode.OK, TimeSpan.Zero));
			await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

			await root.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName).GetAsync("http://localhost");

			Assert.That(scopedResolution, Is.InstanceOf<InvalidOperationException>());
		}

		[Test]
		public async Task Should_create_settings_per_container()
		{
			var resolved = new List<Marker>();
			var services = new ServiceCollection();
			services.AddSingleton<Marker>();
			services
				.AddHttpClient(ClientName)
				.AddResiliencePolicies(provider =>
				{
					resolved.Add(provider.GetRequiredService<Marker>());
					return new ResiliencePoliciesSettings();
				})
				.ConfigurePrimaryHttpMessageHandler(() => new MockHttpMessageHandler(HttpStatusCode.OK, TimeSpan.Zero));
			await using var first = services.BuildServiceProvider();
			await using var second = services.BuildServiceProvider();

			await first.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName).GetAsync("http://localhost");
			await second.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName).GetAsync("http://localhost");

			Assert.That(resolved, Has.Count.EqualTo(2));
			Assert.That(resolved[0], Is.SameAs(first.GetRequiredService<Marker>()));
			Assert.That(resolved[1], Is.SameAs(second.GetRequiredService<Marker>()));
		}

		[Test]
		public async Task Should_create_settings_once_for_concurrent_first_requests()
		{
			const int requestCount = 16;
			var factoryCalls = 0;
			var client = CreateClient(
				HttpStatusCode.OK,
				_ => { },
				_ =>
				{
					Interlocked.Increment(ref factoryCalls);
					// Keep the first call busy while the other requests arrive.
					Thread.Sleep(100);
					return new ResiliencePoliciesSettings();
				});
			using var start = new ManualResetEventSlim();
			var requests = Enumerable.Range(0, requestCount)
				.Select(_ => Task.Run(async () =>
				{
					start.Wait();
					return await client.GetAsync("http://localhost");
				}))
				.ToArray();

			start.Set();
			var responses = await Task.WhenAll(requests);

			Assert.That(responses, Has.All.Property(nameof(HttpResponseMessage.StatusCode)).EqualTo(HttpStatusCode.OK));
			Assert.That(factoryCalls, Is.EqualTo(1));
		}

		[Test]
		public async Task Should_call_settings_factory_again_after_it_throws()
		{
			var factoryCalls = 0;
			var client = CreateClient(
				HttpStatusCode.OK,
				_ => { },
				_ => Interlocked.Increment(ref factoryCalls) == 1
					? throw new InvalidOperationException("Not ready yet.")
					: new ResiliencePoliciesSettings());

			var exception = await Assert.CatchAsync<InvalidOperationException>(async () =>
				await client.GetAsync("http://localhost"));
			var response = await client.GetAsync("http://localhost");

			Assert.That(exception.Message, Is.EqualTo("Not ready yet."));
			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(factoryCalls, Is.EqualTo(2));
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
			await using var provider = services.BuildServiceProvider();
			var factory = provider.GetRequiredService<IHttpClientFactory>();

			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(factory.CreateClient(ClientName), 4));
			// The factory builds a new handler once the expiry timer of the first one has fired.
			for (var deadline = DateTime.UtcNow.AddSeconds(15); handlersCreated < 2 && DateTime.UtcNow < deadline;)
			{
				await Task.Delay(200);
				factory.CreateClient(ClientName).Dispose();
			}

			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(factory.CreateClient(ClientName), 1));

			Assert.That(handlersCreated, Is.EqualTo(2));
			Assert.That(factoryCalls, Is.EqualTo(1));
		}

		[Test]
		public async Task Should_fail_request_and_call_settings_factory_again_when_it_returns_null()
		{
			var factoryCalls = 0;
			var client = CreateClient(
				HttpStatusCode.OK,
				_ => { },
				_ => Interlocked.Increment(ref factoryCalls) == 1
					? null
					: new ResiliencePoliciesSettings());

			var exception = await Assert.CatchAsync<InvalidOperationException>(async () =>
				await client.GetAsync("http://localhost"));
			var response = await client.GetAsync("http://localhost");

			Assert.That(exception.Message, Does.Contain("returned null"));
			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(factoryCalls, Is.EqualTo(2));
		}

		[Test]
		public void Should_throw_when_settings_factory_is_null()
		{
			var builder = new ServiceCollection().AddHttpClient(ClientName);

			Assert.Throws<ArgumentNullException>(() =>
				builder.AddResiliencePolicies((Func<IServiceProvider, ResiliencePoliciesSettings>)null));
		}

		private HttpClient CreateClient(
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

			var provider = services.BuildServiceProvider();
			_providers.Add(provider);
			return provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);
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
					samplingDuration: TimeSpan.FromSeconds(10)),
				OnBreak = (response, time) => onBreak(),
			};
		}

		private sealed class Marker
		{
		}
	}
}
