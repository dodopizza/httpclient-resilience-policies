using System;
using System.Collections.Concurrent;
using System.Net.Http;
using Dodo.HttpClientResiliencePolicies.CircuitBreakerPolicy;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Polly;
using Polly.Extensions.Http;
using Polly.Timeout;

namespace Dodo.HttpClientResiliencePolicies
{
	/// <summary>
	/// Extension methods for configuring <see cref="IHttpClientBuilder"/> with Polly retry, timeout, circuit breaker policies.
	/// </summary>
	public static class PoliciesHttpClientBuilderExtensions
	{
		extension(IHttpClientBuilder clientBuilder)
		{
			/// <summary>Adds pre-configured resilience policies.</summary>
			public IHttpClientBuilder AddResiliencePolicies()
			{
				return clientBuilder
					.AddResiliencePolicies(new ResiliencePoliciesSettings());
			}

			/// <summary>Adds and configures custom resilience policies.</summary>
			public IHttpClientBuilder AddResiliencePolicies(ResiliencePoliciesSettings settings)
			{
				return clientBuilder
					.AddTimeoutPolicy(settings.OverallTimeout)
					.AddRetryPolicy(settings.RetryPolicySettings)
					.AddCircuitBreakerPolicy(settings.CircuitBreakerPolicySettings)
					.AddTimeoutPolicy(settings.TimeoutPerTry);
			}

			/// <summary>Adds custom resilience policies built lazily on the first request from the root container.</summary>
			public IHttpClientBuilder AddResiliencePolicies(
				Func<IServiceProvider, ResiliencePoliciesSettings> settingsFactory)
			{
				ArgumentNullException.ThrowIfNull(settingsFactory);

				// Keyed singleton gives the factory the root provider and keeps breaker state across handler rotations.
				var key = new object();
				clientBuilder.Services.AddKeyedSingleton(key, (services, _) => new LazyPolicies(settingsFactory, services));
				return clientBuilder
					.AddLazyPolicyHandler(key, (policies, _) => policies.OverallTimeout)
					.AddLazyPolicyHandler(key, (policies, _) => policies.Retry)
					.AddLazyPolicyHandler(key, (policies, message) => policies.CircuitBreaker(message))
					.AddLazyPolicyHandler(key, (policies, _) => policies.TimeoutPerTry);
			}

			private IHttpClientBuilder AddLazyPolicyHandler(
				object key,
				Func<Policies, HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> selectPolicy)
			{
				return clientBuilder.AddHttpMessageHandler(services =>
				{
					var policies = services.GetRequiredKeyedService<LazyPolicies>(key);
					return new PolicyHttpMessageHandler(message => selectPolicy(policies.Get(), message));
				});
			}

			private IHttpClientBuilder AddRetryPolicy(RetryPolicySettings settings)
			{
				return clientBuilder.AddPolicyHandler(BuildRetryPolicy(settings));
			}

			private IHttpClientBuilder AddCircuitBreakerPolicy(CircuitBreakerPolicySettings settings)
			{
				// One circuit breaker per host, so an unavailable upstream does not open the breaker for healthy hosts.
				return clientBuilder.AddPolicyHandler(BuildCircuitBreakerPolicySelector(settings));
			}

			private IHttpClientBuilder AddTimeoutPolicy(TimeSpan timeout)
			{
				return clientBuilder.AddPolicyHandler(Policy.TimeoutAsync<HttpResponseMessage>(timeout));
			}
		}

		private static IAsyncPolicy<HttpResponseMessage> BuildRetryPolicy(RetryPolicySettings settings)
		{
			return HttpPolicyExtensions
				.HandleTransientHttpError()
				.Or<TimeoutRejectedException>()
				.WaitAndRetryAsync(settings);
		}

		private static Func<HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> BuildCircuitBreakerPolicySelector(
			CircuitBreakerPolicySettings settings)
		{
			var policies = new ConcurrentDictionary<string, IAsyncPolicy<HttpResponseMessage>>();
			return message => policies.GetOrAdd(message.RequestUri.Host, _ => BuildCircuitBreakerPolicy(settings));
		}

		private static IAsyncPolicy<HttpResponseMessage> BuildCircuitBreakerPolicy(
			CircuitBreakerPolicySettings settings)
		{
			return HttpPolicyExtensions
				.HandleTransientHttpError()
				.Or<TimeoutRejectedException>()
				.OrResult(settings.ExtraBreakCondition)
				.AdvancedCircuitBreakerAsync(settings);
		}

		private sealed class LazyPolicies(
			Func<IServiceProvider, ResiliencePoliciesSettings> settingsFactory,
			IServiceProvider services)
		{
			private readonly object _sync = new();
			private volatile Policies _policies;

			public Policies Get()
			{
				if (_policies != null)
				{
					return _policies;
				}

				lock (_sync)
				{
					return _policies ??= new Policies(settingsFactory(services));
				}
			}
		}

		private sealed class Policies
		{
			public Policies(ResiliencePoliciesSettings settings)
			{
				if (settings == null)
				{
					throw new InvalidOperationException("Resilience policies settings factory returned null.");
				}

				OverallTimeout = Policy.TimeoutAsync<HttpResponseMessage>(settings.OverallTimeout);
				Retry = BuildRetryPolicy(settings.RetryPolicySettings);
				CircuitBreaker = BuildCircuitBreakerPolicySelector(settings.CircuitBreakerPolicySettings);
				TimeoutPerTry = Policy.TimeoutAsync<HttpResponseMessage>(settings.TimeoutPerTry);
			}

			public IAsyncPolicy<HttpResponseMessage> OverallTimeout { get; }

			public IAsyncPolicy<HttpResponseMessage> Retry { get; }

			public Func<HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> CircuitBreaker { get; }

			public IAsyncPolicy<HttpResponseMessage> TimeoutPerTry { get; }
		}
	}
}
