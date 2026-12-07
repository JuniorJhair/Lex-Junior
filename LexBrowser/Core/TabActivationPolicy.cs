using System;
using System.Collections.Generic;

namespace LexBrowser.Core;

/// <summary>
/// Administra el orden MRU de activación de pestañas para volver a la pestaña anterior al cerrar la activa.
/// </summary>
public static class TabActivationPolicy
{
    public static void RecordActivation<T>(IList<T> activationHistory, T? tab) where T : class
    {
        if (activationHistory == null || tab == null) return;

        for (int i = activationHistory.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(activationHistory[i], tab))
                activationHistory.RemoveAt(i);
        }

        activationHistory.Add(tab);
    }

    public static void RemoveTab<T>(IList<T> activationHistory, T? tab) where T : class
    {
        if (activationHistory == null || tab == null) return;

        for (int i = activationHistory.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(activationHistory[i], tab))
                activationHistory.RemoveAt(i);
        }
    }

    public static T? SelectFallbackAfterRemoval<T>(
        IReadOnlyList<T> remainingTabs,
        IReadOnlyList<T> activationHistory,
        int removedIndex,
        Func<T, bool>? isDisposed = null) where T : class
    {
        if (remainingTabs == null || remainingTabs.Count == 0)
            return null;

        if (activationHistory != null)
        {
            for (int i = activationHistory.Count - 1; i >= 0; i--)
            {
                var candidate = activationHistory[i];
                if (candidate == null) continue;
                if (isDisposed != null && isDisposed(candidate)) continue;

                for (int j = 0; j < remainingTabs.Count; j++)
                {
                    if (ReferenceEquals(remainingTabs[j], candidate))
                        return candidate;
                }
            }
        }

        int fallbackIdx = Math.Clamp(removedIndex, 0, remainingTabs.Count - 1);
        var fallback = remainingTabs[fallbackIdx];
        if (isDisposed == null || !isDisposed(fallback))
            return fallback;

        for (int j = 0; j < remainingTabs.Count; j++)
        {
            if (!isDisposed(remainingTabs[j]))
                return remainingTabs[j];
        }

        return null;
    }
}
