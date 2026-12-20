using System.Text.Json;
using Jellyfin.Plugin.JellyRoulette.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace JellyRoulette.Tests;

/// <summary>
/// Pruebas del controlador de traducciones: verifica que los idiomas soportados
/// (es, en, de) están incrustados como recursos y contienen todas las claves.
/// </summary>
public class TranslationsControllerTests
{
    private static Dictionary<string, string> GetJsonDict(string lang)
    {
        var controller = new TranslationsController();
        var result = Assert.IsType<ContentResult>(controller.GetTranslations(lang));
        Assert.Equal("application/json; charset=utf-8", result.ContentType);
        Assert.False(string.IsNullOrWhiteSpace(result.Content));

        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(result.Content!);
        Assert.NotNull(dict);
        return dict!;
    }

    [Theory]
    [InlineData("de")]
    [InlineData("de-DE")]
    [InlineData("de-AT")]
    public void GetTranslations_German_ReturnsCompleteTranslationSet(string lang)
    {
        var en = GetJsonDict("en");
        var de = GetJsonDict(lang);

        Assert.Equal(en.Keys.OrderBy(k => k), de.Keys.OrderBy(k => k));
        Assert.All(de, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"Empty German translation for '{kv.Key}'"));
        Assert.Equal("Drehen!", de["spin_button"]);
        Assert.Equal("Mediathek", de["filter_library"]);
    }

    [Theory]
    [InlineData("es")]
    [InlineData("es-ES")]
    public void GetTranslations_Spanish_ReturnsCompleteTranslationSet(string lang)
    {
        var en = GetJsonDict("en");
        var es = GetJsonDict(lang);

        Assert.Equal(en.Keys.OrderBy(k => k), es.Keys.OrderBy(k => k));
        Assert.Equal("¡Girar!", es["spin_button"]);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("")]
    public void GetTranslations_EnglishOrUnknown_FallsBackToEnglish(string lang)
    {
        var en = GetJsonDict("en");
        var actual = GetJsonDict(lang);

        Assert.Equal(en, actual);
    }
}
