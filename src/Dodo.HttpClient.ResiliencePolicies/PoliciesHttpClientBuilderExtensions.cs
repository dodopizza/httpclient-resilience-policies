using System;
using System.Net.Http;
using Dodo.HttpClientResiliencePolicies.CircuitBreakerPolicy;
using Dodo.HttpClientResiliencePolicies.RetryPolicy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Polly;
using Polly.Extensions.Http;
using Polly.Registry;
using Polly.Timeout;

namespace Dodo.HttpClientResiliencePolicies
{
	/// <summary>
	/// Extension methods for configuring <see cref="IHttpClientBuilder"/> with Polly retry, timeout, circuit breaker policies.
	/// </summary>
	public static class PoliciesHttpClientBuilderExtensions
	{
		/// <summary>
		/// Adds pre-configured resilience policies.
		/// </summary>
		/// <param name="clientBuilder">Configured HttpClient builder.</param>
		/// <returns>An <see cref="IHttpClientBuilder"/> that can be used to configure the client.</returns>
		public static IHttpClientBuilder AddResiliencePolicies(
			this IHttpClientBuilder clientBuilder)
		{
			return clientBuilder
				.AddResiliencePolicies(new ResiliencePoliciesSettings());
		}

		/// <summary>
		/// Adds and configures custom resilience policies.
		/// </summary>
		/// <param name="clientBuilder">Configured HttpClient builder.</param>
		/// <param name="settings">Custom resilience policy settings.</param>
		/// <returns>An <see cref="IHttpClientBuilder"/> that can be used to configure the client.</returns>
		public static IHttpClientBuilder AddResiliencePolicies(
			this IHttpClientBuilder clientBuilder,
			ResiliencePoliciesSettings settings)
		{
			return clientBuilder
				.AddTimeoutPolicy(settings.OverallTimeout)
				.AddRetryPolicy(settings.RetryPolicySettings)
				.AddCircuitBreakerPolicy(settings.CircuitBreakerPolicySettings)
				.AddTimeoutPolicy(settings.TimeoutPerTry);
		}

		/// <summary>
		/// Adds and configures custom resilience policies using services from the application container.
		/// </summary>
		/// <param name="clientBuilder">Configured HttpClient builder.</param>
		/// <param name="settingsFactory">
		/// Creates custom resilience policy settings. It is called on the first request of the named client,
		/// and again on the next request if it throws or returns null. It receives the root service provider,
		/// so resolve only singleton services from it, and it must not send requests through the same client.
		/// </param>
		/// <returns>An <see cref="IHttpClientBuilder"/> that can be used to configure the client.</returns>
		public static IHttpClientBuilder AddResiliencePolicies(
			this IHttpClientBuilder clientBuilder,
			Func<IServiceProvider, ResiliencePoliciesSettings> settingsFactory)
		{
			if (settingsFactory == null)
			{
				throw new ArgumentNullException(nameof(settingsFactory));
			}

			// The policies are a singleton of the container: the factory gets the root provider, which outlives
			// the scopes of rotated handlers, and the circuit breaker keeps its state across handlers.
			var key = new object();
			clientBuilder.Services.AddKeyedSingleton(key, (services, _) => new LazyPolicies(settingsFactory, services));
			return clientBuilder
				.AddLazyPolicyHandler(key, (policies, _) => policies.OverallTimeout)
				.AddLazyPolicyHandler(key, (policies, _) => policies.Retry)
				.AddLazyPolicyHandler(key, (policies, message) => policies.CircuitBreaker(message))
				.AddLazyPolicyHandler(key, (policies, _) => policies.TimeoutPerTry);
		}

		private static IHttpClientBuilder AddLazyPolicyHandler(
			this IHttpClientBuilder clientBuilder,
			object key,
			Func<Policies, HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> selectPolicy)
		{
			return clientBuilder.AddHttpMessageHandler(services =>
			{
				var policies = services.GetRequiredKeyedService<LazyPolicies>(key);
				return new PolicyHttpMessageHandler(message => selectPolicy(policies.Get(), message));
			});
		}

		private static IHttpClientBuilder AddRetryPolicy(
			this IHttpClientBuilder clientBuilder,
			RetryPolicySettings settings)
		{
			return clientBuilder.AddPolicyHandler(BuildRetryPolicy(settings));
		}

		private static IAsyncPolicy<HttpResponseMessage> BuildRetryPolicy(RetryPolicySettings settings)
		{
			return HttpPolicyExtensions
				.HandleTransientHttpError()
				.Or<TimeoutRejectedException>()
				.WaitAndRetryAsync(settings);
		}

		private static IHttpClientBuilder AddCircuitBreakerPolicy(
			this IHttpClientBuilder clientBuilder,
			CircuitBreakerPolicySettings settings)
		{
			// This implementation takes into consideration situations
			// when you use the only HttpClient against different hosts.
			// In this case we want to have separate CircuitBreaker metrics for each host.
			// It allows us avoid situations when all requests to all hosts
			// will be stopped by CircuitBreaker due to single host is not available.
			return clientBuilder.AddPolicyHandler(BuildCircuitBreakerPolicySelector(settings));
		}

		private static Func<HttpRequestMessage, IAsyncPolicy<HttpResponseMessage>> BuildCircuitBreakerPolicySelector(
			CircuitBreakerPolicySettings settings)
		{
			var registry = new PolicyRegistry();
			return message =>
			{
				var policyKey = message.RequestUri.Host;
				var policy = registry.GetOrAdd(policyKey, _ => BuildCircuitBreakerPolicy(settings));
				return policy;
			};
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

		private static IHttpClientBuilder AddTimeoutPolicy(
			this IHttpClientBuilder httpClientBuilder,
			TimeSpan timeout)
		{
			return httpClientBuilder.AddPolicyHandler(Policy.TimeoutAsync<HttpResponseMessage>(timeout));
		}

		private sealed class LazyPolicies
		{
			private readonly object _sync = new object();
			private readonly Func<IServiceProvider, ResiliencePoliciesSettings> _settingsFactory;
			private readonly IServiceProvider _services;
			private volatile Policies _policies;

			public LazyPolicies(Func<IServiceProvider, ResiliencePoliciesSettings> settingsFactory, IServiceProvider services)
			{
				_settingsFactory = settingsFactory;
				_services = services;
			}

			public Policies Get()
			{
				if (_policies != null)
				{
					return _policies;
				}

				lock (_sync)
				{
					return _policies ??= new Policies(_settingsFactory(_services));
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
