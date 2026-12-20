using System.IO;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.JellyRoulette.Controllers
{
    [Route("JellyRoulette/Translations")]
    [ApiController]
    [AllowAnonymous] // Permitimos acceso anónimo porque solo devuelve textos estáticos, no datos privados
    public class TranslationsController : ControllerBase
    {
        [HttpGet]
        public IActionResult GetTranslations([FromQuery] string lang = "en")
        {
            // 1. Normalize: supports Spanish (es), German (de), and English (en, safe fallback)
            var code = (lang ?? "en").Trim();
            var normalizedLang = code.StartsWith("es", System.StringComparison.OrdinalIgnoreCase) ? "es"
                : code.StartsWith("de", System.StringComparison.OrdinalIgnoreCase) ? "de"
                : "en";
            
            // 2. Resource name must match: [RootNamespace].[Folder].[File]
            var resourceName = $"Jellyfin.Plugin.JellyRoulette.translations.{normalizedLang}.json";

            // 3. Read the embedded file from the assembly
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(resourceName);
            
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return Content(reader.ReadToEnd(), "application/json; charset=utf-8");
            }

            // 4. Extreme fallback: return an empty JSON object
            return Content("{}", "application/json; charset=utf-8");
        }
    }
}