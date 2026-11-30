namespace LexBrowser.Core;

/// <summary>
/// Reglas puras para coordinar la inicialización de pestañas y evitar
/// inicializaciones concurrentes o suscripciones duplicadas de eventos WebView2.
/// </summary>
public static class TabInitializationPolicy
{
    /// <summary>
    /// Determina si al seleccionar una pestaña se debe disparar la carga diferida
    /// (<c>EnsureDeferredTabInitializedAndNavigateAsync</c> / navegación lazy).
    /// Las pestañas no diferidas inicializan su CoreWebView2 directamente desde
    /// <c>AddNewTabAsync</c>; activar carga diferida solo por <c>CoreWebView2 == null</c>
    /// provoca doble inicialización y doble suscripción a <c>NewWindowRequested</c>.
    /// </summary>
    public static bool ShouldTriggerDeferredLoadOnSelect(
        bool isDisposed,
        bool isLazyLoaded,
        bool isInitInProgress,
        string? url)
    {
        return !isDisposed &&
               isLazyLoaded &&
               !isInitInProgress &&
               !string.IsNullOrWhiteSpace(url);
    }

    /// <summary>
    /// Determina si una rutina de configuración asíncrona de WebView2 sigue vigente
    /// frente a la generación actual de la pestaña y su instancia activa de CoreWebView2.
    /// </summary>
    public static bool ShouldApplyConfiguredHandlers(
        bool isDisposed,
        bool hasMatchingCoreWebView,
        long expectedGeneration,
        long currentGeneration)
    {
        return !isDisposed &&
               hasMatchingCoreWebView &&
               expectedGeneration > 0 &&
               expectedGeneration == currentGeneration;
    }
}
