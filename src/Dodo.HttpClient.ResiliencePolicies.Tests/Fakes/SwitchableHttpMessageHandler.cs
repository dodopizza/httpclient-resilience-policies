using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Dodo.HttpClientResiliencePolicies.Tests.Fakes
{
	public sealed class SwitchableHttpMessageHandler(HttpStatusCode statusCode) : HttpMessageHandler
	{
		public HttpStatusCode StatusCode { get; set; } = statusCode;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			return Task.FromResult(new HttpResponseMessage { RequestMessage = request, StatusCode = StatusCode });
		}
	}
}
