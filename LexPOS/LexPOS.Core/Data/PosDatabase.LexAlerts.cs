using LexPOS.Core.Models;
using LexPOS.Core.Security;
using LexPOS.Core.Services;

namespace LexPOS.Core.Data;

public sealed record LexAlertsLinkConfig(
    bool IsPaired,
    string HostIp,
    int HostPort,
    string DeviceId,
    string PrincipalAlias,
    bool SpeakOnPc,
    bool AutoMatchCheckout,
    long LastSyncMs,
    string PcVoiceName = "auto",
    int PcVoiceRate = 0,
    int PcVoiceVolume = 100,
    bool PcVoiceChime = true,
    string PcVoiceStyle = "Balanced",
    bool PcVoiceCode = true
);

public sealed record IncomingWalletAlert(
    long Id,
    string Fingerprint,
    string WalletId,
    string WalletLabel,
    long AmountCents,
    string SenderName,
    string SecurityCode,
    string DeviceAlias,
    long ReceivedAtMs,
    string Status,
    long? LinkedSaleId,
    long? LinkedFiadoCustomerId,
    string Note
);

public sealed record ShiftLexAlertsComparison(
    long ShiftId,
    long TotalAlertsDigitalCents,
    long TotalVerifiedPosDigitalCents,
    long TotalUnverifiedPosDigitalCents,
    int UnassignedAlertsCount,
    long UnassignedAlertsCents
);

public sealed partial class PosDatabase
{
    public LexAlertsLinkConfig GetLexAlertsConfig()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT is_paired, host_ip, host_port, device_id, principal_alias, speak_on_pc, auto_match_checkout, last_sync_ms,
                   COALESCE(pc_voice_name, 'auto'), COALESCE(pc_voice_rate, 0), COALESCE(pc_voice_volume, 100),
                   COALESCE(pc_voice_chime, 1), COALESCE(pc_voice_style, 'Balanced'), COALESCE(pc_voice_code, 1)
            FROM lexalerts_links WHERE id = 1;
            """;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return new LexAlertsLinkConfig(false, "", 48720, "", "Principal", true, true, 0L);

        return new LexAlertsLinkConfig(
            r.GetInt32(0) == 1,
            r.GetString(1),
            r.GetInt32(2),
            r.GetString(3),
            r.GetString(4),
            r.GetInt32(5) == 1,
            r.GetInt32(6) == 1,
            r.GetInt64(7),
            r.GetString(8),
            Math.Clamp(r.GetInt32(9), -5, 5),
            Math.Clamp(r.GetInt32(10), 10, 100),
            r.GetInt32(11) == 1,
            r.GetString(12),
            r.GetInt32(13) == 1
        );
    }

    internal string GetLexAlertsDecryptedSecret()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT shared_secret_enc FROM lexalerts_links WHERE id = 1;";
        var raw = cmd.ExecuteScalar() as string;
        return CryptoHelper.UnprotectDpapiSecret(raw);
    }

    public void SaveLexAlertsPairing(
        string hostIp,
        int hostPort,
        string deviceId,
        string sharedSecretHex,
        string principalAlias)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string secretEnc = CryptoHelper.ProtectDpapiSecret(sharedSecretHex);
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO lexalerts_links(id, is_paired, host_ip, host_port, device_id, shared_secret_enc, principal_alias, speak_on_pc, auto_match_checkout, last_sync_ms, updated_at_ms)
                    VALUES(1, 1, @ip, @port, @did, @sec, @al, 1, 1, 0, @now)
                    ON CONFLICT(id) DO UPDATE SET
                        is_paired = 1,
                        host_ip = @ip,
                        host_port = @port,
                        device_id = @did,
                        shared_secret_enc = @sec,
                        principal_alias = @al,
                        updated_at_ms = @now;
                    """;
                cmd.Parameters.AddWithValue("@ip", TextSanitizer.SanitizeSingleLine(hostIp, 64));
                cmd.Parameters.AddWithValue("@port", Math.Clamp(hostPort, 1024, 65535));
                cmd.Parameters.AddWithValue("@did", TextSanitizer.SanitizeSingleLine(deviceId, 64));
                cmd.Parameters.AddWithValue("@sec", secretEnc);
                cmd.Parameters.AddWithValue("@al", TextSanitizer.SanitizeSingleLine(principalAlias, 60));
                cmd.Parameters.AddWithValue("@now", now);
                cmd.ExecuteNonQuery();
            }
            AppendAuditInternal(conn, tx, "system", PosRole.Admin, "LEXALERTS_PAIR", "LexAlerts", deviceId, $"Emparejado con {principalAlias} ({hostIp}:{hostPort})");
            tx.Commit();
        }
    }

    public void UpdateLexAlertsEndpoint(string newHostIp, int newPort)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE lexalerts_links SET host_ip = @ip, host_port = @p, updated_at_ms = @now WHERE id = 1;";
            cmd.Parameters.AddWithValue("@ip", TextSanitizer.SanitizeSingleLine(newHostIp, 64));
            cmd.Parameters.AddWithValue("@p", Math.Clamp(newPort, 1024, 65535));
            cmd.Parameters.AddWithValue("@now", now);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateLexAlertsPreferences(
        bool speakOnPc,
        bool autoMatchCheckout,
        string? pcVoiceName = null,
        int? pcVoiceRate = null,
        int? pcVoiceVolume = null,
        bool? pcVoiceChime = null,
        string? pcVoiceStyle = null,
        bool? pcVoiceCode = null)
    {
        var existing = GetLexAlertsConfig();
        string voiceName = string.IsNullOrWhiteSpace(pcVoiceName) ? existing.PcVoiceName : TextSanitizer.SanitizeSingleLine(pcVoiceName, 220);
        int voiceRate = Math.Clamp(pcVoiceRate ?? existing.PcVoiceRate, -5, 5);
        int voiceVol = Math.Clamp(pcVoiceVolume ?? existing.PcVoiceVolume, 10, 100);
        int chimeInt = (pcVoiceChime ?? existing.PcVoiceChime) ? 1 : 0;
        string style = pcVoiceStyle is "Short" or "Balanced" or "Detailed" ? pcVoiceStyle : existing.PcVoiceStyle;
        int codeInt = (pcVoiceCode ?? existing.PcVoiceCode) ? 1 : 0;

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO lexalerts_links(
                    id, speak_on_pc, auto_match_checkout,
                    pc_voice_name, pc_voice_rate, pc_voice_volume, pc_voice_chime, pc_voice_style, pc_voice_code)
                VALUES(1, @sp, @am, @vn, @vr, @vv, @vc, @vs, @vcd)
                ON CONFLICT(id) DO UPDATE SET
                    speak_on_pc = @sp,
                    auto_match_checkout = @am,
                    pc_voice_name = @vn,
                    pc_voice_rate = @vr,
                    pc_voice_volume = @vv,
                    pc_voice_chime = @vc,
                    pc_voice_style = @vs,
                    pc_voice_code = @vcd;
                """;
            cmd.Parameters.AddWithValue("@sp", speakOnPc ? 1 : 0);
            cmd.Parameters.AddWithValue("@am", autoMatchCheckout ? 1 : 0);
            cmd.Parameters.AddWithValue("@vn", string.IsNullOrWhiteSpace(voiceName) ? "auto" : voiceName);
            cmd.Parameters.AddWithValue("@vr", voiceRate);
            cmd.Parameters.AddWithValue("@vv", voiceVol);
            cmd.Parameters.AddWithValue("@vc", chimeInt);
            cmd.Parameters.AddWithValue("@vs", string.IsNullOrWhiteSpace(style) ? "Balanced" : style);
            cmd.Parameters.AddWithValue("@vcd", codeInt);
            cmd.ExecuteNonQuery();
        }
    }

    public void ClearLexAlertsPairing(string actorUsername, PosRole actorRole)
    {
        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE lexalerts_links SET is_paired = 0, shared_secret_enc = '', device_id = '' WHERE id = 1;";
                cmd.ExecuteNonQuery();
            }
            AppendAuditInternal(conn, tx, actorUsername, actorRole, "LEXALERTS_UNPAIR", "LexAlerts", "1", "Desvinculado");
            tx.Commit();
        }
    }

    public (bool Inserted, IncomingWalletAlert Alert) IngestIncomingWalletAlert(
        string fingerprint,
        string walletId,
        string walletLabel,
        long amountCents,
        string senderName,
        string securityCode,
        string deviceAlias,
        long receivedAtMs)
    {
        if (amountCents <= 0)
            throw new ArgumentOutOfRangeException(nameof(amountCents));

        string cleanFp = TextSanitizer.SanitizeSingleLine(fingerprint, 128);
        string cleanWalletId = TextSanitizer.SanitizeSingleLine(walletId, 32);
        string cleanWalletLabel = TextSanitizer.SanitizeSingleLine(walletLabel, 40);
        string cleanSender = TextSanitizer.SanitizeSingleLine(senderName, 100);
        string cleanSec = TextSanitizer.SanitizeSingleLine(securityCode, 24);
        string cleanAlias = TextSanitizer.SanitizeSingleLine(deviceAlias, 50);

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            using (var exists = conn.CreateCommand())
            {
                exists.Transaction = tx;
                exists.CommandText = """
                    SELECT id, fingerprint, wallet_id, wallet_label, amount_cents, sender_name, security_code,
                           device_alias, received_at_ms, status, linked_sale_id, linked_fiado_customer_id, note
                    FROM incoming_wallet_alerts WHERE fingerprint = @fp LIMIT 1;
                    """;
                exists.Parameters.AddWithValue("@fp", cleanFp);
                using var r = exists.ExecuteReader();
                if (r.Read())
                {
                    return (false, ReadAlertRow(r));
                }
            }

            long id;
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO incoming_wallet_alerts(
                        fingerprint, wallet_id, wallet_label, amount_cents, sender_name,
                        security_code, device_alias, received_at_ms, status)
                    VALUES(@fp, @wid, @wl, @amt, @snd, @sc, @al, @ts, 'Unassigned');
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("@fp", cleanFp);
                ins.Parameters.AddWithValue("@wid", cleanWalletId);
                ins.Parameters.AddWithValue("@wl", cleanWalletLabel);
                ins.Parameters.AddWithValue("@amt", amountCents);
                ins.Parameters.AddWithValue("@snd", string.IsNullOrWhiteSpace(cleanSender) ? "Cliente" : cleanSender);
                ins.Parameters.AddWithValue("@sc", cleanSec);
                ins.Parameters.AddWithValue("@al", cleanAlias);
                ins.Parameters.AddWithValue("@ts", receivedAtMs);
                id = Convert.ToInt64(ins.ExecuteScalar());
            }

            using (var updSync = conn.CreateCommand())
            {
                updSync.Transaction = tx;
                updSync.CommandText = "UPDATE lexalerts_links SET last_sync_ms = MAX(last_sync_ms, @ts) WHERE id = 1;";
                updSync.Parameters.AddWithValue("@ts", receivedAtMs);
                updSync.ExecuteNonQuery();
            }

            tx.Commit();
            return (true, new IncomingWalletAlert(
                id, cleanFp, cleanWalletId, cleanWalletLabel, amountCents,
                string.IsNullOrWhiteSpace(cleanSender) ? "Cliente" : cleanSender,
                cleanSec, cleanAlias, receivedAtMs, "Unassigned", null, null, ""
            ));
        }
    }

    public List<IncomingWalletAlert> ListIncomingAlerts(string? statusFilter = null, int limit = 100)
    {
        limit = Math.Clamp(limit, 1, 500);
        var list = new List<IncomingWalletAlert>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, fingerprint, wallet_id, wallet_label, amount_cents, sender_name, security_code,
                   device_alias, received_at_ms, status, linked_sale_id, linked_fiado_customer_id, note
            FROM incoming_wallet_alerts
            WHERE (@st IS NULL OR status = @st)
            ORDER BY received_at_ms DESC, id DESC
            LIMIT @lim;
            """;
        cmd.Parameters.AddWithValue("@st", string.IsNullOrWhiteSpace(statusFilter) ? DBNull.Value : statusFilter);
        cmd.Parameters.AddWithValue("@lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(ReadAlertRow(r));
        }
        return list;
    }

    public IncomingWalletAlert UpdateIncomingAlertAction(
        long alertId,
        string actionStatus,
        long? fiadoCustomerId,
        string? note,
        string actorUsername,
        PosRole actorRole)
    {
        if (actionStatus is not ("IgnoredNonSale" or "Unassigned" or "AppliedToFiado"))
            throw new ArgumentException("Acción sobre alerta inválida.");

        lock (_writeGate)
        {
            using var conn = OpenConnection();
            using var tx = BeginWriteTx(conn);

            IncomingWalletAlert? alert = null;
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = """
                    SELECT id, fingerprint, wallet_id, wallet_label, amount_cents, sender_name, security_code,
                           device_alias, received_at_ms, status, linked_sale_id, linked_fiado_customer_id, note
                    FROM incoming_wallet_alerts WHERE id = @id;
                    """;
                get.Parameters.AddWithValue("@id", alertId);
                using var r = get.ExecuteReader();
                if (r.Read()) alert = ReadAlertRow(r);
            }

            if (alert == null)
                throw new InvalidOperationException("Alerta de pago no encontrada.");
            if (alert.Status == "LinkedToSale" || alert.Status == "AppliedToFiado")
                throw new InvalidOperationException("Esta alerta ya fue conciliada y vinculada.");

            long? appliedFiadoId = null;
            string cleanNote = TextSanitizer.SanitizeSingleLine(note ?? "", 140);

            if (actionStatus == "AppliedToFiado")
            {
                if (!fiadoCustomerId.HasValue || fiadoCustomerId.Value <= 0)
                    throw new ArgumentException("Selecciona el cliente de Fiados para aplicar este abono.");

                long bal;
                using (var fc = conn.CreateCommand())
                {
                    fc.Transaction = tx;
                    fc.CommandText = "SELECT balance_cents FROM customers_credit WHERE id = @cid;";
                    fc.Parameters.AddWithValue("@cid", fiadoCustomerId.Value);
                    var obj = fc.ExecuteScalar();
                    if (obj == null) throw new InvalidOperationException("Cliente fiado no existe.");
                    bal = Convert.ToInt64(obj);
                }

                long applied = Math.Min(bal, alert.AmountCents);
                if (applied <= 0) throw new InvalidOperationException("El cliente no tiene deuda pendiente.");
                long newBal = bal - applied;
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                using (var uc = conn.CreateCommand())
                {
                    uc.Transaction = tx;
                    uc.CommandText = "UPDATE customers_credit SET balance_cents = @nb, updated_at_ms = @now WHERE id = @cid;";
                    uc.Parameters.AddWithValue("@nb", newBal);
                    uc.Parameters.AddWithValue("@now", nowMs);
                    uc.Parameters.AddWithValue("@cid", fiadoCustomerId.Value);
                    uc.ExecuteNonQuery();
                }

                using (var il = conn.CreateCommand())
                {
                    il.Transaction = tx;
                    il.CommandText = """
                        INSERT INTO credit_ledger(customer_id, entry_type, delta_cents, balance_after_cents, note, actor_username, created_at_ms)
                        VALUES(@cid, 'PAYMENT', @d, @nb, @nt, @act, @now);
                        """;
                    il.Parameters.AddWithValue("@cid", fiadoCustomerId.Value);
                    il.Parameters.AddWithValue("@d", -applied);
                    il.Parameters.AddWithValue("@nb", newBal);
                    il.Parameters.AddWithValue("@nt", $"LexAlerts {alert.WalletLabel}: {alert.SenderName} (Cod {alert.SecurityCode})");
                    il.Parameters.AddWithValue("@act", actorUsername);
                    il.Parameters.AddWithValue("@now", nowMs);
                    il.ExecuteNonQuery();
                }

                appliedFiadoId = fiadoCustomerId.Value;
                cleanNote = string.IsNullOrWhiteSpace(cleanNote) ? $"Abonado S/ {applied / 100.0:0.00}" : cleanNote;
            }

            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE incoming_wallet_alerts
                    SET status = @st, linked_fiado_customer_id = @fid, note = @nt
                    WHERE id = @id;
                    """;
                upd.Parameters.AddWithValue("@st", actionStatus);
                upd.Parameters.AddWithValue("@fid", (object?)appliedFiadoId ?? DBNull.Value);
                upd.Parameters.AddWithValue("@nt", cleanNote);
                upd.Parameters.AddWithValue("@id", alertId);
                upd.ExecuteNonQuery();
            }

            AppendAuditInternal(conn, tx, actorUsername, actorRole, "ALERT_" + actionStatus.ToUpperInvariant(), "IncomingAlert", alertId.ToString(), $"{alert.WalletLabel} {PricingAndUnitEngine.FormatMoney(alert.AmountCents)} - {alert.SenderName}");
            tx.Commit();

            return alert with { Status = actionStatus, LinkedFiadoCustomerId = appliedFiadoId, Note = cleanNote };
        }
    }

    public ShiftLexAlertsComparison GetShiftLexAlertsComparison(long shiftId)
    {
        using var conn = OpenConnection();
        long openedAt = 0;
        long closedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using (var sc = conn.CreateCommand())
        {
            sc.CommandText = "SELECT opened_at_ms, closed_at_ms FROM cash_shifts WHERE id = @sid;";
            sc.Parameters.AddWithValue("@sid", shiftId);
            using var r = sc.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Turno no encontrado.");
            openedAt = r.GetInt64(0);
            if (!r.IsDBNull(1)) closedAt = r.GetInt64(1);
        }

        long verifiedPos = 0, unverifiedPos = 0;
        using (var pc = conn.CreateCommand())
        {
            pc.CommandText = """
                SELECT COALESCE(sp.verified_source, ''), COALESCE(SUM(sp.applied_base_cents), 0)
                FROM sale_payments sp
                INNER JOIN sales s ON s.id = sp.sale_id
                WHERE s.shift_id = @sid AND s.is_voided = 0
                  AND sp.method IN ('Yape', 'Plin', 'BankTransfer')
                GROUP BY COALESCE(sp.verified_source, '');
                """;
            pc.Parameters.AddWithValue("@sid", shiftId);
            using var pr = pc.ExecuteReader();
            while (pr.Read())
            {
                if (pr.GetString(0) == "LEXALERTS") verifiedPos += pr.GetInt64(1);
                else unverifiedPos += pr.GetInt64(1);
            }
        }

        long totalAlerts = 0;
        int unassignedCount = 0;
        long unassignedCents = 0;
        using (var ac = conn.CreateCommand())
        {
            ac.CommandText = """
                SELECT status, COUNT(*), COALESCE(SUM(amount_cents), 0)
                FROM incoming_wallet_alerts
                WHERE received_at_ms BETWEEN @a AND @b
                GROUP BY status;
                """;
            ac.Parameters.AddWithValue("@a", openedAt);
            ac.Parameters.AddWithValue("@b", closedAt);
            using var ar = ac.ExecuteReader();
            while (ar.Read())
            {
                string st = ar.GetString(0);
                int cnt = ar.GetInt32(1);
                long sum = ar.GetInt64(2);
                if (st != "IgnoredNonSale")
                    totalAlerts += sum;
                if (st == "Unassigned")
                {
                    unassignedCount += cnt;
                    unassignedCents += sum;
                }
            }
        }

        return new ShiftLexAlertsComparison(shiftId, totalAlerts, verifiedPos, unverifiedPos, unassignedCount, unassignedCents);
    }

    private static IncomingWalletAlert ReadAlertRow(Microsoft.Data.Sqlite.SqliteDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetInt64(4),
        r.GetString(5),
        r.GetString(6),
        r.GetString(7),
        r.GetInt64(8),
        r.GetString(9),
        r.IsDBNull(10) ? null : r.GetInt64(10),
        r.IsDBNull(11) ? null : r.GetInt64(11),
        r.GetString(12)
    );
}
