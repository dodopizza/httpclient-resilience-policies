using System;
using System.Linq;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using NUnit.Framework;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class SleepDurationProviderTests
	{
		private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(100);

		private static readonly Func<int, TimeSpan, SleepDurationProvider>[] Factories =
		{
			SleepDurationProvider.Constant,
			SleepDurationProvider.Linear,
			SleepDurationProvider.Exponential,
			SleepDurationProvider.Jitter,
		};

		[Test]
		public void Should_keep_retry_count_and_durations()
		{
			var durations = new[] { Delay, Delay };

			var provider = new SleepDurationProvider(2, durations);

			Assert.That(provider.RetryCount, Is.EqualTo(2));
			Assert.That(provider.Durations, Is.SameAs(durations));
		}

		[Test]
		public void Should_throw_when_retry_count_is_negative()
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => new SleepDurationProvider(-1, new[] { Delay }));
		}

		[Test]
		public void Should_throw_when_durations_are_null()
		{
			Assert.Throws<ArgumentNullException>(() => new SleepDurationProvider(1, null));
		}

		[TestCaseSource(nameof(Factories))]
		public void Factory_should_throw_when_retry_count_is_negative(Func<int, TimeSpan, SleepDurationProvider> factory)
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => factory(-1, Delay));
		}

		[TestCaseSource(nameof(Factories))]
		public void Factory_should_throw_when_delay_is_negative(Func<int, TimeSpan, SleepDurationProvider> factory)
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => factory(1, TimeSpan.FromMilliseconds(-1)));
		}

		[TestCaseSource(nameof(Factories))]
		public void Factory_should_create_one_duration_per_retry(Func<int, TimeSpan, SleepDurationProvider> factory)
		{
			var provider = factory(3, Delay);

			Assert.That(provider.RetryCount, Is.EqualTo(3));
			Assert.That(provider.Durations.Count(), Is.EqualTo(3));
			Assert.That(provider.Durations, Has.All.GreaterThanOrEqualTo(TimeSpan.Zero));
		}

		[Test]
		public void Constant_should_wait_the_same_delay_before_each_retry()
		{
			var provider = SleepDurationProvider.Constant(3, Delay);

			Assert.That(provider.Durations, Is.EqualTo(new[] { Delay, Delay, Delay }));
		}

		[Test]
		public void Linear_should_grow_delay_by_initial_delay()
		{
			var provider = SleepDurationProvider.Linear(3, Delay);

			Assert.That(provider.Durations, Is.EqualTo(new[] { Delay, Delay * 2, Delay * 3 }));
		}

		[Test]
		public void Exponential_should_double_delay()
		{
			var provider = SleepDurationProvider.Exponential(3, Delay);

			Assert.That(provider.Durations, Is.EqualTo(new[] { Delay, Delay * 2, Delay * 4 }));
		}
	}
}
