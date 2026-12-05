using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace LexPOS.Core.Security;

public static class CryptoHelper
{
    private const int Pbkdf2Iterations = 100_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("LexJuniorPOS.DPAPI.v1");

    public static (string HashBase64, string SaltBase64) HashSecret(string secret)
    {
        if (string.IsNullOrEmpty(secret))
            throw new ArgumentException("El secreto no puede estar vacío.", nameof(secret));

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(secret),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            HashBytes);

        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    public static bool VerifySecret(string? attempt, string? storedHashBase64, string? storedSaltBase64)
    {
        if (string.IsNullOrEmpty(attempt) ||
            string.IsNullOrWhiteSpace(storedHashBase64) ||
            string.IsNullOrWhiteSpace(storedSaltBase64))
        {
            return false;
        }

        try
        {
            byte[] expectedHash = Convert.FromBase64String(storedHashBase64);
            byte[] salt = Convert.FromBase64String(storedSaltBase64);
            if (expectedHash.Length != HashBytes || salt.Length != SaltBytes)
                return false;

            byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(attempt),
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                HashBytes);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch
        {
            return false;
        }
    }

    public static string GenerateEphemeralToken(int byteCount = 32)
    {
        byte[] raw = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(raw)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string ProtectDpapiSecret(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return string.Empty;

        byte[] input = Encoding.UTF8.GetBytes(plainText);
        byte[] protectedBytes = ProtectedData.Protect(input, DpapiEntropy, DataProtectionScope.CurrentUser);
        return "DPAPI1:" + Convert.ToBase64String(protectedBytes);
    }

    public static string UnprotectDpapiSecret(string? protectedText)
    {
        if (string.IsNullOrWhiteSpace(protectedText))
            return string.Empty;

        if (!protectedText.StartsWith("DPAPI1:", StringComparison.Ordinal))
            return string.Empty;

        try
        {
            byte[] cipher = Convert.FromBase64String(protectedText["DPAPI1:".Length..]);
            byte[] plain = ProtectedData.Unprotect(cipher, DpapiEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string ComputeAuditChainHash(
        string previousHash,
        long timestampEpochMs,
        string actorUsername,
        string action,
        string resourceType,
        string resourceId,
        string details)
    {
        string payload = $"{previousHash}|{timestampEpochMs}|{actorUsername}|{action}|{resourceType}|{resourceId}|{details}";
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }
}

public static class TextSanitizer
{
    public static string SanitizeSingleLine(string? input, int maxLength = 160)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var sb = new StringBuilder(Math.Min(input.Length, maxLength));
        foreach (char ch in input.Trim())
        {
            if (char.IsControl(ch))
                continue;
            sb.Append(ch);
            if (sb.Length >= maxLength)
                break;
        }
        return sb.ToString().Trim();
    }

    public static string SanitizeThermalLine(string? input, int maxLength = 160)
        => SanitizeSingleLine(input, maxLength);

    public static string EscapeHtml(string? input)
        => WebUtility.HtmlEncode(input ?? string.Empty);

    public static string EscapeSpreadsheetCell(string? raw)
    {
        string text = SanitizeSingleLine(raw, 400);
        if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '-' || text[0] == '@' || text[0] == '\t' || text[0] == '\r'))
        {
            text = "'" + text;
        }
        return text;
    }

    public static string EscapeCsvCell(string? raw)
    {
        string text = EscapeSpreadsheetCell(raw);
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}

public sealed record ValidatedImageSaveResult(bool Success, string? RelativePath, string? Error);

public static class ImageUploadValidator
{
    public const int MaxFileBytes = 2 * 1024 * 1024; // 2 MB
    private const int MaxDimensionPx = 4096;

    private static readonly string[] ForbiddenExtensions =
    {
        ".php", ".phtml", ".exe", ".dll", ".bat", ".cmd", ".ps1",
        ".vbs", ".js", ".mjs", ".html", ".htm", ".svg", ".svgz", ".asp", ".aspx"
    };

    private static readonly string[] AllowedExtensions = { ".png", ".jpg", ".jpeg", ".webp" };

    public static ValidatedImageSaveResult SaveValidatedImageAsCleanPng(
        string originalFileName,
        byte[] rawBytes,
        string mediaDirectory)
    {
        if (rawBytes == null || rawBytes.Length == 0)
            return new ValidatedImageSaveResult(false, null, "El archivo está vacío.");

        if (rawBytes.Length > MaxFileBytes)
            return new ValidatedImageSaveResult(false, null, "La imagen supera el límite de 2 MB.");

        string safeName = Path.GetFileName(originalFileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName.Contains("..") ||
            safeName.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
        {
            return new ValidatedImageSaveResult(false, null, "Nombre de archivo inválido.");
        }

        string lowerName = safeName.ToLowerInvariant();
        foreach (var bad in ForbiddenExtensions)
        {
            if (lowerName.Contains(bad, StringComparison.Ordinal))
                return new ValidatedImageSaveResult(false, null, $"Extensión no permitida ({bad}). Solo se aceptan imágenes reales PNG/JPG.");
        }

        string ext = Path.GetExtension(lowerName);
        if (Array.IndexOf(AllowedExtensions, ext) < 0)
            return new ValidatedImageSaveResult(false, null, "Formato no permitido. Usa únicamente PNG o JPG.");

        if (!MatchesImageMagicBytes(rawBytes))
            return new ValidatedImageSaveResult(false, null, "El contenido binario no corresponde a una imagen real PNG, JPG o WebP.");

        try
        {
            using var inputMs = new MemoryStream(rawBytes, writable: false);
            var decoder = BitmapDecoder.Create(
                inputMs,
                BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);

            if (decoder.Frames.Count == 0)
                return new ValidatedImageSaveResult(false, null, "La imagen no contiene cuadros válidos.");

            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 ||
                frame.PixelWidth > MaxDimensionPx || frame.PixelHeight > MaxDimensionPx)
            {
                return new ValidatedImageSaveResult(false, null, $"Dimensiones fuera de rango (máx {MaxDimensionPx}px).");
            }

            // Re-codificar limpiamente a PNG elimina cualquier payload o metadata maliciosa incrustada.
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));

            Directory.CreateDirectory(mediaDirectory);
            string generatedFileName = $"{Guid.NewGuid():N}.png";
            string destPath = Path.GetFullPath(Path.Combine(mediaDirectory, generatedFileName));
            string fullMediaRoot = Path.GetFullPath(mediaDirectory);
            if (!destPath.StartsWith(fullMediaRoot, StringComparison.OrdinalIgnoreCase))
                return new ValidatedImageSaveResult(false, null, "Ruta de destino inválida.");

            using (var fs = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Save(fs);
            }

            return new ValidatedImageSaveResult(true, generatedFileName, null);
        }
        catch
        {
            return new ValidatedImageSaveResult(false, null, "No se pudo decodificar la imagen de forma segura.");
        }
    }

    internal static bool MatchesImageMagicBytes(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return true; // PNG
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return true; // JPEG
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            return true; // WebP
        }

        return false;
    }
}
