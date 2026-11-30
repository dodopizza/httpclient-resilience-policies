using System;
using System.Linq;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using NUnit.Framework;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class RetryPolicySettingsTests
	{
		private static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(Defaults.Retry.InitialDelayMilliseconds);

		[Test]
		public void Should_throw_when_provider_is_null()
		{
			Assert.Throws<ArgumentNullException>(() => new RetryPolicySettings(null));
		}

		[Test]
		public void Should_use_given_provider()
		{
			var provider = SleepDurationProvider.Constant(1, InitialDelay);

			var settings = new RetryPolicySettings(provider);

			Assert.That(settings.SleepProvider, Is.SameAs(provider));
		}

		[Test]
		public void Default_should_use_default_retry_count()
		{
			var settings = new RetryPolicySettings();

			Assert.That(settings.SleepProvider.RetryCount, Is.EqualTo(Defaults.Retry.RetryCount));
		}

		[Test]
		public void Default_should_be_jitter_around_default_median()
		{
			var series = Enumerable.Range(0, 20).Select(_ => new RetryPolicySettings().SleepProvider.Durations.ToArray()).ToArray();
			var total = series.SelectMany(delays => delays).Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay);

			// Around a two second median the delays add up to far more than constant 20 ms ones,
			// and unlike constant delays they differ from one series to another.
			Assert.That(total, Is.GreaterThan(TimeSpan.FromSeconds(8)));
			Assert.That(series.Select(delays => delays[0]).Distinct().Count(), Is.GreaterThan(1));
		}

		[Test]
		public void Constant_should_use_given_delay()
		{
			var delay = TimeSpan.FromMilliseconds(70);

			var settings = RetryPolicySettings.Constant(2, delay);

			Assert.That(settings.SleepProvider.Durations, Is.EqualTo(new[] { delay, delay }));
		}

		[Test]
		public void Jitter_should_scale_with_given_median()
		{
			// Jitter delays grow exponentially with the attempt, so sum many short series instead of one long one.
			static TimeSpan Total(TimeSpan median) => Enumerable.Range(0, 20)
				.SelectMany(_ => RetryPolicySettings.Jitter(3, median).SleepProvider.Durations)
				.Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay);

			Assert.That(Total(TimeSpan.FromSeconds(1)), Is.GreaterThan(Total(TimeSpan.FromMilliseconds(1)) * 100));
		}

		[Test]
		public void Constant_should_use_default_initial_delay()
		{
			var settings = RetryPolicySettings.Constant(3);

			Assert.That(settings.SleepProvider.Durations,
				Is.EqualTo(SleepDurationProvider.Constant(3, InitialDelay).Durations));
		}

		[Test]
		public void Linear_should_use_default_initial_delay()
		{
			var settings = RetryPolicySettings.Linear(3);

			Assert.That(settings.SleepProvider.Durations,
				Is.EqualTo(SleepDurationProvider.Linear(3, InitialDelay).Durations));
		}

		[Test]
		public void Linear_should_use_given_delay()
		{
			var delay = TimeSpan.FromMilliseconds(70);

			var settings = RetryPolicySettings.Linear(2, delay);

			Assert.That(settings.SleepProvider.Durations, Is.EqualTo(new[] { delay, delay * 2 }));
		}

		[Test]
		public void Exponential_should_use_default_initial_delay()
		{
			var settings = RetryPolicySettings.Exponential(3);

			Assert.That(settings.SleepProvider.Durations,
				Is.EqualTo(SleepDurationProvider.Exponential(3, InitialDelay).Durations));
		}

		[Test]
		public void Exponential_should_use_given_delay()
		{
			var delay = TimeSpan.FromMilliseconds(70);

			var settings = RetryPolicySettings.Exponential(2, delay);

			Assert.That(settings.SleepProvider.Durations, Is.EqualTo(new[] { delay, delay * 2 }));
		}

		[Test]
		public void Jitter_should_use_default_retry_count()
		{
			var settings = RetryPolicySettings.Jitter();

			Assert.That(settings.SleepProvider.RetryCount, Is.EqualTo(Defaults.Retry.RetryCount));
			Assert.That(settings.SleepProvider.Durations.Count(), Is.EqualTo(Defaults.Retry.RetryCount));
		}

		[Test]
		public void Jitter_should_use_given_retry_count()
		{
			var settings = RetryPolicySettings.Jitter(4);

			Assert.That(settings.SleepProvider.RetryCount, Is.EqualTo(4));
			Assert.That(settings.SleepProvider.Durations.Count(), Is.EqualTo(4));
		}
	}
}
