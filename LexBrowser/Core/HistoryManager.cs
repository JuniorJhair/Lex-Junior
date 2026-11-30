using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Media;

namespace LexBrowser.Core;

public class HistoryEntry : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private string _url = string.Empty;
    private string _title = string.Empty;
    private string _domain = string.Empty;

    private string? _searchKey;
    private string? _titleLower;
    private string? _cleanDisplayUrl;
    private string? _cleanDisplayUrlLower;
    private string? _extractedSearchQuery;
    private bool _searchQueryEvaluated;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Url
    {
        get => _url;
        set
        {
            _url = value ?? string.Empty;
            InvalidateCachedFields();
        }
    }

    public string Title
    {
        get => _title;
        set
        {
            _title = value ?? string.Empty;
            _searchKey = null;
            _titleLower = null;
        }
    }

    public string Domain
    {
        get => _domain;
        set
        {
            _domain = value ?? string.Empty;
            _searchKey = null;
        }
    }

    public DateTime VisitedAt { get; set; } = DateTime.Now;

    public void InvalidateCachedFields()
    {
        _searchKey = null;
        _titleLower = null;
        _cleanDisplayUrl = null;
        _cleanDisplayUrlLower = null;
        _extractedSearchQuery = null;
        _searchQueryEvaluated = false;
    }

    // Campos precalculados en memoria para filtrado O(1) sin allocaciones repetitivas en UI/Omnibox
    [JsonIgnore]
    public string SearchKey => _searchKey ??= $"{_title}\n{_url}\n{_domain}".ToLowerInvariant();

    [JsonIgnore]
    public string TitleLower => _titleLower ??= _title.ToLowerInvariant();

    [JsonIgnore]
    public string CleanDisplayUrl => _cleanDisplayUrl ??= OmniboxSuggestionService.FormatCleanDisplayUrl(_url);

    [JsonIgnore]
    public string CleanDisplayUrlLower => _cleanDisplayUrlLower ??= CleanDisplayUrl.ToLowerInvariant();

    [JsonIgnore]
    public string? ExtractedSearchQuery
    {
        get
        {
            if (!_searchQueryEvaluated)
            {
                _extractedSearchQuery = OmniboxSuggestionService.TryExtractSearchQueryFromUrl(_url);
                _searchQueryEvaluated = true;
            }
            return _extractedSearchQuery;
        }
    }

    private static readonly System.Globalization.CultureInfo EsCulture = new("es-ES");

    // Propiedades calculadas solo para la interfaz gráfica (no se guardan en disco)
    [JsonIgnore] public string DisplayTime => VisitedAt.ToString("HH:mm:ss");
    [JsonIgnore] public string DisplayDate => VisitedAt.ToString("dd/MM/yyyy");
    [JsonIgnore] public string DisplayDateTime => VisitedAt.ToString("dd/MM/yyyy HH:mm");
    [JsonIgnore]
    public string DayGroup
    {
        get
        {
            var date = VisitedAt.Date;
            if (date == DateTime.Today) return "Hoy";
            if (date == DateTime.Today.AddDays(-1)) return "Ayer";
            return VisitedAt.ToString("dddd, d 'de' MMMM 'de' yyyy", EsCulture);
        }
    }

    [JsonIgnore]
    public string DayGroupHeader
    {
        get
        {
            var date = VisitedAt.Date;
            string formatted = VisitedAt.ToString("dddd, d 'de' MMMM 'de' yyyy", EsCulture);
            if (date == DateTime.Today) return $"Hoy — {formatted}";
            if (date == DateTime.Today.AddDays(-1)) return $"Ayer — {formatted}";
            return formatted;
        }
    }

    private ImageSource? _faviconImage;
    private bool _isResolvingFavicon;

    [JsonIgnore]
    public ImageSource? FaviconImage
    {
        get
        {
            if (_faviconImage != null) return _faviconImage;

            // Consultar caché síncrona en memoria primero
            var cached = Engine.FaviconService.GetCachedFavicon(Domain);
            if (cached != null)
            {
                _faviconImage = cached;
                return cached;
            }

            if (!_isResolvingFavicon && !string.IsNullOrWhiteSpace(Url))
            {
                _isResolvingFavicon = true;
                _ = ResolveFaviconAsync();
            }
            return null;
        }
    }

    [JsonIgnore] public bool HasFaviconImage => FaviconImage != null;
    [JsonIgnore] public bool HasNoFaviconImage => FaviconImage == null;

    private async Task ResolveFaviconAsync()
    {
        try
        {
            var img = await Engine.FaviconService.ResolveFaviconAsync(Url);
            if (img != null)
            {
                _faviconImage = img;
                System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    OnPropertyChanged(nameof(FaviconImage));
                    OnPropertyChanged(nameof(HasFaviconImage));
                    OnPropertyChanged(nameof(HasNoFaviconImage));
                });
            }
        }
        catch { }
    }

    [JsonIgnore] public string FaviconUrl => "pack://application:,,,/LexBrowser;component/Assets/logo.png";
}

public class DomainVisitStat
{
    public string Domain { get; set; } = string.Empty;
    public int Count { get; set; }
    public string DisplayText => $"{Domain} ({Count})";
}

/// <summary>
/// Fachada estática sobre <see cref="HistoryStore"/> para la aplicación.
/// Toda la lógica vive en HistoryStore (que sí es testeable).
/// </summary>
public static class HistoryManager
{
    private static readonly string DefaultHistoryFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LexBrowser",
        "history.json"
    );

    private static string ResolveConfiguredPath()
    {
        string? envOverride = Environment.GetEnvironmentVariable("LEX_TEST_HISTORY_PATH");
        return !string.IsNullOrWhiteSpace(envOverride) ? envOverride : DefaultHistoryFilePath;
    }

    private static readonly HistoryStore _store =
        new(ResolveConfiguredPath(), () => SettingsManager.Current.EnableHistory);

    public static string HistoryPath => _store.FilePath;

    public static string CustomHistoryPath
    {
        get => _store.FilePath;
        set => _store.RebindFilePath(
            string.IsNullOrWhiteSpace(value) ? DefaultHistoryFilePath : value,
            reload: false);
    }

    public static event Action? HistoryChanged
    {
        add => _store.HistoryChanged += value;
        remove => _store.HistoryChanged -= value;
    }

    public static void Load() => _store.Load();
    public static void Save() => _store.Flush();

    /// <summary>Fuerza la escritura de cambios pendientes (llamar al cerrar la aplicación).</summary>
    public static void Flush() => _store.Flush();

    public static string ExtractRootDomain(string url) => HistoryStore.ExtractRootDomain(url);

    public static void AddEntry(string url, string title) => _store.AddEntry(url, title);
    public static void UpdateTitle(string url, string title) => _store.UpdateTitle(url, title);

    public static List<HistoryEntry> GetEntries(string? filterText = null, string? domain = null, DateTime? fromDate = null, DateTime? toDate = null)
        => _store.GetEntries(filterText, domain, fromDate, toDate);

    public static IReadOnlyList<HistoryEntry> GetRecentSnapshot(int maxCount = 2500)
        => _store.GetRecentSnapshot(maxCount);

    public static List<DomainVisitStat> GetDistinctDomains() => _store.GetDistinctDomains();

    public static void DeleteEntry(string id) => _store.DeleteEntry(id);
    public static void DeleteEntries(IEnumerable<string> ids) => _store.DeleteEntries(ids);
    public static void DeleteByDay(DateTime day) => _store.DeleteByDay(day);
    public static void DeleteByDomain(string domain, DateTime? fromTime = null) => _store.DeleteByDomain(domain, fromTime);
    public static void DeleteByTimeRange(DateTime fromTime, DateTime toTime, string? domain = null) => _store.DeleteByTimeRange(fromTime, toTime, domain);
    public static void ClearAll() => _store.ClearAll();

    public static string GetHistoryFileSizeFormatted() => _store.GetFileSizeFormatted();
    public static int GetTotalCount() => _store.GetTotalCount();

    public static (int Imported, int Duplicates, int Skipped, string? Warning) ImportEntries(
        IEnumerable<(string Url, string Title, DateTime VisitedAt)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var staged = entries.ToList();
        if (!SettingsManager.Current.EnableHistory)
        {
            return (0, 0, staged.Count, "El historial está desactivado en la configuración de Lex Junior.");
        }
        return _store.ImportEntries(staged);
    }
}
