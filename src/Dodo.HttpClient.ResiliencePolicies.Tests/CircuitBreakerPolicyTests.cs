using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.CircuitBreakerPolicy;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Dodo.HttpClientResiliencePolicies.Tests.DSL;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture(false)]
	[TestFixture(true)]
	public class CircuitBreakerTests
	{
		private readonly bool _useSettingsFactory;

		public CircuitBreakerTests(bool useSettingsFactory)
		{
			_useSettingsFactory = useSettingsFactory;
		}

		private readonly List<ServiceProvider> _providers = new List<ServiceProvider>();

		private HttpClientWrapperBuilder Builder => new HttpClientWrapperBuilder(_useSettingsFactory);

		[TearDown]
		public void DisposeProviders()
		{
			_providers.ForEach(provider => provider.Dispose());
			_providers.Clear();
		}

		[Test]
		public async Task Should_break_after_4_concurrent_calls()
		{
			const int retryCount = 5;
			const int minimumThroughput = 2;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(5),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(100)),
				CircuitBreakerPolicySettings = BuildCircuitBreakerSettings(minimumThroughput),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 4;
			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount));

			Assert.That(wrapper.NumberOfCalls, Is.LessThanOrEqualTo(taskCount));
		}

		[Test]
		public async Task Should_Open_Circuit_Breaker_for_RU_and_do_not_affect_EE()
		{
			const int retryCount = 5;
			const int minimumThroughput = 2;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(5),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(50)),
				CircuitBreakerPolicySettings = BuildCircuitBreakerSettings(minimumThroughput),
			};
			using var wrapper = Builder
				.WithHostAndStatusCode("ru-prod.com", HttpStatusCode.ServiceUnavailable)
				.WithHostAndStatusCode("ee-prod.com", HttpStatusCode.OK)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 4;
			await Assert.CatchAsync<BrokenCircuitException>(async () =>
				await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount,
					"http://ru-prod.com/Test1/Test2"));

			await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount,
				"http://ee-prod.com/Test3/Test4/Test5");

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(minimumThroughput + taskCount));
		}

		[Test]
		public async Task Should_not_break_on_429()
		{
			const int retryCount = 5;
			const int minimumThroughput = 2;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(5),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(100)),
				CircuitBreakerPolicySettings = BuildCircuitBreakerSettings(minimumThroughput),
				ExtraBreakCondition = BreakConditions.None
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.TooManyRequests)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 4;
			await Assert.DoesNotThrowAsync(async () =>
				await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(taskCount));
		}

		[Test]
		public async Task Should_break_on_429_by_default()
		{
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.TooManyRequests);
			var client = CreateClient(handler, BuildRecoverySettings());

			await client.GetAsync("http://localhost");
			await client.GetAsync("http://localhost");

			await Assert.CatchAsync<BrokenCircuitException>(async () => await client.GetAsync("http://localhost"));
		}

		[Test]
		public async Task Should_break_on_extra_break_condition()
		{
			var settings = BuildRecoverySettings();
			settings.ExtraBreakCondition = response => response.StatusCode == HttpStatusCode.NotFound;
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.NotFound);
			var client = CreateClient(handler, settings);

			await client.GetAsync("http://localhost");
			await client.GetAsync("http://localhost");

			await Assert.CatchAsync<BrokenCircuitException>(async () => await client.GetAsync("http://localhost"));
		}

		[Test]
		public async Task Should_break_on_timeouts_per_try()
		{
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(5),
				TimeoutPerTry = TimeSpan.FromMilliseconds(50),
				RetryPolicySettings = RetryPolicySettings.Constant(0),
				CircuitBreakerPolicySettings = BuildCircuitBreakerSettings(2),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.OK)
				.WithResponseLatency(TimeSpan.FromMilliseconds(500))
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () => await wrapper.Client.GetAsync("http://localhost"));
			await Assert.CatchAsync<TimeoutRejectedException>(async () => await wrapper.Client.GetAsync("http://localhost"));
			await Assert.CatchAsync<BrokenCircuitException>(async () => await wrapper.Client.GetAsync("http://localhost"));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(2));
		}

		[Test]
		public async Task Should_not_break_below_failure_threshold()
		{
			var settings = BuildRecoverySettings();
			settings.CircuitBreakerPolicySettings = new CircuitBreakerPolicySettings(
				failureThreshold: 0.9,
				minimumThroughput: 2,
				durationOfBreak: TimeSpan.FromMinutes(1),
				samplingDuration: TimeSpan.FromSeconds(10));
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.OK);
			var client = CreateClient(handler, settings);

			await client.GetAsync("http://localhost");
			handler.StatusCode = HttpStatusCode.ServiceUnavailable;
			// The breaker checks the ratio on a failure: one out of two is 0.5, which opens it at the default
			// threshold, but not at 0.9.
			await client.GetAsync("http://localhost");
			handler.StatusCode = HttpStatusCode.OK;
			var response = await client.GetAsync("http://localhost");

			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
		}

		[Test]
		public async Task Should_half_open_and_reset_after_break_when_host_recovers()
		{
			var events = new ConcurrentQueue<string>();
			var settings = BuildRecoverySettings();
			settings.OnBreak = (_, __) => events.Enqueue("break");
			settings.OnHalfOpen = () => events.Enqueue("half-open");
			settings.OnReset = () => events.Enqueue("reset");
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
			var client = CreateClient(handler, settings);

			await client.GetAsync("http://localhost");
			await client.GetAsync("http://localhost");
			await Assert.CatchAsync<BrokenCircuitException>(async () => await client.GetAsync("http://localhost"));

			handler.StatusCode = HttpStatusCode.OK;
			await Task.Delay(RecoveryBreak * 2);
			var response = await client.GetAsync("http://localhost");

			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(events, Is.EqualTo(new[] { "break", "half-open", "reset" }));
		}

		[Test]
		public async Task Should_recover_after_break_with_default_handlers()
		{
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
			var client = CreateClient(handler, BuildRecoverySettings());

			await client.GetAsync("http://localhost");
			await client.GetAsync("http://localhost");
			await Assert.CatchAsync<BrokenCircuitException>(async () => await client.GetAsync("http://localhost"));

			handler.StatusCode = HttpStatusCode.OK;
			await Task.Delay(RecoveryBreak * 2);
			var halfOpenResponse = await client.GetAsync("http://localhost");
			var closedResponse = await client.GetAsync("http://localhost");

			Assert.That(halfOpenResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(closedResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
		}

		// Long enough for the request right after the break to still find the circuit open on a slow runner.
		private static readonly TimeSpan RecoveryBreak = TimeSpan.FromSeconds(1);

		private static ResiliencePoliciesSettings BuildRecoverySettings()
		{
			return new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(0),
				CircuitBreakerPolicySettings = new CircuitBreakerPolicySettings(
					failureThreshold: 0.5,
					minimumThroughput: 2,
					durationOfBreak: RecoveryBreak,
					samplingDuration: TimeSpan.FromSeconds(10)),
			};
		}

		private HttpClient CreateClient(HttpMessageHandler handler, ResiliencePoliciesSettings settings)
		{
			var services = new ServiceCollection();
			var builder = services.AddHttpClient("TestClient");
			if (_useSettingsFactory)
			{
				builder.AddResiliencePolicies(_ => settings);
			}
			else
			{
				builder.AddResiliencePolicies(settings);
			}

			builder.ConfigurePrimaryHttpMessageHandler(() => handler);

			var provider = services.BuildServiceProvider();
			_providers.Add(provider);
			return provider.GetRequiredService<IHttpClientFactory>().CreateClient("TestClient");
		}

		private static CircuitBreakerPolicySettings BuildCircuitBreakerSettings(int throughput)
		{
			return new CircuitBreakerPolicySettings(
				failureThreshold: 0.5,
				minimumThroughput: throughput,
				durationOfBreak: TimeSpan.FromMinutes(1),
				// Long enough for the failures that open the breaker to fall into one window on a slow runner.
				samplingDuration: TimeSpan.FromSeconds(10)
			);
		}
	}
}
