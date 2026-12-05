using System.Security.Cryptography;
using LexPOS.Core.Data;
using LexPOS.Core.Models;

namespace LexPOS.Core.Security;

public sealed record PosSessionState(
    bool IsAuthenticated,
    string Username,
    string DisplayName,
    PosRole Role,
    bool IsMasterPinElevated,
    long MasterPinExpiresAtMs,
    bool SetupCompleted,
    AccessMode AccessMode
);

/// <summary>
/// Motor de autorización central del backend C#: ninguna vista o acción administrativa
/// confía en el HTML/JS ni en rutas del navegador (/admin).
/// </summary>
public sealed class PosAuthService
{
    private readonly PosDatabase _db;
    private readonly string _bridgeToken;

    private string _activeUsername = "operador";
    private string _activeDisplay = "Operador Directo";
    private PosRole _activeRole = PosRole.Cashier;
    private bool _isUserAuthenticated;
    private long _masterPinElevatedUntilMs;

    public PosAuthService(PosDatabase db)
    {
        _db = db;
        _bridgeToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        RefreshAutoSession();
    }

    public string BridgeToken => _bridgeToken;

    public bool ValidateBridgeToken(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length != _bridgeToken.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(candidate),
            System.Text.Encoding.UTF8.GetBytes(_bridgeToken)
        );
    }

    public void RefreshAutoSession()
    {
        var settings = _db.GetStoreSettings();
        if (!settings.OnboardingCompleted)
        {
            _isUserAuthenticated = false;
            _activeUsername = "setup";
            _activeDisplay = "Configuración Inicial";
            _activeRole = PosRole.Admin;
            return;
        }

        if (settings.AccessMode == AccessMode.DirectNoUsers)
        {
            _isUserAuthenticated = true;
            _activeUsername = "operador";
            _activeDisplay = "Operador Local";
            _activeRole = PosRole.Admin;
        }
        else if (settings.AccessMode == AccessMode.DirectWithMasterPin)
        {
            _isUserAuthenticated = true;
            _activeUsername = "cajero-directo";
            _activeDisplay = "Caja Directa";
            _activeRole = PosRole.Cashier;
        }
        else
        {
            // MultiUserRoles exige login explícito
            if (_activeUsername is "operador" or "cajero-directo" or "setup")
            {
                _isUserAuthenticated = false;
                _activeRole = PosRole.Cashier;
            }
        }
    }

    public PosSessionState GetSessionState()
    {
        var settings = _db.GetStoreSettings();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool pinElevated = _masterPinElevatedUntilMs > now;
        PosRole effectiveRole = ComputeEffectiveRole(settings, now);

        return new PosSessionState(
            _isUserAuthenticated || !settings.OnboardingCompleted,
            _activeUsername,
            _activeDisplay,
            effectiveRole,
            pinElevated,
            pinElevated ? _masterPinElevatedUntilMs : 0,
            settings.OnboardingCompleted,
            settings.AccessMode
        );
    }

    public (bool Success, string? Error) LoginUser(string username, string password)
    {
        var settings = _db.GetStoreSettings();
        if (settings.AccessMode != AccessMode.MultiUserRoles)
            return (false, "El modo actual no utiliza usuarios múltiples.");

        var (ok, user, err) = _db.AuthenticateUserWithThrottle(username, password);
        if (!ok || user == null)
            return (false, err);

        _isUserAuthenticated = true;
        _activeUsername = user.Username;
        _activeDisplay = user.DisplayName;
        _activeRole = user.Role;
        _masterPinElevatedUntilMs = 0;
        return (true, null);
    }

    public void Logout()
    {
        var settings = _db.GetStoreSettings();
        _masterPinElevatedUntilMs = 0;
        if (settings.AccessMode == AccessMode.MultiUserRoles)
        {
            _isUserAuthenticated = false;
            _activeUsername = "";
            _activeDisplay = "";
            _activeRole = PosRole.Cashier;
        }
        else
        {
            RefreshAutoSession();
        }
    }

    public (bool Success, string? Error) UnlockWithMasterPin(string? pin, int minutesValid = 5)
    {
        if (!_db.VerifyMasterPinWithThrottle(pin, out string? error))
            return (false, error);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _masterPinElevatedUntilMs = now + Math.Clamp(minutesValid, 1, 30) * 60_000L;
        return (true, null);
    }

    public void DropMasterPinElevation() => _masterPinElevatedUntilMs = 0;

    public (bool Allowed, int StatusCode, string? Reason) Authorize(PosPermission requiredPermission, string? inlineMasterPin = null)
    {
        var settings = _db.GetStoreSettings();
        if (!settings.OnboardingCompleted)
        {
            return (false, 403, "Completa primero la configuración inicial del negocio.");
        }

        if (!_isUserAuthenticated)
        {
            return (false, 401, "Debes iniciar sesión para realizar esta acción.");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        PosRole effective = ComputeEffectiveRole(settings, now);

        if (RoleMatrixHelper.HasPermission(effective, requiredPermission))
            return (true, 200, null);

        // En DirectWithMasterPin (o si un cajero ingresa el PIN maestro del dueño para una acción puntual)
        if (!string.IsNullOrEmpty(inlineMasterPin))
        {
            if (_db.VerifyMasterPinWithThrottle(inlineMasterPin, out string? pinErr))
            {
                _masterPinElevatedUntilMs = now + 5 * 60_000L;
                return (true, 200, null);
            }
            return (false, 403, pinErr ?? "PIN maestro incorrecto.");
        }

        return (false, 403, $"403 Prohibido: tu rol ({effective}) no tiene permiso para '{requiredPermission}'. Se requiere usuario autorizado o PIN maestro.");
    }

    private PosRole ComputeEffectiveRole(StoreSettings settings, long nowMs)
    {
        if (!settings.OnboardingCompleted)
            return PosRole.Admin;

        if (settings.AccessMode == AccessMode.DirectNoUsers)
            return PosRole.Admin;

        if (_masterPinElevatedUntilMs > nowMs)
            return PosRole.Admin;

        if (settings.AccessMode == AccessMode.DirectWithMasterPin)
            return PosRole.Cashier;

        return _activeRole;
    }
}
