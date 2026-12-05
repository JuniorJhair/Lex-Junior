using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Text.Json;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using Microsoft.Data.Sqlite;

namespace LexPOS.Core.Data;

public sealed partial class PosDatabase
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _connectionString;
    private readonly object _writeGate = new();

    public string DataDirectory { get; }
    public string DbFilePath { get; }
    public string MediaDirectory { get; }

    public PosDatabase(string? customDataDirectory = null)
    {
        DataDirectory = !string.IsNullOrWhiteSpace(customDataDirectory)
            ? customDataDirectory
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LexJuniorPOS");

        Directory.CreateDirectory(DataDirectory);
        MediaDirectory = Path.Combine(DataDirectory, "media");
        Directory.CreateDirectory(MediaDirectory);
        DbFilePath = Path.Combine(DataDirectory, "lexpos.db");

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private static SqliteTransaction BeginWriteTx(SqliteConnection conn)
        => conn.BeginTransaction(IsolationLevel.Serializable);

    private void InitializeSchema()
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS store_config (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    settings_json TEXT NOT NULL,
                    master_pin_hash TEXT NOT NULL DEFAULT '',
                    master_pin_salt TEXT NOT NULL DEFAULT '',
                    master_pin_fails INTEGER NOT NULL DEFAULT 0,
                    master_pin_locked_until_ms INTEGER NOT NULL DEFAULT 0,
                    next_nota_num INTEGER NOT NULL DEFAULT 1,
                    next_proforma_num INTEGER NOT NULL DEFAULT 1,
                    next_comanda_num INTEGER NOT NULL DEFAULT 1
                );

                CREATE TABLE IF NOT EXISTS users (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    username TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    display_name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    password_hash TEXT NOT NULL,
                    password_salt TEXT NOT NULL,
                    is_active INTEGER NOT NULL DEFAULT 1,
                    must_change_password INTEGER NOT NULL DEFAULT 0,
                    failed_attempts INTEGER NOT NULL DEFAULT 0,
                    locked_until_ms INTEGER NOT NULL DEFAULT 0,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS products (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    sku TEXT NOT NULL,
                    name TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'General',
                    base_unit TEXT NOT NULL DEFAULT 'Unit',
                    stock_base_units INTEGER NOT NULL DEFAULT 0,
                    min_stock_base_units INTEGER NOT NULL DEFAULT 0,
                    avg_cost_micros INTEGER NOT NULL DEFAULT 0,
                    bulk_price_cents INTEGER NOT NULL DEFAULT 0,
                    allow_bulk_weight INTEGER NOT NULL DEFAULT 0,
                    allow_money_amount INTEGER NOT NULL DEFAULT 0,
                    is_tax_exempt INTEGER NOT NULL DEFAULT 0,
                    is_active INTEGER NOT NULL DEFAULT 1,
                    image_rel_path TEXT,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_products_name ON products(name);
                CREATE INDEX IF NOT EXISTS idx_products_sku ON products(sku);

                CREATE TABLE IF NOT EXISTS product_presentations (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    product_id INTEGER NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    units_per_presentation INTEGER NOT NULL,
                    price_cents INTEGER NOT NULL,
                    barcode TEXT,
                    is_default INTEGER NOT NULL DEFAULT 0,
                    allow_fractional INTEGER NOT NULL DEFAULT 0
                );

                CREATE INDEX IF NOT EXISTS idx_pres_product ON product_presentations(product_id);
                CREATE INDEX IF NOT EXISTS idx_pres_barcode ON product_presentations(barcode);

                CREATE TABLE IF NOT EXISTS product_batches (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    product_id INTEGER NOT NULL REFERENCES products(id) ON DELETE CASCADE,
                    batch_code TEXT NOT NULL,
                    qty_base_units INTEGER NOT NULL DEFAULT 0,
                    expiry_iso TEXT,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS purchases (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    supplier_name TEXT NOT NULL,
                    supplier_doc TEXT NOT NULL DEFAULT '',
                    invoice_ref TEXT NOT NULL DEFAULT '',
                    total_cost_cents INTEGER NOT NULL,
                    actor_username TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS purchase_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    purchase_id INTEGER NOT NULL REFERENCES purchases(id) ON DELETE CASCADE,
                    product_id INTEGER NOT NULL REFERENCES products(id),
                    qty_base_units INTEGER NOT NULL,
                    total_line_cost_cents INTEGER NOT NULL,
                    batch_code TEXT,
                    expiry_iso TEXT
                );

                CREATE TABLE IF NOT EXISTS kardex_movements (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    product_id INTEGER NOT NULL REFERENCES products(id),
                    movement_type TEXT NOT NULL,
                    delta_base_units INTEGER NOT NULL,
                    balance_after_base_units INTEGER NOT NULL,
                    unit_cost_micros INTEGER NOT NULL DEFAULT 0,
                    reference TEXT NOT NULL,
                    actor_username TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS cash_shifts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    cashier_username TEXT NOT NULL,
                    cashier_display TEXT NOT NULL,
                    is_open INTEGER NOT NULL DEFAULT 1,
                    opening_pen_cents INTEGER NOT NULL DEFAULT 0,
                    opening_usd_cents INTEGER NOT NULL DEFAULT 0,
                    manual_in_pen_cents INTEGER NOT NULL DEFAULT 0,
                    manual_out_pen_cents INTEGER NOT NULL DEFAULT 0,
                    closing_counted_pen_cents INTEGER,
                    closing_counted_usd_cents INTEGER,
                    opened_at_ms INTEGER NOT NULL,
                    closed_at_ms INTEGER
                );

                CREATE TABLE IF NOT EXISTS cash_movements (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    shift_id INTEGER NOT NULL REFERENCES cash_shifts(id),
                    direction TEXT NOT NULL,
                    currency TEXT NOT NULL DEFAULT 'PEN',
                    amount_cents INTEGER NOT NULL,
                    reason TEXT NOT NULL,
                    actor_username TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS customers_credit (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    document TEXT NOT NULL DEFAULT '',
                    phone TEXT NOT NULL DEFAULT '',
                    balance_cents INTEGER NOT NULL DEFAULT 0,
                    updated_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS credit_ledger (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    customer_id INTEGER NOT NULL REFERENCES customers_credit(id) ON DELETE CASCADE,
                    entry_type TEXT NOT NULL,
                    delta_cents INTEGER NOT NULL,
                    balance_after_cents INTEGER NOT NULL,
                    note TEXT NOT NULL DEFAULT '',
                    actor_username TEXT NOT NULL,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS coupons (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    code TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    description TEXT NOT NULL DEFAULT '',
                    percent_bps INTEGER NOT NULL DEFAULT 0,
                    fixed_cents INTEGER NOT NULL DEFAULT 0,
                    max_uses INTEGER NOT NULL DEFAULT 1,
                    used_count INTEGER NOT NULL DEFAULT 0,
                    is_active INTEGER NOT NULL DEFAULT 1,
                    expires_at_ms INTEGER
                );

                CREATE TABLE IF NOT EXISTS coupon_redemptions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    coupon_id INTEGER NOT NULL REFERENCES coupons(id),
                    idempotency_key TEXT NOT NULL UNIQUE,
                    sale_id INTEGER,
                    redeemed_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sales (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    idempotency_key TEXT NOT NULL UNIQUE,
                    doc_type TEXT NOT NULL,
                    document_number TEXT NOT NULL,
                    shift_id INTEGER NOT NULL REFERENCES cash_shifts(id),
                    subtotal_cents INTEGER NOT NULL,
                    discount_cents INTEGER NOT NULL,
                    tax_igv_cents INTEGER NOT NULL,
                    total_cents INTEGER NOT NULL,
                    change_base_cents INTEGER NOT NULL,
                    balance_credit_cents INTEGER NOT NULL,
                    customer_name TEXT NOT NULL DEFAULT 'Público General',
                    customer_doc TEXT NOT NULL DEFAULT '',
                    customer_credit_id INTEGER,
                    cashier_username TEXT NOT NULL,
                    cashier_display TEXT NOT NULL,
                    is_voided INTEGER NOT NULL DEFAULT 0,
                    void_reason TEXT,
                    sunat_hash TEXT,
                    sunat_qr TEXT,
                    sunat_status TEXT,
                    created_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sale_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    sale_id INTEGER NOT NULL REFERENCES sales(id) ON DELETE CASCADE,
                    product_id INTEGER NOT NULL,
                    product_name TEXT NOT NULL,
                    presentation_id INTEGER,
                    presentation_label TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    units_per_presentation INTEGER NOT NULL,
                    requested_count INTEGER NOT NULL,
                    deducted_base_units INTEGER NOT NULL,
                    unit_price_cents INTEGER NOT NULL,
                    line_subtotal_cents INTEGER NOT NULL,
                    estimated_cost_cents INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sale_payments (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    sale_id INTEGER NOT NULL REFERENCES sales(id) ON DELETE CASCADE,
                    method TEXT NOT NULL,
                    currency TEXT NOT NULL,
                    tendered_cents INTEGER NOT NULL,
                    exchange_rate_micros INTEGER NOT NULL,
                    equivalent_base_cents INTEGER NOT NULL,
                    applied_base_cents INTEGER NOT NULL,
                    change_base_cents INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS exchange_rates (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    base_currency TEXT NOT NULL DEFAULT 'PEN',
                    quote_currency TEXT NOT NULL DEFAULT 'USD',
                    buy_micros INTEGER NOT NULL,
                    sell_micros INTEGER NOT NULL,
                    source_label TEXT NOT NULL,
                    updated_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sunat_config (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    mode TEXT NOT NULL DEFAULT 'Disabled',
                    environment TEXT NOT NULL DEFAULT 'Beta',
                    ruc TEXT NOT NULL DEFAULT '',
                    legal_name TEXT NOT NULL DEFAULT '',
                    trade_name TEXT NOT NULL DEFAULT '',
                    ubigeo TEXT NOT NULL DEFAULT '',
                    address TEXT NOT NULL DEFAULT '',
                    boleta_series TEXT NOT NULL DEFAULT 'B001',
                    next_boleta_correlative INTEGER NOT NULL DEFAULT 1,
                    factura_series TEXT NOT NULL DEFAULT 'F001',
                    next_factura_correlative INTEGER NOT NULL DEFAULT 1,
                    sol_user TEXT NOT NULL DEFAULT '',
                    sol_password_enc TEXT NOT NULL DEFAULT '',
                    pfx_path TEXT,
                    pfx_password_enc TEXT NOT NULL DEFAULT '',
                    external_api_url TEXT,
                    external_api_token_enc TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS sunat_queue (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    sale_id INTEGER NOT NULL UNIQUE REFERENCES sales(id),
                    document_number TEXT NOT NULL,
                    xml_payload TEXT NOT NULL,
                    qr_payload TEXT NOT NULL,
                    hash_sha256 TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'PENDING_OFFLINE',
                    last_error TEXT,
                    attempts INTEGER NOT NULL DEFAULT 0,
                    updated_at_ms INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS audit_log (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts_ms INTEGER NOT NULL,
                    actor_username TEXT NOT NULL,
                    actor_role TEXT NOT NULL,
                    action TEXT NOT NULL,
                    resource_type TEXT NOT NULL,
                    resource_id TEXT NOT NULL,
                    details TEXT NOT NULL,
                    chain_hash TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS lexalerts_links (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    is_paired INTEGER NOT NULL DEFAULT 0,
                    host_ip TEXT NOT NULL DEFAULT '',
                    host_port INTEGER NOT NULL DEFAULT 48720,
                    device_id TEXT NOT NULL DEFAULT '',
                    shared_secret_enc TEXT NOT NULL DEFAULT '',
                    principal_alias TEXT NOT NULL DEFAULT 'Principal',
                    speak_on_pc INTEGER NOT NULL DEFAULT 1,
                    auto_match_checkout INTEGER NOT NULL DEFAULT 1,
                    last_sync_ms INTEGER NOT NULL DEFAULT 0,
                    updated_at_ms INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS incoming_wallet_alerts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    fingerprint TEXT NOT NULL UNIQUE,
                    wallet_id TEXT NOT NULL,
                    wallet_label TEXT NOT NULL,
                    amount_cents INTEGER NOT NULL,
                    sender_name TEXT NOT NULL,
                    security_code TEXT NOT NULL DEFAULT '',
                    device_alias TEXT NOT NULL DEFAULT 'Principal',
                    received_at_ms INTEGER NOT NULL,
                    status TEXT NOT NULL DEFAULT 'Unassigned',
                    linked_sale_id INTEGER,
                    linked_fiado_customer_id INTEGER,
                    note TEXT NOT NULL DEFAULT ''
                );

                CREATE INDEX IF NOT EXISTS idx_alerts_status_ts ON incoming_wallet_alerts(status, received_at_ms DESC);
                """;
            cmd.ExecuteNonQuery();

            EnsureColumnExists(conn, "sale_payments", "verified_source", "TEXT NOT NULL DEFAULT ''");
            EnsureColumnExists(conn, "sale_payments", "verification_ref", "TEXT NOT NULL DEFAULT ''");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_name", "TEXT NOT NULL DEFAULT 'auto'");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_rate", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_volume", "INTEGER NOT NULL DEFAULT 100");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_chime", "INTEGER NOT NULL DEFAULT 1");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_style", "TEXT NOT NULL DEFAULT 'Balanced'");
            EnsureColumnExists(conn, "lexalerts_links", "pc_voice_code", "INTEGER NOT NULL DEFAULT 1");

            EnsureDefaultRows(conn);
        }
    }

    private static void EnsureColumnExists(SqliteConnection conn, string table, string colName, string colDef)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table});";
        using var r = check.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), colName, StringComparison.OrdinalIgnoreCase))
                return;
        }
        r.Close();
        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {colName} {colDef};";
        alter.ExecuteNonQuery();
    }

    private static void EnsureDefaultRows(SqliteConnection conn)
    {
        using var check = conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM store_config;";
        long count = Convert.ToInt64(check.ExecuteScalar());
        if (count == 0)
        {
            var initial = new StoreSettings();
            string json = JsonSerializer.Serialize(initial, JsonOpts);
            using var ins = conn.CreateCommand();
            ins.CommandText = "INSERT INTO store_config(id, settings_json) VALUES(1, @json);";
            ins.Parameters.AddWithValue("@json", json);
            ins.ExecuteNonQuery();
        }

        using var sunatCheck = conn.CreateCommand();
        sunatCheck.CommandText = "SELECT COUNT(*) FROM sunat_config;";
        if (Convert.ToInt64(sunatCheck.ExecuteScalar()) == 0)
        {
            using var insSunat = conn.CreateCommand();
            insSunat.CommandText = "INSERT INTO sunat_config(id) VALUES(1);";
            insSunat.ExecuteNonQuery();
        }

        using var rateCheck = conn.CreateCommand();
        rateCheck.CommandText = "SELECT COUNT(*) FROM exchange_rates;";
        if (Convert.ToInt64(rateCheck.ExecuteScalar()) == 0)
        {
            using var insRate = conn.CreateCommand();
            insRate.CommandText = """
                INSERT INTO exchange_rates(id, base_currency, quote_currency, buy_micros, sell_micros, source_label, updated_at_ms)
                VALUES(1, 'PEN', 'USD', 3740000, 3760000, 'Referencia Inicial', @now);
                """;
            insRate.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            insRate.ExecuteNonQuery();
        }
    }

    public StoreSettings GetStoreSettings()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT settings_json, master_pin_hash FROM store_config WHERE id = 1;";
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return new StoreSettings();

        string json = reader.GetString(0);
        string pinHash = reader.GetString(1);
        var parsed = JsonSerializer.Deserialize<StoreSettings>(json, JsonOpts) ?? new StoreSettings();
        return parsed with { HasMasterPin = !string.IsNullOrWhiteSpace(pinHash) };
    }

    public StoreSettings SaveStoreSettings(StoreSettings settings, string? newMasterPin = null, bool clearMasterPin = false)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            string currentHash = string.Empty;
            string currentSalt = string.Empty;
            using (var getPin = conn.CreateCommand())
            {
                getPin.Transaction = tx;
                getPin.CommandText = "SELECT master_pin_hash, master_pin_salt FROM store_config WHERE id = 1;";
                using var r = getPin.ExecuteReader();
                if (r.Read())
                {
                    currentHash = r.GetString(0);
                    currentSalt = r.GetString(1);
                }
            }

            if (clearMasterPin)
            {
                currentHash = string.Empty;
                currentSalt = string.Empty;
            }
            else if (!string.IsNullOrWhiteSpace(newMasterPin))
            {
                (currentHash, currentSalt) = CryptoHelper.HashSecret(newMasterPin.Trim());
            }

            var clean = settings with
            {
                BusinessName = TextSanitizer.SanitizeSingleLine(settings.BusinessName, 120),
                TradeName = TextSanitizer.SanitizeSingleLine(settings.TradeName, 120),
                RucOrDni = TextSanitizer.SanitizeSingleLine(settings.RucOrDni, 20),
                Address = TextSanitizer.SanitizeSingleLine(settings.Address, 180),
                Phone = TextSanitizer.SanitizeSingleLine(settings.Phone, 40),
                FooterNote = TextSanitizer.SanitizeSingleLine(settings.FooterNote, 180),
                DefaultPrinterName = TextSanitizer.SanitizeSingleLine(settings.DefaultPrinterName, 120),
                ManualUsdRateMicros = Math.Clamp(settings.ManualUsdRateMicros, 1_000_000L, 15_000_000L),
                IgvPercent = Math.Clamp(settings.IgvPercent, 0, 25),
                HasMasterPin = !string.IsNullOrWhiteSpace(currentHash)
            };

            string json = JsonSerializer.Serialize(clean, JsonOpts);
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE store_config
                    SET settings_json = @json,
                        master_pin_hash = @hash,
                        master_pin_salt = @salt
                    WHERE id = 1;
                    """;
                upd.Parameters.AddWithValue("@json", json);
                upd.Parameters.AddWithValue("@hash", currentHash);
                upd.Parameters.AddWithValue("@salt", currentSalt);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
            return clean;
        }
    }

    public bool VerifyMasterPinWithThrottle(string? attempt, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(attempt))
        {
            error = "Ingresa el PIN maestro.";
            return false;
        }

        lock (_writeGate)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            string hash = string.Empty;
            string salt = string.Empty;
            int fails = 0;
            long lockedUntil = 0;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT master_pin_hash, master_pin_salt, master_pin_fails, master_pin_locked_until_ms FROM store_config WHERE id = 1;";
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    hash = r.GetString(0);
                    salt = r.GetString(1);
                    fails = r.GetInt32(2);
                    lockedUntil = r.GetInt64(3);
                }
            }

            if (string.IsNullOrWhiteSpace(hash))
            {
                error = "No hay un PIN maestro configurado.";
                return false;
            }

            if (lockedUntil > nowMs)
            {
                long waitSec = Math.Max(1L, (lockedUntil - nowMs + 999L) / 1000L);
                error = $"Demasiados intentos. Espera {waitSec}s.";
                return false;
            }

            if (CryptoHelper.VerifySecret(attempt.Trim(), hash, salt))
            {
                using var reset = conn.CreateCommand();
                reset.Transaction = tx;
                reset.CommandText = "UPDATE store_config SET master_pin_fails = 0, master_pin_locked_until_ms = 0 WHERE id = 1;";
                reset.ExecuteNonQuery();
                tx.Commit();
                return true;
            }

            int nextFails = fails + 1;
            long nextLock = 0;
            if (nextFails % 5 == 0)
            {
                int stage = Math.Clamp(nextFails / 5, 1, 4);
                long lockMs = stage switch { 1 => 30_000L, 2 => 60_000L, _ => 300_000L };
                nextLock = nowMs + lockMs;
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE store_config SET master_pin_fails = @f, master_pin_locked_until_ms = @l WHERE id = 1;";
                upd.Parameters.AddWithValue("@f", nextFails);
                upd.Parameters.AddWithValue("@l", nextLock);
                upd.ExecuteNonQuery();
            }
            tx.Commit();

            error = nextLock > nowMs
                ? "Demasiados intentos fallidos. Acceso bloqueado temporalmente."
                : $"PIN maestro incorrecto ({5 - (nextFails % 5)} intentos restantes antes de bloqueo).";
            return false;
        }
    }

    private void AppendAuditInternal(
        SqliteConnection conn,
        SqliteTransaction tx,
        string actorUsername,
        PosRole actorRole,
        string action,
        string resourceType,
        string resourceId,
        string details)
    {
        long tsMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string prevHash = "0";
        using (var lastCmd = conn.CreateCommand())
        {
            lastCmd.Transaction = tx;
            lastCmd.CommandText = "SELECT chain_hash FROM audit_log ORDER BY id DESC LIMIT 1;";
            var obj = lastCmd.ExecuteScalar();
            if (obj is string s && !string.IsNullOrWhiteSpace(s))
                prevHash = s;
        }

        string safeActor = TextSanitizer.SanitizeSingleLine(actorUsername, 64);
        string safeDetails = TextSanitizer.SanitizeSingleLine(details, 300);
        string hash = CryptoHelper.ComputeAuditChainHash(prevHash, tsMs, safeActor, action, resourceType, resourceId, safeDetails);

        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO audit_log(ts_ms, actor_username, actor_role, action, resource_type, resource_id, details, chain_hash)
            VALUES(@ts, @actor, @role, @act, @rtype, @rid, @det, @hash);
            """;
        ins.Parameters.AddWithValue("@ts", tsMs);
        ins.Parameters.AddWithValue("@actor", safeActor);
        ins.Parameters.AddWithValue("@role", actorRole.ToString());
        ins.Parameters.AddWithValue("@act", action);
        ins.Parameters.AddWithValue("@rtype", resourceType);
        ins.Parameters.AddWithValue("@rid", resourceId);
        ins.Parameters.AddWithValue("@det", safeDetails);
        ins.Parameters.AddWithValue("@hash", hash);
        ins.ExecuteNonQuery();
    }

    public IReadOnlyList<AuditEntry> GetAuditLogs(int limit = 150)
    {
        var list = new List<AuditEntry>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, ts_ms, actor_username, actor_role, action, resource_type, resource_id, details, chain_hash
            FROM audit_log
            ORDER BY id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 500));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            Enum.TryParse<PosRole>(r.GetString(3), out var role);
            list.Add(new AuditEntry(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetString(2),
                role,
                r.GetString(4),
                r.GetString(5),
                r.GetString(6),
                r.GetString(7),
                r.GetString(8)));
        }
        return list;
    }

    public void SeedStarterCatalogForTemplate(BusinessTemplate template, string actorUsername)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cnt = conn.CreateCommand();
            cnt.CommandText = "SELECT COUNT(*) FROM products;";
            if (Convert.ToInt64(cnt.ExecuteScalar()) > 0)
                return;
        }

        if (template == BusinessTemplate.GroceryStore || template == BusinessTemplate.General)
        {
            UpsertProduct(
                productId: null,
                sku: "GRN-001",
                name: "Azúcar Rubia a Granel",
                category: "Abarrotes",
                baseUnit: MeasurementUnit.Gram,
                initialStockBaseUnits: 50_000L, // 50 kg
                minStockBaseUnits: 5_000L,
                averageCostPerBaseUnitMicros: 230_000L, // 230 cent/1000g * 1_000_000 = 230_000
                bulkPricePerDisplayUnitCents: 300L, // S/ 3.00 por Kg
                allowBulkWeight: true,
                allowSellByMoneyAmount: true,
                isTaxExempt: false,
                imageRelPath: null,
                presentations: new[]
                {
                    new ProductPresentation(0, 0, "1 Kilo", 1000L, 300L, "2000001001", true, false),
                    new ProductPresentation(0, 0, "Medio Kilo", 500L, 160L, "2000001002", false, false)
                },
                actorUsername: actorUsername,
                actorRole: PosRole.Admin);

            UpsertProduct(
                productId: null,
                sku: "BEB-001",
                name: "Gaseosa 500 ml",
                category: "Bebidas",
                baseUnit: MeasurementUnit.Unit,
                initialStockBaseUnits: 72L,
                minStockBaseUnits: 12L,
                averageCostPerBaseUnitMicros: 160_000_000L, // S/ 1.60 por unidad
                bulkPricePerDisplayUnitCents: 250L,
                allowBulkWeight: false,
                allowSellByMoneyAmount: false,
                isTaxExempt: false,
                imageRelPath: null,
                presentations: new[]
                {
                    new ProductPresentation(0, 0, "Unidad", 1L, 250L, "775000100001", true, false),
                    new ProductPresentation(0, 0, "Media Docena (6)", 6L, 1400L, "775000100006", false, false),
                    new ProductPresentation(0, 0, "Docena (12)", 12L, 2650L, "775000100012", false, false)
                },
                actorUsername: actorUsername,
                actorRole: PosRole.Admin);
        }
        else if (template == BusinessTemplate.Pharmacy)
        {
            UpsertProduct(
                productId: null,
                sku: "FAR-001",
                name: "Paracetamol 500 mg",
                category: "Analgésicos",
                baseUnit: MeasurementUnit.Unit,
                initialStockBaseUnits: 200L,
                minStockBaseUnits: 30L,
                averageCostPerBaseUnitMicros: 15_000_000L, // S/ 0.15 por pastilla
                bulkPricePerDisplayUnitCents: 50L,
                allowBulkWeight: false,
                allowSellByMoneyAmount: false,
                isTaxExempt: false,
                imageRelPath: null,
                presentations: new[]
                {
                    new ProductPresentation(0, 0, "Pastilla (1 u)", 1L, 50L, "775100100001", true, false),
                    new ProductPresentation(0, 0, "Blíster (10 u)", 10L, 400L, "775100100010", false, false),
                    new ProductPresentation(0, 0, "Caja (100 u)", 100L, 3200L, "775100100100", false, false)
                },
                actorUsername: actorUsername,
                actorRole: PosRole.Admin);
        }
    }
}
