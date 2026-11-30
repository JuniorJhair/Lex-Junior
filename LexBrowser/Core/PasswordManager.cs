using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LexBrowser.Core;

public sealed class SavedCredential
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Domain { get; set; } = string.Empty;
    public string OriginHost { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public string DomainInitial => string.IsNullOrWhiteSpace(Domain) ? "🌐" : Domain.Substring(0, 1).ToUpperInvariant();
    public string UpdatedDisplay => $"Guardado el {UpdatedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}";

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayUsername => string.IsNullOrWhiteSpace(Username) ? "(Sin usuario)" : Username;

    [System.Text.Json.Serialization.JsonIgnore]
    public System.Windows.Media.ImageSource? FaviconImage
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Domain)) return null;
            return Engine.FaviconService.GetCachedFavicon(Domain);
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasFaviconImage => FaviconImage != null;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasNoFaviconImage => FaviconImage == null;
}

public sealed class VaultFileModel
{
    public List<SavedCredential> Credentials { get; set; } = new();
    public List<string> ExcludedDomains { get; set; } = new();
}

/// <summary>
/// Motor criptográfico y almacén en memoria O(1) para la Bóveda de Contraseñas de Lex Junior.
/// Cifrado nativo con Windows DPAPI (ProtectedData), sin sondeos en segundo plano.
/// Regla de oro: si el cifrado falla, NO se escribe nada en disco y se avisa (nunca se degrada a texto plano).
/// </summary>
public sealed class PasswordVaultStore
{
    private readonly object _lock = new();
    private readonly string _vaultFilePath;
    private readonly List<SavedCredential> _credentials = new();
    private readonly HashSet<string> _excludedDomains = new(StringComparer.OrdinalIgnoreCase);
    private bool _isLoaded;

    private static readonly byte[] VaultEntropy = Encoding.UTF8.GetBytes("LexJunior.Vault.DPAPI.v1");

    // Sufijos compuestos de segundo nivel comunes (.com.pe, .gob.pe, .co.uk, .com.ar, .com.mx, etc.)
    private static readonly HashSet<string> CompoundSecondLevelDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "edu", "gob", "gov", "mil", "co", "ac", "nom"
    };

    public event Action? VaultChanged;

    /// <summary>
    /// Se dispara cuando la bóveda no pudo leerse o guardarse de forma segura (p. ej. DPAPI falló).
    /// La bóveda nunca degrada a texto plano: ante un error, no escribe nada y avisa.
    /// </summary>
    public event Action<string>? VaultError;

    /// <summary>Último error de lectura/escritura de la bóveda (null si todo está bien).</summary>
    public string? LastError { get; private set; }

    public PasswordVaultStore(string vaultFilePath, bool deferLoad = false)
    {
        _vaultFilePath = vaultFilePath;
        if (!deferLoad)
        {
            EnsureLoadedLocked();
        }
    }

    private void EnsureLoadedLocked()
    {
        if (!_isLoaded)
        {
            Load();
        }
    }

    internal void UnloadFromMemory()
    {
        lock (_lock)
        {
            _credentials.Clear();
            _excludedDomains.Clear();
            _isLoaded = false;
        }
    }

    /// <summary>
    /// Extrae el dominio raíz registrable (ej. "https://accounts.google.com/signin?hl=es" -> "google.com",
    /// "https://banca.viabcp.com.pe/login" -> "viabcp.com.pe") ignorando rutas, subdominios de login y parámetros.
    /// </summary>
    public static string ExtractBaseDomain(string? urlOrHost)
    {
        if (string.IsNullOrWhiteSpace(urlOrHost))
            return string.Empty;

        string raw = urlOrHost.Trim();
        string host;

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                return string.Empty;
            host = uri.Host;
        }
        else if (Uri.TryCreate("https://" + raw, UriKind.Absolute, out var fallbackUri))
        {
            host = fallbackUri.Host;
        }
        else
        {
            return string.Empty;
        }

        host = host.Trim().Trim('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(host))
            return string.Empty;

        if (host == "localhost" || System.Net.IPAddress.TryParse(host, out _))
            return host;

        string[] parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2)
            return host;

        string registrable = AdBlock.PublicSuffix.GetRegistrableDomain(host);
        if (!string.IsNullOrEmpty(registrable) &&
            !string.Equals(registrable, $"{parts[^2]}.{parts[^1]}", StringComparison.OrdinalIgnoreCase))
        {
            return registrable;
        }

        // Si termina en un TLD de país de 2 letras (ej. .pe, .ar, .mx, .uk, .br, .es, .co)
        // y la penúltima parte es un dominio compuesto (.com, .gob, .edu, .org, .co), tomar los últimos 3 segmentos.
        string last = parts[^1];
        string secondLast = parts[^2];
        if (last.Length == 2 && CompoundSecondLevelDomains.Contains(secondLast) && parts.Length >= 3)
        {
            return $"{parts[^3]}.{secondLast}.{last}";
        }

        return !string.IsNullOrEmpty(registrable) ? registrable : $"{secondLast}.{last}";
    }

    public static string ExtractHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return uri.Host.Trim().Trim('.').ToLowerInvariant();
        }
        if (Uri.TryCreate("https://" + url.Trim(), UriKind.Absolute, out var fallbackUri) &&
            !url.Contains("://", StringComparison.Ordinal))
        {
            return fallbackUri.Host.Trim().Trim('.').ToLowerInvariant();
        }
        return string.Empty;
    }

    private static string StripLeadingWww(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    internal static string NormalizeCredentialHostKey(string? urlOrHost, string? fallbackDomain = null)
    {
        string host = ExtractHost(urlOrHost);
        if (!string.IsNullOrWhiteSpace(host))
            return StripLeadingWww(host);

        string fallbackHost = ExtractHost(fallbackDomain);
        if (!string.IsNullOrWhiteSpace(fallbackHost))
            return StripLeadingWww(fallbackHost);

        return string.IsNullOrWhiteSpace(fallbackDomain)
            ? string.Empty
            : StripLeadingWww(fallbackDomain.Trim().ToLowerInvariant());
    }

    private static string GetCredentialHostKey(SavedCredential cred)
        => NormalizeCredentialHostKey(cred.OriginHost, cred.Domain);

    public static bool IsSameExactOrWwwHost(string? urlOrHostA, string? urlOrHostB)
    {
        string hostA = ExtractHost(urlOrHostA);
        string hostB = ExtractHost(urlOrHostB);
        if (string.IsNullOrEmpty(hostA) || string.IsNullOrEmpty(hostB))
            return false;

        return string.Equals(StripLeadingWww(hostA), StripLeadingWww(hostB), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAutofillMatch(string? pageUrl, SavedCredential? credential)
    {
        if (credential == null || string.IsNullOrWhiteSpace(pageUrl))
            return false;

        if (!IsDomainMatch(pageUrl, pageUrl, requireHttpsForAutofill: true))
            return false;

        string targetHost = !string.IsNullOrWhiteSpace(credential.OriginHost)
            ? credential.OriginHost
            : credential.Domain;

        if (string.IsNullOrWhiteSpace(targetHost))
            return false;

        if (!IsSameExactOrWwwHost(pageUrl, targetHost))
            return false;

        string pageBase = ExtractBaseDomain(pageUrl);
        string credBase = ExtractBaseDomain(targetHost);
        return !string.IsNullOrEmpty(pageBase) &&
               string.Equals(pageBase, credBase, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifica si una URL pertenece al mismo sitio web guardado (mismo dominio raíz) y es segura para autocompletar.
    /// </summary>
    public static bool IsDomainMatch(string? pageUrl, string? savedDomain, bool requireHttpsForAutofill = false)
    {
        if (string.IsNullOrWhiteSpace(pageUrl) || string.IsNullOrWhiteSpace(savedDomain))
            return false;

        if (requireHttpsForAutofill && Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var uri))
        {
            bool isLocal = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                           uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase);
            if (uri.Scheme != Uri.UriSchemeHttps && !isLocal)
                return false;
        }

        string pageBase = ExtractBaseDomain(pageUrl);
        string targetBase = ExtractBaseDomain(savedDomain);
        if (string.IsNullOrEmpty(pageBase) || string.IsNullOrEmpty(targetBase))
            return false;

        return string.Equals(pageBase, targetBase, StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<SavedCredential> GetAllCredentials(string? searchFilter = null)
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            IEnumerable<SavedCredential> query = _credentials;
            if (!string.IsNullOrWhiteSpace(searchFilter))
            {
                string term = searchFilter.Trim();
                query = query.Where(c =>
                    c.Domain.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    c.OriginHost.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    c.Username.Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            return query
                .OrderBy(c => c.Domain, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Username, StringComparer.OrdinalIgnoreCase)
                .Select(CloneCredential)
                .ToList();
        }
    }

    public IReadOnlyList<SavedCredential> GetCredentialsForUrl(string? pageUrl)
    {
        string baseDomain = ExtractBaseDomain(pageUrl);
        if (string.IsNullOrEmpty(baseDomain))
            return Array.Empty<SavedCredential>();

        string exactHost = ExtractHost(pageUrl);

        lock (_lock)
        {
            EnsureLoadedLocked();
            // Priorizar coincidencia exacta de host primero, luego mismo dominio base (.com / .com.pe)
            return _credentials
                .Where(c =>
                {
                    string credBase = !string.IsNullOrWhiteSpace(c.OriginHost)
                        ? ExtractBaseDomain(c.OriginHost)
                        : c.Domain;
                    return string.Equals(credBase, baseDomain, StringComparison.OrdinalIgnoreCase) &&
                           !AdBlock.PublicSuffix.IsSharedHostingSuffix(c.Domain);
                })
                .OrderByDescending(c => string.Equals(c.OriginHost, exactHost, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.UpdatedAtUtc)
                .Select(CloneCredential)
                .ToList();
        }
    }

    public IReadOnlyList<SavedCredential> GetAutofillCredentialsForUrl(string? pageUrl)
    {
        string exactHost = ExtractHost(pageUrl);
        if (string.IsNullOrEmpty(exactHost))
            return Array.Empty<SavedCredential>();

        lock (_lock)
        {
            EnsureLoadedLocked();
            return _credentials
                .Where(c => IsAutofillMatch(pageUrl, c))
                .OrderByDescending(c => string.Equals(c.OriginHost, exactHost, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.UpdatedAtUtc)
                .Select(CloneCredential)
                .ToList();
        }
    }

    public SavedCredential? FindExistingCredential(string? urlOrDomain, string? username)
    {
        string hostKey = NormalizeCredentialHostKey(urlOrDomain, ExtractBaseDomain(urlOrDomain));
        if (string.IsNullOrEmpty(hostKey) || string.IsNullOrWhiteSpace(username))
            return null;

        string cleanUser = username.Trim();
        lock (_lock)
        {
            EnsureLoadedLocked();
            var match = _credentials.FirstOrDefault(c =>
                string.Equals(GetCredentialHostKey(c), hostKey, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(c.Username, cleanUser, StringComparison.OrdinalIgnoreCase));
            return match != null ? CloneCredential(match) : null;
        }
    }

    public string? GetPasswordById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _credentials.FirstOrDefault(c => c.Id == id)?.Password;
        }
    }

    public SavedCredential SaveOrUpdateCredential(string urlOrDomain, string username, string password)
    {
        string baseDomain = ExtractBaseDomain(urlOrDomain);
        if (string.IsNullOrEmpty(baseDomain))
            throw new ArgumentException("El dominio o URL no es válido.", nameof(urlOrDomain));

        string originHost = ExtractHost(urlOrDomain);
        if (string.IsNullOrEmpty(originHost)) originHost = baseDomain;
        string targetHostKey = NormalizeCredentialHostKey(originHost, baseDomain);

        string cleanUser = (username ?? string.Empty).Trim();
        SavedCredential result;

        lock (_lock)
        {
            EnsureLoadedLocked();
            var existing = _credentials.FirstOrDefault(c =>
                string.Equals(GetCredentialHostKey(c), targetHostKey, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(c.Username, cleanUser, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                existing.Password = password;
                existing.Domain = baseDomain;
                existing.OriginHost = originHost;
                existing.UpdatedAtUtc = DateTime.UtcNow;
                result = CloneCredential(existing);
            }
            else
            {
                var created = new SavedCredential
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Domain = baseDomain,
                    OriginHost = originHost,
                    Username = cleanUser,
                    Password = password,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                _credentials.Add(created);
                result = CloneCredential(created);
            }

            _excludedDomains.Remove(baseDomain);
            SaveInternal();
        }

        VaultChanged?.Invoke();
        return result;
    }

    public bool DeleteCredential(string id)
    {
        bool removed;
        lock (_lock)
        {
            EnsureLoadedLocked();
            removed = _credentials.RemoveAll(c => c.Id == id) > 0;
            if (removed)
            {
                SaveInternal();
            }
        }
        if (removed) VaultChanged?.Invoke();
        return removed;
    }

    public void ClearAllCredentials(bool clearExcludedDomains = false)
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            _credentials.Clear();
            if (clearExcludedDomains)
            {
                _excludedDomains.Clear();
            }
            SaveInternal();
        }
        VaultChanged?.Invoke();
    }

    public int GetTotalCount()
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _credentials.Count;
        }
    }

    public bool IsDomainExcluded(string? urlOrDomain)
    {
        string baseDomain = ExtractBaseDomain(urlOrDomain);
        if (string.IsNullOrEmpty(baseDomain)) return false;
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _excludedDomains.Contains(baseDomain);
        }
    }

    public void AddExcludedDomain(string? urlOrDomain)
    {
        string baseDomain = ExtractBaseDomain(urlOrDomain);
        if (string.IsNullOrEmpty(baseDomain)) return;
        lock (_lock)
        {
            EnsureLoadedLocked();
            if (_excludedDomains.Add(baseDomain))
            {
                SaveInternal();
            }
        }
        VaultChanged?.Invoke();
    }

    public void RemoveExcludedDomain(string? urlOrDomain)
    {
        string baseDomain = ExtractBaseDomain(urlOrDomain);
        if (string.IsNullOrEmpty(baseDomain)) return;
        lock (_lock)
        {
            EnsureLoadedLocked();
            if (_excludedDomains.Remove(baseDomain))
            {
                SaveInternal();
            }
        }
        VaultChanged?.Invoke();
    }

    public IReadOnlyList<string> GetExcludedDomains()
    {
        lock (_lock)
        {
            EnsureLoadedLocked();
            return _excludedDomains.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            _isLoaded = true;
            _credentials.Clear();
            _excludedDomains.Clear();

            try
            {
                if (!File.Exists(_vaultFilePath)) return;
                byte[] encrypted = File.ReadAllBytes(_vaultFilePath);
                if (encrypted.Length == 0) return;

                byte[] plainBytes;
                bool migrateFromPlainText = false;
                try
                {
                    plainBytes = ProtectedData.Unprotect(encrypted, VaultEntropy, DataProtectionScope.CurrentUser);
                }
                catch (Exception ex)
                {
                    // Migración única: versiones anteriores podían dejar vault.dat en texto plano si DPAPI fallaba.
                    // Solo se acepta si es un JSON de bóveda válido, y se re-cifra de inmediato.
                    if (TryReadLegacyPlainTextVault(encrypted))
                    {
                        plainBytes = encrypted;
                        migrateFromPlainText = true;
                    }
                    else
                    {
                        QuarantineVaultFile("No se pudo descifrar vault.dat con Windows (DPAPI): puede pertenecer a otro usuario de Windows o estar dañado.", ex);
                        return;
                    }
                }

                string json = Encoding.UTF8.GetString(plainBytes);
                var model = JsonSerializer.Deserialize<VaultFileModel>(json);
                if (model != null)
                {
                    if (model.Credentials != null)
                    {
                        foreach (var c in model.Credentials)
                        {
                            if (!string.IsNullOrWhiteSpace(c.Domain))
                            {
                                if (AdBlock.PublicSuffix.IsSharedHostingSuffix(c.Domain) &&
                                    !string.IsNullOrWhiteSpace(c.OriginHost))
                                {
                                    string isolated = ExtractBaseDomain(c.OriginHost);
                                    if (!string.IsNullOrEmpty(isolated) &&
                                        !string.Equals(isolated, c.Domain, StringComparison.OrdinalIgnoreCase))
                                    {
                                        c.Domain = isolated;
                                        migrateFromPlainText = true;
                                    }
                                }
                                _credentials.Add(c);
                            }
                        }
                    }
                    if (model.ExcludedDomains != null)
                    {
                        foreach (var d in model.ExcludedDomains)
                        {
                            if (!string.IsNullOrWhiteSpace(d))
                                _excludedDomains.Add(d);
                        }
                    }
                }

                // Si venía en texto plano, re-cifrar ya. Si el cifrado falla, SaveInternal no escribe nada y avisa.
                if (migrateFromPlainText)
                    SaveInternal();
            }
            catch (Exception ex)
            {
                QuarantineVaultFile("vault.dat no se pudo leer.", ex);
            }
        }
    }

    private static bool TryReadLegacyPlainTextVault(byte[] data)
    {
        try
        {
            string text = Encoding.UTF8.GetString(data).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (!text.StartsWith("{", StringComparison.Ordinal)) return false;
            return JsonSerializer.Deserialize<VaultFileModel>(text) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Conserva una copia del archivo ilegible (para no perder datos si luego se guarda una bóveda nueva) y avisa.
    /// No duplica la copia si ya existe una idéntica (evita acumular respaldos en cada arranque).
    /// </summary>
    private void QuarantineVaultFile(string reason, Exception? ex)
    {
        string message = reason;
        try
        {
            string? dirName = Path.GetDirectoryName(_vaultFilePath);
            string dir = string.IsNullOrEmpty(dirName) ? "." : dirName;
            string name = Path.GetFileName(_vaultFilePath);
            byte[] current = File.ReadAllBytes(_vaultFilePath);

            string? existing = null;
            foreach (string candidate in Directory.GetFiles(dir, name + ".unreadable-*"))
            {
                try
                {
                    if (File.ReadAllBytes(candidate).AsSpan().SequenceEqual(current))
                    {
                        existing = candidate;
                        break;
                    }
                }
                catch { }
            }

            string backup = existing ?? $"{_vaultFilePath}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            if (existing == null)
                File.WriteAllBytes(backup, current);

            message = $"{reason} Se conservó una copia en: {backup}";
        }
        catch { }

        ReportVaultError(message, ex);
    }

    private void ReportVaultError(string message, Exception? ex)
    {
        LastError = message;
        try
        {
            File.AppendAllText(
                _vaultFilePath + ".log",
                $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] {message} ({ex?.GetType().Name}: {ex?.Message}){Environment.NewLine}");
        }
        catch { }
        try { VaultError?.Invoke(message); } catch { }
    }

    private bool SaveInternal()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_vaultFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var model = new VaultFileModel
            {
                Credentials = _credentials,
                ExcludedDomains = _excludedDomains.ToList()
            };

            string json = JsonSerializer.Serialize(model);
            byte[] plainBytes = Encoding.UTF8.GetBytes(json);
            byte[] encryptedBytes;
            try
            {
                encryptedBytes = ProtectedData.Protect(plainBytes, VaultEntropy, DataProtectionScope.CurrentUser);
            }
            catch (Exception ex)
            {
                // Regla de oro: si el cifrado falla, NO se escribe nada en disco y se avisa.
                ReportVaultError("No se pudo cifrar la bóveda con Windows (DPAPI). Los cambios NO se guardaron en disco.", ex);
                return false;
            }

            string tmpPath = $"{_vaultFilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(tmpPath, encryptedBytes);
                File.Move(tmpPath, _vaultFilePath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            ReportVaultError("No se pudo guardar la bóveda en disco.", ex);
            return false;
        }
    }

    private sealed class HostUserKeyComparer : IEqualityComparer<(string HostKey, string Username)>
    {
        public static readonly HostUserKeyComparer Instance = new();

        public bool Equals((string HostKey, string Username) x, (string HostKey, string Username) y) =>
            string.Equals(x.HostKey, y.HostKey, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Username, y.Username, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string HostKey, string Username) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.HostKey ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Username ?? string.Empty));
    }

    public (int Imported, int Duplicates, int Skipped, string? Error) ImportCredentials(
        IEnumerable<(string Url, string Username, string Password)> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var staged = entries.ToList();
        if (staged.Count == 0) return (0, 0, 0, null);

        int imported = 0, duplicates = 0, skipped = 0;
        bool saved = false;

        lock (_lock)
        {
            EnsureLoadedLocked();
            var existingKeys = new HashSet<(string HostKey, string Username)>(HostUserKeyComparer.Instance);
            foreach (var cred in _credentials)
            {
                string existingHostKey = GetCredentialHostKey(cred);
                if (!string.IsNullOrWhiteSpace(existingHostKey))
                {
                    existingKeys.Add((existingHostKey, cred.Username.Trim()));
                }
            }

            int originalCount = _credentials.Count;
            foreach (var (rawUrl, rawUser, rawPass) in staged)
            {
                if (string.IsNullOrWhiteSpace(rawUrl) || string.IsNullOrEmpty(rawPass))
                {
                    skipped++;
                    continue;
                }

                string trimmedUrl = rawUrl.Trim();
                if (Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) &&
                    uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                {
                    skipped++;
                    continue;
                }

                string baseDomain = ExtractBaseDomain(trimmedUrl);
                if (string.IsNullOrWhiteSpace(baseDomain))
                {
                    skipped++;
                    continue;
                }

                string originHost = ExtractHost(trimmedUrl);
                if (string.IsNullOrWhiteSpace(originHost)) originHost = baseDomain;
                string hostKey = NormalizeCredentialHostKey(originHost, baseDomain);
                string cleanUser = (rawUser ?? string.Empty).Trim();

                if (!existingKeys.Add((hostKey, cleanUser)))
                {
                    duplicates++;
                    continue;
                }

                _credentials.Add(new SavedCredential
                {
                    Domain = baseDomain,
                    OriginHost = originHost,
                    Username = cleanUser,
                    Password = rawPass,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                imported++;
            }

            if (imported > 0)
            {
                saved = SaveInternal();
                if (!saved)
                {
                    _credentials.RemoveRange(originalCount, _credentials.Count - originalCount);
                    return (0, duplicates, skipped, LastError ?? "No se pudo guardar la bóveda de contraseñas.");
                }
            }
        }

        if (imported > 0 && saved)
        {
            VaultChanged?.Invoke();
        }

        return (imported, duplicates, skipped, null);
    }

    private static SavedCredential CloneCredential(SavedCredential src) => new()
    {
        Id = src.Id,
        Domain = src.Domain,
        OriginHost = src.OriginHost,
        Username = src.Username,
        Password = src.Password,
        UpdatedAtUtc = src.UpdatedAtUtc
    };
}

public static class PasswordManager
{
    private static readonly string DefaultVaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LexBrowser",
        "vault.dat"
    );

    public static PasswordVaultStore Store { get; } = new(DefaultVaultPath, deferLoad: true);

    public static (int Imported, int Duplicates, int Skipped, string? Error) ImportCredentials(
        IEnumerable<(string Url, string Username, string Password)> entries) => Store.ImportCredentials(entries);

    // Indica si el usuario ya desbloqueó la sesión en el proceso actual
    public static bool IsUnlockedInCurrentProcess { get; set; } = false;

    static PasswordManager()
    {
        try
        {
            // Escuchar eventos nativos del sistema operativo (sin sondeos periódicos):
            // Si el usuario bloquea su sesión de Windows (Win+L) o suspende la PC, el Modo Inteligente vuelve a proteger el navegador.
            Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) =>
            {
                if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock ||
                    e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLogoff)
                {
                    InvalidateSmartSessionUnlock();
                }
            };

            Microsoft.Win32.SystemEvents.PowerModeChanged += (_, e) =>
            {
                if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
                {
                    InvalidateSmartSessionUnlock();
                }
            };

            Microsoft.Win32.SystemEvents.SessionEnding += (_, _) =>
            {
                InvalidateSmartSessionUnlock();
            };
        }
        catch { }
    }

    /// <summary>
    /// Calcula el identificador del arranque actual de Windows en O(1) (< 0.001 ms) sin leer disco ni abrir procesos.
    /// Si la PC se apaga o reinicia, este identificador cambia automáticamente.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SystemTimeOfDayInformation
    {
        public long BootTime;
        public long CurrentTime;
        public long TimeZoneBias;
        public uint TimeZoneId;
        public uint Reserved;
        public ulong BootTimeBias;
        public ulong SleepTimeBias;
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int systemInformationClass,
        ref SystemTimeOfDayInformation systemInformation,
        int systemInformationLength,
        out int returnLength);

    public static long GetCurrentWindowsBootId()
    {
        try
        {
            var info = new SystemTimeOfDayInformation();
            int status = NtQuerySystemInformation(
                3,
                ref info,
                System.Runtime.InteropServices.Marshal.SizeOf<SystemTimeOfDayInformation>(),
                out _);
            if (status == 0 && info.BootTime > 116444736000000000L)
            {
                long unixBootSec = (info.BootTime - 116444736000000000L) / 10_000_000L;
                return unixBootSec / 30L;
            }
        }
        catch { }

        long bootEpochSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (Environment.TickCount64 / 1000L);
        // Redondear a bloques de 30 segundos para absorber micro-ajustes de reloj NTP
        return bootEpochSeconds / 30L;
    }

    public static bool HasMasterPasswordConfigured()
    {
        var s = SettingsManager.Current;
        return s.BrowserLockMode != "None" &&
               !string.IsNullOrWhiteSpace(s.MasterPasswordHash) &&
               !string.IsNullOrWhiteSpace(s.MasterPasswordSalt);
    }

    /// <summary>
    /// Determina si se debe mostrar la pantalla de bloqueo al abrir el navegador.
    /// </summary>
    public static bool ShouldRequireUnlockOnStartup()
    {
        if (!HasMasterPasswordConfigured())
            return false;

        string mode = SettingsManager.Current.BrowserLockMode;
        if (mode == "AlwaysOnStartup")
            return true;

        if (mode == "SmartSession")
        {
            long currentBootId = GetCurrentWindowsBootId();
            return SettingsManager.Current.LastUnlockedBootId != currentBootId;
        }

        // En "VaultOnly" o "None" el navegador abre directo
        return false;
    }

    public static bool IsVaultLockedByRecovery => SettingsManager.IsVaultRecoveryLockActive;

    /// <summary>
    /// Determina si se debe pedir el PIN antes de abrir la bóveda, ver una contraseña o desactivar el guardador.
    /// </summary>
    public static bool ShouldRequireUnlockForVaultAction()
    {
        if (IsVaultLockedByRecovery)
            return true;

        if (!HasMasterPasswordConfigured())
            return false;

        if (IsUnlockedInCurrentProcess)
            return false;

        if (SettingsManager.Current.BrowserLockMode == "SmartSession")
        {
            long currentBootId = GetCurrentWindowsBootId();
            if (SettingsManager.Current.LastUnlockedBootId == currentBootId)
            {
                IsUnlockedInCurrentProcess = true;
                return false;
            }
        }

        return true;
    }

    public static void MarkSessionUnlocked()
    {
        IsUnlockedInCurrentProcess = true;
        if (SettingsManager.Current.BrowserLockMode == "SmartSession")
        {
            SettingsManager.Current.LastUnlockedBootId = GetCurrentWindowsBootId();
            SettingsManager.Save(notify: false);
        }
    }

    public static void InvalidateSmartSessionUnlock()
    {
        IsUnlockedInCurrentProcess = false;
        if (SettingsManager.Current.LastUnlockedBootId != 0)
        {
            SettingsManager.Current.LastUnlockedBootId = 0;
            SettingsManager.Save(notify: false);
        }
    }

    // ─────────────────────────────────────────────────────────────────
    //  HASHES DEL PIN Y DE LA RECUPERACIÓN
    //  Formato nuevo (autodescriptivo):  v2$<iteraciones>$<sal base64>$<hash base64>   (PBKDF2-HMAC-SHA256)
    //  Formato antiguo:                  64 caracteres hex (SHA-256 con la sal MasterPasswordSalt)
    //  El formato antiguo se sigue aceptando y se migra al nuevo tras un acierto.
    // ─────────────────────────────────────────────────────────────────
    private const string Pbkdf2Prefix = "v2$";
    private const int Pbkdf2Iterations = 210_000;
    private const int Pbkdf2MaxIterations = 5_000_000; // tope por si settings.json fuera manipulado
    private const int Pbkdf2SaltBytes = 16;
    private const int Pbkdf2HashBytes = 32;

    /// <summary>Hash antiguo (SHA-256 con sal). Solo se conserva para verificar y migrar datos existentes.</summary>
    public static string ComputeSaltedHash(string input, string salt)
    {
        byte[] bytes = Encoding.UTF8.GetBytes($"{salt}::LexJunior::{input}");
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }

    /// <summary>Hash nuevo: PBKDF2-HMAC-SHA256 con sal aleatoria propia. Devuelve "v2$iter$sal$hash".</summary>
    public static string ComputePbkdf2Hash(string input, int iterations = Pbkdf2Iterations)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(Pbkdf2SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(input, salt, iterations, HashAlgorithmName.SHA256, Pbkdf2HashBytes);
        return $"{Pbkdf2Prefix}{iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool IsPbkdf2Hash(string? stored)
        => stored != null && stored.StartsWith(Pbkdf2Prefix, StringComparison.Ordinal);

    private static bool VerifyPbkdf2Hash(string input, string stored)
    {
        string[] parts = stored.Split('$');
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[1], out int iterations) || iterations < 1 || iterations > Pbkdf2MaxIterations) return false;

        try
        {
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);
            if (expected.Length == 0) return false;
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(input, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Compara un texto contra un hash guardado (nuevo o antiguo). wasLegacy indica que coincidió con el formato antiguo.</summary>
    private static bool MatchesStoredHash(string input, string? stored, string legacySalt, out bool wasLegacy)
    {
        wasLegacy = false;
        if (string.IsNullOrWhiteSpace(stored)) return false;

        if (IsPbkdf2Hash(stored))
            return VerifyPbkdf2Hash(input, stored);

        wasLegacy = true;
        if (string.IsNullOrWhiteSpace(legacySalt)) return false;
        string candidate = ComputeSaltedHash(input, legacySalt);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(candidate),
            Encoding.ASCII.GetBytes(stored));
    }

    // ─────────────────────────────────────────────────────────────────
    //  LÍMITE DE INTENTOS (persistente en settings.json: cerrar y abrir el navegador no lo reinicia)
    //  1–2 fallos: sin espera · 3: 5 s · 4: 15 s · 5: 30 s · 6: 60 s · 7 o más: 5 min
    //  Un acierto reinicia el contador. Aplica al PIN y a la recuperación (comparten contador).
    // ─────────────────────────────────────────────────────────────────
    private static readonly object LockoutSync = new();
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(5);

    public static TimeSpan GetLockoutDelayForAttempts(int failedAttempts) => failedAttempts switch
    {
        < 3 => TimeSpan.Zero,
        3 => TimeSpan.FromSeconds(5),
        4 => TimeSpan.FromSeconds(15),
        5 => TimeSpan.FromSeconds(30),
        6 => TimeSpan.FromSeconds(60),
        _ => MaxLockout
    };

    /// <summary>Tiempo que falta para poder volver a intentar el PIN (TimeSpan.Zero si no hay bloqueo).</summary>
    public static TimeSpan GetPinLockoutRemaining()
    {
        long ticks = SettingsManager.Current.PinLockoutUntilUtcTicks;
        if (ticks <= DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
            return TimeSpan.Zero;

        TimeSpan remaining = new DateTime(ticks, DateTimeKind.Utc) - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;

        // Tope: si alguien adelanta el reloj o altera el valor, nunca se espera más del máximo.
        return remaining > MaxLockout ? MaxLockout : remaining;
    }

    public static bool IsPinLockedOut => GetPinLockoutRemaining() > TimeSpan.Zero;

    private static void RegisterPinFailure()
    {
        lock (LockoutSync)
        {
            var s = SettingsManager.Current;
            if (s.PinFailedAttempts < int.MaxValue) s.PinFailedAttempts++;

            TimeSpan delay = GetLockoutDelayForAttempts(s.PinFailedAttempts);
            s.PinLockoutUntilUtcTicks = delay > TimeSpan.Zero ? (DateTime.UtcNow + delay).Ticks : 0;
            SettingsManager.Save(notify: false);
        }
    }

    private static void RegisterPinSuccess()
    {
        lock (LockoutSync)
        {
            var s = SettingsManager.Current;
            if (s.PinFailedAttempts == 0 && s.PinLockoutUntilUtcTicks == 0) return;

            s.PinFailedAttempts = 0;
            s.PinLockoutUntilUtcTicks = 0;
            SettingsManager.Save(notify: false);
        }
    }

    public static string NormalizeRecoveryText(string? input)
    {
        return (input ?? string.Empty).Trim().ToLowerInvariant();
    }

    public static string GenerateRecoveryCode()
    {
        int part1 = RandomNumberGenerator.GetInt32(1000, 10000);
        int part2 = RandomNumberGenerator.GetInt32(1000, 10000);
        return $"LEX-{part1}-{part2}";
    }

    /// <summary>
    /// Configura el PIN/contraseña maestra, el modo de bloqueo, la pregunta secreta y genera un código de recuperación.
    /// Sin reglas molestas: acepta PIN de 6 dígitos, números o letras de cualquier longitud.
    /// Todos los hashes se guardan con PBKDF2.
    /// </summary>
    public static string ConfigureMasterPassword(
        string plainPassword,
        string lockMode,
        string? securityQuestion,
        string? securityAnswer)
    {
        if (string.IsNullOrEmpty(plainPassword))
            throw new ArgumentException("La contraseña o PIN no puede estar vacío.");

        // La sal global se conserva (HasMasterPasswordConfigured la exige y los hashes antiguos de
        // recuperación dependen de ella); los hashes nuevos llevan su propia sal dentro del texto.
        string salt = Guid.NewGuid().ToString("N");
        string recoveryCode = GenerateRecoveryCode();

        var s = SettingsManager.Current;
        s.MasterPasswordSalt = salt;
        s.MasterPasswordHash = ComputePbkdf2Hash(plainPassword);
        s.MasterPasswordLength = plainPassword.Length;
        s.BrowserLockMode = string.IsNullOrWhiteSpace(lockMode) || lockMode == "None" ? "SmartSession" : lockMode;

        if (!string.IsNullOrWhiteSpace(securityQuestion) && !string.IsNullOrWhiteSpace(securityAnswer))
        {
            s.SecurityQuestion = securityQuestion.Trim();
            s.SecurityAnswerHash = ComputePbkdf2Hash(NormalizeRecoveryText(securityAnswer));
        }
        else
        {
            s.SecurityQuestion = string.Empty;
            s.SecurityAnswerHash = string.Empty;
        }

        s.RecoveryCodeHash = ComputePbkdf2Hash(NormalizeRecoveryText(recoveryCode));
        s.RecoveryCodeHint = $"LEX-****-{recoveryCode[^4..]}";
        s.LastUnlockedBootId = GetCurrentWindowsBootId();
        s.HasCompletedInitialSecuritySetup = true;
        s.PinFailedAttempts = 0;
        s.PinLockoutUntilUtcTicks = 0;
        IsUnlockedInCurrentProcess = true;

        SettingsManager.ClearRecoveryLockRestriction();
        SettingsManager.ResolveRecoveryAndAllowSaves();
        SettingsManager.Save();
        return recoveryCode;
    }

    public sealed record PinRecoveryResult(
        bool Success,
        string? NewRecoveryCode,
        string ErrorMessage,
        bool IsLockedOut);

    public static string FormatLockoutWait(TimeSpan wait)
    {
        if (wait.TotalSeconds >= 60)
            return $"{(int)Math.Ceiling(wait.TotalMinutes)} min";
        return $"{Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))} s";
    }

    /// <summary>
    /// Restablece el PIN maestro tras verificar recuperación, genera un nuevo código de emergencia
    /// y preserva intactas la pregunta y respuesta secretas previas.
    /// </summary>
    public static string ResetPinAfterRecovery(string newPin)
    {
        if (string.IsNullOrEmpty(newPin))
            throw new ArgumentException("La contraseña o PIN no puede estar vacío.", nameof(newPin));

        var s = SettingsManager.Current;
        string newRecoveryCode = GenerateRecoveryCode();

        if (string.IsNullOrWhiteSpace(s.MasterPasswordSalt))
        {
            s.MasterPasswordSalt = Guid.NewGuid().ToString("N");
        }

        s.MasterPasswordHash = ComputePbkdf2Hash(newPin);
        s.MasterPasswordLength = newPin.Length;
        s.BrowserLockMode = string.IsNullOrWhiteSpace(s.BrowserLockMode) || s.BrowserLockMode == "None"
            ? "SmartSession"
            : s.BrowserLockMode;

        s.RecoveryCodeHash = ComputePbkdf2Hash(NormalizeRecoveryText(newRecoveryCode));
        s.RecoveryCodeHint = $"LEX-****-{newRecoveryCode[^4..]}";
        s.LastUnlockedBootId = GetCurrentWindowsBootId();
        s.HasCompletedInitialSecuritySetup = true;
        s.PinFailedAttempts = 0;
        s.PinLockoutUntilUtcTicks = 0;
        IsUnlockedInCurrentProcess = true;

        SettingsManager.ClearRecoveryLockRestriction();
        SettingsManager.ResolveRecoveryAndAllowSaves();
        SettingsManager.Save();
        return newRecoveryCode;
    }

    public static async Task<PinRecoveryResult> TryRecoverAndResetPinAsync(string recoveryInput, string newPin)
    {
        TimeSpan wait = GetPinLockoutRemaining();
        if (wait > TimeSpan.Zero)
        {
            return new PinRecoveryResult(
                false,
                null,
                $"⏳ Demasiados intentos. Espera {FormatLockoutWait(wait)} para volver a intentar.",
                IsLockedOut: true);
        }

        bool valid = await VerifyRecoveryAnswerOrCodeAsync(recoveryInput);
        if (!valid)
        {
            wait = GetPinLockoutRemaining();
            return new PinRecoveryResult(
                false,
                null,
                wait > TimeSpan.Zero
                    ? $"⏳ Demasiados intentos. Espera {FormatLockoutWait(wait)} para volver a intentar."
                    : "❌ La respuesta secreta o el código de recuperación no coinciden.",
                IsLockedOut: wait > TimeSpan.Zero);
        }

        if (string.IsNullOrWhiteSpace(newPin))
        {
            return new PinRecoveryResult(
                false,
                null,
                "⚠️ Escribe tu nuevo PIN o contraseña para continuar.",
                IsLockedOut: false);
        }

        string newRecoveryCode = await Task.Run(() => ResetPinAfterRecovery(newPin));
        return new PinRecoveryResult(true, newRecoveryCode, string.Empty, IsLockedOut: false);
    }

    public static string BuildPinRecoveredMessage(string newRecoveryCode)
        => $"¡Tu PIN/contraseña fue actualizado con éxito!\n" +
           $"Todas tus contraseñas guardadas se conservaron intactas.\n\n" +
           $"• Nuevo Código de Recuperación de Emergencia: {newRecoveryCode}\n" +
           $"(El código anterior quedó invalidado. Guarda este nuevo código en un lugar seguro por si algún día vuelves a olvidar tu PIN).";

    public static void DisableMasterPassword()
    {
        var s = SettingsManager.Current;
        s.BrowserLockMode = "None";
        s.MasterPasswordHash = string.Empty;
        s.MasterPasswordSalt = string.Empty;
        s.MasterPasswordLength = 0;
        s.SecurityQuestion = string.Empty;
        s.SecurityAnswerHash = string.Empty;
        s.RecoveryCodeHash = string.Empty;
        s.RecoveryCodeHint = string.Empty;
        s.LastUnlockedBootId = 0;
        s.HasCompletedInitialSecuritySetup = true;
        s.PinFailedAttempts = 0;
        s.PinLockoutUntilUtcTicks = 0;
        IsUnlockedInCurrentProcess = false;
        SettingsManager.Save();
    }

    /// <summary>
    /// Verifica el PIN. Mientras haya un bloqueo por intentos fallidos devuelve false sin comprobar nada
    /// (ni siquiera con el PIN correcto) y sin sumar intentos; la interfaz debe consultar GetPinLockoutRemaining().
    /// </summary>
    public static bool VerifyMasterPassword(string? candidatePassword)
    {
        if (string.IsNullOrEmpty(candidatePassword)) return false;
        var s = SettingsManager.Current;
        if (string.IsNullOrWhiteSpace(s.MasterPasswordHash) || string.IsNullOrWhiteSpace(s.MasterPasswordSalt))
            return false;

        if (IsPinLockedOut) return false;

        if (!MatchesStoredHash(candidatePassword, s.MasterPasswordHash, s.MasterPasswordSalt, out bool wasLegacy))
        {
            RegisterPinFailure();
            return false;
        }

        RegisterPinSuccess();

        if (wasLegacy)
        {
            // Migración transparente: al primer acierto con el SHA-256 antiguo se guarda con PBKDF2.
            // MasterPasswordSalt NO se toca: los hashes antiguos de recuperación todavía dependen de ella.
            s.MasterPasswordHash = ComputePbkdf2Hash(candidatePassword);
            SettingsManager.Save(notify: false);
        }

        return true;
    }

    /// <summary>
    /// Verifica el PIN en un hilo de fondo (Task.Run) para que las 210.000 iteraciones de PBKDF2
    /// y la escritura en disco no congelen el hilo de la interfaz gráfica.
    /// </summary>
    public static System.Threading.Tasks.Task<bool> VerifyMasterPasswordAsync(string? candidatePassword)
        => System.Threading.Tasks.Task.Run(() => VerifyMasterPassword(candidatePassword));

    public static bool VerifyRecoveryAnswerOrCode(string? answerOrCode)
    {
        if (string.IsNullOrWhiteSpace(answerOrCode)) return false;
        var s = SettingsManager.Current;
        if (string.IsNullOrWhiteSpace(s.MasterPasswordSalt)) return false;

        if (IsPinLockedOut) return false;

        string normalized = NormalizeRecoveryText(answerOrCode);

        bool matchedAnswer = MatchesStoredHash(normalized, s.SecurityAnswerHash, s.MasterPasswordSalt, out bool answerWasLegacy);
        bool matchedCode = false;
        bool codeWasLegacy = false;
        if (!matchedAnswer)
            matchedCode = MatchesStoredHash(normalized, s.RecoveryCodeHash, s.MasterPasswordSalt, out codeWasLegacy);

        if (!matchedAnswer && !matchedCode)
        {
            RegisterPinFailure();
            return false;
        }

        RegisterPinSuccess();

        // Migrar a PBKDF2 solo el hash que acaba de coincidir (de los demás no se conoce el texto original).
        if (matchedAnswer && answerWasLegacy)
        {
            s.SecurityAnswerHash = ComputePbkdf2Hash(normalized);
            SettingsManager.Save(notify: false);
        }
        else if (matchedCode && codeWasLegacy)
        {
            s.RecoveryCodeHash = ComputePbkdf2Hash(normalized);
            SettingsManager.Save(notify: false);
        }

        return true;
    }

    public static System.Threading.Tasks.Task<bool> VerifyRecoveryAnswerOrCodeAsync(string? answerOrCode)
        => System.Threading.Tasks.Task.Run(() => VerifyRecoveryAnswerOrCode(answerOrCode));

    /// <summary>
    /// Restablecimiento de emergencia cuando el usuario olvidó su PIN y su respuesta secreta:
    /// Borra únicamente las contraseñas guardadas por seguridad y quita el bloqueo, conservando marcadores, historial y ajustes.
    /// </summary>
    public static void EmergencyResetLockAndClearVault()
    {
        Store.ClearAllCredentials(clearExcludedDomains: false);
        SettingsManager.ClearRecoveryLockRestriction();
        SettingsManager.ResolveRecoveryAndAllowSaves();
        DisableMasterPassword();
    }

    /// <summary>
    /// Genera un script aislado (IIFE) para inyectar credenciales vía ExecuteScriptAsync.
    /// A diferencia de PostWebMessageAsJson, ExecuteScriptAsync no emite ningún evento 'message'
    /// en window.chrome.webview, impidiendo que scripts de terceros en la página intercepten la clave.
    /// </summary>
    public static string BuildSafeAutofillScript(string username, string password, bool forceReplace = false)
    {
        string safeUserJson = JsonSerializer.Serialize(username ?? string.Empty);
        string safePassJson = JsonSerializer.Serialize(password ?? string.Empty);
        string forceLiteral = forceReplace ? "true" : "false";

        return $@"
(function() {{
    try {{
        if (window.top !== window.self) return;
        if (location.protocol !== 'https:' && location.hostname !== 'localhost' && location.hostname !== '127.0.0.1') return;
        const d = Object.getOwnPropertyDescriptor(window, '__lexApplyAutofill');
        if (!d || typeof d.value !== 'function' || d.writable || d.configurable || d.get || d.set) return;
        const pwds = document.querySelectorAll('input[type=""password""]');
        if (!pwds || pwds.length === 0) return;
        const u = {safeUserJson};
        const p = {safePassJson};
        if (typeof window.__lexApplyAutofill === 'function') {{
            window.__lexApplyAutofill(u, p, {forceLiteral});
        }}
    }} catch (_) {{}}
}})();";
    }

    public static string BuildInjectedPasswordScript(string? runtimeToken)
    {
        string tokenJson = JsonSerializer.Serialize(runtimeToken ?? string.Empty);
        return InjectedPasswordScript.Replace("\"" + "__LEX_PWD_TOKEN__" + "\"", tokenJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// Script pasivo bajo demanda (sin timers ni MutationObserver).
    /// Solo se activa cuando el usuario enfoca un campo de login o envía un formulario con campo de contraseña.
    /// </summary>
    public const string InjectedPasswordScript = @"
(function() {
    if (window.__lexPwdGuardActive) return;
    if (window.top !== window.self) return;
    window.__lexPwdGuardActive = true;
    const __lexPwdToken = ""__LEX_PWD_TOKEN__"";

    let lastSentKey = '';
    let lastSentTime = 0;
    let lastAutofillReqTime = 0;

    function isElementActuallyVisible(el) {
        if (!el || el.disabled || el.readOnly) return false;
        const rect = el.getBoundingClientRect();
        if (rect.width < 20 || rect.height < 10) return false;
        if (rect.bottom <= 0 || rect.right <= 0) return false;
        try {
            const st = window.getComputedStyle(el);
            if (!st || st.display === 'none' || st.visibility === 'hidden' || st.visibility === 'collapse') return false;
            if (parseFloat(st.opacity || '1') <= 0.05) return false;
            if (typeof el.checkVisibility === 'function' && !el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true })) return false;
        } catch (_) {}
        return true;
    }

    function findUsernameField(pwdInput) {
        const container = pwdInput.closest('form') || pwdInput.closest('div[role=""dialog""], [class*=""login"" i], [class*=""signin"" i], [class*=""auth"" i], main, section') || document.body;
        if (!container) return null;

        const inputs = Array.from(container.querySelectorAll('input:not([type=""hidden""]):not([type=""password""]):not([type=""submit""]):not([type=""button""]):not([type=""checkbox""]):not([type=""radio""])'));
        let best = null;
        for (const inp of inputs) {
            if (!isElementActuallyVisible(inp)) continue;

            const type = (inp.type || 'text').toLowerCase();
            const nameId = ((inp.name || '') + ' ' + (inp.id || '') + ' ' + (inp.autocomplete || '') + ' ' + (inp.placeholder || '')).toLowerCase();

            if (type === 'email' || /user|mail|login|account|correo|usuario|ident|phone|dni|doc/.test(nameId)) {
                if (inp.value && inp.value.trim().length > 0) return inp;
                if (!best) best = inp;
            } else if (type === 'text' || type === 'tel') {
                if (inp.value && inp.value.trim().length > 0 && !best) best = inp;
            }
        }
        return best;
    }

    function pickSubmittedPasswordInput(pwdInputs) {
        const filled = pwdInputs.filter(p => p && p.value && p.value.length > 0);
        if (filled.length === 0) return null;
        if (filled.length === 1) return filled[0];

        const newPwd = filled.find(p => {
            const ac = (p.autocomplete || '').toLowerCase();
            const meta = ((p.name || '') + ' ' + (p.id || '')).toLowerCase();
            return ac.includes('new-password') || /\b(new|nuevo|nueva)\b/.test(meta);
        });
        if (newPwd) return newPwd;

        return filled[filled.length - 1];
    }

    function captureCredentialsFromNode(rootNode) {
        try {
            if (location.protocol !== 'https:' && location.hostname !== 'localhost' && location.hostname !== '127.0.0.1') return;
            const scope = (rootNode && rootNode.querySelectorAll) ? rootNode : document;
            const pwdInputs = Array.from(scope.querySelectorAll('input[type=""password""]'));
            if (pwdInputs.length === 0) return;

            const targetPwd = pickSubmittedPasswordInput(pwdInputs);
            if (!targetPwd) return;

            const userField = findUsernameField(targetPwd);
            let username = userField && userField.value ? userField.value.trim() : '';

            // En logins de 2 pasos (ej. Google/Microsoft donde el correo está en un texto visible)
            if (!username) {
                const emailBadge = document.querySelector('[data-identifier], [id*=""profileIdentifier""], [class*=""user-email""], [class*=""identity""]');
                if (emailBadge) {
                    username = (emailBadge.getAttribute('data-identifier') || emailBadge.textContent || '').trim();
                }
            }

            const password = targetPwd.value;
            if (!password) return;

            const dedupKey = location.hostname + '|' + username + '|' + password.length;
            const now = Date.now();
            if (dedupKey === lastSentKey && (now - lastSentTime) < 2500) return;
            lastSentKey = dedupKey;
            lastSentTime = now;

            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage({
                    type: 'password_submitted',
                    token: __lexPwdToken,
                    url: location.href,
                    username: username,
                    password: password
                });
            }
        } catch (_) {}
    }

    function isLikelyNonSubmitControl(btn) {
        const tag = (btn.tagName || '').toLowerCase();
        const type = (btn.getAttribute('type') || '').toLowerCase();
        if (tag === 'input' && type === 'submit') return false;

        const hint = ((btn.getAttribute('aria-label') || '') + ' ' +
                      (btn.getAttribute('title') || '') + ' ' +
                      (btn.className || '') + ' ' +
                      (btn.textContent || '')).toLowerCase();
        if (/\b(ver|mostrar|ocultar|show|hide|toggle|eye|reveal|cancel|cerrar|olvid|forgot|back|atr[aá]s)\b/i.test(hint)) {
            return true;
        }
        return tag === 'button' && type === 'button' && !/\b(login|sign|iniciar|entrar|continu|next|siguiente|guard|save|submit|enviar|acceder|registr)\b/i.test(hint);
    }

    window.addEventListener('submit', function(e) {
        captureCredentialsFromNode(e.target);
    }, true);

    window.addEventListener('keydown', function(e) {
        if (e.key === 'Enter' && e.target && e.target.tagName === 'INPUT') {
            captureCredentialsFromNode(e.target.closest('form') || document);
        }
    }, true);

    window.addEventListener('click', function(e) {
        if (!e.target || !e.target.closest) return;
        const btn = e.target.closest('button, input[type=""submit""], [role=""button""]');
        if (btn) {
            if (!isLikelyNonSubmitControl(btn)) {
                captureCredentialsFromNode(btn.closest('form') || document);
            }
            return;
        }
        if (e.target.tagName === 'INPUT' && document.activeElement === e.target) {
            requestAutofillForInput(e.target, 500);
        }
    }, true);

    function requestAutofillForInput(el, minIntervalMs) {
        try {
            if (navigator.userActivation && !navigator.userActivation.isActive) return;
            if (!el || el.tagName !== 'INPUT' || !isElementActuallyVisible(el)) return;
            if (location.protocol !== 'https:' && location.hostname !== 'localhost' && location.hostname !== '127.0.0.1') return;

            const type = (el.type || 'text').toLowerCase();
            let isLoginInput = (type === 'password');
            if (!isLoginInput && (type === 'email' || type === 'text' || type === 'tel')) {
                const container = el.closest('form') || el.closest('div[role=""dialog""], [class*=""login"" i], [class*=""signin"" i], [class*=""auth"" i]');
                const pwdField = container ? container.querySelector('input[type=""password""]') : null;
                if (pwdField && isElementActuallyVisible(pwdField)) {
                    isLoginInput = true;
                }
            }
            if (!isLoginInput) return;

            const now = Date.now();
            if (now - lastAutofillReqTime < minIntervalMs) return;
            lastAutofillReqTime = now;
            window.__lexLastLoginField = el;

            const r = el.getBoundingClientRect();
            if (window.chrome && window.chrome.webview) {
                window.chrome.webview.postMessage({
                    type: 'autofill_requested',
                    token: __lexPwdToken,
                    rect: {
                        left: r.left,
                        top: r.top,
                        right: r.right,
                        bottom: r.bottom
                    }
                });
            }
        } catch (_) {}
    }

    // E5: Solicitar autocompletado únicamente cuando el usuario interactúa con un campo visible de login
    window.addEventListener('focusin', function(e) {
        requestAutofillForInput(e.target, 800);
    }, true);

    function setNativeInputValue(input, value) {
        if (!input || input.value === value) return;
        const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value')?.set;
        if (setter) {
            setter.call(input, value);
        } else {
            input.value = value;
        }
        input.dispatchEvent(new Event('input', { bubbles: true }));
        input.dispatchEvent(new Event('change', { bubbles: true }));
    }

    const applyAutofillFn = function(username, password, forceReplace) {
        try {
            const allowReplace = forceReplace === true;
            if (!allowReplace && navigator.userActivation && !navigator.userActivation.isActive) return;

            const activeEl = document.activeElement;
            const visiblePwds = Array.from(document.querySelectorAll('input[type=""password""]'))
                .filter(p => isElementActuallyVisible(p));
            if (visiblePwds.length === 0) return;

            let targetPwd = null;
            const lastField = window.__lexLastLoginField;
            if (lastField && document.contains(lastField) && isElementActuallyVisible(lastField)) {
                if ((lastField.type || '').toLowerCase() === 'password') {
                    targetPwd = lastField;
                } else {
                    const lastScope = lastField.closest('form') || lastField.closest('div[role=""dialog""], [class*=""login"" i], [class*=""signin"" i], [class*=""auth"" i], main, section') || document;
                    const scopedPwd = lastScope.querySelector('input[type=""password""]');
                    if (scopedPwd && isElementActuallyVisible(scopedPwd)) {
                        targetPwd = scopedPwd;
                    }
                }
            }

            const candidates = targetPwd ? [targetPwd, ...visiblePwds.filter(p => p !== targetPwd)] : visiblePwds;
            for (const pwd of candidates) {
                const userInp = findUsernameField(pwd);
                const formScope = pwd.closest('form') || pwd.closest('div[role=""dialog""], [class*=""login"" i], [class*=""signin"" i], [class*=""auth"" i], main, section');
                if (!allowReplace &&
                    activeEl && activeEl !== document.body && activeEl !== document.documentElement &&
                    activeEl !== pwd && activeEl !== userInp &&
                    (!formScope || !formScope.contains(activeEl))) {
                    continue;
                }

                if (userInp && username && (allowReplace || !userInp.value)) {
                    setNativeInputValue(userInp, username);
                }
                if (password && (allowReplace || !pwd.value)) {
                    setNativeInputValue(pwd, password);
                }
                break;
            }
        } catch (_) {}
    };

    try {
        Object.defineProperty(window, '__lexApplyAutofill', {
            value: applyAutofillFn,
            writable: false,
            configurable: false,
            enumerable: false
        });
    } catch (_) {
    }
})();
";
}
