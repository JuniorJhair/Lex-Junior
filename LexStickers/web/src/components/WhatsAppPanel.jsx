import React, { useState } from 'react';
import { ArrowLeft, Check, Copy, Globe, LogOut, QrCode, RefreshCw, Smartphone } from 'lucide-react';
import { api, getApiBase, setApiBase } from '../api.js';

function formatPairingCode(code) {
  const clean = String(code || '').replace(/[^a-zA-Z0-9]/g, '').toUpperCase();
  if (clean.length === 8) return `${clean.slice(0, 4)}-${clean.slice(4)}`;
  return code || '';
}

export default function WhatsAppPanel({
  serverOnline,
  serverWaking,
  waStatus,
  onRefresh,
  targetJid,
  onChangeTargetJid,
  sendMode,
  onChangeSendMode,
  onGoCreate,
}) {
  const [phoneInput, setPhoneInput] = useState('');
  const [linkMethod, setLinkMethod] = useState(() => {
    if (typeof window !== 'undefined' && window.innerWidth <= 760) return 'code';
    return 'qr';
  });
  const [serverUrlInput, setServerUrlInput] = useState(() => getApiBase());
  const [busy, setBusy] = useState(false);
  const [busyAction, setBusyAction] = useState('');
  const [err, setErr] = useState('');
  const [serverMsg, setServerMsg] = useState('');
  const [copied, setCopied] = useState(false);

  const handleSaveServerUrl = async (e) => {
    e.preventDefault();
    setErr('');
    setServerMsg('');
    try {
      const saved = setApiBase(serverUrlInput);
      setServerUrlInput(saved);
      await onRefresh();
      setServerMsg(
        saved
          ? `Servidor configurado (${saved}). Verificando conexión...`
          : 'URL limpiada. Trabajando en modo web directo.'
      );
    } catch (ex) {
      setErr(ex.message);
    }
  };

  const startQr = async () => {
    setLinkMethod('qr');
    setBusy(true);
    setBusyAction('qr');
    setErr('');
    try {
      await api.waConnect({ forceFresh: true });
      await onRefresh();
    } catch (e) {
      setErr(e.message);
    } finally {
      setBusy(false);
      setBusyAction('');
    }
  };

  const startPairingCode = async (e) => {
    e.preventDefault();
    setLinkMethod('code');
    setBusy(true);
    setBusyAction('code');
    setErr('');
    setCopied(false);
    try {
      await api.waConnect({ phoneNumber: phoneInput, forceFresh: true });
      await onRefresh();
    } catch (e) {
      setErr(e.message);
    } finally {
      setBusy(false);
      setBusyAction('');
    }
  };

  const handleCopyCode = async () => {
    const raw = String(waStatus?.pairingCode || '').replace(/[^a-zA-Z0-9]/g, '');
    if (!raw) return;
    try {
      await navigator.clipboard.writeText(raw);
      setCopied(true);
      setTimeout(() => setCopied(false), 2200);
    } catch {
      setCopied(false);
    }
  };

  const handleLogout = async () => {
    setBusy(true);
    setBusyAction('logout');
    setErr('');
    try {
      await api.waLogout();
      await onRefresh();
    } catch (e) {
      setErr(e.message);
    } finally {
      setBusy(false);
      setBusyAction('');
    }
  };

  const status = waStatus?.status || 'disconnected';
  const effectiveError = err || (status !== 'connected' ? waStatus?.lastError : '');

  return (
    <div className="panel" style={{ maxWidth: 740, margin: '0 auto' }}>
      <div className="panel-title">
        <h2>Conectar WhatsApp para envío directo</h2>
        <button type="button" className="btn btn-sm" onClick={onRefresh} disabled={busy}>
          <RefreshCw size={14} /> Actualizar
        </button>
      </div>

      <p className="muted-text" style={{ marginTop: 0 }}>
        Vincula tu WhatsApp una vez mediante <strong>código de 8 dígitos</strong> (ideal si estás desde tu celular) o con <strong>código QR</strong> (si estás en PC/laptop) para recibir stickers con audio nativo (<code>audioStickerMessage</code>).
      </p>

      {!serverOnline && (
        <div className="alert warn" style={{ marginBottom: 14 }}>
          {serverWaking ? (
            <>
              <strong>⏳ Conectando y despertando servidor gratuito de WhatsApp...</strong>
              <div style={{ marginTop: 4 }}>
                En Render Free puede tardar ~35–50 segundos la primera vez si estaba dormido. En cuanto responda podrás generar tu código o QR aquí mismo.
              </div>
            </>
          ) : (
            <>
              <strong>Servidor gratuito temporalmente inaccesible o despertando:</strong>
              <div style={{ marginTop: 4 }}>
                Pulsa <strong>Actualizar</strong> arriba para reintentar despertar <code>https://lexsticker.onrender.com</code>, o conecta tu propia URL Render abajo.
              </div>
            </>
          )}
        </div>
      )}

      {serverMsg && (
        <div className="alert ok" style={{ marginBottom: 14 }}>
          {serverMsg}
        </div>
      )}

      {effectiveError && (
        <div className="alert err" style={{ marginBottom: 14 }}>
          {effectiveError}
        </div>
      )}

      <form onSubmit={handleSaveServerUrl} className="link-row" style={{ alignItems: 'center', marginBottom: 16 }}>
        <input
          id="lex-server-url"
          name="serverUrl"
          type="url"
          className="input-box"
          placeholder="URL del servidor Render Free (ej. https://lexsticker.onrender.com)"
          value={serverUrlInput}
          onChange={(e) => setServerUrlInput(e.target.value)}
        />
        <button type="submit" className="btn btn-sm" disabled={busy}>
          <Globe size={15} /> Conectar servidor
        </button>
      </form>

      {serverOnline && status === 'connected' ? (
        <div className="alert ok" style={{ marginBottom: 16 }}>
          <div style={{ fontWeight: 700 }}>
            Conectado como: {waStatus.me?.name} ({waStatus.me?.id})
          </div>
          <div style={{ marginTop: 4 }}>
            Todo listo para crear y enviar stickers desde la pestaña <strong>Crear Sticker</strong>.
          </div>
        </div>
      ) : waStatus?.pairingCode ? (
        <div className="alert ok" style={{ marginBottom: 16 }}>
          <div style={{ fontWeight: 700, marginBottom: 6 }}>
            Tu código de 8 dígitos para WhatsApp:
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 12, margin: '8px 0' }}>
            <div style={{ fontSize: 30, fontWeight: 800, letterSpacing: '0.16em', fontFamily: 'monospace' }}>
              {formatPairingCode(waStatus.pairingCode)}
            </div>
            <button type="button" className="btn btn-sm btn-primary" onClick={handleCopyCode}>
              {copied ? <Check size={14} /> : <Copy size={14} />}
              {copied ? 'Copiado' : 'Copiar código'}
            </button>
          </div>
          <div style={{ fontSize: 13, lineHeight: 1.5, marginTop: 8 }}>
            1. Abre <strong>WhatsApp</strong> en tu teléfono → <strong>Dispositivos vinculados</strong> → <strong>Vincular un dispositivo</strong>.<br />
            2. Toca abajo <strong>"Vincular con el número de teléfono"</strong>.<br />
            3. Escribe o pega el código <strong>{formatPairingCode(waStatus.pairingCode)}</strong> y espera unos segundos sin cerrar esta pestaña.
          </div>
        </div>
      ) : status === 'qr' && waStatus?.qrDataUrl ? (
        <div style={{ marginBottom: 16 }}>
          <p style={{ fontWeight: 600, marginBottom: 10 }}>
            Escanea este código en WhatsApp → Dispositivos vinculados → Vincular dispositivo:
          </p>
          <div className="qr-box">
            <img src={waStatus.qrDataUrl} alt="QR de WhatsApp" width={230} height={230} />
          </div>
        </div>
      ) : serverOnline ? (
        <div className="alert warn" style={{ marginBottom: 16 }}>
          Estado actual:{' '}
          <strong>
            {status === 'connecting'
              ? waStatus?.hasSavedSession
                ? 'Sincronizando sesión con WhatsApp...'
                : 'Conectando con WhatsApp...'
              : 'Desconectado'}
          </strong>
          {status !== 'connecting' && '. Elige cómo quieres vincular tu cuenta abajo.'}
        </div>
      ) : null}

      {!serverOnline ? (
        <div className="row-wrap" style={{ marginTop: 8 }}>
          <button type="button" className="btn btn-brand" onClick={onRefresh} disabled={busy}>
            <RefreshCw size={15} /> {serverWaking ? 'Conectando...' : 'Despertar / Reintentar conexión'}
          </button>
          {onGoCreate && (
            <button type="button" className="btn btn-primary" onClick={onGoCreate}>
              <ArrowLeft size={16} /> Volver a Crear Sticker
            </button>
          )}
        </div>
      ) : status !== 'connected' ? (
        <div style={{ display: 'grid', gap: 14, marginTop: 12 }}>
          <div className="seg-switch" role="tablist" aria-label="Método de vinculación">
            <button
              type="button"
              className={linkMethod === 'code' ? 'on' : ''}
              onClick={() => setLinkMethod('code')}
            >
              📱 Código 8 dígitos (celular)
            </button>
            <button
              type="button"
              className={linkMethod === 'qr' ? 'on' : ''}
              onClick={() => setLinkMethod('qr')}
            >
              📷 Código QR (PC)
            </button>
          </div>

          {linkMethod === 'code' ? (
            <div style={{ display: 'grid', gap: 10 }}>
              <div className="muted-text" style={{ fontSize: 13 }}>
                Ingresa tu número completo con <strong>código de país</strong> (sin el signo <code>+</code> ni espacios).
                Ejemplos: <strong>51</strong>999888777 (Perú), <strong>521</strong>5512345678 (México), <strong>549</strong>1112345678 (Argentina), <strong>57</strong>3001234567 (Colombia), <strong>34</strong>600123456 (España).
              </div>
              <form onSubmit={startPairingCode} className="link-row" style={{ alignItems: 'center' }}>
                <input
                  id="lex-wa-phone"
                  name="phoneNumber"
                  type="tel"
                  inputMode="numeric"
                  className="input-box"
                  placeholder="Código país + número (ej. 51999888777)"
                  value={phoneInput}
                  onChange={(e) => setPhoneInput(e.target.value)}
                />
                <button type="submit" className="btn btn-brand" disabled={busy || !phoneInput.trim()}>
                  <Smartphone size={16} />
                  {busyAction === 'code' ? 'Generando código...' : 'Pedir código 8 dígitos'}
                </button>
              </form>
            </div>
          ) : (
            <div style={{ display: 'grid', gap: 10 }}>
              <div className="muted-text" style={{ fontSize: 13 }}>
                Ideal si estás usando una laptop o PC: genera el QR y escanéalo desde la app de WhatsApp de tu celular.
              </div>
              <div className="row-wrap">
                <button type="button" className="btn btn-brand" onClick={startQr} disabled={busy}>
                  <QrCode size={16} />
                  {busyAction === 'qr' ? 'Generando QR...' : 'Generar código QR'}
                </button>
              </div>
            </div>
          )}
        </div>
      ) : (
        <div style={{ display: 'grid', gap: 14, marginTop: 12 }}>
          <div>
            <label htmlFor="lex-wa-target" style={{ display: 'block', fontSize: 13, fontWeight: 600, marginBottom: 6 }}>
              Destino por defecto al pulsar "Enviar por WhatsApp"
            </label>
            <input
              id="lex-wa-target"
              name="targetJid"
              type="text"
              className="input-box"
              style={{ width: '100%' }}
              placeholder="Vacío = Tu propio chat (Mensajes contigo mismo), o número / JID"
              value={targetJid}
              onChange={(e) => onChangeTargetJid(e.target.value)}
            />
            {waStatus?.chats?.length > 0 && (
              <div className="row-wrap" style={{ marginTop: 8 }}>
                {waStatus.chats.slice(0, 6).map((c) => (
                  <button
                    key={c.id}
                    type="button"
                    className={`btn btn-sm ${targetJid === c.id ? 'btn-primary' : ''}`}
                    onClick={() => onChangeTargetJid(c.id)}
                  >
                    {c.name}
                  </button>
                ))}
              </div>
            )}
          </div>

          <div>
            <label htmlFor="lex-wa-sendmode" style={{ display: 'block', fontSize: 13, fontWeight: 600, marginBottom: 6 }}>
              Formato de envío por WhatsApp
            </label>
            <select
              id="lex-wa-sendmode"
              name="sendMode"
              className="input-box"
              style={{ width: '100%' }}
              value={sendMode}
              onChange={(e) => onChangeSendMode(e.target.value)}
            >
              <option value="audioSticker">
                Sticker con audio nativo (audioStickerMessage)
              </option>
              <option value="stickerDirect">
                Sticker directo con pista embebida (stickerMessage + audioMessage)
              </option>
              <option value="dual">
                Sticker + Nota de voz aparte (universal)
              </option>
            </select>
          </div>

          <div className="row-wrap" style={{ marginTop: 4 }}>
            {onGoCreate && (
              <button type="button" className="btn btn-primary" onClick={onGoCreate}>
                <ArrowLeft size={16} /> Ir a Crear Sticker
              </button>
            )}
            <button type="button" className="btn btn-danger" onClick={handleLogout} disabled={busy}>
              <LogOut size={16} /> Cerrar sesión
            </button>
          </div>
        </div>
      )}
    </div>
  );
}
