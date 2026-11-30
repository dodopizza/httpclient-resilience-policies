using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Dodo.HttpClientResiliencePolicies.Tests.DSL;
using NUnit.Framework;
using Polly;
using Polly.Timeout;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class RetryPolicyTests
	{
		[Test]
		public async Task Should_retry_3_times_when_client_returns_503()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(1)),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			var result = await wrapper.Client.GetAsync("http://localhost");

			Assert.That(result.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(retryCount + 1));
		}

		[Test]
		public async Task Should_retry_6_times_for_two_threads_when_client_returns_503()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Jitter(retryCount, TimeSpan.FromMilliseconds(50)),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 2;
			await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount);

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo((retryCount + 1) * taskCount));
		}

		[Test]
		public async Task Should_separately_distribute_retry_attempts_for_multiple_tasks()
		{
			const int retryCount = 3;
			var retryAttempts = new Dictionary<string, List<TimeSpan>>();
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Jitter(retryCount, TimeSpan.FromMilliseconds(50)),
				OnRetry = BuildOnRetryAction(retryAttempts),
			};

			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 2;
			await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount);

			Assert.That(retryAttempts.Last().Value, Is.Not.EquivalentTo(retryAttempts.First().Value));
		}

		[Test]
		public async Task Should_retry_when_client_returns_500()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(1)),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.InternalServerError)
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(retryCount + 1));
		}

		[Test]
		public async Task Should_retry_sleep_longer_when_RetryAfterDecorator_is_on()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithRetryAfterHeader(TimeSpan.FromSeconds(1))
				.WithStatusCode(HttpStatusCode.InternalServerError)
				.WithResiliencePolicySettings(settings)
				.Please();

			var stopWatch = Stopwatch.StartNew();
			await wrapper.Client.GetAsync("http://localhost");
			stopWatch.Stop();

			Assert.That(3.0d, Is.GreaterThanOrEqualTo(stopWatch.Elapsed.TotalSeconds).Within(0.1));
		}

		[Test]
		public async Task Should_wait_until_RetryAfter_date()
		{
			var sleepDurations = new ConcurrentBag<TimeSpan>();
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(1),
				OnRetry = (_, sleep) => sleepDurations.Add(sleep),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithRetryAfterHeader(DateTime.UtcNow.AddSeconds(2))
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(2));
			// The header keeps whole seconds, so the wait is somewhere within the next two seconds.
			Assert.That(sleepDurations, Has.Exactly(1).InRange(TimeSpan.Zero, TimeSpan.FromSeconds(2)));
		}

		[Test]
		public async Task Should_catch_timeout_because_of_overall_less_then_sleep_duration_of_RetryAfterDecorator()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromSeconds(2),
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount),
			};
			var wrapper = Create.HttpClientWrapperWrapperBuilder
				.WithRetryAfterHeader(TimeSpan.FromSeconds(1))
				.WithStatusCode(HttpStatusCode.InternalServerError)
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));
		}

		private static Action<DelegateResult<HttpResponseMessage>, TimeSpan> BuildOnRetryAction(
			IDictionary<string, List<TimeSpan>> retryAttempts)
		{
			return (result, span) =>
			{
				var taskId = result.Result.RequestMessage.Headers.GetValues("TaskId").First();
				if (retryAttempts.ContainsKey(taskId))
				{
					retryAttempts[taskId].Add(span);
				}
				else
				{
					retryAttempts[taskId] = new List<TimeSpan> { span };
				}
			};
		}
	}
}
