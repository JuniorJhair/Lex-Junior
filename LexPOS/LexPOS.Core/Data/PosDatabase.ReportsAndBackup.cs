using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using Microsoft.Data.Sqlite;

namespace LexPOS.Core.Data;

public sealed record KardexMovementView(
    long Id,
    long ProductId,
    string ProductName,
    MeasurementUnit BaseUnit,
    string MovementType,
    long DeltaBaseUnits,
    long BalanceAfterBaseUnits,
    long UnitCostMicros,
    string Reference,
    string ActorUsername,
    long CreatedAtMs
);

public sealed record PurchaseSummaryView(
    long Id,
    string SupplierName,
    string SupplierDoc,
    string InvoiceRef,
    long TotalCostCents,
    string ActorUsername,
    long CreatedAtMs,
    int ItemsCount
);

public sealed record CouponView(
    long Id,
    string Code,
    string Description,
    int PercentBps,
    long FixedCents,
    int MaxUses,
    int UsedCount,
    bool IsActive,
    long? ExpiresAtMs
);

public sealed record SunatQueueEntryView(
    long Id,
    long SaleId,
    string DocumentNumber,
    string DocType,
    string CustomerName,
    long TotalCents,
    string HashSha256,
    string QrPayload,
    string XmlPayload,
    string Status,
    string? LastError,
    int Attempts,
    long UpdatedAtMs
);

public sealed record MethodBreakdownRow(string Method, string Currency, long BaseCents, long TenderedCents);
public sealed record DocTypeBreakdownRow(string DocType, int Count, long TotalCents);
public sealed record TopProductRow(
    long ProductId,
    string ProductName,
    MeasurementUnit BaseUnit,
    long TotalBaseUnits,
    long TotalRevenueCents,
    long? EstimatedProfitCents
);

public sealed record SalesReportSummary(
    long FromMs,
    long ToMs,
    int ValidSalesCount,
    int VoidedSalesCount,
    long GrossRevenueCents,
    long DiscountCents,
    long TaxIgvCents,
    long? EstimatedCostCents,
    long? EstimatedProfitCents,
    List<MethodBreakdownRow> ByPaymentMethod,
    List<DocTypeBreakdownRow> ByReceiptType,
    List<TopProductRow> TopProducts
);

public sealed partial class PosDatabase
{
    public List<KardexMovementView> ListKardexMovements(long? productId = null, int limit = 200)
    {
        limit = Math.Clamp(limit, 1, 500);
        var list = new List<KardexMovementView>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT k.id, k.product_id, p.name, p.base_unit, k.movement_type,
                   k.delta_base_units, k.balance_after_base_units, k.unit_cost_micros,
                   k.reference, k.actor_username, k.created_at_ms
            FROM kardex_movements k
            INNER JOIN products p ON p.id = k.product_id
            WHERE (@pid IS NULL OR k.product_id = @pid)
            ORDER BY k.id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@pid", productId.HasValue ? productId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            Enum.TryParse<MeasurementUnit>(r.GetString(3), out var unit);
            list.Add(new KardexMovementView(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                unit,
                r.GetString(4),
                r.GetInt64(5),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetString(8),
                r.GetString(9),
                r.GetInt64(10)
            ));
        }
        return list;
    }

    public List<PurchaseSummaryView> ListPurchases(int limit = 100)
    {
        limit = Math.Clamp(limit, 1, 500);
        var list = new List<PurchaseSummaryView>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT p.id, p.supplier_name, p.supplier_doc, p.invoice_ref, p.total_cost_cents,
                   p.actor_username, p.created_at_ms, COUNT(pi.id)
            FROM purchases p
            LEFT JOIN purchase_items pi ON pi.purchase_id = p.id
            GROUP BY p.id
            ORDER BY p.id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PurchaseSummaryView(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetInt64(4),
                r.GetString(5),
                r.GetInt64(6),
                r.GetInt32(7)
            ));
        }
        return list;
    }

    public List<CouponView> ListCoupons()
    {
        var list = new List<CouponView>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, code, description, percent_bps, fixed_cents, max_uses, used_count, is_active, expires_at_ms
            FROM coupons
            ORDER BY id DESC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CouponView(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                r.GetInt32(3),
                r.GetInt64(4),
                r.GetInt32(5),
                r.GetInt32(6),
                r.GetInt32(7) == 1,
                r.IsDBNull(8) ? null : r.GetInt64(8)
            ));
        }
        return list;
    }

    public void ToggleCouponActive(long couponId, bool isActive, string actorUsername, PosRole actorRole)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE coupons SET is_active = @act WHERE id = @id;";
            cmd.Parameters.AddWithValue("@act", isActive ? 1 : 0);
            cmd.Parameters.AddWithValue("@id", couponId);
            if (cmd.ExecuteNonQuery() == 0)
                throw new InvalidOperationException("Cupón no encontrado.");

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "COUPON_TOGGLE", "Coupon", couponId.ToString(), $"activo={isActive}");
            tx.Commit();
        }
    }

    public List<SunatQueueEntryView> ListSunatQueue(int limit = 100)
    {
        limit = Math.Clamp(limit, 1, 500);
        var list = new List<SunatQueueEntryView>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT sq.id, sq.sale_id, sq.document_number, s.doc_type, s.customer_name, s.total_cents,
                   sq.hash_sha256, sq.qr_payload, sq.xml_payload, sq.status, sq.last_error, sq.attempts, sq.updated_at_ms
            FROM sunat_queue sq
            INNER JOIN sales s ON s.id = sq.sale_id
            ORDER BY sq.id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SunatQueueEntryView(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4),
                r.GetInt64(5),
                r.GetString(6),
                r.GetString(7),
                r.GetString(8),
                r.GetString(9),
                r.IsDBNull(10) ? null : r.GetString(10),
                r.GetInt32(11),
                r.GetInt64(12)
            ));
        }
        return list;
    }

    public void UpdateSunatQueueStatus(long saleId, string status, string? lastError, string actorUsername, PosRole actorRole)
    {
        string cleanStatus = TextSanitizer.SanitizeSingleLine(status, 32).ToUpperInvariant();
        if (cleanStatus is not ("PENDING_OFFLINE" or "SENT_ACCEPTED" or "SENT_ERROR" or "EXPORTED_XML"))
            throw new ArgumentException("Estado SUNAT inválido.");

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE sunat_queue
                    SET status = @st, last_error = @err, attempts = attempts + 1, updated_at_ms = @now
                    WHERE sale_id = @sid;
                    UPDATE sales SET sunat_status = @st WHERE id = @sid;
                    """;
                cmd.Parameters.AddWithValue("@st", cleanStatus);
                cmd.Parameters.AddWithValue("@err", (object?)TextSanitizer.SanitizeSingleLine(lastError ?? "", 240) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@now", nowMs);
                cmd.Parameters.AddWithValue("@sid", saleId);
                cmd.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "SUNAT_STATUS_UPDATE", "SunatQueue", saleId.ToString(), $"Estado -> {cleanStatus}");
            tx.Commit();
        }
    }

    public List<CashShiftSummary> ListCashShifts(int limit = 50)
    {
        limit = Math.Clamp(limit, 1, 200);
        var list = new List<CashShiftSummary>();
        using var conn = OpenConnection();
        var ids = new List<long>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id FROM cash_shifts ORDER BY id DESC LIMIT @lim;";
            cmd.Parameters.AddWithValue("@lim", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }
        foreach (long id in ids)
        {
            var summary = BuildCashShiftSummary(conn, id);
            if (summary != null) list.Add(summary);
        }
        return list;
    }

    public SalesReportSummary GetSalesReport(long fromMs, long toMs, bool includeProfitAndCosts)
    {
        if (toMs < fromMs) (fromMs, toMs) = (toMs, fromMs);
        using var conn = OpenConnection();

        int validCount = 0;
        int voidedCount = 0;
        long grossCents = 0;
        long discountCents = 0;
        long igvCents = 0;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT
                    SUM(CASE WHEN is_voided = 0 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN is_voided = 1 THEN 1 ELSE 0 END),
                    COALESCE(SUM(CASE WHEN is_voided = 0 THEN total_cents ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN is_voided = 0 THEN discount_cents ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN is_voided = 0 THEN tax_igv_cents ELSE 0 END), 0)
                FROM sales
                WHERE created_at_ms BETWEEN @from AND @to;
                """;
            cmd.Parameters.AddWithValue("@from", fromMs);
            cmd.Parameters.AddWithValue("@to", toMs);
            using var r = cmd.ExecuteReader();
            if (r.Read())
            {
                validCount = r.IsDBNull(0) ? 0 : r.GetInt32(0);
                voidedCount = r.IsDBNull(1) ? 0 : r.GetInt32(1);
                grossCents = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                discountCents = r.IsDBNull(3) ? 0 : r.GetInt64(3);
                igvCents = r.IsDBNull(4) ? 0 : r.GetInt64(4);
            }
        }

        long? estimatedCost = null;
        long? estimatedProfit = null;
        if (includeProfitAndCosts)
        {
            using var costCmd = conn.CreateCommand();
            costCmd.CommandText = """
                SELECT COALESCE(SUM(si.estimated_cost_cents), 0)
                FROM sale_items si
                INNER JOIN sales s ON s.id = si.sale_id
                WHERE s.is_voided = 0 AND s.created_at_ms BETWEEN @from AND @to;
                """;
            costCmd.Parameters.AddWithValue("@from", fromMs);
            costCmd.Parameters.AddWithValue("@to", toMs);
            long costVal = Convert.ToInt64(costCmd.ExecuteScalar() ?? 0L);
            estimatedCost = costVal;
            estimatedProfit = grossCents - costVal;
        }

        var byMethod = new List<MethodBreakdownRow>();
        using (var mCmd = conn.CreateCommand())
        {
            mCmd.CommandText = """
                SELECT sp.method, sp.currency, COALESCE(SUM(sp.applied_base_cents), 0), COALESCE(SUM(sp.tendered_cents), 0)
                FROM sale_payments sp
                INNER JOIN sales s ON s.id = sp.sale_id
                WHERE s.is_voided = 0 AND s.created_at_ms BETWEEN @from AND @to
                GROUP BY sp.method, sp.currency
                ORDER BY SUM(sp.applied_base_cents) DESC;
                """;
            mCmd.Parameters.AddWithValue("@from", fromMs);
            mCmd.Parameters.AddWithValue("@to", toMs);
            using var r = mCmd.ExecuteReader();
            while (r.Read())
            {
                byMethod.Add(new MethodBreakdownRow(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)));
            }
        }

        var byType = new List<DocTypeBreakdownRow>();
        using (var tCmd = conn.CreateCommand())
        {
            tCmd.CommandText = """
                SELECT doc_type, COUNT(*), COALESCE(SUM(total_cents), 0)
                FROM sales
                WHERE is_voided = 0 AND created_at_ms BETWEEN @from AND @to
                GROUP BY doc_type
                ORDER BY SUM(total_cents) DESC;
                """;
            tCmd.Parameters.AddWithValue("@from", fromMs);
            tCmd.Parameters.AddWithValue("@to", toMs);
            using var r = tCmd.ExecuteReader();
            while (r.Read())
            {
                byType.Add(new DocTypeBreakdownRow(r.GetString(0), r.GetInt32(1), r.GetInt64(2)));
            }
        }

        var topProducts = new List<TopProductRow>();
        using (var pCmd = conn.CreateCommand())
        {
            pCmd.CommandText = """
                SELECT si.product_id, MAX(si.product_name), COALESCE(MAX(p.base_unit), 'Unit'),
                       COALESCE(SUM(si.deducted_base_units), 0),
                       COALESCE(SUM(si.line_subtotal_cents), 0),
                       COALESCE(SUM(si.estimated_cost_cents), 0)
                FROM sale_items si
                INNER JOIN sales s ON s.id = si.sale_id
                LEFT JOIN products p ON p.id = si.product_id
                WHERE s.is_voided = 0 AND s.created_at_ms BETWEEN @from AND @to
                GROUP BY si.product_id
                ORDER BY SUM(si.line_subtotal_cents) DESC
                LIMIT 20;
                """;
            pCmd.Parameters.AddWithValue("@from", fromMs);
            pCmd.Parameters.AddWithValue("@to", toMs);
            using var r = pCmd.ExecuteReader();
            while (r.Read())
            {
                Enum.TryParse<MeasurementUnit>(r.GetString(2), out var unit);
                long rev = r.GetInt64(4);
                long cost = r.GetInt64(5);
                topProducts.Add(new TopProductRow(
                    r.GetInt64(0),
                    r.GetString(1),
                    unit,
                    r.GetInt64(3),
                    rev,
                    includeProfitAndCosts ? rev - cost : null
                ));
            }
        }

        return new SalesReportSummary(
            fromMs, toMs, validCount, voidedCount,
            grossCents, discountCents, igvCents,
            estimatedCost, estimatedProfit,
            byMethod, byType, topProducts
        );
    }

    public string ExportSalesCsv(long fromMs, long toMs)
    {
        if (toMs < fromMs) (fromMs, toMs) = (toMs, fromMs);
        var sb = new StringBuilder();
        sb.AppendLine("ID,FechaISO,Comprobante,Tipo,Cliente,DocCliente,Cajero,Total,IGV,Descuento,Estado");

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_at_ms, document_number, doc_type, customer_name, customer_doc,
                   cashier_username, total_cents, tax_igv_cents, discount_cents, is_voided
            FROM sales
            WHERE created_at_ms BETWEEN @from AND @to
            ORDER BY id DESC;
            """;
        cmd.Parameters.AddWithValue("@from", fromMs);
        cmd.Parameters.AddWithValue("@to", toMs);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string dt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            string total = (r.GetInt64(7) / 100.0m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string igv = (r.GetInt64(8) / 100.0m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string disc = (r.GetInt64(9) / 100.0m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string state = r.GetInt32(10) == 1 ? "ANULADA" : "VALIDA";

            sb.Append(r.GetInt64(0)).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(dt)).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(r.GetString(2))).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(r.GetString(3))).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(r.GetString(4))).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(r.GetString(5))).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(r.GetString(6))).Append(',')
              .Append(total).Append(',')
              .Append(igv).Append(',')
              .Append(disc).Append(',')
              .Append(TextSanitizer.EscapeCsvCell(state))
              .AppendLine();
        }
        return sb.ToString();
    }

    private sealed record EncryptedBackupPayload(
        string Format,
        long CreatedAtMs,
        string SqliteBase64,
        List<BackupMediaEntry> MediaFiles
    );

    private sealed record BackupMediaEntry(string FileName, string Base64Data);

    public byte[] ExportEncryptedBackup(string backupPassword, string actorUsername, PosRole actorRole)
    {
        if (string.IsNullOrWhiteSpace(backupPassword) || backupPassword.Length < 6)
            throw new ArgumentException("La contraseña del respaldo debe tener al menos 6 caracteres.");

        string tempSnap = Path.Combine(Path.GetTempPath(), $"lexpos_snap_{Guid.NewGuid():N}.db");
        try
        {
            byte[] sqliteBytes;
            lock (_writeGate)
            {
                using var srcConn = OpenConnection();
                using (var destConn = new SqliteConnection($"Data Source={tempSnap};Mode=ReadWriteCreate"))
                {
                    destConn.Open();
                    srcConn.BackupDatabase(destConn);
                }
                using var tx = BeginWriteTx(srcConn);
                AppendAuditInternal(srcConn, tx, actorUsername, actorRole, "BACKUP_EXPORT", "Database", "lexpos.db", "Respaldo cifrado AES-GCM generado");
                tx.Commit();
            }
            SqliteConnection.ClearAllPools();
            sqliteBytes = File.ReadAllBytes(tempSnap);

            var media = new List<BackupMediaEntry>();
            if (Directory.Exists(MediaDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(MediaDirectory, "*.png"))
                {
                    string name = Path.GetFileName(file);
                    media.Add(new BackupMediaEntry(name, Convert.ToBase64String(File.ReadAllBytes(file))));
                }
            }

            var payload = new EncryptedBackupPayload(
                "LEXPOS_BACKUP_V1",
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Convert.ToBase64String(sqliteBytes),
                media
            );
            byte[] plainJson = JsonSerializer.SerializeToUtf8Bytes(payload);

            // Envelope: Magic(8) + Salt(16) + Nonce(12) + Tag(16) + Ciphertext
            byte[] magic = "LXPOSBK1"u8.ToArray();
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(backupPassword, salt, 100_000, HashAlgorithmName.SHA256, 32);
            byte[] cipher = new byte[plainJson.Length];
            byte[] tag = new byte[16];

            using (var aes = new AesGcm(key, 16))
            {
                aes.Encrypt(nonce, plainJson, cipher, tag, magic);
            }

            byte[] output = new byte[magic.Length + salt.Length + nonce.Length + tag.Length + cipher.Length];
            int pos = 0;
            Buffer.BlockCopy(magic, 0, output, pos, magic.Length); pos += magic.Length;
            Buffer.BlockCopy(salt, 0, output, pos, salt.Length); pos += salt.Length;
            Buffer.BlockCopy(nonce, 0, output, pos, nonce.Length); pos += nonce.Length;
            Buffer.BlockCopy(tag, 0, output, pos, tag.Length); pos += tag.Length;
            Buffer.BlockCopy(cipher, 0, output, pos, cipher.Length);
            return output;
        }
        finally
        {
            if (File.Exists(tempSnap))
            {
                try { File.Delete(tempSnap); } catch { }
            }
        }
    }

    public void RestoreEncryptedBackup(byte[] encryptedBytes, string backupPassword, string actorUsername, PosRole actorRole)
    {
        if (encryptedBytes == null || encryptedBytes.Length < 60)
            throw new InvalidOperationException("Archivo de respaldo inválido o corrupto.");
        if (string.IsNullOrEmpty(backupPassword))
            throw new ArgumentException("Ingresa la contraseña del respaldo.");

        byte[] expectedMagic = "LXPOSBK1"u8.ToArray();
        if (!encryptedBytes.AsSpan(0, 8).SequenceEqual(expectedMagic))
            throw new InvalidOperationException("El archivo no es un respaldo válido de Lex POS.");

        byte[] salt = encryptedBytes.AsSpan(8, 16).ToArray();
        byte[] nonce = encryptedBytes.AsSpan(24, 12).ToArray();
        byte[] tag = encryptedBytes.AsSpan(36, 16).ToArray();
        byte[] cipher = encryptedBytes.AsSpan(52).ToArray();

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(backupPassword, salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] plainJson = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plainJson, expectedMagic);
        }
        catch (CryptographicException)
        {
            throw new UnauthorizedAccessException("Contraseña incorrecta o respaldo manipulado.");
        }

        var payload = JsonSerializer.Deserialize<EncryptedBackupPayload>(plainJson)
            ?? throw new InvalidOperationException("No se pudo leer el contenido del respaldo.");
        if (payload.Format != "LEXPOS_BACKUP_V1")
            throw new InvalidOperationException("Versión de respaldo no compatible.");

        byte[] dbBytes = Convert.FromBase64String(payload.SqliteBase64);
        if (dbBytes.Length < 100 || !dbBytes.AsSpan(0, 15).SequenceEqual("SQLite format 3"u8))
            throw new InvalidOperationException("La base de datos dentro del respaldo está dañada.");

        string tempVerify = Path.Combine(Path.GetTempPath(), $"lexpos_verify_{Guid.NewGuid():N}.db");
        try
        {
            File.WriteAllBytes(tempVerify, dbBytes);
            using (var vConn = new SqliteConnection($"Data Source={tempVerify};Mode=ReadOnly"))
            {
                vConn.Open();
                using var check = vConn.CreateCommand();
                check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='store_config';";
                if (Convert.ToInt64(check.ExecuteScalar() ?? 0L) != 1)
                    throw new InvalidOperationException("El archivo no contiene tablas válidas de Lex POS.");
            }
            SqliteConnection.ClearAllPools();

            lock (_writeGate)
            {
                SqliteConnection.ClearAllPools();
                foreach (string suffix in new[] { "-wal", "-shm" })
                {
                    string walPath = DbFilePath + suffix;
                    if (File.Exists(walPath)) File.Delete(walPath);
                }
                File.Copy(tempVerify, DbFilePath, overwrite: true);

                if (payload.MediaFiles != null)
                {
                    Directory.CreateDirectory(MediaDirectory);
                    foreach (var m in payload.MediaFiles)
                    {
                        string safeName = Path.GetFileName(m.FileName);
                        if (string.IsNullOrWhiteSpace(safeName) || !safeName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            continue;
                        byte[] imgBytes = Convert.FromBase64String(m.Base64Data);
                        var cleanRes = ImageUploadValidator.SaveValidatedImageAsCleanPng(safeName, imgBytes, MediaDirectory);
                        if (!cleanRes.Success || string.IsNullOrWhiteSpace(cleanRes.RelativePath))
                            continue;
                        string written = Path.Combine(MediaDirectory, Path.GetFileName(cleanRes.RelativePath));
                        string desired = Path.Combine(MediaDirectory, safeName);
                        if (!string.Equals(written, desired, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Move(written, desired, overwrite: true);
                        }
                    }
                }

                InitializeSchema();
                using var conn = OpenConnection();
                using var tx = BeginWriteTx(conn);
                AppendAuditInternal(conn, tx, actorUsername, actorRole, "BACKUP_RESTORE", "Database", "lexpos.db", "Respaldo restaurado exitosamente");
                tx.Commit();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(tempVerify))
            {
                try { File.Delete(tempVerify); } catch { }
            }
        }
    }

    public bool HasPreImportAutoSnapshot()
        => File.Exists(Path.Combine(DataDirectory, "pre_import_snapshot.lexbak")) &&
           File.Exists(Path.Combine(DataDirectory, "pre_import_snapshot.key"));

    public void SavePreImportAutoSnapshot(string actorUsername, PosRole actorRole)
    {
        string pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        byte[] encrypted = ExportEncryptedBackup(pass, actorUsername, actorRole);
        string snapPath = Path.Combine(DataDirectory, "pre_import_snapshot.lexbak");
        string keyPath = Path.Combine(DataDirectory, "pre_import_snapshot.key");
        File.WriteAllBytes(snapPath, encrypted);
        File.WriteAllText(keyPath, CryptoHelper.ProtectDpapiSecret(pass), Encoding.UTF8);
    }

    public void RestorePreImportAutoSnapshot(string actorUsername, PosRole actorRole)
    {
        string snapPath = Path.Combine(DataDirectory, "pre_import_snapshot.lexbak");
        string keyPath = Path.Combine(DataDirectory, "pre_import_snapshot.key");
        if (!File.Exists(snapPath) || !File.Exists(keyPath))
            throw new InvalidOperationException("No existe ningún punto de restauración de importación reciente.");

        string pass = CryptoHelper.UnprotectDpapiSecret(File.ReadAllText(keyPath, Encoding.UTF8));
        if (string.IsNullOrEmpty(pass))
            throw new UnauthorizedAccessException("No se pudo desbloquear la clave local del snapshot (DPAPI).");

        byte[] bytes = File.ReadAllBytes(snapPath);
        RestoreEncryptedBackup(bytes, pass, actorUsername, actorRole);
    }
}
