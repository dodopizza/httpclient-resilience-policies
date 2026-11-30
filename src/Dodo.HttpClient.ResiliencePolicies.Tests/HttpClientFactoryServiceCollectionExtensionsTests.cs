using System;
using System.Net.Http;
using Dodo.HttpClientResiliencePolicies.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Dodo.HttpClientResiliencePolicies.Tests
{
	[TestFixture]
	public class HttpClientFactoryServiceCollectionExtensionsTests
	{
		[Test]
		public void When_AddJsonClient_WithNullClientName_than_ConfiguresDefaultJsonClient()
		{
			// Arrange
			var serviceCollection = new ServiceCollection();

			// Act1
			serviceCollection.AddJsonClient<IMockJsonClient, MockJsonClient>(
				new Uri("http://example.com/"));

			var services = serviceCollection.BuildServiceProvider();

			var factory = services.GetRequiredService<IHttpClientFactory>();

			// Act2
			var client = factory.CreateClient(nameof(IMockJsonClient));

			// Assert
			Assert.That(client, Is.Not.Null);
			Assert.That(client.BaseAddress.AbsoluteUri, Is.EqualTo("http://example.com/"));
		}

		[Test]
		public void When_AddJsonClient_WithSpecificClientName_than_ConfiguresSpecificJsonClient()
		{
			// Arrange
			var serviceCollection = new ServiceCollection();

			// Act1
			serviceCollection.AddJsonClient<IMockJsonClient, MockJsonClient>(
				new Uri("http://example.com/"),
				"specificName");

			var services = serviceCollection.BuildServiceProvider();

			var factory = services.GetRequiredService<IHttpClientFactory>();

			// Act2
			var client = factory.CreateClient("specificName");

			// Assert
			Assert.That(client, Is.Not.Null);
			Assert.That(client.BaseAddress.AbsoluteUri, Is.EqualTo("http://example.com/"));
		}

		[Test]
		public void When_AddJsonClient_WithSpecificOverallTimeout_than_ConfiguresSpecificJsonClientTimeout()
		{
			// Arrange
			var serviceCollection = new ServiceCollection();
			var overallTimeout = TimeSpan.FromSeconds(300);

			// Act1
			serviceCollection.AddJsonClient<IMockJsonClient, MockJsonClient>(
				new Uri("http://example.com/"),
				new ResiliencePoliciesSettings
				{
					OverallTimeout = overallTimeout,
				});

			var services = serviceCollection.BuildServiceProvider();

			var factory = services.GetRequiredService<IHttpClientFactory>();

			// Act2
			var client = factory.CreateClient(nameof(IMockJsonClient));

			// Assert
			Assert.That(client, Is.Not.Null);
			Assert.That(client.Timeout, Is.EqualTo(overallTimeout.Add(TimeSpan.FromMilliseconds(1000))));
		}

		[Test]
		public void When_AddJsonClient_WithDefaultOverallTimeout_than_DefaultJsonClientTimeout()
		{
			// Arrange
			var serviceCollection = new ServiceCollection();

			// Act1
			serviceCollection.AddJsonClient<IMockJsonClient, MockJsonClient>(
				new Uri("http://example.com/"));

			var services = serviceCollection.BuildServiceProvider();

			var factory = services.GetRequiredService<IHttpClientFactory>();

			// Act2
			var client = factory.CreateClient(nameof(IMockJsonClient));

			// Assert
			Assert.That(client, Is.Not.Null);
			var overallTimeout = TimeSpan.FromMilliseconds(Defaults.Timeout.TimeoutOverallInMilliseconds);
			Assert.That(client.Timeout, Is.EqualTo(overallTimeout.Add(TimeSpan.FromMilliseconds(1000))));
		}
	}
}
