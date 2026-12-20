using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.JellyRoulette.Configuration;

/// <summary>
/// Controls when the floating roulette button is displayed.
/// </summary>
public enum FloatingButtonMode
{
    /// <summary>
    /// Automatic: shown on small screens or when header injection fails.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Always visible.
    /// </summary>
    Always = 1,

    /// <summary>
    /// Never shown.
    /// </summary>
    Never = 2
}

/// <summary>
/// Plugin configuration options, persisted automatically to
/// <c>&lt;Jellyfin data&gt;/configurations/JellyRoulette_&lt;guid&gt;.xml</c>
/// and editable from the dashboard settings page (Dashboard → Plugins → JellyRoulette).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PluginConfiguration"/> class.
    /// </summary>
    public PluginConfiguration()
    {
        EnableUiInjection = true;
        FloatingButtonMode = FloatingButtonMode.Auto;
        DefaultMediaType = "both";
        DefaultUnwatchedOnly = false;
        SpinDurationMs = 4200;
        WheelCandidates = 28;
        MaxGenreChips = 40;
    }

    /// <summary>
    /// Gets or sets a value indicating whether the plugin injects its button/UI
    /// into the Jellyfin web client. Disable to use only the REST API.
    /// </summary>
    public bool EnableUiInjection { get; set; }

    /// <summary>
    /// Gets or sets when the floating action button (FAB) is shown.
    /// </summary>
    public FloatingButtonMode FloatingButtonMode { get; set; }

    /// <summary>
    /// Gets or sets the default media type: <c>movie</c>, <c>series</c>, or <c>both</c>.
    /// </summary>
    public string DefaultMediaType { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the "unwatched only" filter is enabled by default.
    /// </summary>
    public bool DefaultUnwatchedOnly { get; set; }

    /// <summary>
    /// Gets or sets the wheel spin duration in milliseconds.
    /// </summary>
    public int SpinDurationMs { get; set; }

    /// <summary>
    /// Gets or sets how many candidate posters are fetched to populate the wheel.
    /// </summary>
    public int WheelCandidates { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of genre chips shown in the filter bar.
    /// </summary>
    public int MaxGenreChips { get; set; }
}
