using System;
using System.Collections.Generic;
using System.Linq;
using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;
using LexPOS.Core.Services.Sunat;
using Microsoft.Data.Sqlite;

namespace LexPOS.Core.Data;

public sealed partial class PosDatabase
{
    public CashShiftSummary? GetOpenCashShift()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM cash_shifts WHERE is_open = 1 ORDER BY id DESC LIMIT 1;";
        var obj = cmd.ExecuteScalar();
        if (obj == null) return null;
        return BuildCashShiftSummary(conn, Convert.ToInt64(obj));
    }

    public CashShiftSummary OpenCashShift(long openingPenCents, long openingUsdCents, string cashierUsername, string cashierDisplay, PosRole actorRole)
    {
        if (openingPenCents < 0 || openingUsdCents < 0)
            throw new ArgumentOutOfRangeException(nameof(openingPenCents), "Los montos de apertura no pueden ser negativos.");

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText = "SELECT id FROM cash_shifts WHERE is_open = 1 LIMIT 1;";
                if (check.ExecuteScalar() != null)
                    throw new InvalidOperationException("Ya existe un turno de caja abierto. Ciérralo antes de abrir uno nuevo.");
            }

            long shiftId;
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO cash_shifts(cashier_username, cashier_display, is_open, opening_pen_cents, opening_usd_cents, opened_at_ms)
                    VALUES(@u, @d, 1, @pen, @usd, @now);
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("@u", cashierUsername);
                ins.Parameters.AddWithValue("@d", cashierDisplay);
                ins.Parameters.AddWithValue("@pen", openingPenCents);
                ins.Parameters.AddWithValue("@usd", openingUsdCents);
                ins.Parameters.AddWithValue("@now", nowMs);
                shiftId = Convert.ToInt64(ins.ExecuteScalar());
            }

            AppendAuditInternal(conn, tx, cashierUsername, actorRole, "SHIFT_OPEN", "CashShift", shiftId.ToString(), $"PEN={openingPenCents}, USD={openingUsdCents}");
            tx.Commit();
            return BuildCashShiftSummary(conn, shiftId)!;
        }
    }

    public CashShiftSummary RecordCashDrawerMovement(bool isCashIn, long amountCents, string reason, string actorUsername, PosRole actorRole)
    {
        if (amountCents <= 0) throw new ArgumentOutOfRangeException(nameof(amountCents));
        string cleanReason = TextSanitizer.SanitizeSingleLine(reason, 120);
        if (string.IsNullOrWhiteSpace(cleanReason)) throw new ArgumentException("Indica el motivo del movimiento.");
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long shiftId;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT id FROM cash_shifts WHERE is_open = 1 ORDER BY id DESC LIMIT 1;";
                var obj = get.ExecuteScalar();
                if (obj == null) throw new InvalidOperationException("No hay un turno de caja abierto.");
                shiftId = Convert.ToInt64(obj);
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = isCashIn
                    ? "UPDATE cash_shifts SET manual_in_pen_cents = manual_in_pen_cents + @amt WHERE id = @sid;"
                    : "UPDATE cash_shifts SET manual_out_pen_cents = manual_out_pen_cents + @amt WHERE id = @sid;";
                upd.Parameters.AddWithValue("@amt", amountCents);
                upd.Parameters.AddWithValue("@sid", shiftId);
                upd.ExecuteNonQuery();
            }

            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO cash_movements(shift_id, direction, currency, amount_cents, reason, actor_username, created_at_ms)
                    VALUES(@sid, @dir, 'PEN', @amt, @rsn, @act, @now);
                    """;
                ins.Parameters.AddWithValue("@sid", shiftId);
                ins.Parameters.AddWithValue("@dir", isCashIn ? "IN" : "OUT");
                ins.Parameters.AddWithValue("@amt", amountCents);
                ins.Parameters.AddWithValue("@rsn", cleanReason);
                ins.Parameters.AddWithValue("@act", actorUsername);
                ins.Parameters.AddWithValue("@now", nowMs);
                ins.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, isCashIn ? "CASH_IN" : "CASH_OUT", "CashShift", shiftId.ToString(), $"{cleanReason}: {amountCents} cént.");
            tx.Commit();
            return BuildCashShiftSummary(conn, shiftId)!;
        }
    }

    public CashShiftSummary CloseOpenCashShift(long countedPenCents, long countedUsdCents, string actorUsername, PosRole actorRole)
    {
        if (countedPenCents < 0 || countedUsdCents < 0)
            throw new ArgumentOutOfRangeException(nameof(countedPenCents));

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            long shiftId;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT id FROM cash_shifts WHERE is_open = 1 ORDER BY id DESC LIMIT 1;";
                var obj = get.ExecuteScalar();
                if (obj == null) throw new InvalidOperationException("No hay caja abierta para cerrar.");
                shiftId = Convert.ToInt64(obj);
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE cash_shifts
                    SET is_open = 0, closing_counted_pen_cents = @pen, closing_counted_usd_cents = @usd, closed_at_ms = @now
                    WHERE id = @sid;
                    """;
                upd.Parameters.AddWithValue("@pen", countedPenCents);
                upd.Parameters.AddWithValue("@usd", countedUsdCents);
                upd.Parameters.AddWithValue("@now", nowMs);
                upd.Parameters.AddWithValue("@sid", shiftId);
                upd.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "SHIFT_CLOSE", "CashShift", shiftId.ToString(), $"Conteo PEN={countedPenCents}, USD={countedUsdCents}");
            tx.Commit();
            return BuildCashShiftSummary(conn, shiftId)!;
        }
    }

    public SaleReceiptRecord ProcessCheckout(
        CheckoutRequest req,
        string actorUsername,
        string actorDisplay,
        PosRole actorRole)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.IdempotencyKey))
            throw new ArgumentException("Falta IdempotencyKey de transacción.");
        if (req.Lines == null || req.Lines.Count == 0)
            throw new ArgumentException("El carrito está vacío.");
        if (req.Payments == null || req.Payments.Count == 0)
            throw new ArgumentException("Debes indicar al menos un medio de pago.");
        if (req.ManualDiscountCents < 0)
            throw new ArgumentOutOfRangeException(nameof(req.ManualDiscountCents), "El descuento no puede ser negativo.");

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            var settings = GetStoreSettings();
            var rateState = GetStoredExchangeRate();
            long activeUsdRateMicros = settings.UseManualUsdRateOnly
                ? settings.ManualUsdRateMicros
                : rateState.BuyRateMicros; // Para recibir USD en caja se toma tasa de compra o comercial definida

            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            // 1. Idempotencia: si la misma clave ya fue cobrada, devolver el recibo original sin cobrar dos veces.
            using (var existingCmd = conn.CreateCommand())
            {
                existingCmd.Transaction = tx;
                existingCmd.CommandText = "SELECT id FROM sales WHERE idempotency_key = @ikey LIMIT 1;";
                existingCmd.Parameters.AddWithValue("@ikey", req.IdempotencyKey.Trim());
                var existingObj = existingCmd.ExecuteScalar();
                if (existingObj != null)
                {
                    long existingSaleId = Convert.ToInt64(existingObj);
                    tx.Rollback();
                    return GetSaleReceiptById(existingSaleId)!;
                }
            }

            // 2. Asegurar turno abierto (o abrir turno automático en modo simple si es 0? En POS real exigimos o creamos turno limpio si modo directo).
            long shiftId;
            using (var shiftCmd = conn.CreateCommand())
            {
                shiftCmd.Transaction = tx;
                shiftCmd.CommandText = "SELECT id FROM cash_shifts WHERE is_open = 1 ORDER BY id DESC LIMIT 1;";
                var sObj = shiftCmd.ExecuteScalar();
                if (sObj != null)
                {
                    shiftId = Convert.ToInt64(sObj);
                }
                else
                {
                    using var autoOpen = conn.CreateCommand();
                    autoOpen.Transaction = tx;
                    autoOpen.CommandText = """
                        INSERT INTO cash_shifts(cashier_username, cashier_display, is_open, opening_pen_cents, opening_usd_cents, opened_at_ms)
                        VALUES(@u, @d, 1, 0, 0, @now);
                        SELECT last_insert_rowid();
                        """;
                    autoOpen.Parameters.AddWithValue("@u", actorUsername);
                    autoOpen.Parameters.AddWithValue("@d", actorDisplay);
                    autoOpen.Parameters.AddWithValue("@now", nowMs);
                    shiftId = Convert.ToInt64(autoOpen.ExecuteScalar());
                }
            }

            // 3. Resolver productos, presentaciones y calcular importes 100% desde BD autoritativa.
            var computedLines = new List<ComputedSaleLine>();
            var pendingDeductionsByProduct = new Dictionary<long, long>();
            long subtotalBeforeDiscount = 0;

            foreach (var line in req.Lines)
            {
                var prod = LoadProductInsideTx(conn, tx, line.ProductId)
                    ?? throw new InvalidOperationException($"Producto #{line.ProductId} no encontrado.");
                if (!prod.IsActive)
                    throw new InvalidOperationException($"El producto '{prod.Name}' está desactivado.");

                ProductPresentation? pres = null;
                if (line.Mode == SaleLineMode.Presentation)
                {
                    pres = prod.Presentations.FirstOrDefault(p => p.Id == line.PresentationId)
                        ?? prod.Presentations.FirstOrDefault(p => p.IsDefault);
                }

                var computed = PricingAndUnitEngine.ComputeSaleLine(prod, line, pres);
                computedLines.Add(computed);
                subtotalBeforeDiscount = checked(subtotalBeforeDiscount + computed.LineSubtotalCents);

                pendingDeductionsByProduct[prod.Id] = pendingDeductionsByProduct.TryGetValue(prod.Id, out var acc)
                    ? checked(acc + computed.DeductedBaseUnits)
                    : computed.DeductedBaseUnits;
            }

            // 4. Validar stock disponible atómicamente antes de descontar.
            foreach (var (prodId, totalToDeduct) in pendingDeductionsByProduct)
            {
                var prod = LoadProductInsideTx(conn, tx, prodId)!;
                if (!settings.Features.AllowNegativeStock && prod.StockBaseUnits < totalToDeduct)
                {
                    throw new InvalidOperationException(
                        $"Stock insuficiente para '{prod.Name}'. Disponible: {PricingAndUnitEngine.FormatBaseQuantity(prod.StockBaseUnits, prod.BaseUnit)}, pedido: {PricingAndUnitEngine.FormatBaseQuantity(totalToDeduct, prod.BaseUnit)}.");
                }
            }

            // 5. Calcular descuentos (manual + cupón con control atómico contra doble canje).
            long couponDiscount = 0;
            if (!string.IsNullOrWhiteSpace(req.CouponCode))
            {
                couponDiscount = RedeemCouponInsideTx(conn, tx, req.CouponCode, req.IdempotencyKey, subtotalBeforeDiscount, nowMs);
            }

            long totalDiscount = checked(req.ManualDiscountCents + couponDiscount);
            if (totalDiscount > subtotalBeforeDiscount)
                totalDiscount = subtotalBeforeDiscount;

            long finalTotalCents = checked(subtotalBeforeDiscount - totalDiscount);
            var (taxBaseCents, taxIgvCents) = PricingAndUnitEngine.ExtractTaxBreakdown(
                finalTotalCents,
                settings.EnableTaxIgvBreakdown || req.ReceiptType == ReceiptType.Factura || req.ReceiptType == ReceiptType.Boleta,
                settings.IgvPercent);

            // 6. Validar y calcular pagos (incluyendo USD / multi-moneda + efectivo + vuelto + fiado).
            long remainingToCover = finalTotalCents;
            long totalChangeBase = 0;
            long creditCents = 0;
            var computedPayments = new List<ComputedSalePayment>();
            var linkedAlertIds = new HashSet<long>();

            foreach (var pReq in req.Payments)
            {
                if (pReq.TenderedCents <= 0)
                    throw new ArgumentOutOfRangeException(nameof(req.Payments), "Todo monto de pago debe ser mayor a 0.");

                if (pReq.Currency == CurrencyCode.USD && !settings.Features.EnableUsdMultiCurrency)
                    throw new InvalidOperationException("El cobro en dólares (USD) no está activado en la configuración de tienda.");

                if (pReq.Method == PaymentMethod.CreditFiado)
                {
                    if (!settings.Features.EnableCreditFiados)
                        throw new InvalidOperationException("El módulo de Fiados está desactivado.");
                    if (!req.CustomerCreditId.HasValue || req.CustomerCreditId.Value <= 0)
                        throw new InvalidOperationException("Selecciona un cliente para registrar venta al fiado.");
                    if (pReq.Currency != settings.BaseCurrency)
                        throw new InvalidOperationException("Las cuentas al fiado se registran en la moneda principal.");
                }

                bool verifiedByAlerts = false;
                string? verificationRef = null;
                if (pReq.LinkedAlertId.HasValue && pReq.LinkedAlertId.Value > 0)
                {
                    long aid = pReq.LinkedAlertId.Value;
                    if (!linkedAlertIds.Add(aid))
                        throw new InvalidOperationException("No puedes aplicar la misma alerta de Lex Alerts dos veces en la misma venta.");

                    using var ac = conn.CreateCommand();
                    ac.Transaction = tx;
                    ac.CommandText = "SELECT amount_cents, status, security_code, wallet_label FROM incoming_wallet_alerts WHERE id = @aid;";
                    ac.Parameters.AddWithValue("@aid", aid);
                    using var ar = ac.ExecuteReader();
                    if (!ar.Read())
                        throw new InvalidOperationException("La alerta de pago de Lex Alerts no existe.");
                    long alertAmt = ar.GetInt64(0);
                    string alertStatus = ar.GetString(1);
                    string secCode = ar.GetString(2);
                    string wLabel = ar.GetString(3);
                    if (alertStatus != "Unassigned")
                        throw new InvalidOperationException("Esa notificación de Lex Alerts ya fue vinculada anteriormente a otra operación.");
                    if (pReq.Currency != settings.BaseCurrency || alertAmt != pReq.TenderedCents)
                        throw new InvalidOperationException($"El monto verificado en Lex Alerts ({PricingAndUnitEngine.FormatMoney(alertAmt)}) no coincide con el monto del pago.");

                    verifiedByAlerts = true;
                    verificationRef = string.IsNullOrWhiteSpace(secCode) ? wLabel : $"{wLabel} #{secCode}";
                }

                long rateUsed = pReq.Currency == settings.BaseCurrency ? PricingAndUnitEngine.MicrosScale : activeUsdRateMicros;
                long equivBase = PricingAndUnitEngine.ConvertPaymentToBaseCents(
                    pReq.TenderedCents,
                    pReq.Currency,
                    settings.BaseCurrency,
                    activeUsdRateMicros);

                long appliedBase = Math.Min(remainingToCover, equivBase);
                long overpay = equivBase - appliedBase;

                if (overpay > 0 && pReq.Method != PaymentMethod.Cash)
                    throw new InvalidOperationException($"El pago digital o fiado ({pReq.Method}) no puede exceder el saldo pendiente.");

                remainingToCover -= appliedBase;
                totalChangeBase = checked(totalChangeBase + overpay);
                if (pReq.Method == PaymentMethod.CreditFiado)
                    creditCents = checked(creditCents + appliedBase);

                computedPayments.Add(new ComputedSalePayment(
                    pReq.Method,
                    pReq.Currency,
                    pReq.TenderedCents,
                    rateUsed,
                    equivBase,
                    appliedBase,
                    overpay,
                    verifiedByAlerts,
                    verificationRef));
            }

            if (remainingToCover > 0)
            {
                throw new InvalidOperationException(
                    $"Pago insuficiente. Faltan {PricingAndUnitEngine.FormatMoney(remainingToCover, settings.BaseCurrency)}.");
            }

            // 7. Generar numeración correlativa atómica + datos SUNAT si corresponde.
            string docNumber = AllocateDocumentNumberInsideTx(conn, tx, req.ReceiptType);
            string customerName = TextSanitizer.SanitizeSingleLine(req.CustomerName, 120);
            if (string.IsNullOrWhiteSpace(customerName)) customerName = "Público General";
            string customerDoc = TextSanitizer.SanitizeSingleLine(req.CustomerDocument, 20);

            if (req.ReceiptType == ReceiptType.Factura && !SunatFoundationService.IsValidRuc(customerDoc))
                throw new InvalidOperationException("Para emitir Factura debes ingresar un RUC válido de 11 dígitos.");

            // 8. Insertar venta, ítems, pagos y actualizar stock / kardex / fiado.
            long saleId;
            using (var insSale = conn.CreateCommand())
            {
                insSale.Transaction = tx;
                insSale.CommandText = """
                    INSERT INTO sales(
                        idempotency_key, doc_type, document_number, shift_id,
                        subtotal_cents, discount_cents, tax_igv_cents, total_cents,
                        change_base_cents, balance_credit_cents, customer_name, customer_doc,
                        customer_credit_id, cashier_username, cashier_display, is_voided, created_at_ms)
                    VALUES(
                        @ik, @dt, @dn, @sid,
                        @sub, @disc, @igv, @tot,
                        @chg, @cred, @cn, @cd,
                        @ccid, @cu, @cdsp, 0, @now);
                    SELECT last_insert_rowid();
                    """;
                insSale.Parameters.AddWithValue("@ik", req.IdempotencyKey.Trim());
                insSale.Parameters.AddWithValue("@dt", req.ReceiptType.ToString());
                insSale.Parameters.AddWithValue("@dn", docNumber);
                insSale.Parameters.AddWithValue("@sid", shiftId);
                insSale.Parameters.AddWithValue("@sub", taxBaseCents);
                insSale.Parameters.AddWithValue("@disc", totalDiscount);
                insSale.Parameters.AddWithValue("@igv", taxIgvCents);
                insSale.Parameters.AddWithValue("@tot", finalTotalCents);
                insSale.Parameters.AddWithValue("@chg", totalChangeBase);
                insSale.Parameters.AddWithValue("@cred", creditCents);
                insSale.Parameters.AddWithValue("@cn", customerName);
                insSale.Parameters.AddWithValue("@cd", customerDoc);
                insSale.Parameters.AddWithValue("@ccid", (object?)req.CustomerCreditId ?? DBNull.Value);
                insSale.Parameters.AddWithValue("@cu", actorUsername);
                insSale.Parameters.AddWithValue("@cdsp", actorDisplay);
                insSale.Parameters.AddWithValue("@now", nowMs);
                saleId = Convert.ToInt64(insSale.ExecuteScalar());
            }

            if (!string.IsNullOrWhiteSpace(req.CouponCode) && couponDiscount > 0)
            {
                using var updRedeem = conn.CreateCommand();
                updRedeem.Transaction = tx;
                updRedeem.CommandText = "UPDATE coupon_redemptions SET sale_id = @sid WHERE idempotency_key = @ik;";
                updRedeem.Parameters.AddWithValue("@sid", saleId);
                updRedeem.Parameters.AddWithValue("@ik", req.IdempotencyKey.Trim());
                updRedeem.ExecuteNonQuery();
            }

            foreach (var cl in computedLines)
            {
                using var insLine = conn.CreateCommand();
                insLine.Transaction = tx;
                insLine.CommandText = """
                    INSERT INTO sale_items(
                        sale_id, product_id, product_name, presentation_id, presentation_label,
                        mode, units_per_presentation, requested_count, deducted_base_units,
                        unit_price_cents, line_subtotal_cents, estimated_cost_cents)
                    VALUES(
                        @sid, @pid, @pname, @presId, @plabel,
                        @mode, @upp, @reqc, @ded,
                        @up, @lsub, @cost);
                    """;
                insLine.Parameters.AddWithValue("@sid", saleId);
                insLine.Parameters.AddWithValue("@pid", cl.ProductId);
                insLine.Parameters.AddWithValue("@pname", cl.ProductName);
                insLine.Parameters.AddWithValue("@presId", (object?)cl.PresentationId ?? DBNull.Value);
                insLine.Parameters.AddWithValue("@plabel", cl.PresentationLabel);
                insLine.Parameters.AddWithValue("@mode", cl.Mode.ToString());
                insLine.Parameters.AddWithValue("@upp", cl.UnitsPerPresentation);
                insLine.Parameters.AddWithValue("@reqc", cl.RequestedCount);
                insLine.Parameters.AddWithValue("@ded", cl.DeductedBaseUnits);
                insLine.Parameters.AddWithValue("@up", cl.UnitPriceCents);
                insLine.Parameters.AddWithValue("@lsub", cl.LineSubtotalCents);
                insLine.Parameters.AddWithValue("@cost", cl.EstimatedCostCents);
                insLine.ExecuteNonQuery();
            }

            foreach (var (prodId, deductQty) in pendingDeductionsByProduct)
            {
                long oldStock = LoadProductInsideTx(conn, tx, prodId)!.StockBaseUnits;
                long newStock = checked(oldStock - deductQty);
                using var updProd = conn.CreateCommand();
                updProd.Transaction = tx;
                updProd.CommandText = "UPDATE products SET stock_base_units = @ns WHERE id = @pid;";
                updProd.Parameters.AddWithValue("@ns", newStock);
                updProd.Parameters.AddWithValue("@pid", prodId);
                updProd.ExecuteNonQuery();

                InsertKardexInternal(conn, tx, prodId, "SALE", -deductQty, newStock, 0L, $"Venta {docNumber}", actorUsername, nowMs);
            }

            foreach (var cp in computedPayments)
            {
                using var insPay = conn.CreateCommand();
                insPay.Transaction = tx;
                insPay.CommandText = """
                    INSERT INTO sale_payments(
                        sale_id, method, currency, tendered_cents, exchange_rate_micros,
                        equivalent_base_cents, applied_base_cents, change_base_cents, verified_source, verification_ref)
                    VALUES(@sid, @m, @cur, @ten, @rate, @eq, @app, @chg, @vs, @vr);
                    """;
                insPay.Parameters.AddWithValue("@sid", saleId);
                insPay.Parameters.AddWithValue("@m", cp.Method.ToString());
                insPay.Parameters.AddWithValue("@cur", cp.Currency.ToString());
                insPay.Parameters.AddWithValue("@ten", cp.TenderedCents);
                insPay.Parameters.AddWithValue("@rate", cp.ExchangeRateMicros);
                insPay.Parameters.AddWithValue("@eq", cp.EquivalentBaseCents);
                insPay.Parameters.AddWithValue("@app", cp.AppliedBaseCents);
                insPay.Parameters.AddWithValue("@chg", cp.ChangeBaseCents);
                insPay.Parameters.AddWithValue("@vs", cp.VerifiedByLexAlerts ? "LEXALERTS" : "");
                insPay.Parameters.AddWithValue("@vr", cp.VerificationRef ?? "");
                insPay.ExecuteNonQuery();
            }

            foreach (long aid in linkedAlertIds)
            {
                using var linkCmd = conn.CreateCommand();
                linkCmd.Transaction = tx;
                linkCmd.CommandText = """
                    UPDATE incoming_wallet_alerts
                    SET status = 'LinkedToSale', linked_sale_id = @sid, note = @nt
                    WHERE id = @aid AND status = 'Unassigned';
                    """;
                linkCmd.Parameters.AddWithValue("@sid", saleId);
                linkCmd.Parameters.AddWithValue("@nt", $"Vinculado a {docNumber}");
                linkCmd.Parameters.AddWithValue("@aid", aid);
                if (linkCmd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Conflicto concurrente al vincular pago de Lex Alerts.");
            }

            if (creditCents > 0 && req.CustomerCreditId.HasValue)
            {
                using var updCred = conn.CreateCommand();
                updCred.Transaction = tx;
                updCred.CommandText = "UPDATE customers_credit SET balance_cents = balance_cents + @add, updated_at_ms = @now WHERE id = @cid;";
                updCred.Parameters.AddWithValue("@add", creditCents);
                updCred.Parameters.AddWithValue("@now", nowMs);
                updCred.Parameters.AddWithValue("@cid", req.CustomerCreditId.Value);
                updCred.ExecuteNonQuery();

                long newBal;
                using (var getBal = conn.CreateCommand())
                {
                    getBal.Transaction = tx;
                    getBal.CommandText = "SELECT balance_cents FROM customers_credit WHERE id = @cid;";
                    getBal.Parameters.AddWithValue("@cid", req.CustomerCreditId.Value);
                    newBal = Convert.ToInt64(getBal.ExecuteScalar());
                }

                using var insLed = conn.CreateCommand();
                insLed.Transaction = tx;
                insLed.CommandText = """
                    INSERT INTO credit_ledger(customer_id, entry_type, delta_cents, balance_after_cents, note, actor_username, created_at_ms)
                    VALUES(@cid, 'SALE', @d, @b, @note, @act, @now);
                    """;
                insLed.Parameters.AddWithValue("@cid", req.CustomerCreditId.Value);
                insLed.Parameters.AddWithValue("@d", creditCents);
                insLed.Parameters.AddWithValue("@b", newBal);
                insLed.Parameters.AddWithValue("@note", $"Venta {docNumber}");
                insLed.Parameters.AddWithValue("@act", actorUsername);
                insLed.Parameters.AddWithValue("@now", nowMs);
                insLed.ExecuteNonQuery();
            }

            // 9. Si el módulo SUNAT está activo y el comprobante es Boleta o Factura, encolar XML UBL 2.1 + QR.
            var sunatCfg = LoadSunatSettingsInsideTx(conn, tx);
            if (settings.Features.EnableSunatModule &&
                sunatCfg.Mode != SunatMode.Disabled &&
                (req.ReceiptType == ReceiptType.Boleta || req.ReceiptType == ReceiptType.Factura))
            {
                var receiptDraft = new SaleReceiptRecord(
                    saleId, docNumber, req.ReceiptType, settings.BaseCurrency,
                    taxBaseCents, totalDiscount, taxIgvCents, finalTotalCents, totalChangeBase, creditCents,
                    customerName, customerDoc, actorDisplay, false, nowMs,
                    computedLines, computedPayments, null, null, null);

                var (xml, hash, qr) = SunatFoundationService.BuildUbl21Envelope(sunatCfg, receiptDraft, settings.IgvPercent);
                using var insQ = conn.CreateCommand();
                insQ.Transaction = tx;
                insQ.CommandText = """
                    INSERT INTO sunat_queue(sale_id, document_number, xml_payload, qr_payload, hash_sha256, status, attempts, updated_at_ms)
                    VALUES(@sid, @dn, @xml, @qr, @hash, 'PENDING_SEND', 0, @now);
                    """;
                insQ.Parameters.AddWithValue("@sid", saleId);
                insQ.Parameters.AddWithValue("@dn", docNumber);
                insQ.Parameters.AddWithValue("@xml", xml);
                insQ.Parameters.AddWithValue("@qr", qr);
                insQ.Parameters.AddWithValue("@hash", hash);
                insQ.Parameters.AddWithValue("@now", nowMs);
                insQ.ExecuteNonQuery();

                using var updS = conn.CreateCommand();
                updS.Transaction = tx;
                updS.CommandText = "UPDATE sales SET sunat_hash = @h, sunat_qr = @q, sunat_status = 'PENDING_SEND' WHERE id = @sid;";
                updS.Parameters.AddWithValue("@h", hash);
                updS.Parameters.AddWithValue("@q", qr);
                updS.Parameters.AddWithValue("@sid", saleId);
                updS.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "SALE_COMPLETE", "Sale", saleId.ToString(), $"{docNumber} Total={finalTotalCents}");
            tx.Commit();

            return GetSaleReceiptById(saleId)!;
        }
    }

    public void VoidSale(long saleId, string reason, string actorUsername, PosRole actorRole)
    {
        string cleanReason = TextSanitizer.SanitizeSingleLine(reason, 140);
        if (string.IsNullOrWhiteSpace(cleanReason)) cleanReason = "Anulación autorizada";
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            bool isVoided;
            string docNum;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT is_voided, document_number FROM sales WHERE id = @id;";
                get.Parameters.AddWithValue("@id", saleId);
                using var r = get.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException("Venta no encontrada.");
                isVoided = r.GetInt32(0) == 1;
                docNum = r.GetString(1);
            }

            if (isVoided) throw new InvalidOperationException("La venta ya fue anulada previamente.");

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE sales SET is_voided = 1, void_reason = @rsn WHERE id = @id;";
                upd.Parameters.AddWithValue("@rsn", cleanReason);
                upd.Parameters.AddWithValue("@id", saleId);
                upd.ExecuteNonQuery();
            }

            using (var freeAlert = conn.CreateCommand())
            {
                freeAlert.Transaction = tx;
                freeAlert.CommandText = """
                    UPDATE incoming_wallet_alerts
                    SET status = 'Unassigned', linked_sale_id = NULL, note = @nt
                    WHERE linked_sale_id = @sid AND status = 'LinkedToSale';
                    """;
                freeAlert.Parameters.AddWithValue("@nt", $"Liberado tras anular {docNum}");
                freeAlert.Parameters.AddWithValue("@sid", saleId);
                freeAlert.ExecuteNonQuery();
            }

            // Devolver inventario al Kardex
            var linesToRestore = new List<(long ProductId, long Qty)>();
            using (var itemsCmd = conn.CreateCommand())
            {
                itemsCmd.Transaction = tx;
                itemsCmd.CommandText = "SELECT product_id, deducted_base_units FROM sale_items WHERE sale_id = @sid;";
                itemsCmd.Parameters.AddWithValue("@sid", saleId);
                using var ir = itemsCmd.ExecuteReader();
                while (ir.Read())
                {
                    linesToRestore.Add((ir.GetInt64(0), ir.GetInt64(1)));
                }
            }

            foreach (var (prodId, qty) in linesToRestore)
            {
                var prod = LoadProductInsideTx(conn, tx, prodId);
                if (prod == null) continue;
                long newStock = checked(prod.StockBaseUnits + qty);
                using var updP = conn.CreateCommand();
                updP.Transaction = tx;
                updP.CommandText = "UPDATE products SET stock_base_units = @ns WHERE id = @pid;";
                updP.Parameters.AddWithValue("@ns", newStock);
                updP.Parameters.AddWithValue("@pid", prodId);
                updP.ExecuteNonQuery();

                InsertKardexInternal(conn, tx, prodId, "VOID_RESTORE", qty, newStock, 0L, $"Anulación {docNum}", actorUsername, nowMs);
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "SALE_VOID", "Sale", saleId.ToString(), $"{docNum}: {cleanReason}");
            tx.Commit();
        }
    }

    public SaleReceiptRecord? GetSaleReceiptById(long saleId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, document_number, doc_type, subtotal_cents, discount_cents, tax_igv_cents,
                   total_cents, change_base_cents, balance_credit_cents, customer_name, customer_doc,
                   cashier_display, is_voided, created_at_ms, sunat_hash, sunat_qr, sunat_status
            FROM sales WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", saleId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        Enum.TryParse<ReceiptType>(r.GetString(2), out var rType);
        var settings = GetStoreSettings();

        var lines = new List<ComputedSaleLine>();
        using (var lc = conn.CreateCommand())
        {
            lc.CommandText = """
                SELECT product_id, product_name, presentation_id, presentation_label, mode,
                       units_per_presentation, requested_count, deducted_base_units,
                       unit_price_cents, line_subtotal_cents, estimated_cost_cents
                FROM sale_items WHERE sale_id = @sid;
                """;
            lc.Parameters.AddWithValue("@sid", saleId);
            using var lr = lc.ExecuteReader();
            while (lr.Read())
            {
                Enum.TryParse<SaleLineMode>(lr.GetString(4), out var lm);
                lines.Add(new ComputedSaleLine(
                    lr.GetInt64(0), lr.GetString(1),
                    lr.IsDBNull(2) ? null : lr.GetInt64(2),
                    lr.GetString(3), lm,
                    lr.GetInt64(5), lr.GetInt64(6), lr.GetInt64(7),
                    lr.GetInt64(8), lr.GetInt64(9), lr.GetInt64(10)));
            }
        }

        var payments = new List<ComputedSalePayment>();
        using (var pc = conn.CreateCommand())
        {
            pc.CommandText = """
                SELECT method, currency, tendered_cents, exchange_rate_micros,
                       equivalent_base_cents, applied_base_cents, change_base_cents,
                       COALESCE(verified_source, ''), COALESCE(verification_ref, '')
                FROM sale_payments WHERE sale_id = @sid;
                """;
            pc.Parameters.AddWithValue("@sid", saleId);
            using var pr = pc.ExecuteReader();
            while (pr.Read())
            {
                Enum.TryParse<PaymentMethod>(pr.GetString(0), out var pm);
                Enum.TryParse<CurrencyCode>(pr.GetString(1), out var cur);
                payments.Add(new ComputedSalePayment(
                    pm, cur, pr.GetInt64(2), pr.GetInt64(3),
                    pr.GetInt64(4), pr.GetInt64(5), pr.GetInt64(6),
                    pr.GetString(7) == "LEXALERTS",
                    string.IsNullOrWhiteSpace(pr.GetString(8)) ? null : pr.GetString(8)));
            }
        }

        return new SaleReceiptRecord(
            r.GetInt64(0),
            r.GetString(1),
            rType,
            settings.BaseCurrency,
            r.GetInt64(3),
            r.GetInt64(4),
            r.GetInt64(5),
            r.GetInt64(6),
            r.GetInt64(7),
            r.GetInt64(8),
            r.GetString(9),
            r.GetString(10),
            r.GetString(11),
            r.GetInt32(12) == 1,
            r.GetInt64(13),
            lines,
            payments,
            r.IsDBNull(14) ? null : r.GetString(14),
            r.IsDBNull(15) ? null : r.GetString(15),
            r.IsDBNull(16) ? null : r.GetString(16));
    }

    public IReadOnlyList<SaleReceiptRecord> ListRecentSales(int limit = 50)
    {
        var ids = new List<long>();
        using (var conn = OpenConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id FROM sales ORDER BY id DESC LIMIT @lim;";
            cmd.Parameters.AddWithValue("@lim", Math.Clamp(limit, 1, 200));
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetInt64(0));
        }

        var result = new List<SaleReceiptRecord>(ids.Count);
        foreach (long id in ids)
        {
            var rec = GetSaleReceiptById(id);
            if (rec != null) result.Add(rec);
        }
        return result;
    }

    public ExchangeRateState GetStoredExchangeRate()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT base_currency, quote_currency, buy_micros, sell_micros, source_label, updated_at_ms FROM exchange_rates WHERE id = 1;";
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return new ExchangeRateState(CurrencyCode.PEN, CurrencyCode.USD, 3_740_000L, 3_760_000L, "Referencia", false, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        Enum.TryParse<CurrencyCode>(r.GetString(0), out var baseC);
        Enum.TryParse<CurrencyCode>(r.GetString(1), out var quoteC);
        return new ExchangeRateState(baseC, quoteC, r.GetInt64(2), r.GetInt64(3), r.GetString(4), false, r.GetInt64(5));
    }

    public void SaveExchangeRate(long buyMicros, long sellMicros, string sourceLabel)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE exchange_rates
                SET buy_micros = @b, sell_micros = @s, source_label = @src, updated_at_ms = @now
                WHERE id = 1;
                """;
            cmd.Parameters.AddWithValue("@b", Math.Clamp(buyMicros, 1_000_000L, 15_000_000L));
            cmd.Parameters.AddWithValue("@s", Math.Clamp(sellMicros, 1_000_000L, 15_000_000L));
            cmd.Parameters.AddWithValue("@src", TextSanitizer.SanitizeSingleLine(sourceLabel, 60));
            cmd.Parameters.AddWithValue("@now", nowMs);
            cmd.ExecuteNonQuery();
        }
    }

    public SunatSettings GetSunatSettings()
    {
        using var conn = OpenConnection();
        return LoadSunatSettingsInsideTx(conn, null);
    }

    public void SaveSunatSettings(
        SunatSettings settings,
        string? newSolPassword,
        string? newPfxPassword,
        string? newExternalToken,
        string actorUsername,
        PosRole actorRole)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            string solEnc = "";
            string pfxEnc = "";
            string tokEnc = "";
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT sol_password_enc, pfx_password_enc, external_api_token_enc FROM sunat_config WHERE id = 1;";
                using var r = get.ExecuteReader();
                if (r.Read())
                {
                    solEnc = r.GetString(0);
                    pfxEnc = r.GetString(1);
                    tokEnc = r.GetString(2);
                }
            }

            if (!string.IsNullOrEmpty(newSolPassword)) solEnc = CryptoHelper.ProtectDpapiSecret(newSolPassword);
            if (!string.IsNullOrEmpty(newPfxPassword)) pfxEnc = CryptoHelper.ProtectDpapiSecret(newPfxPassword);
            if (!string.IsNullOrEmpty(newExternalToken)) tokEnc = CryptoHelper.ProtectDpapiSecret(newExternalToken);

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE sunat_config
                    SET mode = @m, environment = @env, ruc = @ruc, legal_name = @ln, trade_name = @tn,
                        ubigeo = @ub, address = @addr, boleta_series = @bs, next_boleta_correlative = @bc,
                        factura_series = @fs, next_factura_correlative = @fc, sol_user = @su,
                        sol_password_enc = @sp, pfx_path = @pp, pfx_password_enc = @ppx,
                        external_api_url = @eu, external_api_token_enc = @et
                    WHERE id = 1;
                    """;
                upd.Parameters.AddWithValue("@m", settings.Mode.ToString());
                upd.Parameters.AddWithValue("@env", settings.Environment.ToString());
                upd.Parameters.AddWithValue("@ruc", TextSanitizer.SanitizeSingleLine(settings.Ruc, 15));
                upd.Parameters.AddWithValue("@ln", TextSanitizer.SanitizeSingleLine(settings.LegalName, 140));
                upd.Parameters.AddWithValue("@tn", TextSanitizer.SanitizeSingleLine(settings.TradeName, 140));
                upd.Parameters.AddWithValue("@ub", TextSanitizer.SanitizeSingleLine(settings.Ubigeo, 10));
                upd.Parameters.AddWithValue("@addr", TextSanitizer.SanitizeSingleLine(settings.Address, 180));
                upd.Parameters.AddWithValue("@bs", TextSanitizer.SanitizeSingleLine(settings.BoletaSeries, 6).ToUpperInvariant());
                upd.Parameters.AddWithValue("@bc", Math.Max(1, settings.NextBoletaCorrelative));
                upd.Parameters.AddWithValue("@fs", TextSanitizer.SanitizeSingleLine(settings.FacturaSeries, 6).ToUpperInvariant());
                upd.Parameters.AddWithValue("@fc", Math.Max(1, settings.NextFacturaCorrelative));
                upd.Parameters.AddWithValue("@su", TextSanitizer.SanitizeSingleLine(settings.SolSecondaryUser, 40));
                upd.Parameters.AddWithValue("@sp", solEnc);
                upd.Parameters.AddWithValue("@pp", string.IsNullOrWhiteSpace(settings.CertificatePfxPath) ? DBNull.Value : settings.CertificatePfxPath);
                upd.Parameters.AddWithValue("@ppx", pfxEnc);
                upd.Parameters.AddWithValue("@eu", string.IsNullOrWhiteSpace(settings.ExternalApiEndpoint) ? DBNull.Value : settings.ExternalApiEndpoint);
                upd.Parameters.AddWithValue("@et", tokEnc);
                upd.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "SUNAT_UPDATE", "SunatConfig", "1", $"mode={settings.Mode}, env={settings.Environment}");
            tx.Commit();
        }
    }

    private static SunatSettings LoadSunatSettingsInsideTx(SqliteConnection conn, SqliteTransaction? tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT mode, environment, ruc, legal_name, trade_name, ubigeo, address,
                   boleta_series, next_boleta_correlative, factura_series, next_factura_correlative,
                   sol_user, sol_password_enc, pfx_path, pfx_password_enc, external_api_url, external_api_token_enc
            FROM sunat_config WHERE id = 1;
            """;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return new SunatSettings(SunatMode.Disabled, SunatEnvironment.Beta, "", "", "", "", "", "B001", 1, "F001", 1, "", false, null, false, null, false);
        }

        Enum.TryParse<SunatMode>(r.GetString(0), out var mode);
        Enum.TryParse<SunatEnvironment>(r.GetString(1), out var env);
        return new SunatSettings(
            mode, env, r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
            r.GetString(7), r.GetInt32(8), r.GetString(9), r.GetInt32(10),
            r.GetString(11), !string.IsNullOrWhiteSpace(r.GetString(12)),
            r.IsDBNull(13) ? null : r.GetString(13), !string.IsNullOrWhiteSpace(r.GetString(14)),
            r.IsDBNull(15) ? null : r.GetString(15), !string.IsNullOrWhiteSpace(r.GetString(16)));
    }

    private ProductItem? LoadProductInsideTx(SqliteConnection conn, SqliteTransaction tx, long productId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, sku, name, category, base_unit, stock_base_units, min_stock_base_units,
                   avg_cost_micros, bulk_price_cents, allow_bulk_weight, allow_money_amount,
                   is_tax_exempt, is_active, image_rel_path
            FROM products WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", productId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        Enum.TryParse<MeasurementUnit>(r.GetString(4), out var unit);
        var pres = new List<ProductPresentation>();
        using (var pc = conn.CreateCommand())
        {
            pc.Transaction = tx;
            pc.CommandText = "SELECT id, product_id, name, units_per_presentation, price_cents, barcode, is_default, allow_fractional FROM product_presentations WHERE product_id = @pid;";
            pc.Parameters.AddWithValue("@pid", productId);
            using var pr = pc.ExecuteReader();
            while (pr.Read())
            {
                pres.Add(new ProductPresentation(pr.GetInt64(0), pr.GetInt64(1), pr.GetString(2), pr.GetInt64(3), pr.GetInt64(4), pr.IsDBNull(5) ? null : pr.GetString(5), pr.GetInt32(6) == 1, pr.GetInt32(7) == 1));
            }
        }

        return new ProductItem(
            r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), unit,
            r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8),
            r.GetInt32(9) == 1, r.GetInt32(10) == 1, r.GetInt32(11) == 1, r.GetInt32(12) == 1,
            r.IsDBNull(13) ? null : r.GetString(13), pres, Array.Empty<ProductBatch>());
    }

    private static long RedeemCouponInsideTx(
        SqliteConnection conn,
        SqliteTransaction tx,
        string rawCode,
        string idempotencyKey,
        long subtotalCents,
        long nowMs)
    {
        string code = TextSanitizer.SanitizeSingleLine(rawCode, 32).ToUpperInvariant();
        long couponId;
        int percentBps;
        long fixedCents;
        int maxUses;
        int usedCount;
        bool active;
        long? expires;

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id, percent_bps, fixed_cents, max_uses, used_count, is_active, expires_at_ms FROM coupons WHERE code = @c;";
            cmd.Parameters.AddWithValue("@c", code);
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                throw new InvalidOperationException($"Cupón '{code}' no existe.");
            couponId = r.GetInt64(0);
            percentBps = r.GetInt32(1);
            fixedCents = r.GetInt64(2);
            maxUses = r.GetInt32(3);
            usedCount = r.GetInt32(4);
            active = r.GetInt32(5) == 1;
            expires = r.IsDBNull(6) ? null : r.GetInt64(6);
        }

        if (!active) throw new InvalidOperationException($"El cupón '{code}' está desactivado.");
        if (expires.HasValue && nowMs > expires.Value) throw new InvalidOperationException($"El cupón '{code}' ha expirado.");
        if (usedCount >= maxUses) throw new InvalidOperationException($"El cupón '{code}' alcanzó su límite de usos.");

        // Garantiza atomicidad contra race-conditions o canjes repetidos con update condicional.
        using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE coupons SET used_count = used_count + 1 WHERE id = @cid AND used_count < max_uses;";
            upd.Parameters.AddWithValue("@cid", couponId);
            if (upd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"El cupón '{code}' ya fue utilizado.");
        }

        using (var red = conn.CreateCommand())
        {
            red.Transaction = tx;
            red.CommandText = "INSERT INTO coupon_redemptions(coupon_id, idempotency_key, redeemed_at_ms) VALUES(@cid, @ik, @now);";
            red.Parameters.AddWithValue("@cid", couponId);
            red.Parameters.AddWithValue("@ik", idempotencyKey);
            red.Parameters.AddWithValue("@now", nowMs);
            red.ExecuteNonQuery();
        }

        long pctDiscount = percentBps > 0 ? checked((long)Math.Round(subtotalCents * (percentBps / 10_000m), 0, MidpointRounding.AwayFromZero)) : 0L;
        return Math.Min(subtotalCents, checked(pctDiscount + fixedCents));
    }

    private static string AllocateDocumentNumberInsideTx(SqliteConnection conn, SqliteTransaction tx, ReceiptType type)
    {
        switch (type)
        {
            case ReceiptType.Boleta:
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT boleta_series, next_boleta_correlative FROM sunat_config WHERE id = 1;";
                using var r = get.ExecuteReader();
                r.Read();
                string series = r.GetString(0);
                int num = r.GetInt32(1);
                r.Close();
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE sunat_config SET next_boleta_correlative = next_boleta_correlative + 1 WHERE id = 1;";
                upd.ExecuteNonQuery();
                return $"{series}-{num:D8}";
            }
            case ReceiptType.Factura:
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT factura_series, next_factura_correlative FROM sunat_config WHERE id = 1;";
                using var r = get.ExecuteReader();
                r.Read();
                string series = r.GetString(0);
                int num = r.GetInt32(1);
                r.Close();
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE sunat_config SET next_factura_correlative = next_factura_correlative + 1 WHERE id = 1;";
                upd.ExecuteNonQuery();
                return $"{series}-{num:D8}";
            }
            case ReceiptType.Proforma:
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT next_proforma_num FROM store_config WHERE id = 1;";
                int num = Convert.ToInt32(get.ExecuteScalar());
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE store_config SET next_proforma_num = next_proforma_num + 1 WHERE id = 1;";
                upd.ExecuteNonQuery();
                return $"PROF-{num:D6}";
            }
            case ReceiptType.Comanda:
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT next_comanda_num FROM store_config WHERE id = 1;";
                int num = Convert.ToInt32(get.ExecuteScalar());
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE store_config SET next_comanda_num = next_comanda_num + 1 WHERE id = 1;";
                upd.ExecuteNonQuery();
                return $"CMD-{num:D6}";
            }
            default:
            {
                using var get = conn.CreateCommand();
                get.Transaction = tx;
                get.CommandText = "SELECT next_nota_num FROM store_config WHERE id = 1;";
                int num = Convert.ToInt32(get.ExecuteScalar());
                using var upd = conn.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE store_config SET next_nota_num = next_nota_num + 1 WHERE id = 1;";
                upd.ExecuteNonQuery();
                return $"NV01-{num:D6}";
            }
        }
    }

    private CashShiftSummary? BuildCashShiftSummary(SqliteConnection conn, long shiftId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, cashier_display, is_open, opened_at_ms, closed_at_ms,
                   opening_pen_cents, opening_usd_cents, manual_in_pen_cents, manual_out_pen_cents
            FROM cash_shifts WHERE id = @sid;
            """;
        cmd.Parameters.AddWithValue("@sid", shiftId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        string cashierDisplay = r.GetString(1);
        bool isOpen = r.GetInt32(2) == 1;
        long opened = r.GetInt64(3);
        long? closed = r.IsDBNull(4) ? null : r.GetInt64(4);
        long openPen = r.GetInt64(5);
        long openUsd = r.GetInt64(6);
        long manualInPen = r.GetInt64(7);
        long manualOutPen = r.GetInt64(8);
        r.Close();

        long cashPenNet = 0, cashUsdTotal = 0, yape = 0, plin = 0, cardTransfer = 0, fiado = 0;
        int salesCount = 0;

        using (var cntCmd = conn.CreateCommand())
        {
            cntCmd.CommandText = "SELECT COUNT(*) FROM sales WHERE shift_id = @sid AND is_voided = 0;";
            cntCmd.Parameters.AddWithValue("@sid", shiftId);
            salesCount = Convert.ToInt32(cntCmd.ExecuteScalar());
        }

        using (var payCmd = conn.CreateCommand())
        {
            payCmd.CommandText = """
                SELECT sp.method, sp.currency, sp.tendered_cents, sp.applied_base_cents, sp.change_base_cents
                FROM sale_payments sp
                INNER JOIN sales s ON s.id = sp.sale_id
                WHERE s.shift_id = @sid AND s.is_voided = 0;
                """;
            payCmd.Parameters.AddWithValue("@sid", shiftId);
            using var pr = payCmd.ExecuteReader();
            while (pr.Read())
            {
                Enum.TryParse<PaymentMethod>(pr.GetString(0), out var m);
                Enum.TryParse<CurrencyCode>(pr.GetString(1), out var cur);
                long tendered = pr.GetInt64(2);
                long appliedBase = pr.GetInt64(3);
                long changeBase = pr.GetInt64(4);

                switch (m)
                {
                    case PaymentMethod.Cash when cur == CurrencyCode.USD:
                        cashUsdTotal = checked(cashUsdTotal + tendered);
                        cashPenNet = checked(cashPenNet - changeBase); // vuelto dado en PEN
                        break;
                    case PaymentMethod.Cash:
                        cashPenNet = checked(cashPenNet + tendered - changeBase);
                        break;
                    case PaymentMethod.Yape:
                        yape = checked(yape + appliedBase);
                        break;
                    case PaymentMethod.Plin:
                        plin = checked(plin + appliedBase);
                        break;
                    case PaymentMethod.Card:
                    case PaymentMethod.BankTransfer:
                        cardTransfer = checked(cardTransfer + appliedBase);
                        break;
                    case PaymentMethod.CreditFiado:
                        fiado = checked(fiado + appliedBase);
                        break;
                }
            }
        }

        long expectedPen = checked(openPen + cashPenNet + manualInPen - manualOutPen);
        long expectedUsd = checked(openUsd + cashUsdTotal);

        return new CashShiftSummary(
            shiftId, cashierDisplay, isOpen, opened, closed,
            openPen, openUsd, cashPenNet, cashUsdTotal, yape, plin, cardTransfer, fiado,
            manualInPen, manualOutPen, expectedPen, expectedUsd, salesCount);
    }
}
