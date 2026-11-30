using System;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace LexBrowser.Core;

/// <summary>
/// Servicio de traducción de páginas web bajo demanda.
/// No ejecuta procesos ni inyecta scripts hasta que el usuario hace clic en el botón de traducir.
/// Oculta completamente los banners invasivos y menús de tablas deformadas de Google Translate.
/// </summary>
public static class TranslationService
{
    /// <summary>
    /// Detecta el código de idioma principal de la página HTML actual (ej. "en", "ja", "fr", "es").
    /// </summary>
    public static async Task<string> DetectPageLanguageAsync(CoreWebView2? core)
    {
        if (core == null) return string.Empty;
        try
        {
            string json = await core.ExecuteScriptAsync(
                @"(function() {
                    var l = (document.documentElement.lang || document.querySelector('meta[http-equiv=""content-language""]')?.content || '').toLowerCase().trim();
                    if (l.length >= 2) return l.substring(0, 2);
                    return '';
                })()");
            if (!string.IsNullOrWhiteSpace(json) && json != "null" && json != "\"\"")
            {
                return json.Trim('"', ' ');
            }
        }
        catch { }
        return string.Empty;
    }

    /// <summary>
    /// Traduce la página web al idioma de destino especificado (ej. "es", "en", "fr") sin banners invasivos.
    /// Neutraliza .goog-te-banner-frame y .goog-te-menu-frame y activa la traducción por selector de Google.
    /// </summary>
    public static async Task<bool> TranslatePageAsync(CoreWebView2? core, string targetLang = "es")
    {
        if (core == null) return false;
        try
        {
            string targetLangLiteral = System.Text.Json.JsonSerializer.Serialize(
                string.IsNullOrWhiteSpace(targetLang) ? "es" : targetLang.Trim());
            string script = $@"
(function(tl) {{
    try {{
        var host = location.hostname;
        var parts = host.split('.');
        var baseDomain = parts.length > 2 ? parts.slice(-2).join('.') : host;

        var src = (document.documentElement.lang || document.querySelector('meta[http-equiv=""content-language""]')?.content || '').toLowerCase().trim();
        if (src.length > 2) src = src.substring(0, 2);
        if (!src) src = 'auto';

        // 1. Configurar cookies de traducción en todos los niveles de dominio
        var vals = ['/auto/' + tl, '/' + src + '/' + tl];
        vals.forEach(function(val) {{
            document.cookie = 'googtrans=' + val + '; path=/;';
            document.cookie = 'googtrans=' + val + '; domain=' + host + '; path=/;';
            document.cookie = 'googtrans=' + val + '; domain=.' + baseDomain + '; path=/;';
        }});

        // 2. Inyectar CSS que neutraliza el banner superior y los menús flotantes desproporcionados
        var style = document.getElementById('lex_gt_clean_style');
        if (!style) {{
            style = document.createElement('style');
            style.id = 'lex_gt_clean_style';
            style.innerHTML = '.goog-te-banner-frame, .goog-te-menu-frame, #goog-gt-tt, .skiptranslate, #goog-gt-vt, iframe[class*=""goog-te-""], iframe[class*=""VIpgJd""] {{ display: none !important; visibility: hidden !important; }} body {{ top: 0px !important; position: static !important; margin-top: 0px !important; }}';
            (document.head || document.documentElement).appendChild(style);
        }}

        function triggerCombo() {{
            var cb = document.querySelector('.goog-te-combo');
            if (!cb) return false;
            if (cb.options && cb.options.length > 1) {{
                for (var i = 0; i < cb.options.length; i++) {{
                    var optVal = (cb.options[i].value || '').toLowerCase();
                    if (optVal === tl.toLowerCase() || optVal.startsWith(tl.toLowerCase())) {{
                        cb.selectedIndex = i;
                        cb.value = cb.options[i].value;
                        cb.dispatchEvent(new Event('change', {{ bubbles: true, cancelable: true }}));
                        if (typeof cb.onchange === 'function') cb.onchange();
                        window.__lexIsTranslated = true;
                        window.__lexCurrentLang = tl;
                        window.__lexTranslateCspBlocked = false;
                        return true;
                    }}
                }}
            }}
            return false;
        }}

        // 3. Si el combo interno de Google ya está en el DOM, disparar el cambio inmediatamente
        if (triggerCombo()) {{
            return 'ok';
        }}

        window.__lexTranslateCspBlocked = false;

        // 4. Si el script no ha sido inyectado aún, inyectarlo con detección de CSP y error de red
        if (!document.getElementById('lex_gt_script')) {{
            var el = document.getElementById('google_translate_element');
            if (!el) {{
                el = document.createElement('div');
                el.id = 'google_translate_element';
                el.style.display = 'none';
                (document.body || document.documentElement).appendChild(el);
            }}

            var onCspViolation = function(ev) {{
                try {{
                    var blocked = (ev && ev.blockedURI ? String(ev.blockedURI) : '').toLowerCase();
                    if (blocked.indexOf('translate.google') !== -1 || blocked.indexOf('gstatic') !== -1) {{
                        window.__lexTranslateCspBlocked = true;
                        window.__lexIsTranslated = false;
                    }}
                }} catch(_) {{}}
            }};
            document.addEventListener('securitypolicyviolation', onCspViolation);

            window.googleTranslateElementInit = function() {{
                document.removeEventListener('securitypolicyviolation', onCspViolation);
                try {{
                    new google.translate.TranslateElement({{
                        pageLanguage: src,
                        autoDisplay: false
                    }}, 'google_translate_element');

                    var attempts = 0;
                    var checkTimer = setInterval(function() {{
                        attempts++;
                        if (window.__lexTranslateCspBlocked || triggerCombo() || attempts > 50) {{
                            clearInterval(checkTimer);
                        }}
                    }}, 100);
                }} catch(_) {{}}
            }};

            var s = document.createElement('script');
            s.id = 'lex_gt_script';
            s.src = 'https://translate.google.com/translate_a/element.js?cb=googleTranslateElementInit';
            s.onerror = function() {{
                document.removeEventListener('securitypolicyviolation', onCspViolation);
                window.__lexTranslateCspBlocked = true;
                window.__lexIsTranslated = false;
            }};
            (document.head || document.documentElement).appendChild(s);
        }} else {{
            var attempts = 0;
            var checkTimer = setInterval(function() {{
                attempts++;
                if (window.__lexTranslateCspBlocked || triggerCombo() || attempts > 15) {{
                    clearInterval(checkTimer);
                }}
            }}, 100);
        }}

        if (window.__lexTranslateCspBlocked) {{
            return 'csp';
        }}
        window.__lexIsTranslated = true;
        window.__lexCurrentLang = tl;
        return 'ok';
    }} catch(_) {{
        return 'err';
    }}
}})({targetLangLiteral});";
            string result = await core.ExecuteScriptAsync(script);
            if (result == "\"csp\"")
            {
                return false;
            }
            if (result == "\"ok\"")
            {
                await Task.Delay(350);
                string cspCheck = await core.ExecuteScriptAsync("!!window.__lexTranslateCspBlocked");
                return cspCheck != "true";
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Restaura la página web a su idioma original limpiando cookies y recargando limpiamente.
    /// </summary>
    public static async Task<bool> RestoreOriginalAsync(CoreWebView2? core)
    {
        if (core == null) return false;
        try
        {
            string script = @"
(function() {
    try {
        var host = location.hostname;
        var parts = host.split('.');
        var baseDomain = parts.length > 2 ? parts.slice(-2).join('.') : host;

        var exp = 'googtrans=; expires=Thu, 01 Jan 1970 00:00:00 UTC; path=/;';
        document.cookie = exp;
        document.cookie = 'googtrans=; expires=Thu, 01 Jan 1970 00:00:00 UTC; domain=' + host + '; path=/;';
        document.cookie = 'googtrans=; expires=Thu, 01 Jan 1970 00:00:00 UTC; domain=.' + baseDomain + '; path=/;';

        window.__lexIsTranslated = false;
        window.__lexCurrentLang = '';

        var cb = document.querySelector('.goog-te-combo');
        if (cb && cb.options && cb.options.length > 0) {
            cb.selectedIndex = 0;
            cb.value = '';
            cb.dispatchEvent(new Event('change', { bubbles: true, cancelable: true }));
            if (typeof cb.onchange === 'function') cb.onchange();
        }

        location.reload();
        return true;
    } catch(_) {
        return false;
    }
})()";
            string result = await core.ExecuteScriptAsync(script);
            return result == "true";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Indica si la página actual se encuentra traducida.
    /// </summary>
    public static async Task<bool> IsPageTranslatedAsync(CoreWebView2? core)
    {
        if (core == null) return false;
        try
        {
            string script = @"(function() { return (window.__lexIsTranslated === true || document.cookie.indexOf('googtrans=/auto/') !== -1); })()";
            string res = await core.ExecuteScriptAsync(script);
            return res == "true";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Activa o desactiva la traducción in-place de la página web (compatibilidad hacia atrás).
    /// </summary>
    public static async Task<bool> ToggleInPageTranslateAsync(CoreWebView2? core, string targetLang = "es")
    {
        if (core == null) return false;
        bool isTranslated = await IsPageTranslatedAsync(core);
        if (isTranslated)
        {
            await RestoreOriginalAsync(core);
            return false;
        }
        else
        {
            return await TranslatePageAsync(core, targetLang);
        }
    }

    /// <summary>
    /// Genera la URL de traducción directa oficial en caso de páginas con restricciones CSP estrictas.
    /// </summary>
    public static string GetGoogleTranslateProxyUrl(string originalUrl, string targetLang = "es")
    {
        if (string.IsNullOrWhiteSpace(originalUrl)) return string.Empty;
        return $"https://translate.google.com/translate?sl=auto&tl={targetLang}&u={Uri.EscapeDataString(originalUrl)}";
    }
}
