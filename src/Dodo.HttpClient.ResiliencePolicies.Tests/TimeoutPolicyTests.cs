using System;
using System.Net;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Dodo.HttpClientResiliencePolicies.Tests.DSL;
using NUnit.Framework;
using Polly.Timeout;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture(false)]
	[TestFixture(true)]
	public class TimeoutPolicyTests
	{
		private readonly bool _useSettingsFactory;

		public TimeoutPolicyTests(bool useSettingsFactory)
		{
			_useSettingsFactory = useSettingsFactory;
		}

		private HttpClientWrapperBuilder Builder => new HttpClientWrapperBuilder(_useSettingsFactory);

		[Test]
		public async Task Should_retry_5_times_200_status_code_because_of_per_try_timeout()
		{
			const int retryCount = 5;
			var settings = new ResiliencePoliciesSettings
			{
				TimeoutPerTry = TimeSpan.FromMilliseconds(100),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(200)),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.OK)
				.WithResponseLatency(TimeSpan.FromMilliseconds(200))
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(retryCount + 1));
		}

		[Test]
		public async Task Should_fail_on_HttpClient_timeout_with_retry()
		{
			const int retryCount = 5;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromMilliseconds(200),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(1)),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				// The second call would end at about 300 ms, well after the 200 ms overall timeout.
				.WithResponseLatency(TimeSpan.FromMilliseconds(150))
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));
			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(2));
		}

		[Test]
		public async Task Should_catch_timeout_because_of_overall_timeout()
		{
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromMilliseconds(100),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.OK)
				.WithResponseLatency(TimeSpan.FromMilliseconds(200))
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));
			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(1));
		}

		[Test]
		public async Task Should_catch_timeout_1_times_because_of_overall_timeout_less_than_per_try_timeout()
		{
			const int retryCount = 5;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromMilliseconds(100),
				TimeoutPerTry = TimeSpan.FromMilliseconds(200),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(200)),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.OK)
				.WithResponseLatency(TimeSpan.FromMilliseconds(300))
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(1));
		}

		[Test]
		public void Should_set_HttpClient_Timeout_property_to_overall_timeout_plus_delta_1000ms()
		{
			const int overallTimeoutInMilliseconds = 200;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout =
					TimeSpan.FromMilliseconds(overallTimeoutInMilliseconds),
			};
			using var wrapper = Builder
				.WithResiliencePolicySettings(settings)
				.Please();

			Assert.That(wrapper.Client.Timeout.TotalMilliseconds, Is.EqualTo(overallTimeoutInMilliseconds + 1000));
		}
	}
}
