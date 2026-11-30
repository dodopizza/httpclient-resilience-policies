using System;
using System.Collections.Concurrent;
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
	[TestFixture(false)]
	[TestFixture(true)]
	public class RetryPolicyTests
	{
		private readonly bool _useSettingsFactory;

		public RetryPolicyTests(bool useSettingsFactory)
		{
			_useSettingsFactory = useSettingsFactory;
		}

		private HttpClientWrapperBuilder Builder => new HttpClientWrapperBuilder(_useSettingsFactory);

		[Test]
		public async Task Should_retry_3_times_when_client_returns_503()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(1)),
			};
			using var wrapper = Builder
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
			using var wrapper = Builder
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
			var retryAttempts = new ConcurrentDictionary<string, ConcurrentQueue<TimeSpan>>();
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Jitter(retryCount, TimeSpan.FromMilliseconds(50)),
				OnRetry = BuildOnRetryAction(retryAttempts),
			};

			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			const int taskCount = 2;
			await Helper.InvokeMultipleHttpRequests(wrapper.Client, taskCount);

			Assert.That(retryAttempts, Has.Count.EqualTo(taskCount));
			Assert.That(retryAttempts.Last().Value, Is.Not.EquivalentTo(retryAttempts.First().Value));
		}

		[Test]
		public async Task Should_wait_the_duration_of_each_attempt()
		{
			var sleepDurations = new ConcurrentQueue<TimeSpan>();
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Linear(3, TimeSpan.FromMilliseconds(10)),
				OnRetry = (_, sleep) => sleepDurations.Enqueue(sleep),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithResiliencePolicySettings(settings)
				.Please();

			await wrapper.Client.GetAsync("http://localhost");

			Assert.That(sleepDurations, Is.EqualTo(new[]
			{
				TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(30),
			}));
		}

		[Test]
		public async Task Should_retry_when_client_returns_500()
		{
			const int retryCount = 3;
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount, TimeSpan.FromMilliseconds(1)),
			};
			using var wrapper = Builder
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
			var sleepDurations = new ConcurrentQueue<TimeSpan>();
			var settings = new ResiliencePoliciesSettings
			{
				RetryPolicySettings = RetryPolicySettings.Constant(retryCount),
				OnRetry = (_, sleep) => sleepDurations.Enqueue(sleep),
			};
			using var wrapper = Builder
				.WithRetryAfterHeader(TimeSpan.FromSeconds(1))
				.WithStatusCode(HttpStatusCode.InternalServerError)
				.WithResiliencePolicySettings(settings)
				.Please();

			var stopWatch = Stopwatch.StartNew();
			await wrapper.Client.GetAsync("http://localhost");
			stopWatch.Stop();

			Assert.That(sleepDurations, Is.EqualTo(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1) }));
			Assert.That(stopWatch.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(2.9)));
		}

		[Test]
		public async Task Should_wait_until_RetryAfter_date()
		{
			var sleepDurations = new ConcurrentQueue<TimeSpan>();
			var settings = new ResiliencePoliciesSettings
			{
				OverallTimeout = TimeSpan.FromMilliseconds(500),
				RetryPolicySettings = RetryPolicySettings.Constant(1),
				OnRetry = (_, sleep) => sleepDurations.Enqueue(sleep),
			};
			using var wrapper = Builder
				.WithStatusCode(HttpStatusCode.ServiceUnavailable)
				.WithRetryAfterHeader(DateTime.UtcNow.AddHours(1))
				.WithResiliencePolicySettings(settings)
				.Please();

			// OnRetry gets the sleep before it starts, and the overall timeout cuts the hour-long wait.
			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));

			Assert.That(wrapper.NumberOfCalls, Is.EqualTo(1));
			Assert.That(sleepDurations, Has.Exactly(1).InRange(TimeSpan.FromMinutes(59), TimeSpan.FromHours(1)));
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
			using var wrapper = Builder
				.WithRetryAfterHeader(TimeSpan.FromSeconds(1))
				.WithStatusCode(HttpStatusCode.InternalServerError)
				.WithResiliencePolicySettings(settings)
				.Please();

			await Assert.CatchAsync<TimeoutRejectedException>(async () =>
				await wrapper.Client.GetAsync("http://localhost"));
		}

		private static Action<DelegateResult<HttpResponseMessage>, TimeSpan> BuildOnRetryAction(
			ConcurrentDictionary<string, ConcurrentQueue<TimeSpan>> retryAttempts)
		{
			return (result, span) =>
			{
				var taskId = result.Result.RequestMessage.Headers.GetValues("TaskId").First();
				retryAttempts.GetOrAdd(taskId, _ => new ConcurrentQueue<TimeSpan>()).Enqueue(span);
			};
		}
	}
}
