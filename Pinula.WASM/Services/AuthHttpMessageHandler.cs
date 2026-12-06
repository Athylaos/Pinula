using Pinula.Shared.Interface;

using System.Net;
using System.Net.Http.Headers;

namespace Pinula.WASM.Services
{
    public class AuthHttpMessageHandler : DelegatingHandler
    {
        private readonly ILocalStorage _localStorage;
        private readonly ApiAuthenticationStateProvider _authStateProvider;

        public AuthHttpMessageHandler(ILocalStorage localStorage, ApiAuthenticationStateProvider authStateProvider)
        {
            _localStorage = localStorage;
            _authStateProvider = authStateProvider;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await _localStorage.GetTokenAsync();
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            var culture = await _localStorage.GetStringAsync("culture");
            var cultureCode = string.IsNullOrEmpty(culture) ? "en" : culture;
            request.Headers.AcceptLanguage.Clear();
            request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(cultureCode));


            var response = await base.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized && request.Headers.Authorization is not null)
            {
                await HandleRejectedTokenAsync(request.Headers.Authorization.Parameter);
            }

            return response;
        }

        private async Task HandleRejectedTokenAsync(string? sentToken)
        {
            var currentToken = await _localStorage.GetTokenAsync();
            if (string.IsNullOrEmpty(currentToken) || currentToken != sentToken)
            {
                return;
            }
            await _localStorage.RemoveTokenAsync();
            _authStateProvider.MarkUserAsLoggedOut();
        }
    }
}
