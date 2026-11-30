using System;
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

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class CircuitBreakerTests
	{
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
			var wrapper = Create.HttpClientWrapperWrapperBuilder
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
				RetryPolicySettings =RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(50)),
				CircuitBreakerPolicySettings = BuildCircuitBreakerSettings(minimumThroughput),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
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
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.TooManyRequests)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 4;
			await Assert.DoesNotThrowAsync(async () =>
				await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(taskCount));
		}

		[Test]
		public async Task Should_half_open_and_reset_after_break_when_host_recovers()
		{
			var breaks = 0;
			var halfOpens = 0;
			var resets = 0;
			var settings = BuildRecoverySettings();
			settings.OnBreak = (_, __) => breaks++;
			settings.OnHalfOpen = () => halfOpens++;
			settings.OnReset = () => resets++;
			var handler = new SwitchableHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
			var client = CreateClient(handler, settings);

			await client.GetAsync("http://localhost");
			await client.GetAsync("http://localhost");
			await Assert.CatchAsync<BrokenCircuitException>(async () => await client.GetAsync("http://localhost"));

			handler.StatusCode = HttpStatusCode.OK;
			await Task.Delay(RecoveryBreak * 2);
			var response = await client.GetAsync("http://localhost");

			Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
			Assert.That(breaks, Is.EqualTo(1));
			Assert.That(halfOpens, Is.EqualTo(1));
			Assert.That(resets, Is.EqualTo(1));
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

		private static readonly TimeSpan RecoveryBreak = TimeSpan.FromMilliseconds(200);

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

		private static HttpClient CreateClient(HttpMessageHandler handler, ResiliencePoliciesSettings settings)
		{
			var services = new ServiceCollection();
			services
				.AddHttpClient("TestClient")
				.AddResiliencePolicies(settings)
				.ConfigurePrimaryHttpMessageHandler(() => handler);

			return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("TestClient");
		}

		private static CircuitBreakerPolicySettings BuildCircuitBreakerSettings(int throughput)
		{
			return new CircuitBreakerPolicySettings(
				failureThreshold: 0.5,
				minimumThroughput: throughput,
				durationOfBreak: TimeSpan.FromMinutes(1),
				samplingDuration: TimeSpan.FromMilliseconds(20)
			);
		}
	}
}
