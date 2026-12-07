using System;
using System.Collections.Generic;
using System.Text.Json;

namespace LexBrowser.Core;

public sealed record NavigationHistoryMenuItem(
    int EntryId,
    int EntryIndex,
    int StepDelta,
    string Title,
    string Url,
    string HostDisplay);

/// <summary>
/// Construye la lista ordenada de historial hacia atrás o adelante de una pestaña a partir de CDP Page.getNavigationHistory.
/// </summary>
public static class NavigationHistoryMenuBuilder
{
    public static IReadOnlyList<NavigationHistoryMenuItem> ParseDevToolsHistoryJson(
        string? json,
        bool forward,
        int maxItems = 20)
    {
        if (string.IsNullOrWhiteSpace(json) || maxItems <= 0)
            return Array.Empty<NavigationHistoryMenuItem>();

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("currentIndex", out var curEl) || !curEl.TryGetInt32(out int currentIndex))
                return Array.Empty<NavigationHistoryMenuItem>();
            if (!root.TryGetProperty("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
                return Array.Empty<NavigationHistoryMenuItem>();

            int count = entriesEl.GetArrayLength();
            if (currentIndex < 0 || currentIndex >= count)
                return Array.Empty<NavigationHistoryMenuItem>();

            var result = new List<NavigationHistoryMenuItem>(Math.Min(maxItems, count));
            if (forward)
            {
                for (int i = currentIndex + 1; i < count && result.Count < maxItems; i++)
                {
                    if (TryBuildItem(entriesEl[i], i, i - currentIndex, out var item))
                        result.Add(item);
                }
            }
            else
            {
                for (int i = currentIndex - 1; i >= 0 && result.Count < maxItems; i--)
                {
                    if (TryBuildItem(entriesEl[i], i, currentIndex - i, out var item))
                        result.Add(item);
                }
            }

            return result;
        }
        catch
        {
            return Array.Empty<NavigationHistoryMenuItem>();
        }
    }

    private static bool TryBuildItem(
        JsonElement el,
        int index,
        int stepDelta,
        out NavigationHistoryMenuItem item)
    {
        item = null!;
        if (!el.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out int entryId))
            return false;

        string rawUrl = el.TryGetProperty("url", out var urlEl) ? (urlEl.GetString() ?? string.Empty) : string.Empty;
        string rawTitle = el.TryGetProperty("title", out var titleEl) ? (titleEl.GetString() ?? string.Empty) : string.Empty;

        bool isInternalBlank = string.IsNullOrWhiteSpace(rawUrl) ||
                               rawUrl.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) ||
                               rawUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase);

        string displayTitle;
        string hostDisplay;
        if (isInternalBlank)
        {
            displayTitle = "Nueva pestaña";
            hostDisplay = "Lex Junior";
        }
        else
        {
            if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
                hostDisplay = uri.Host;
            else
                hostDisplay = TruncateText(rawUrl, 44);

            string cleanTitle = rawTitle.Trim();
            displayTitle = !string.IsNullOrWhiteSpace(cleanTitle)
                ? TruncateText(cleanTitle, 58)
                : TruncateText(hostDisplay, 58);
        }

        item = new NavigationHistoryMenuItem(
            EntryId: entryId,
            EntryIndex: index,
            StepDelta: stepDelta,
            Title: displayTitle,
            Url: rawUrl,
            HostDisplay: hostDisplay);
        return true;
    }

    private static string TruncateText(string text, int maxLen)
    {
        string trimmed = text.Trim();
        if (trimmed.Length <= maxLen) return trimmed;
        return trimmed[..Math.Max(1, maxLen - 1)].TrimEnd() + "…";
    }
}
