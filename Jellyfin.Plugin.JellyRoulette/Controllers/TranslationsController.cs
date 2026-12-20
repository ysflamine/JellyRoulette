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
            // 1. Normalizar: soporta español (es), alemán (de) e inglés (en, fallback seguro)
            var code = (lang ?? "en").Trim();
            var normalizedLang = code.StartsWith("es", System.StringComparison.OrdinalIgnoreCase) ? "es"
                : code.StartsWith("de", System.StringComparison.OrdinalIgnoreCase) ? "de"
                : "en";
            
            // 2. El nombre del recurso debe coincidir con: [RootNamespace].[Carpeta].[Archivo]
            var resourceName = $"Jellyfin.Plugin.JellyRoulette.translations.{normalizedLang}.json";

            // 3. Leer el archivo incrustado en la DLL
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(resourceName);
            
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return Content(reader.ReadToEnd(), "application/json; charset=utf-8");
            }

            // 4. Fallback extremo por si acaso (devuelve un JSON vacío)
            return Content("{}", "application/json; charset=utf-8");
        }
    }
}