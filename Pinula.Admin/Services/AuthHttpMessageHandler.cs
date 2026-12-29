using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class AuthHttpMessageHandler(ILocalStorage storage, SessionState session, ReviewLanguage language) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? token = await storage.GetTokenAsync();
        if (!string.IsNullOrEmpty(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (request.Headers.AcceptLanguage.Count == 0)
            request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(language.Current.Name));

        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized
            && !string.IsNullOrEmpty(token)
            && token == await storage.GetTokenAsync())
        {
            await storage.RemoveTokenAsync();
            session.NotifyExpired();
        }

        return response;
    }
}
