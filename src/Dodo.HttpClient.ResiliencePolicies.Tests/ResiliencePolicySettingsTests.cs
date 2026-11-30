using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.CircuitBreakerPolicy;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Dodo.HttpClientResiliencePolicies.Tests.DSL;
using NUnit.Framework;
using Polly;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class ResiliencePolicySettingsTests
	{
		[Test]
		public async Task Should_catch_retry_in_OnRetry_handler_passed_after_RetryPolicySettings()
		{
			var retryCounter = 0;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(Defaults.Retry.RetryCount),
				OnRetry = (_, __) => Interlocked.Increment(ref retryCounter),
			};
			using var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(retryCounter, Is.EqualTo(Defaults.Retry.RetryCount));
		}

		[Test]
		public async Task Should_catch_retry_in_OnRetry_handler_passed_before_RetryPolicySettings()
		{
			var retryCounter = 0;
			var settings = new ResiliencePoliciesSettings
			{
				OnRetry = (_, __) => Interlocked.Increment(ref retryCounter),
				RetryPolicySettings = RetryPolicySettings.Constant(Defaults.Retry.RetryCount),
			};
			using var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(retryCounter, Is.EqualTo(Defaults.Retry.RetryCount));
		}

		[Test]
		public async Task Should_retry_when_OnRetry_handler_is_null()
		{
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(Defaults.Retry.RetryCount),
				OnRetry = null,
			};
			using var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(Defaults.Retry.RetryCount + 1));
		}

		[Test]
		public void Should_throw_when_RetryPolicySettings_is_set_to_null()
		{
			var settings = new ResiliencePoliciesSettings();

			Assert.Throws<ArgumentNullException>(() => settings.RetryPolicySettings = null);
		}

		[Test]
		public void Should_throw_when_CircuitBreakerPolicySettings_is_set_to_null()
		{
			var settings = new ResiliencePoliciesSettings();

			Assert.Throws<ArgumentNullException>(() => settings.CircuitBreakerPolicySettings = null);
		}

		[Test]
		public void Should_keep_circuit_breaker_handlers_passed_before_CircuitBreakerPolicySettings()
		{
			Action<DelegateResult<HttpResponseMessage>, TimeSpan> onBreak = (_, __) => { };
			Action onReset = () => { };
			Action onHalfOpen = () => { };
			Func<HttpResponseMessage, bool> extraBreakCondition = _ => true;
			var circuitBreakerSettings = new CircuitBreakerPolicySettings();

			var settings = new ResiliencePoliciesSettings
			{
				OnBreak = onBreak,
				OnReset = onReset,
				OnHalfOpen = onHalfOpen,
				ExtraBreakCondition = extraBreakCondition,
				CircuitBreakerPolicySettings = circuitBreakerSettings,
			};

			Assert.That(settings.CircuitBreakerPolicySettings, Is.SameAs(circuitBreakerSettings));
			Assert.That(settings.OnBreak, Is.SameAs(onBreak));
			Assert.That(settings.OnReset, Is.SameAs(onReset));
			Assert.That(settings.OnHalfOpen, Is.SameAs(onHalfOpen));
			Assert.That(settings.ExtraBreakCondition, Is.SameAs(extraBreakCondition));
		}
	}
}
