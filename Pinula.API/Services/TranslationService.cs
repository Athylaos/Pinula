using Pinula.API.Interface;
using DeepL;

using Microsoft.Extensions.Options;

using Pinula.API.Options;

namespace Pinula.API.Services
{
    public class TranslationService(IOptions<DeepLOptions> options) : ITranslationService
    {
        private readonly Translator _translator = new(options.Value.ApiKey);

        public async Task<string?> TranslateTextAsync(string text, string targetLanguageCode)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            var targetLang = targetLanguageCode.ToLower() == "en" ? LanguageCode.EnglishAmerican : LanguageCode.Czech;

            var result = await _translator.TranslateTextAsync(text, null, targetLang);
            return result.Text;

        }
    }
}
