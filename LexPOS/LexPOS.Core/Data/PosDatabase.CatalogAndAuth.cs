using System;
using System.Collections.Generic;
using System.Linq;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using Microsoft.Data.Sqlite;

namespace LexPOS.Core.Data;

public sealed partial class PosDatabase
{
    public int GetUsersCount()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public IReadOnlyList<PosUserSummary> ListUsers()
    {
        var list = new List<PosUserSummary>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, username, display_name, role, is_active, must_change_password, failed_attempts, locked_until_ms, created_at_ms
            FROM users
            ORDER BY id ASC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            Enum.TryParse<PosRole>(r.GetString(3), out var role);
            list.Add(new PosUserSummary(
                r.GetInt64(0),
                r.GetString(1),
                r.GetString(2),
                role,
                r.GetInt32(4) == 1,
                r.GetInt32(5) == 1,
                r.GetInt32(6),
                r.GetInt64(7),
                r.GetInt64(8)));
        }
        return list;
    }

    public PosUserSummary CreateUser(
        string username,
        string displayName,
        PosRole role,
        string password,
        string actorUsername,
        PosRole actorRole)
    {
        string cleanUser = TextSanitizer.SanitizeSingleLine(username, 40).ToLowerInvariant();
        if (cleanUser.Length < 3)
            throw new ArgumentException("El usuario debe tener al menos 3 caracteres.");
        if (string.IsNullOrWhiteSpace(password) || password.Length < 4)
            throw new ArgumentException("La contraseña/PIN debe tener al menos 4 caracteres.");

        string cleanDisplay = TextSanitizer.SanitizeSingleLine(displayName, 80);
        if (string.IsNullOrWhiteSpace(cleanDisplay)) cleanDisplay = cleanUser;

        var (hash, salt) = CryptoHelper.HashSecret(password);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO users(username, display_name, role, password_hash, password_salt, is_active, must_change_password, created_at_ms)
                VALUES(@u, @d, @r, @h, @s, 1, 0, @now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@u", cleanUser);
            cmd.Parameters.AddWithValue("@d", cleanDisplay);
            cmd.Parameters.AddWithValue("@r", role.ToString());
            cmd.Parameters.AddWithValue("@h", hash);
            cmd.Parameters.AddWithValue("@s", salt);
            cmd.Parameters.AddWithValue("@now", nowMs);
            long id = Convert.ToInt64(cmd.ExecuteScalar());

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "USER_CREATE", "User", id.ToString(), $"Usuario {cleanUser} ({role})");
            tx.Commit();

            return new PosUserSummary(id, cleanUser, cleanDisplay, role, true, false, 0, 0, nowMs);
        }
    }

    public void UpdateUserRoleAndStatus(long targetUserId, PosRole newRole, bool isActive, string? newPassword, string actorUsername, PosRole actorRole)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            string? targetName = null;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT username FROM users WHERE id = @id;";
                get.Parameters.AddWithValue("@id", targetUserId);
                targetName = get.ExecuteScalar() as string;
            }
            if (targetName == null)
                throw new InvalidOperationException("Usuario no encontrado.");

            if (string.Equals(targetName, actorUsername, StringComparison.OrdinalIgnoreCase) && !isActive)
                throw new InvalidOperationException("No puedes desactivar tu propio usuario activo.");

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                if (!string.IsNullOrWhiteSpace(newPassword))
                {
                    if (newPassword.Length < 4)
                        throw new ArgumentException("La nueva contraseña debe tener al menos 4 caracteres.");
                    var (h, s) = CryptoHelper.HashSecret(newPassword);
                    upd.CommandText = """
                        UPDATE users SET role = @r, is_active = @act, password_hash = @h, password_salt = @s, failed_attempts = 0, locked_until_ms = 0
                        WHERE id = @id;
                        """;
                    upd.Parameters.AddWithValue("@h", h);
                    upd.Parameters.AddWithValue("@s", s);
                }
                else
                {
                    upd.CommandText = "UPDATE users SET role = @r, is_active = @act WHERE id = @id;";
                }
                upd.Parameters.AddWithValue("@r", newRole.ToString());
                upd.Parameters.AddWithValue("@act", isActive ? 1 : 0);
                upd.Parameters.AddWithValue("@id", targetUserId);
                upd.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "USER_UPDATE", "User", targetUserId.ToString(), $"Usuario {targetName} -> rol={newRole}, activo={isActive}");
            tx.Commit();
        }
    }

    public (bool Success, PosUserSummary? User, string? Error) AuthenticateUserWithThrottle(string username, string password)
    {
        string cleanUser = TextSanitizer.SanitizeSingleLine(username, 40).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(cleanUser) || string.IsNullOrEmpty(password))
            return (false, null, "Ingresa usuario y contraseña.");

        lock (_writeGate)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long id = 0;
            string display = "";
            PosRole role = PosRole.Cashier;
            string hash = "";
            string salt = "";
            bool isActive = false;
            bool mustChange = false;
            int fails = 0;
            long lockedUntil = 0;
            long created = 0;

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT id, display_name, role, password_hash, password_salt, is_active, must_change_password, failed_attempts, locked_until_ms, created_at_ms
                    FROM users WHERE username = @u;
                    """;
                cmd.Parameters.AddWithValue("@u", cleanUser);
                using var r = cmd.ExecuteReader();
                if (!r.Read())
                {
                    return (false, null, "Usuario o contraseña incorrectos.");
                }
                id = r.GetInt64(0);
                display = r.GetString(1);
                Enum.TryParse<PosRole>(r.GetString(2), out role);
                hash = r.GetString(3);
                salt = r.GetString(4);
                isActive = r.GetInt32(5) == 1;
                mustChange = r.GetInt32(6) == 1;
                fails = r.GetInt32(7);
                lockedUntil = r.GetInt64(8);
                created = r.GetInt64(9);
            }

            if (!isActive)
                return (false, null, "Usuario desactivado por el administrador.");

            if (lockedUntil > nowMs)
            {
                long waitSec = Math.Max(1L, (lockedUntil - nowMs + 999L) / 1000L);
                return (false, null, $"Cuenta bloqueada temporalmente. Espera {waitSec}s.");
            }

            if (CryptoHelper.VerifySecret(password, hash, salt))
            {
                using (var reset = conn.CreateCommand())
                {
                    reset.Transaction = tx;
                    reset.CommandText = "UPDATE users SET failed_attempts = 0, locked_until_ms = 0 WHERE id = @id;";
                    reset.Parameters.AddWithValue("@id", id);
                    reset.ExecuteNonQuery();
                }
                AppendAuditInternal(conn, tx, cleanUser, role, "LOGIN_SUCCESS", "Session", id.ToString(), "Inicio de sesión exitoso");
                tx.Commit();
                return (true, new PosUserSummary(id, cleanUser, display, role, true, mustChange, 0, 0, created), null);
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
                upd.CommandText = "UPDATE users SET failed_attempts = @f, locked_until_ms = @l WHERE id = @id;";
                upd.Parameters.AddWithValue("@f", nextFails);
                upd.Parameters.AddWithValue("@l", nextLock);
                upd.Parameters.AddWithValue("@id", id);
                upd.ExecuteNonQuery();
            }
            AppendAuditInternal(conn, tx, cleanUser, role, "LOGIN_FAILED", "Session", id.ToString(), $"Intento fallido #{nextFails}");
            tx.Commit();

            string err = nextLock > nowMs
                ? "Demasiados intentos fallidos. Usuario bloqueado temporalmente."
                : $"Usuario o contraseña incorrectos ({5 - (nextFails % 5)} intentos antes de bloqueo).";
            return (false, null, err);
        }
    }

    public IReadOnlyList<ProductItem> ListProducts(string? search = null, bool includeInactive = false)
    {
        var products = new List<ProductItem>();
        var presMap = new Dictionary<long, List<ProductPresentation>>();
        var batchMap = new Dictionary<long, List<ProductBatch>>();

        using var conn = OpenConnection();

        using (var pCmd = conn.CreateCommand())
        {
            pCmd.CommandText = "SELECT id, product_id, name, units_per_presentation, price_cents, barcode, is_default, allow_fractional FROM product_presentations ORDER BY units_per_presentation ASC, id ASC;";
            using var pr = pCmd.ExecuteReader();
            while (pr.Read())
            {
                long prodId = pr.GetInt64(1);
                if (!presMap.TryGetValue(prodId, out var list))
                {
                    list = new List<ProductPresentation>();
                    presMap[prodId] = list;
                }
                list.Add(new ProductPresentation(
                    pr.GetInt64(0),
                    prodId,
                    pr.GetString(2),
                    pr.GetInt64(3),
                    pr.GetInt64(4),
                    pr.IsDBNull(5) ? null : pr.GetString(5),
                    pr.GetInt32(6) == 1,
                    pr.GetInt32(7) == 1));
            }
        }

        using (var bCmd = conn.CreateCommand())
        {
            bCmd.CommandText = "SELECT id, product_id, batch_code, qty_base_units, expiry_iso, created_at_ms FROM product_batches WHERE qty_base_units > 0 ORDER BY expiry_iso ASC, id ASC;";
            using var br = bCmd.ExecuteReader();
            while (br.Read())
            {
                long prodId = br.GetInt64(1);
                if (!batchMap.TryGetValue(prodId, out var list))
                {
                    list = new List<ProductBatch>();
                    batchMap[prodId] = list;
                }
                list.Add(new ProductBatch(
                    br.GetInt64(0),
                    prodId,
                    br.GetString(2),
                    br.GetInt64(3),
                    br.IsDBNull(4) ? null : br.GetString(4),
                    br.GetInt64(5)));
            }
        }

        string cleanSearch = TextSanitizer.SanitizeSingleLine(search, 80);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, sku, name, category, base_unit, stock_base_units, min_stock_base_units,
                   avg_cost_micros, bulk_price_cents, allow_bulk_weight, allow_money_amount,
                   is_tax_exempt, is_active, image_rel_path
            FROM products
            WHERE (@incAll = 1 OR is_active = 1)
            ORDER BY name COLLATE NOCASE ASC;
            """;
        cmd.Parameters.AddWithValue("@incAll", includeInactive ? 1 : 0);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            long id = r.GetInt64(0);
            Enum.TryParse<MeasurementUnit>(r.GetString(4), out var unit);
            var presentations = presMap.TryGetValue(id, out var pl) ? (IReadOnlyList<ProductPresentation>)pl : Array.Empty<ProductPresentation>();
            var batches = batchMap.TryGetValue(id, out var bl) ? (IReadOnlyList<ProductBatch>)bl : Array.Empty<ProductBatch>();

            var item = new ProductItem(
                Id: id,
                Sku: r.GetString(1),
                Name: r.GetString(2),
                Category: r.GetString(3),
                BaseUnit: unit,
                StockBaseUnits: r.GetInt64(5),
                MinStockBaseUnits: r.GetInt64(6),
                AverageCostPerBaseUnitMicros: r.GetInt64(7),
                BulkPricePerDisplayUnitCents: r.GetInt64(8),
                AllowBulkWeight: r.GetInt32(9) == 1,
                AllowSellByMoneyAmount: r.GetInt32(10) == 1,
                IsTaxExempt: r.GetInt32(11) == 1,
                IsActive: r.GetInt32(12) == 1,
                ImageRelativePath: r.IsDBNull(13) ? null : r.GetString(13),
                Presentations: presentations,
                Batches: batches);

            if (!string.IsNullOrEmpty(cleanSearch))
            {
                bool matches =
                    item.Name.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                    item.Sku.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                    item.Category.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase) ||
                    presentations.Any(p => !string.IsNullOrWhiteSpace(p.Barcode) &&
                                           p.Barcode.Contains(cleanSearch, StringComparison.OrdinalIgnoreCase));
                if (!matches) continue;
            }

            products.Add(item);
        }

        return products;
    }

    public ProductItem UpsertProduct(
        long? productId,
        string sku,
        string name,
        string category,
        MeasurementUnit baseUnit,
        long initialStockBaseUnits,
        long minStockBaseUnits,
        long averageCostPerBaseUnitMicros,
        long bulkPricePerDisplayUnitCents,
        bool allowBulkWeight,
        bool allowSellByMoneyAmount,
        bool isTaxExempt,
        string? imageRelPath,
        IReadOnlyList<ProductPresentation> presentations,
        string actorUsername,
        PosRole actorRole,
        bool isActive = true)
    {
        string cleanName = TextSanitizer.SanitizeSingleLine(name, 120);
        if (string.IsNullOrWhiteSpace(cleanName))
            throw new ArgumentException("El nombre del producto es obligatorio.");

        string cleanSku = TextSanitizer.SanitizeSingleLine(sku, 40);
        if (string.IsNullOrWhiteSpace(cleanSku))
            cleanSku = "SKU-" + Random.Shared.Next(100000, 999999);

        string cleanCat = TextSanitizer.SanitizeSingleLine(category, 60);
        if (string.IsNullOrWhiteSpace(cleanCat)) cleanCat = "General";

        if (minStockBaseUnits < 0 || averageCostPerBaseUnitMicros < 0 || bulkPricePerDisplayUnitCents < 0)
            throw new ArgumentOutOfRangeException(nameof(bulkPricePerDisplayUnitCents), "Precios y stock mínimo no pueden ser negativos.");

        if (presentations == null || presentations.Count == 0)
            throw new ArgumentException("Define al menos una presentación de venta.");

        foreach (var pres in presentations)
        {
            if (string.IsNullOrWhiteSpace(pres.Name))
                throw new ArgumentException("Toda presentación debe tener nombre.");
            if (pres.UnitsPerPresentation <= 0)
                throw new ArgumentOutOfRangeException(nameof(presentations), "Las unidades por presentación deben ser mayores a 0.");
            if (pres.PriceCents < 0)
                throw new ArgumentOutOfRangeException(nameof(presentations), "El precio de presentación no puede ser negativo.");
        }

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long id;
            if (productId.HasValue && productId.Value > 0)
            {
                id = productId.Value;
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE products
                    SET sku = @sku, name = @name, category = @cat, base_unit = @unit,
                        min_stock_base_units = @min, avg_cost_micros = @cost, bulk_price_cents = @bulk,
                        allow_bulk_weight = @ab, allow_money_amount = @am, is_tax_exempt = @txe,
                        is_active = @act, image_rel_path = COALESCE(@img, image_rel_path)
                    WHERE id = @id;
                    """;
                upd.Parameters.AddWithValue("@id", id);
                upd.Parameters.AddWithValue("@sku", cleanSku);
                upd.Parameters.AddWithValue("@name", cleanName);
                upd.Parameters.AddWithValue("@cat", cleanCat);
                upd.Parameters.AddWithValue("@unit", baseUnit.ToString());
                upd.Parameters.AddWithValue("@min", minStockBaseUnits);
                upd.Parameters.AddWithValue("@cost", averageCostPerBaseUnitMicros);
                upd.Parameters.AddWithValue("@bulk", bulkPricePerDisplayUnitCents);
                upd.Parameters.AddWithValue("@ab", allowBulkWeight ? 1 : 0);
                upd.Parameters.AddWithValue("@am", allowSellByMoneyAmount ? 1 : 0);
                upd.Parameters.AddWithValue("@txe", isTaxExempt ? 1 : 0);
                upd.Parameters.AddWithValue("@act", isActive ? 1 : 0);
                upd.Parameters.AddWithValue("@img", (object?)imageRelPath ?? DBNull.Value);
                int rows = upd.ExecuteNonQuery();
                if (rows == 0)
                    throw new InvalidOperationException("Producto no encontrado.");

                using var delPres = conn.CreateCommand();
                delPres.Transaction = tx;
                delPres.CommandText = "DELETE FROM product_presentations WHERE product_id = @pid;";
                delPres.Parameters.AddWithValue("@pid", id);
                delPres.ExecuteNonQuery();
            }
            else
            {
                if (initialStockBaseUnits < 0)
                    throw new ArgumentOutOfRangeException(nameof(initialStockBaseUnits), "El stock inicial no puede ser negativo.");

                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO products(
                        sku, name, category, base_unit, stock_base_units, min_stock_base_units,
                        avg_cost_micros, bulk_price_cents, allow_bulk_weight, allow_money_amount,
                        is_tax_exempt, is_active, image_rel_path, created_at_ms)
                    VALUES(@sku, @name, @cat, @unit, @stock, @min, @cost, @bulk, @ab, @am, @txe, @act, @img, @now);
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("@sku", cleanSku);
                ins.Parameters.AddWithValue("@name", cleanName);
                ins.Parameters.AddWithValue("@cat", cleanCat);
                ins.Parameters.AddWithValue("@unit", baseUnit.ToString());
                ins.Parameters.AddWithValue("@stock", initialStockBaseUnits);
                ins.Parameters.AddWithValue("@min", minStockBaseUnits);
                ins.Parameters.AddWithValue("@cost", averageCostPerBaseUnitMicros);
                ins.Parameters.AddWithValue("@bulk", bulkPricePerDisplayUnitCents);
                ins.Parameters.AddWithValue("@ab", allowBulkWeight ? 1 : 0);
                ins.Parameters.AddWithValue("@am", allowSellByMoneyAmount ? 1 : 0);
                ins.Parameters.AddWithValue("@txe", isTaxExempt ? 1 : 0);
                ins.Parameters.AddWithValue("@act", isActive ? 1 : 0);
                ins.Parameters.AddWithValue("@img", (object?)imageRelPath ?? DBNull.Value);
                ins.Parameters.AddWithValue("@now", nowMs);
                id = Convert.ToInt64(ins.ExecuteScalar());

                if (initialStockBaseUnits > 0)
                {
                    InsertKardexInternal(conn, tx, id, "INITIAL", initialStockBaseUnits, initialStockBaseUnits, averageCostPerBaseUnitMicros, "Inventario inicial", actorUsername, nowMs);
                }
            }

            bool hasDefault = presentations.Any(p => p.IsDefault);
            for (int i = 0; i < presentations.Count; i++)
            {
                var p = presentations[i];
                using var insP = conn.CreateCommand();
                insP.Transaction = tx;
                insP.CommandText = """
                    INSERT INTO product_presentations(product_id, name, units_per_presentation, price_cents, barcode, is_default, allow_fractional)
                    VALUES(@pid, @name, @units, @price, @bc, @def, @frac);
                    """;
                insP.Parameters.AddWithValue("@pid", id);
                insP.Parameters.AddWithValue("@name", TextSanitizer.SanitizeSingleLine(p.Name, 60));
                insP.Parameters.AddWithValue("@units", p.UnitsPerPresentation);
                insP.Parameters.AddWithValue("@price", p.PriceCents);
                insP.Parameters.AddWithValue("@bc", string.IsNullOrWhiteSpace(p.Barcode) ? DBNull.Value : TextSanitizer.SanitizeSingleLine(p.Barcode, 64));
                insP.Parameters.AddWithValue("@def", (p.IsDefault || (!hasDefault && i == 0)) ? 1 : 0);
                insP.Parameters.AddWithValue("@frac", p.AllowFractional ? 1 : 0);
                insP.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, productId.HasValue ? "PRODUCT_UPDATE" : "PRODUCT_CREATE", "Product", id.ToString(), $"{cleanName} ({presentations.Count} presentaciones)");
            tx.Commit();
            return ListProducts(null, true).First(x => x.Id == id);
        }
    }

    public void AdjustStockAndBatchFromMigration(
        long productId,
        long? newStockBaseUnits,
        string reference,
        string? batchCode,
        long batchQtyBaseUnits,
        string? expiryDateIso,
        string actorUsername,
        PosRole actorRole)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long currentStock = 0;
            using (var g = conn.CreateCommand())
            {
                g.Transaction = tx;
                g.CommandText = "SELECT stock_base_units FROM products WHERE id = @id;";
                g.Parameters.AddWithValue("@id", productId);
                var obj = g.ExecuteScalar();
                if (obj == null) throw new InvalidOperationException("Producto no encontrado.");
                currentStock = Convert.ToInt64(obj);
            }

            if (newStockBaseUnits.HasValue && newStockBaseUnits.Value >= 0 && newStockBaseUnits.Value != currentStock)
            {
                long delta = newStockBaseUnits.Value - currentStock;
                using var u = conn.CreateCommand();
                u.Transaction = tx;
                u.CommandText = "UPDATE products SET stock_base_units = @ns WHERE id = @id;";
                u.Parameters.AddWithValue("@ns", newStockBaseUnits.Value);
                u.Parameters.AddWithValue("@id", productId);
                u.ExecuteNonQuery();

                InsertKardexInternal(conn, tx, productId, "MIGRATION", delta, newStockBaseUnits.Value, 0L, reference, actorUsername, nowMs);
            }

            if (!string.IsNullOrWhiteSpace(batchCode) && batchQtyBaseUnits > 0)
            {
                string cleanBatch = TextSanitizer.SanitizeSingleLine(batchCode, 40);
                string? cleanExp = string.IsNullOrWhiteSpace(expiryDateIso) ? null : TextSanitizer.SanitizeSingleLine(expiryDateIso, 16);
                using var insB = conn.CreateCommand();
                insB.Transaction = tx;
                insB.CommandText = """
                    INSERT INTO product_batches(product_id, batch_code, qty_base_units, expiry_iso, created_at_ms)
                    VALUES(@pid, @bc, @qty, @exp, @now);
                    """;
                insB.Parameters.AddWithValue("@pid", productId);
                insB.Parameters.AddWithValue("@bc", cleanBatch);
                insB.Parameters.AddWithValue("@qty", batchQtyBaseUnits);
                insB.Parameters.AddWithValue("@exp", (object?)cleanExp ?? DBNull.Value);
                insB.Parameters.AddWithValue("@now", nowMs);
                insB.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public long RecordPurchase(PurchaseRequest req, string actorUsername, PosRole actorRole)
    {
        if (req.Lines == null || req.Lines.Count == 0)
            throw new ArgumentException("La compra debe incluir al menos un producto.");

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string supplier = TextSanitizer.SanitizeSingleLine(req.SupplierName, 120);
        if (string.IsNullOrWhiteSpace(supplier)) supplier = "Proveedor General";

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long totalPurchaseCost = 0;
            foreach (var l in req.Lines)
            {
                if (l.QuantityBaseUnits <= 0) throw new ArgumentOutOfRangeException(nameof(l.QuantityBaseUnits), "La cantidad comprada debe ser mayor a 0.");
                if (l.TotalLineCostCents < 0) throw new ArgumentOutOfRangeException(nameof(l.TotalLineCostCents), "El costo no puede ser negativo.");
                totalPurchaseCost = checked(totalPurchaseCost + l.TotalLineCostCents);
            }

            long purchaseId;
            using (var insP = conn.CreateCommand())
            {
                insP.Transaction = tx;
                insP.CommandText = """
                    INSERT INTO purchases(supplier_name, supplier_doc, invoice_ref, total_cost_cents, actor_username, created_at_ms)
                    VALUES(@sn, @sd, @ir, @tc, @act, @now);
                    SELECT last_insert_rowid();
                    """;
                insP.Parameters.AddWithValue("@sn", supplier);
                insP.Parameters.AddWithValue("@sd", TextSanitizer.SanitizeSingleLine(req.SupplierDocument, 20));
                insP.Parameters.AddWithValue("@ir", TextSanitizer.SanitizeSingleLine(req.InvoiceReference, 60));
                insP.Parameters.AddWithValue("@tc", totalPurchaseCost);
                insP.Parameters.AddWithValue("@act", actorUsername);
                insP.Parameters.AddWithValue("@now", nowMs);
                purchaseId = Convert.ToInt64(insP.ExecuteScalar());
            }

            foreach (var l in req.Lines)
            {
                long oldStock = 0;
                long oldCostMicros = 0;
                using (var getProd = conn.CreateCommand())
                {
                    getProd.Transaction = tx;
                    getProd.CommandText = "SELECT stock_base_units, avg_cost_micros FROM products WHERE id = @id;";
                    getProd.Parameters.AddWithValue("@id", l.ProductId);
                    using var pr = getProd.ExecuteReader();
                    if (!pr.Read())
                        throw new InvalidOperationException($"Producto #{l.ProductId} no existe.");
                    oldStock = pr.GetInt64(0);
                    oldCostMicros = pr.GetInt64(1);
                }

                long newLineUnitCostMicros = checked((long)Math.Round((decimal)l.TotalLineCostCents * PricingAndUnitEngine.MicrosScale / l.QuantityBaseUnits, 0, MidpointRounding.AwayFromZero));
                long newStock = checked(oldStock + l.QuantityBaseUnits);
                long newAvgCostMicros = oldStock <= 0
                    ? newLineUnitCostMicros
                    : checked((long)Math.Round(((decimal)oldStock * oldCostMicros + (decimal)l.TotalLineCostCents * PricingAndUnitEngine.MicrosScale) / newStock, 0, MidpointRounding.AwayFromZero));

                using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE products SET stock_base_units = @ns, avg_cost_micros = @nc WHERE id = @id;";
                    upd.Parameters.AddWithValue("@ns", newStock);
                    upd.Parameters.AddWithValue("@nc", newAvgCostMicros);
                    upd.Parameters.AddWithValue("@id", l.ProductId);
                    upd.ExecuteNonQuery();
                }

                string? cleanBatch = string.IsNullOrWhiteSpace(l.BatchCode) ? null : TextSanitizer.SanitizeSingleLine(l.BatchCode, 40);
                string? cleanExp = string.IsNullOrWhiteSpace(l.ExpiryDateIso) ? null : TextSanitizer.SanitizeSingleLine(l.ExpiryDateIso, 16);

                using (var insLine = conn.CreateCommand())
                {
                    insLine.Transaction = tx;
                    insLine.CommandText = """
                        INSERT INTO purchase_items(purchase_id, product_id, qty_base_units, total_line_cost_cents, batch_code, expiry_iso)
                        VALUES(@pid, @prod, @qty, @cost, @bc, @exp);
                        """;
                    insLine.Parameters.AddWithValue("@pid", purchaseId);
                    insLine.Parameters.AddWithValue("@prod", l.ProductId);
                    insLine.Parameters.AddWithValue("@qty", l.QuantityBaseUnits);
                    insLine.Parameters.AddWithValue("@cost", l.TotalLineCostCents);
                    insLine.Parameters.AddWithValue("@bc", (object?)cleanBatch ?? DBNull.Value);
                    insLine.Parameters.AddWithValue("@exp", (object?)cleanExp ?? DBNull.Value);
                    insLine.ExecuteNonQuery();
                }

                if (cleanBatch != null || cleanExp != null)
                {
                    using var insBatch = conn.CreateCommand();
                    insBatch.Transaction = tx;
                    insBatch.CommandText = """
                        INSERT INTO product_batches(product_id, batch_code, qty_base_units, expiry_iso, created_at_ms)
                        VALUES(@pid, @bc, @qty, @exp, @now);
                        """;
                    insBatch.Parameters.AddWithValue("@pid", l.ProductId);
                    insBatch.Parameters.AddWithValue("@bc", cleanBatch ?? "LOTE");
                    insBatch.Parameters.AddWithValue("@qty", l.QuantityBaseUnits);
                    insBatch.Parameters.AddWithValue("@exp", (object?)cleanExp ?? DBNull.Value);
                    insBatch.Parameters.AddWithValue("@now", nowMs);
                    insBatch.ExecuteNonQuery();
                }

                InsertKardexInternal(conn, tx, l.ProductId, "PURCHASE", l.QuantityBaseUnits, newStock, newLineUnitCostMicros, $"Compra #{purchaseId} ({supplier})", actorUsername, nowMs);
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "PURCHASE_CREATE", "Purchase", purchaseId.ToString(), $"Proveedor {supplier} • {req.Lines.Count} ítems");
            tx.Commit();
            return purchaseId;
        }
    }

    public void CreateCoupon(string code, string description, int percentBps, long fixedCents, int maxUses, string actorUsername, PosRole actorRole)
    {
        string cleanCode = TextSanitizer.SanitizeSingleLine(code, 32).ToUpperInvariant();
        if (cleanCode.Length < 2) throw new ArgumentException("Código de cupón inválido.");
        if (percentBps < 0 || percentBps > 9000) throw new ArgumentOutOfRangeException(nameof(percentBps));
        if (fixedCents < 0) throw new ArgumentOutOfRangeException(nameof(fixedCents));
        if (maxUses <= 0) throw new ArgumentOutOfRangeException(nameof(maxUses));

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO coupons(code, description, percent_bps, fixed_cents, max_uses, used_count, is_active)
                VALUES(@c, @d, @p, @f, @m, 0, 1);
                """;
            cmd.Parameters.AddWithValue("@c", cleanCode);
            cmd.Parameters.AddWithValue("@d", TextSanitizer.SanitizeSingleLine(description, 120));
            cmd.Parameters.AddWithValue("@p", percentBps);
            cmd.Parameters.AddWithValue("@f", fixedCents);
            cmd.Parameters.AddWithValue("@m", maxUses);
            cmd.ExecuteNonQuery();

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "COUPON_CREATE", "Coupon", cleanCode, $"maxUses={maxUses}");
            tx.Commit();
        }
    }

    public CustomerCreditSummary CreateOrUpdateCreditCustomer(string name, string document, string phone)
    {
        string cleanName = TextSanitizer.SanitizeSingleLine(name, 100);
        if (string.IsNullOrWhiteSpace(cleanName)) throw new ArgumentException("Nombre del cliente requerido.");
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO customers_credit(name, document, phone, balance_cents, updated_at_ms)
                VALUES(@n, @d, @p, 0, @now);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("@n", cleanName);
            ins.Parameters.AddWithValue("@d", TextSanitizer.SanitizeSingleLine(document, 20));
            ins.Parameters.AddWithValue("@p", TextSanitizer.SanitizeSingleLine(phone, 30));
            ins.Parameters.AddWithValue("@now", nowMs);
            long id = Convert.ToInt64(ins.ExecuteScalar());
            tx.Commit();
            return new CustomerCreditSummary(id, cleanName, TextSanitizer.SanitizeSingleLine(document, 20), TextSanitizer.SanitizeSingleLine(phone, 30), 0L, nowMs);
        }
    }

    public IReadOnlyList<CustomerCreditSummary> ListCreditCustomers()
    {
        var list = new List<CustomerCreditSummary>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, document, phone, balance_cents, updated_at_ms FROM customers_credit ORDER BY balance_cents DESC, name COLLATE NOCASE ASC;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CustomerCreditSummary(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt64(4), r.GetInt64(5)));
        }
        return list;
    }

    public long RecordCustomerCreditPayment(long customerId, long amountCents, string note, string actorUsername, PosRole actorRole)
    {
        if (amountCents <= 0) throw new ArgumentOutOfRangeException(nameof(amountCents), "El abono debe ser mayor a 0.");
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long bal;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT balance_cents FROM customers_credit WHERE id = @id;";
                get.Parameters.AddWithValue("@id", customerId);
                var obj = get.ExecuteScalar();
                if (obj == null) throw new InvalidOperationException("Cliente fiado no encontrado.");
                bal = Convert.ToInt64(obj);
            }

            long applied = Math.Min(bal, amountCents);
            if (applied <= 0) throw new InvalidOperationException("El cliente no tiene deuda pendiente.");
            long newBal = bal - applied;

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE customers_credit SET balance_cents = @nb, updated_at_ms = @now WHERE id = @id;";
                upd.Parameters.AddWithValue("@nb", newBal);
                upd.Parameters.AddWithValue("@now", nowMs);
                upd.Parameters.AddWithValue("@id", customerId);
                upd.ExecuteNonQuery();
            }

            using (var led = conn.CreateCommand())
            {
                led.Transaction = tx;
                led.CommandText = """
                    INSERT INTO credit_ledger(customer_id, entry_type, delta_cents, balance_after_cents, note, actor_username, created_at_ms)
                    VALUES(@cid, 'PAYMENT', @delta, @bal, @note, @act, @now);
                    """;
                led.Parameters.AddWithValue("@cid", customerId);
                led.Parameters.AddWithValue("@delta", -applied);
                led.Parameters.AddWithValue("@bal", newBal);
                led.Parameters.AddWithValue("@note", TextSanitizer.SanitizeSingleLine(note, 120));
                led.Parameters.AddWithValue("@act", actorUsername);
                led.Parameters.AddWithValue("@now", nowMs);
                led.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "CREDIT_PAYMENT", "CustomerCredit", customerId.ToString(), $"Abono {PricingAndUnitEngine.FormatMoney(applied)}");
            tx.Commit();
            return newBal;
        }
    }

    private static void InsertKardexInternal(
        SqliteConnection conn,
        SqliteTransaction tx,
        long productId,
        string movementType,
        long deltaBaseUnits,
        long balanceAfter,
        long unitCostMicros,
        string reference,
        string actorUsername,
        long tsMs)
    {
        using var k = conn.CreateCommand();
        k.Transaction = tx;
        k.CommandText = """
            INSERT INTO kardex_movements(product_id, movement_type, delta_base_units, balance_after_base_units, unit_cost_micros, reference, actor_username, created_at_ms)
            VALUES(@pid, @mt, @d, @b, @c, @ref, @act, @ts);
            """;
        k.Parameters.AddWithValue("@pid", productId);
        k.Parameters.AddWithValue("@mt", movementType);
        k.Parameters.AddWithValue("@d", deltaBaseUnits);
        k.Parameters.AddWithValue("@b", balanceAfter);
        k.Parameters.AddWithValue("@c", unitCostMicros);
        k.Parameters.AddWithValue("@ref", TextSanitizer.SanitizeSingleLine(reference, 140));
        k.Parameters.AddWithValue("@act", actorUsername);
        k.Parameters.AddWithValue("@ts", tsMs);
        k.ExecuteNonQuery();
    }
}
