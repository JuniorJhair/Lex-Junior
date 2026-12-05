(() => {
    "use strict";

    const tokenMeta = document.querySelector('meta[name="lexpos-bridge-token"]');
    const BRIDGE_TOKEN = tokenMeta ? tokenMeta.getAttribute("content") || "" : "";
    if (tokenMeta) tokenMeta.remove();

    let nextRpcId = 1;
    const pendingRpc = new Map();

    window.chrome?.webview?.addEventListener("message", (ev) => {
        const msg = ev.data;
        if (!msg) return;
        if (typeof msg.requestId === "number") {
            const entry = pendingRpc.get(msg.requestId);
            if (!entry) return;
            pendingRpc.delete(msg.requestId);
            entry.resolve(msg);
            return;
        }
        if (msg.event === "alertArrived" && msg.data) {
            handlePushAlertArrived(msg.data);
        } else if (msg.event === "barcodeScanned" && msg.data) {
            handlePushBarcodeScanned(msg.data);
        } else if (msg.event === "lexAlertsState" && msg.data) {
            if (appState.boot) {
                appState.boot.lexAlerts = msg.data;
                refreshTopbarAlertsPill();
            }
        }
    });

    function api(action, payload = {}) {
        return new Promise((resolve, reject) => {
            if (!window.chrome?.webview) {
                reject(new Error("WebView2 bridge no disponible."));
                return;
            }
            const requestId = nextRpcId++;
            pendingRpc.set(requestId, { resolve, reject });
            window.chrome.webview.postMessage({
                requestId,
                bridgeToken: BRIDGE_TOKEN,
                action,
                payload
            });
        }).then((res) => {
            if (!res.ok) {
                const err = new Error(res.error || "Error inesperado");
                err.statusCode = res.statusCode;
                throw err;
            }
            return res.data;
        });
    }

    const appState = {
        boot: null,
        route: "/pos",
        wizardStep: 1,
        wizardDraft: null,
        wizardLogoPreview: null,
        products: [],
        creditCustomers: [],
        cart: [],
        posSearch: "",
        posPaperWidth: "Thermal80mm",
        posReceiptType: "NotaVenta",
        posCustomerName: "Público General",
        posCustomerDoc: "",
        posCreditCustomerId: null,
        posCouponCode: "",
        posManualDiscountCents: 0,
        lastReceipt: null,
        practiceMode: false,
        incomingAlerts: [],
        unassignedAlertsCount: 0,
        activeCheckoutAutoMatchCb: null,
        pendingLinkedAlert: null
    };

    const appRoot = document.getElementById("app");
    const modalRoot = document.getElementById("modal-root");
    const toastRoot = document.getElementById("toast-root");

    function el(tag, attrs = {}, ...children) {
        const node = document.createElement(tag);
        for (const [k, v] of Object.entries(attrs || {})) {
            if (v === undefined || v === null) continue;
            if (k === "class") node.className = v;
            else if (k === "text") node.textContent = String(v);
            else if (k.startsWith("on") && typeof v === "function") {
                node.addEventListener(k.slice(2).toLowerCase(), v);
            } else if (k === "checked" || k === "disabled" || k === "selected") {
                node[k] = Boolean(v);
            } else if (k === "value") {
                node.value = String(v);
            } else {
                node.setAttribute(k, String(v));
            }
        }
        for (const ch of children.flat()) {
            if (ch === undefined || ch === null || ch === false) continue;
            node.appendChild(typeof ch === "string" || typeof ch === "number"
                ? document.createTextNode(String(ch))
                : ch);
        }
        return node;
    }

    function clearEl(node) {
        while (node.firstChild) node.removeChild(node.firstChild);
    }

    function toast(msg, kind = "ok") {
        const t = el("div", { class: `toast ${kind}`, text: msg });
        toastRoot.appendChild(t);
        setTimeout(() => t.remove(), 4200);
    }

    function closeModal() {
        appState.activeCheckoutAutoMatchCb = null;
        modalRoot.classList.add("hidden");
        modalRoot.setAttribute("aria-hidden", "true");
        clearEl(modalRoot);
    }

    function showModal(title, bodyBuilder, footerButtons = [], isWide = false) {
        clearEl(modalRoot);
        const box = el("div", { class: `modal-box ${isWide ? "wide" : ""}` },
            el("div", { class: "view-header" },
                el("h2", { style: "margin:0;font-size:17px;", text: title }),
                el("button", { class: "btn-ghost btn-sm", text: "✕", onClick: closeModal })
            ),
            el("div", { id: "modal-body", style: "display:flex;flex-direction:column;gap:12px;" }),
            footerButtons.length ? el("div", { class: "row", style: "justify-content:flex-end;" }, footerButtons) : null
        );
        modalRoot.appendChild(box);
        bodyBuilder(box.querySelector("#modal-body"));
        modalRoot.classList.remove("hidden");
        modalRoot.setAttribute("aria-hidden", "false");
    }

    function money(cents, cur = "PEN") {
        const sym = cur === "USD" ? "US$" : "S/";
        const val = (Number(cents || 0) / 100).toFixed(2);
        return `${sym} ${val}`;
    }

    function formatStock(qty, unit) {
        if (unit === "Gram") return `${(Number(qty) / 1000).toFixed(3)} kg`;
        if (unit === "Milliliter") return `${(Number(qty) / 1000).toFixed(3)} L`;
        if (unit === "Meter") return `${Number(qty)} m`;
        return `${Number(qty)} unid.`;
    }

    function baseUnitDisplayLabel(unit) {
        if (unit === "Gram") return "kg (1000g base)";
        if (unit === "Milliliter") return "L (1000ml base)";
        if (unit === "Meter") return "metros";
        return "unidades";
    }

    function toCents(str) {
        const n = parseFloat(String(str || "0").replace(",", "."));
        if (!Number.isFinite(n) || n < 0) return 0;
        return Math.round(n * 100);
    }

    function toMicros(str) {
        const n = parseFloat(String(str || "0").replace(",", "."));
        if (!Number.isFinite(n) || n < 0) return 0;
        return Math.round(n * 1_000_000);
    }

    function formatDate(ms) {
        if (!ms) return "-";
        return new Date(Number(ms)).toLocaleString("es-PE", {
            day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit"
        });
    }

    async function promptMasterPin(subtitle) {
        return new Promise((resolve) => {
            let resolved = false;
            const pinInput = el("input", { type: "password", placeholder: "Ingresa el PIN Maestro", autocomplete: "off" });
            showModal("Autorización PIN Maestro", (b) => {
                b.appendChild(el("p", { class: "muted", text: subtitle || "Esta operación requiere autorización del dueño / supervisor." }));
                b.appendChild(el("div", { class: "field" }, el("label", { text: "PIN Maestro" }), pinInput));
            }, [
                el("button", { text: "Cancelar", onClick: () => { if (!resolved) { resolved = true; closeModal(); resolve(null); } } }),
                el("button", { class: "btn-primary", text: "Autorizar", onClick: () => { if (!resolved) { resolved = true; const v = pinInput.value; closeModal(); resolve(v); } } })
            ]);
            setTimeout(() => pinInput.focus(), 50);
        });
    }

    function formatChangeDenominationSuggestion(changeCents) {
        if (changeCents <= 0) return "";
        let rem = Math.round(changeCents / 10) * 10;
        const denoms = [
            [20000, "S/200"], [10000, "S/100"], [5000, "S/50"], [2000, "S/20"],
            [1000, "S/10"], [500, "S/5"], [200, "S/2"], [100, "S/1"],
            [50, "S/0.50"], [20, "S/0.20"], [10, "S/0.10"]
        ];
        const parts = [];
        for (const [val, label] of denoms) {
            if (rem >= val) {
                const cnt = Math.floor(rem / val);
                rem -= cnt * val;
                parts.push(`${cnt}× ${label}`);
            }
        }
        return parts.length ? `💡 Vuelto sugerido: ${parts.join(" + ")}` : "";
    }

    async function syncCustomerDisplay(statusText = "En espera", isVerifiedSuccess = false) {
        if (!appState.boot?.settings) return;
        const subtotal = appState.cart.reduce((acc, c) => acc + (c.preview?.lineSubtotalCents || 0), 0);
        const net = Math.max(0, subtotal - (appState.posManualDiscountCents || 0));
        const items = appState.cart.map(c => ({
            title: c.preview.productName,
            subtitle: `${c.preview.presentationLabel} × ${c.preview.requestedCount}`,
            amount: money(c.preview.lineSubtotalCents)
        }));
        try {
            await api("host:updateCustomerDisplay", {
                businessName: appState.boot.settings.businessName,
                statusText,
                isVerifiedSuccess,
                isPracticeMode: appState.practiceMode,
                totalText: money(net),
                items
            });
        } catch { }
    }

    function refreshTopbarAlertsPill() {
        const btn = document.getElementById("topbar-lexalerts-pill");
        if (!btn || !appState.boot) return;
        const la = appState.boot.lexAlerts;
        const pendingCnt = appState.unassignedAlertsCount ?? appState.boot.unassignedAlertsCount ?? 0;
        const badge = pendingCnt > 0 ? ` (${pendingCnt})` : "";
        if (la?.isConnected) {
            btn.className = "pill pill-online";
            btn.textContent = `📱 LexAlerts En línea${badge}`;
        } else if (la?.isPaired) {
            btn.className = "pill pill-warn";
            btn.textContent = `📱 LexAlerts En espera${badge}`;
        } else {
            btn.className = "pill";
            btn.textContent = `📱 Conectar LexAlerts${badge}`;
        }
    }

    async function handlePushAlertArrived(alertObj) {
        appState.incomingAlerts = [alertObj, ...appState.incomingAlerts.filter(a => a.id !== alertObj.id)].slice(0, 80);
        if (alertObj.status === "Unassigned") {
            appState.unassignedAlertsCount = (appState.unassignedAlertsCount || 0) + 1;
        }
        refreshTopbarAlertsPill();
        toast(`📱 ${alertObj.walletLabel} recibido: ${money(alertObj.amountCents)} — ${alertObj.senderName}`);

        if (typeof appState.activeCheckoutAutoMatchCb === "function") {
            await appState.activeCheckoutAutoMatchCb(alertObj);
        } else if (appState.route === "/pos" || appState.route === "/alerts") {
            await renderWorkspaceView();
        }
    }

    async function handlePushBarcodeScanned(evData) {
        const code = String(evData.barcode || "").trim();
        if (!code) return;
        if (appState.route === "/pos") {
            appState.posSearch = code;
            await loadPosCatalog();
            for (const p of appState.products) {
                const mp = (p.presentations || []).find(pr => pr.barcode && pr.barcode.toLowerCase() === code.toLowerCase());
                if (mp) {
                    await addLineFromServerPreview({ productId: p.id, presentationId: mp.id, mode: "Presentation", quantityOrBaseUnits: 1, requestedAmountCents: 0 });
                    appState.posSearch = "";
                    await renderWorkspaceView();
                    return;
                }
            }
            toast(`📷 Código desde teléfono: ${code}`, "ok");
            await renderWorkspaceView();
        } else {
            toast(`📷 Código escaneado desde ${evData.source || "Celular"}: ${code}`);
        }
    }

    async function reloadBootstrap() {
        appState.boot = await api("getBootstrap");
        appState.unassignedAlertsCount = appState.boot.unassignedAlertsCount || 0;
        const st = appState.boot.settings;
        appState.posPaperWidth = st.defaultPaperWidth || "Thermal80mm";
        appState.posReceiptType = st.defaultReceiptType || "NotaVenta";
        renderApp();
    }

    async function loadPosCatalog() {
        const [prods, creds] = await Promise.all([
            api("listProducts", { query: appState.posSearch || null, includeInactive: false }),
            appState.boot.settings.features.enableCreditFiados ? api("listCreditCustomers") : Promise.resolve([])
        ]);
        appState.products = prods || [];
        appState.creditCustomers = creds || [];
    }

    function initWizardDraft() {
        const cur = appState.boot.settings;
        appState.wizardDraft = {
            settings: JSON.parse(JSON.stringify(cur)),
            masterPin: "",
            adminUsername: "admin",
            adminDisplayName: "Administrador",
            adminPassword: "",
            seedStarterCatalog: true
        };
        appState.wizardLogoPreview = appState.boot.logoDataUri || null;
        appState.wizardStep = 1;
    }

    function applyTemplatePresets(tpl) {
        const s = appState.wizardDraft.settings;
        s.template = tpl;
        const f = s.features;
        if (tpl === "GroceryStore") {
            f.enableBulkAndWeight = true; f.enableSellByMoneyAmount = true;
            f.enableCreditFiados = true; f.enableBatchesAndExpiry = false; f.enablePurchasesAndKardex = true;
        } else if (tpl === "Pharmacy") {
            f.enableBulkAndWeight = false; f.enableSellByMoneyAmount = false;
            f.enableBatchesAndExpiry = true; f.enablePurchasesAndKardex = true; f.enableCreditFiados = false;
        } else if (tpl === "Restaurant") {
            f.enableBulkAndWeight = false; f.enableSellByMoneyAmount = false;
            f.enableBatchesAndExpiry = false; f.enableCreditFiados = false; f.enablePurchasesAndKardex = true;
        } else if (tpl === "HardwareStore") {
            f.enableBulkAndWeight = true; f.enableSellByMoneyAmount = false;
            f.enableCreditFiados = true; f.enablePurchasesAndKardex = true;
        } else {
            f.enableBulkAndWeight = true; f.enableSellByMoneyAmount = true;
            f.enableCreditFiados = true; f.enablePurchasesAndKardex = true;
        }
    }

    function renderOnboarding() {
        if (!appState.wizardDraft) initWizardDraft();
        const d = appState.wizardDraft;
        const s = d.settings;
        const f = s.features;

        clearEl(appRoot);
        const card = el("div", { class: "wizard-card" });

        card.appendChild(el("div", { class: "view-header", style: "margin-bottom:12px;" },
            el("div", { class: "row" },
                el("img", { src: appState.wizardLogoPreview || "https://pos.lex.local/pos.png", class: "brand-logo", style: "width:44px;height:44px;" }),
                el("div", {},
                    el("h1", { style: "margin:0;font-size:clamp(17px,1.8vw,21px);", text: "Bienvenido a Lex Junior POS" }),
                    el("div", { class: "muted", text: `Configuración inicial modular • Paso ${appState.wizardStep} de 4 (100% local en tu PC)` })
                )
            ),
            el("span", { class: "pill pill-local", text: "Sin suscripciones • Sin nube obligatoria" })
        ));

        const prog = el("div", { class: "wizard-progress" });
        for (let stepNum = 1; stepNum <= 4; stepNum++) {
            const cls = stepNum < appState.wizardStep ? "done" : (stepNum === appState.wizardStep ? "active" : "");
            prog.appendChild(el("div", { class: `wizard-step-bar ${cls}` }));
        }
        card.appendChild(prog);

        const body = el("div", { style: "display:flex;flex-direction:column;gap:14px;" });

        if (appState.wizardStep === 1) {
            body.appendChild(el("h3", { style: "margin:0;", text: "1. Identidad de tu negocio y Logo propio" }));
            const g = el("div", { class: "grid-2" });
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Nombre del Negocio / Marca *" }),
                el("input", { value: s.businessName, placeholder: "Ej. Bodega Don Pepe / Botica Salud", onInput: (e) => { s.businessName = e.target.value; } })));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "RUC o DNI (opcional)" }),
                el("input", { value: s.rucOrDni, placeholder: "11 dígitos RUC u 8 DNI", onInput: (e) => { s.rucOrDni = e.target.value; } })));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Dirección del local" }),
                el("input", { value: s.address, placeholder: "Av. Principal 123...", onInput: (e) => { s.address = e.target.value; } })));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Teléfono / WhatsApp" }),
                el("input", { value: s.phone, placeholder: "999 888 777", onInput: (e) => { s.phone = e.target.value; } })));
            body.appendChild(g);

            body.appendChild(el("div", { class: "field" }, el("label", { text: "Mensaje al pie del ticket" }),
                el("input", { value: s.footerNote, onInput: (e) => { s.footerNote = e.target.value; } })));

            const fileInput = el("input", { id: "logo-file-input", class: "file-picker-input", type: "file", accept: ".png,.jpg,.jpeg,.bmp,.gif,.webp" });
            const fileNameBadge = el("span", {
                class: "muted",
                text: s.logoRelativePath ? "Logo cargado ✓" : "Sin imagen seleccionada (opcional)"
            });
            fileInput.addEventListener("change", () => {
                const file = fileInput.files?.[0];
                if (!file) return;
                if (file.size > 2 * 1024 * 1024) {
                    toast("El logo no debe superar 2 MB.", "err");
                    return;
                }
                const reader = new FileReader();
                reader.onload = async () => {
                    try {
                        const base64 = String(reader.result).split(",")[1];
                        const res = await api("uploadImage", { target: "logo", fileName: file.name, base64Data: base64 });
                        s.logoRelativePath = res.relativePath;
                        appState.wizardLogoPreview = res.dataUri;
                        toast("Logo validado y guardado como PNG limpio.");
                        renderOnboarding();
                    } catch (err) {
                        toast(err.message, "err");
                    }
                };
                reader.readAsDataURL(file);
            });
            body.appendChild(el("div", { class: "card", style: "background:var(--bg-input);" },
                el("div", { class: "row-wrap", style: "justify-content:space-between;" },
                    el("div", { style: "min-width:220px;flex:1;" },
                        el("div", { style: "font-weight:700;", text: "Subir Logo del Negocio" }),
                        el("div", { class: "muted", text: "Validamos la firma real de la imagen y bloqueamos archivos falsos (.php/.svg/.exe)." })
                    ),
                    el("div", { class: "file-picker-wrap" },
                        fileInput,
                        el("label", { for: "logo-file-input", class: "file-picker-btn", text: "📷 Elegir logo (PNG/JPG)" }),
                        fileNameBadge
                    )
                )
            ));
        }

        if (appState.wizardStep === 2) {
            body.appendChild(el("h3", { style: "margin:0;", text: "2. Giro de negocio y módulos activos (tú decides qué activar)" }));
            const templates = [
                ["GroceryStore", "🛒 Bodega / Minimarket", "Unidad, media/docena, kilos/gramos, S/ 0.50 o S/ 2.80 y fiados."],
                ["Pharmacy", "💊 Farmacia / Botica", "Pastilla, blíster, caja, control de lotes y vencimiento."],
                ["General", "🏪 Comercio General", "Flexible para tienda, bazar o emprendimiento."],
                ["Restaurant", "🍽️ Cafetería / Comida", "Venta rápida y comandas."],
                ["HardwareStore", "🔧 Ferretería / Librería", "Metros, docenas, caja y proformas."]
            ];
            const cgrid = el("div", { class: "choice-grid" });
            for (const [key, label, desc] of templates) {
                const c = el("button", {
                    type: "button",
                    class: `choice-card ${s.template === key ? "selected" : ""}`,
                    onClick: () => { applyTemplatePresets(key); renderOnboarding(); }
                }, el("strong", { text: label }), el("span", { class: "muted", text: desc }));
                cgrid.appendChild(c);
            }
            body.appendChild(cgrid);

            const flagsList = [
                ["enableBulkAndWeight", "Venta a granel / peso (kg, gramos, litros, metros)"],
                ["enableSellByMoneyAmount", "Venta por monto en soles (ej. S/ 0.50 o S/ 2.80 de azúcar)"],
                ["enableBatchesAndExpiry", "Control de Lotes y Fechas de Vencimiento"],
                ["enablePurchasesAndKardex", "Compras a proveedores y Kardex valorizado"],
                ["enableCreditFiados", "Cuentas por cobrar / Fiados"],
                ["enableUsdMultiCurrency", "Aceptar cobros en Dólares (USD) además de Soles (PEN)"],
                ["enableOnlineUsdRateLookup", "Consultar dólar en tiempo real (si no hay red dice 100% Local)"],
                ["enableThermalPrinting", "Ticketera térmica ESC/POS (58mm / 80mm / A4 / A5)"],
                ["enableSunatModule", "Módulo SUNAT opcional (UBL 2.1 + QR + Cola offline)"],
                ["enableAuditLog", "Auditoría con cadena criptográfica SHA-256"],
                ["allowNegativeStock", "Permitir vender aunque el stock esté en 0"]
            ];
            const tgrid = el("div", { class: "grid-2" });
            for (const [k, label] of flagsList) {
                const chk = el("input", { type: "checkbox", checked: f[k] });
                chk.addEventListener("change", () => { f[k] = chk.checked; });
                tgrid.appendChild(el("label", { class: "toggle-row", style: "cursor:pointer;" },
                    el("span", { style: "font-size:12.5px;", text: label }), chk));
            }
            body.appendChild(tgrid);

            const seedChk = el("input", { type: "checkbox", checked: d.seedStarterCatalog });
            seedChk.addEventListener("change", () => { d.seedStarterCatalog = seedChk.checked; });
            body.appendChild(el("label", { class: "toggle-row", style: "cursor:pointer;border-color:var(--accent);" },
                el("span", { text: "Cargar catálogo de ejemplo según el giro elegido (azúcar por S/ o kg, paracetamol por unidad/blíster/caja, gaseosa por docena...)" }), seedChk));
        }

        if (appState.wizardStep === 3) {
            body.appendChild(el("h3", { style: "margin:0;", text: "3. Modo de Acceso y Seguridad" }));
            const modes = [
                ["DirectNoUsers", "⚡ Directo sin usuarios", "Entras directo a vender y configurar sin contraseñas. Ideal para dueño único."],
                ["DirectWithMasterPin", "🔐 Caja directa + PIN Maestro", "Vendes rápido sin login, pero exige PIN para editar precios, anular, dar descuentos o entrar a Ajustes."],
                ["MultiUserRoles", "👥 Usuarios y Roles (Blindado)", "Cada persona entra con su usuario/clave (Admin, Supervisor, Cajero, Almacén). Tablero y rutas /admin restringidas por rol."]
            ];
            const mgrid = el("div", { class: "choice-grid" });
            for (const [key, title, desc] of modes) {
                mgrid.appendChild(el("button", {
                    type: "button",
                    class: `choice-card ${s.accessMode === key ? "selected" : ""}`,
                    onClick: () => { s.accessMode = key; renderOnboarding(); }
                }, el("strong", { text: title }), el("span", { class: "muted", text: desc })));
            }
            body.appendChild(mgrid);

            if (s.accessMode === "DirectWithMasterPin") {
                body.appendChild(el("div", { class: "field" },
                    el("label", { text: "PIN Maestro del Dueño (mínimo 4 caracteres) *" }),
                    el("input", { type: "password", value: d.masterPin, placeholder: "Ej. 4829", onInput: (e) => { d.masterPin = e.target.value; } })
                ));
            } else if (s.accessMode === "MultiUserRoles") {
                const ug = el("div", { class: "grid-3" },
                    el("div", { class: "field" }, el("label", { text: "Usuario Administrador *" }),
                        el("input", { value: d.adminUsername, onInput: (e) => { d.adminUsername = e.target.value; } })),
                    el("div", { class: "field" }, el("label", { text: "Nombre visible" }),
                        el("input", { value: d.adminDisplayName, onInput: (e) => { d.adminDisplayName = e.target.value; } })),
                    el("div", { class: "field" }, el("label", { text: "Contraseña *" }),
                        el("input", { type: "password", value: d.adminPassword, placeholder: "Mín. 4 caracteres", onInput: (e) => { d.adminPassword = e.target.value; } }))
                );
                body.appendChild(ug);
            }
        }

        if (appState.wizardStep === 4) {
            body.appendChild(el("h3", { style: "margin:0;", text: "4. Impresoras, Comprobantes y Tipo de Cambio" }));
            const g = el("div", { class: "grid-2" });

            const receiptSel = el("select", {
                onChange: (e) => { s.defaultReceiptType = e.target.value; }
            },
                el("option", { value: "NotaVenta", text: "Nota de Venta (Interna)", selected: s.defaultReceiptType === "NotaVenta" }),
                el("option", { value: "Boleta", text: "Boleta de Venta", selected: s.defaultReceiptType === "Boleta" }),
                el("option", { value: "Factura", text: "Factura", selected: s.defaultReceiptType === "Factura" })
            );
            const paperSel = el("select", {
                onChange: (e) => { s.defaultPaperWidth = e.target.value; }
            },
                el("option", { value: "Thermal80mm", text: "Ticketera 80 mm (48 col)", selected: s.defaultPaperWidth === "Thermal80mm" }),
                el("option", { value: "Thermal58mm", text: "Ticketera 58 mm (32 col)", selected: s.defaultPaperWidth === "Thermal58mm" }),
                el("option", { value: "PageA4", text: "Hoja A4 (Impresora / PDF)", selected: s.defaultPaperWidth === "PageA4" }),
                el("option", { value: "PageA5", text: "Media Hoja A5", selected: s.defaultPaperWidth === "PageA5" })
            );

            const printers = appState.boot.printers || [];
            const printerSel = el("select", { onChange: (e) => { s.defaultPrinterName = e.target.value; } },
                el("option", { value: "", text: "(Elegir al imprimir / Vista previa PDF)", selected: !s.defaultPrinterName }),
                ...printers.map(p => el("option", { value: p, text: p, selected: s.defaultPrinterName === p }))
            );

            g.appendChild(el("div", { class: "field" }, el("label", { text: "Comprobante por defecto" }), receiptSel));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Formato / Tamaño de papel" }), paperSel));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Impresora Windows para ESC/POS directo" }), printerSel));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Tasa USD respaldo offline (PEN por 1 USD)" }),
                el("input", {
                    value: (s.manualUsdRateMicros / 1_000_000).toFixed(2),
                    onInput: (e) => { s.manualUsdRateMicros = Math.max(1_000_000, toMicros(e.target.value)); }
                })));
            body.appendChild(g);

            const igvChk = el("input", { type: "checkbox", checked: s.enableTaxIgvBreakdown });
            igvChk.addEventListener("change", () => { s.enableTaxIgvBreakdown = igvChk.checked; });
            body.appendChild(el("label", { class: "toggle-row", style: "cursor:pointer;" },
                el("span", { text: "Desglosar IGV (18%) en comprobantes y tickets" }), igvChk));
        }

        card.appendChild(body);

        const navRow = el("div", { class: "row", style: "justify-content:space-between;margin-top:22px;padding-top:16px;border-top:1px solid var(--border);" },
            el("button", {
                text: "← Anterior",
                disabled: appState.wizardStep === 1,
                onClick: () => { appState.wizardStep--; renderOnboarding(); }
            }),
            appState.wizardStep < 4
                ? el("button", {
                    class: "btn-primary",
                    text: "Siguiente →",
                    onClick: () => {
                        if (appState.wizardStep === 1 && !s.businessName.trim()) {
                            toast("Ingresa el nombre de tu negocio.", "err");
                            return;
                        }
                        appState.wizardStep++;
                        renderOnboarding();
                    }
                })
                : el("button", {
                    class: "btn-emerald",
                    text: "Finalizar y Empezar a Vender ✓",
                    onClick: async () => {
                        try {
                            await api("completeOnboarding", d);
                            toast("¡Lex Junior POS configurado y listo!");
                            appState.route = "/pos";
                            await reloadBootstrap();
                        } catch (err) {
                            toast(err.message, "err");
                        }
                    }
                })
        );
        card.appendChild(navRow);
        appRoot.appendChild(el("div", { class: "center-wrap" }, card));
    }

    function renderLogin() {
        const s = appState.boot.settings;
        clearEl(appRoot);
        const userIn = el("input", { placeholder: "Usuario", autocomplete: "off" });
        const passIn = el("input", { type: "password", placeholder: "Contraseña", autocomplete: "off" });
        const errBox = el("div", { class: "pill pill-danger hidden", style: "width:100%;justify-content:center;" });

        const doLogin = async () => {
            errBox.classList.add("hidden");
            try {
                await api("login", { username: userIn.value, password: passIn.value });
                await reloadBootstrap();
            } catch (err) {
                errBox.textContent = err.message;
                errBox.classList.remove("hidden");
            }
        };

        passIn.addEventListener("keydown", (e) => { if (e.key === "Enter") doLogin(); });

        const card = el("div", { class: "login-card", style: "display:flex;flex-direction:column;gap:14px;" },
            el("div", { class: "row" },
                el("img", { src: appState.boot.logoDataUri || "https://pos.lex.local/pos.png", class: "brand-logo", style: "width:44px;height:44px;" }),
                el("div", {},
                    el("h2", { style: "margin:0;font-size:18px;", text: s.businessName }),
                    el("div", { class: "muted", text: "Control de acceso por roles • Local" })
                )
            ),
            errBox,
            el("div", { class: "field" }, el("label", { text: "Usuario" }), userIn),
            el("div", { class: "field" }, el("label", { text: "Contraseña" }), passIn),
            el("button", { class: "btn-primary", text: "Iniciar Sesión", onClick: doLogin }),
            el("div", { class: "muted", style: "text-align:center;", text: "Bloqueo automático ante 5 intentos fallidos." })
        );
        appRoot.appendChild(el("div", { class: "center-wrap" }, card));
        setTimeout(() => userIn.focus(), 50);
    }

    async function navigateTo(route) {
        try {
            await api("navigateRoute", { route });
            appState.route = route;
            await renderWorkspaceView();
        } catch (err) {
            toast(err.message, "err");
        }
    }

    function renderApp() {
        const b = appState.boot;
        if (!b.settings.onboardingCompleted) {
            renderOnboarding();
            return;
        }
        if (b.settings.accessMode === "MultiUserRoles" && !b.session.isAuthenticated) {
            renderLogin();
            return;
        }
        renderShell();
    }

    function renderShell() {
        const { settings, session, exchangeRate, logoDataUri } = appState.boot;
        clearEl(appRoot);

        const fxPill = el("button", {
            class: `pill ${exchangeRate.isOnlineLive ? "pill-online" : "pill-local"}`,
            title: "Clic para actualizar estado del dólar",
            text: exchangeRate.isOnlineLive
                ? `💵 USD S/ ${(exchangeRate.buyRateMicros / 1_000_000).toFixed(2)} • ${exchangeRate.sourceLabel}`
                : `🔒 ${exchangeRate.sourceLabel} (USD ref S/ ${(exchangeRate.buyRateMicros / 1_000_000).toFixed(2)})`,
            onClick: async () => {
                try {
                    const fx = await api("refreshExchangeRate");
                    appState.boot.exchangeRate = fx;
                    toast(fx.isOnlineLive ? "Tipo de cambio actualizado." : "Operando 100% Local sin conexión.");
                    renderShell();
                } catch (err) { toast(err.message, "err"); }
            }
        });

        const alertsPill = el("button", {
            id: "topbar-lexalerts-pill",
            class: "pill",
            title: "Ver pagos recibidos y vincular con Lex Alerts Android",
            onClick: () => navigateTo("/alerts")
        });

        const customerScreenBtn = el("button", {
            class: "btn-sm",
            title: "Abrir ventana Pantalla del Cliente (segundo monitor / mostrador)",
            text: "🖥️ Pantalla Cliente",
            onClick: async () => {
                try {
                    await api("host:openCustomerDisplay");
                    await syncCustomerDisplay("En espera", false);
                } catch (err) { toast(err.message, "err"); }
            }
        });

        const practiceToggleBtn = el("button", {
            class: `btn-sm ${appState.practiceMode ? "pill-warn" : ""}`,
            title: "Modo Simulacro para entrenar sin modificar stock ni caja",
            text: appState.practiceMode ? "🎓 Práctica ON" : "🎓 Práctica",
            onClick: () => {
                appState.practiceMode = !appState.practiceMode;
                toast(appState.practiceMode ? "Modo Práctica activado: las ventas son simuladas." : "Modo Práctica desactivado: ventas reales.");
                renderShell();
                syncCustomerDisplay("En espera", false);
            }
        });

        const topRight = el("div", { class: "topbar-right" }, fxPill, alertsPill, customerScreenBtn, practiceToggleBtn);

        topRight.appendChild(el("span", {
            class: "pill",
            text: `👤 ${session.displayName || session.username} (${session.role})`
        }));

        if (settings.accessMode === "DirectWithMasterPin" || session.role !== "Admin") {
            if (session.isMasterPinElevated) {
                topRight.appendChild(el("button", {
                    class: "pill pill-warn",
                    text: "🔓 Admin temporal (Bloquear)",
                    onClick: async () => { await api("lockPin"); await reloadBootstrap(); }
                }));
            } else {
                topRight.appendChild(el("button", {
                    class: "btn-sm",
                    text: "🔑 PIN Admin",
                    onClick: async () => {
                        const pin = await promptMasterPin("Eleva privilegios temporalmente por 5 minutos:");
                        if (!pin) return;
                        try {
                            await api("unlockPin", { pin, minutes: 5 });
                            toast("Privilegios elevados por 5 minutos.");
                            await reloadBootstrap();
                        } catch (err) { toast(err.message, "err"); }
                    }
                }));
            }
        }

        if (settings.accessMode === "MultiUserRoles") {
            topRight.appendChild(el("button", {
                class: "btn-sm btn-danger",
                text: "Salir",
                onClick: async () => { await api("logout"); appState.cart = []; await reloadBootstrap(); }
            }));
        }

        const topbar = el("header", { class: "topbar" },
            el("div", { class: "brand-box" },
                el("img", { src: logoDataUri || "https://pos.lex.local/pos.png", class: "brand-logo" }),
                el("div", {},
                    el("div", { class: "brand-title", text: settings.businessName }),
                    el("div", { class: "brand-sub", text: settings.rucOrDni ? `RUC/DNI ${settings.rucOrDni} • Lex Junior POS` : "Lex Junior POS • 100% Local" })
                )
            ),
            topRight
        );

        const navDefs = [
            ["/pos", "🧾 Punto de Venta", true],
            ["/alerts", "📱 Lex Alerts (Pagos)", true],
            ["/cash", "💵 Caja y Turno", true],
            ["/products", "📦 Productos", session.role !== "Cashier" || settings.accessMode === "DirectNoUsers"],
            ["/purchases", "🚚 Compras y Kardex", settings.features.enablePurchasesAndKardex && (session.role === "Admin" || session.role === "Supervisor" || session.role === "Warehouse")],
            ["/fiados", "📒 Fiados / Créditos", settings.features.enableCreditFiados],
            ["/reports", "📊 Ventas y Reportes", session.role !== "Cashier" || settings.accessMode === "DirectNoUsers"],
            ["/sunat", "🏛️ SUNAT UBL 2.1", settings.features.enableSunatModule && session.role === "Admin"],
            ["/settings", "⚙️ Negocio y Usuarios", session.role === "Admin"]
        ];

        const sidebar = el("aside", { class: "sidebar" });
        for (const [route, label, visible] of navDefs) {
            if (!visible) continue;
            sidebar.appendChild(el("button", {
                class: `nav-item ${appState.route === route ? "active" : ""}`,
                "data-route": route,
                text: label,
                onClick: () => navigateTo(route)
            }));
        }
        sidebar.appendChild(el("div", { class: "nav-sep" }));
        sidebar.appendChild(el("div", { class: "sidebar-admin-probe", style: "padding:6px 8px;" },
            el("div", { class: "muted", style: "margin-bottom:6px;", text: "Probar ruta protegida:" }),
            el("button", {
                class: "btn-sm",
                style: "width:100%;",
                text: "Ir a /admin",
                onClick: () => navigateTo("/admin")
            })
        ));

        const mainView = el("main", { id: "main-view", class: "main-view" });
        appRoot.appendChild(topbar);
        if (appState.practiceMode) {
            appRoot.appendChild(el("div", { class: "practice-banner" },
                el("span", { text: "🎓 MODO PRÁCTICA / CAJA ESCUELA ACTIVO — Las ventas no modifican inventario, stock ni dinero real de caja." }),
                el("button", { class: "btn-sm", text: "Salir de Práctica", onClick: () => { appState.practiceMode = false; renderShell(); } })
            ));
        }
        appRoot.appendChild(el("div", { class: "workspace" }, sidebar, mainView));
        refreshTopbarAlertsPill();
        renderWorkspaceView();
    }

    async function renderWorkspaceView() {
        const container = document.getElementById("main-view");
        if (!container) return;
        clearEl(container);

        document.querySelectorAll(".sidebar .nav-item").forEach((btn) => {
            const dr = btn.getAttribute("data-route");
            btn.classList.toggle("active", dr === appState.route || (appState.route === "/admin" && dr === "/settings"));
        });

        try {
            if (appState.route === "/pos") await renderPosView(container);
            else if (appState.route === "/alerts") await renderAlertsView(container);
            else if (appState.route === "/cash") await renderCashView(container);
            else if (appState.route === "/products") await renderProductsView(container);
            else if (appState.route === "/purchases") await renderPurchasesView(container);
            else if (appState.route === "/fiados") await renderFiadosView(container);
            else if (appState.route === "/reports") await renderReportsView(container);
            else if (appState.route === "/sunat") await renderSunatView(container);
            else if (appState.route === "/settings" || appState.route === "/admin") await renderAdminSettingsView(container);
        } catch (err) {
            container.appendChild(el("div", { class: "card", style: "border-color:var(--danger);" },
                el("h2", { style: "margin:0;color:#fca5a5;", text: "Acceso / Error" }),
                el("p", { text: err.message })
            ));
        }
    }

    // ==================== 1. POS CAJA ====================
    async function renderPosView(container) {
        await loadPosCatalog();
        const { settings, openShift } = appState.boot;
        let pendingAlerts = [];
        try {
            pendingAlerts = await api("listIncomingAlerts", { statusFilter: "Unassigned", limit: 5 });
            appState.incomingAlerts = pendingAlerts;
            appState.unassignedAlertsCount = pendingAlerts.length;
            refreshTopbarAlertsPill();
        } catch { }

        if (!openShift && !appState.practiceMode) {
            const openPen = el("input", { value: "0.00", placeholder: "0.00" });
            const openUsd = el("input", { value: "0.00", placeholder: "0.00" });
            container.appendChild(el("div", { class: "card", style: "max-width:500px;margin:24px auto;" },
                el("h2", { style: "margin:0 0 8px 0;", text: "Abrir Turno de Caja" }),
                el("p", { class: "muted", text: "Para registrar ventas y cuadrar efectivo Soles / Dólares, abre un turno." }),
                el("div", { class: "grid-2" },
                    el("div", { class: "field" }, el("label", { text: "Fondo inicial Soles (S/)" }), openPen),
                    settings.features.enableUsdMultiCurrency
                        ? el("div", { class: "field" }, el("label", { text: "Fondo inicial Dólares (US$)" }), openUsd)
                        : el("div")
                ),
                el("button", {
                    class: "btn-primary",
                    style: "margin-top:14px;width:100%;",
                    text: "Abrir Caja y Comenzar a Vender",
                    onClick: async () => {
                        try {
                            appState.boot.openShift = await api("openShift", {
                                openingPenCents: toCents(openPen.value),
                                openingUsdCents: toCents(openUsd.value)
                            });
                            toast("Caja abierta correctamente.");
                            await renderPosView(container);
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            ));
            return;
        }

        const split = el("div", { class: "pos-split" });
        const leftCol = el("div", { class: "pos-catalog-col" });

        if (pendingAlerts.length > 0) {
            const topAlert = pendingAlerts[0];
            leftCol.appendChild(el("div", { class: "live-alert-banner" },
                el("div", {},
                    el("strong", { style: "color:#6ee7b7;", text: `📲 ${topAlert.walletLabel} recibido: ${money(topAlert.amountCents)}` }),
                    el("div", { class: "muted", text: `${topAlert.senderName}${topAlert.securityCode ? " • Cód " + topAlert.securityCode : ""} (${pendingAlerts.length} pendiente${pendingAlerts.length > 1 ? "s" : ""})` })
                ),
                el("div", { class: "row-wrap", style: "gap:6px;" },
                    appState.cart.length > 0 ? el("button", {
                        class: "btn-emerald btn-sm",
                        text: "✔ Cobrar y Vincular",
                        onClick: () => {
                            const net = Math.max(0, appState.cart.reduce((a, c) => a + c.preview.lineSubtotalCents, 0) - appState.posManualDiscountCents);
                            openCheckoutModal(net, container, topAlert);
                        }
                    }) : null,
                    el("button", {
                        class: "btn-sm",
                        text: "Bandeja",
                        onClick: () => navigateTo("/alerts")
                    }),
                    el("button", {
                        class: "btn-sm btn-danger",
                        text: "No es venta",
                        onClick: async () => {
                            await api("actionIncomingAlert", { alertId: topAlert.id, actionStatus: "IgnoredNonSale" });
                            toast("Pago archivado como no comercial.");
                            await renderWorkspaceView();
                        }
                    })
                )
            ));
        }

        const searchIn = el("input", {
            placeholder: "Buscar producto o escanear código de barras + Enter...",
            value: appState.posSearch
        });

        const handleScanOrSearch = async () => {
            const q = searchIn.value.trim();
            appState.posSearch = q;
            await loadPosCatalog();
            // Si escaneó un código de barras exacto de presentación o SKU único, agregar directo 1 unidad
            if (q.length >= 4) {
                for (const p of appState.products) {
                    const matchedPres = (p.presentations || []).find(pr => pr.barcode && pr.barcode.toLowerCase() === q.toLowerCase());
                    if (matchedPres) {
                        await addLineFromServerPreview({ productId: p.id, presentationId: matchedPres.id, mode: "Presentation", quantityOrBaseUnits: 1, requestedAmountCents: 0 });
                        searchIn.value = "";
                        appState.posSearch = "";
                        await renderPosView(container);
                        return;
                    }
                }
            }
            renderProductGrid(grid);
        };

        searchIn.addEventListener("keydown", (e) => { if (e.key === "Enter") handleScanOrSearch(); });
        leftCol.appendChild(el("div", { class: "pos-search-bar" },
            searchIn,
            el("button", { text: "Buscar", onClick: handleScanOrSearch })
        ));

        const grid = el("div", { class: "product-grid" });
        renderProductGrid(grid);
        leftCol.appendChild(grid);

        const rightCol = el("div", { class: "pos-cart-col" });
        renderCartPanel(rightCol, container);

        split.appendChild(leftCol);
        split.appendChild(rightCol);
        container.appendChild(split);
    }

    function renderProductGrid(grid) {
        clearEl(grid);
        const q = (appState.posSearch || "").toLowerCase();
        const filtered = q
            ? appState.products.filter(p =>
                p.name.toLowerCase().includes(q) ||
                p.sku.toLowerCase().includes(q) ||
                p.presentations.some(pr => (pr.barcode || "").toLowerCase().includes(q)))
            : appState.products;

        if (!filtered.length) {
            grid.appendChild(el("div", { class: "muted", style: "padding:18px;", text: "No se encontraron productos." }));
            return;
        }

        for (const p of filtered) {
            const defPres = p.presentations.find(x => x.isDefault) || p.presentations[0];
            const card = el("button", {
                class: "product-card",
                onClick: () => openProductSellModal(p)
            },
                el("div", { class: "product-name", text: p.name }),
                el("div", { class: "product-meta" },
                    el("span", { text: p.sku }),
                    el("span", { class: "num", text: formatStock(p.stockBaseUnits, p.baseUnit) })
                ),
                el("div", { class: "row-wrap", style: "justify-content:space-between;align-items:center;" },
                    el("span", {
                        class: "product-price num",
                        text: defPres ? money(defPres.priceCents) : money(p.bulkPricePerDisplayUnitCents)
                    }),
                    el("div", { class: "row-wrap", style: "gap:4px;" },
                        p.presentations.length > 1 ? el("span", { class: "tag-mini", text: `${p.presentations.length} pres.` }) : null,
                        p.allowBulkWeight ? el("span", { class: "tag-mini", text: "Granel" }) : null,
                        p.allowSellByMoneyAmount ? el("span", { class: "tag-mini", text: "Por S/" }) : null
                    )
                )
            );
            grid.appendChild(card);
        }
    }

    async function addLineFromServerPreview(lineReq) {
        try {
            const computed = await api("previewLine", lineReq);
            appState.cart.push({ req: lineReq, preview: computed });
            toast(`Agregado: ${computed.productName} (${computed.presentationLabel})`);
        } catch (err) {
            toast(err.message, "err");
        }
    }

    function openProductSellModal(product) {
        const { features } = appState.boot.settings;
        const canWeight = features.enableBulkAndWeight && product.allowBulkWeight;
        const canMoney = features.enableSellByMoneyAmount && product.allowSellByMoneyAmount;

        let activeTab = product.presentations.length ? "Presentation" : (canWeight ? "BulkWeight" : "MoneyAmount");
        let selectedPresId = (product.presentations.find(x => x.isDefault) || product.presentations[0])?.id || null;
        const qtyInput = el("input", { type: "number", min: "1", step: "1", value: "1" });
        const weightInput = el("input", { type: "number", min: "0.001", step: "0.05", value: "1.000" });
        const moneyInput = el("input", { type: "number", min: "0.10", step: "0.10", value: "0.50" });

        showModal(product.name, (body) => {
            const tabs = el("div", { class: "row-wrap" });
            const contentBox = el("div", { style: "display:flex;flex-direction:column;gap:10px;" });

            const renderBody = () => {
                clearEl(tabs);
                clearEl(contentBox);
                tabs.appendChild(el("button", {
                    class: activeTab === "Presentation" ? "btn-primary btn-sm" : "btn-sm",
                    text: "📦 Presentaciones",
                    onClick: () => { activeTab = "Presentation"; renderBody(); }
                }));
                if (canWeight) {
                    tabs.appendChild(el("button", {
                        class: activeTab === "BulkWeight" ? "btn-primary btn-sm" : "btn-sm",
                        text: `⚖️ Por Peso / Medida (${product.baseUnit === "Gram" ? "kg" : product.baseUnit})`,
                        onClick: () => { activeTab = "BulkWeight"; renderBody(); }
                    }));
                }
                if (canMoney) {
                    tabs.appendChild(el("button", {
                        class: activeTab === "MoneyAmount" ? "btn-primary btn-sm" : "btn-sm",
                        text: "🪙 Por Monto (S/ 0.50, 2.80...)",
                        onClick: () => { activeTab = "MoneyAmount"; renderBody(); }
                    }));
                }

                if (activeTab === "Presentation") {
                    const pList = el("div", { class: "choice-grid" });
                    for (const pr of product.presentations) {
                        pList.appendChild(el("button", {
                            type: "button",
                            class: `choice-card ${selectedPresId === pr.id ? "selected" : ""}`,
                            onClick: () => { selectedPresId = pr.id; renderBody(); }
                        },
                            el("strong", { text: pr.name }),
                            el("span", { class: "product-price num", text: money(pr.priceCents) }),
                            el("span", { class: "muted", text: `Descuenta ${pr.unitsPerPresentation} ${product.baseUnit}` })
                        ));
                    }
                    contentBox.appendChild(pList);
                    contentBox.appendChild(el("div", { class: "field" }, el("label", { text: "Cantidad de presentaciones" }), qtyInput));
                } else if (activeTab === "BulkWeight") {
                    contentBox.appendChild(el("p", {
                        class: "muted",
                        text: `Precio referencial: ${money(product.bulkPricePerDisplayUnitCents)} por ${product.baseUnit === "Gram" ? "1 kg (1000 g)" : product.baseUnit}`
                    }));
                    contentBox.appendChild(el("div", { class: "field" },
                        el("label", { text: product.baseUnit === "Gram" ? "Peso en Kilos (ej. 0.500 = 500 g, 1.250 = 1 kg cuarto)" : "Cantidad" }),
                        weightInput));
                    const presets = el("div", { class: "row-wrap" },
                        [0.25, 0.5, 1.0, 2.0, 5.0].map(w => el("button", {
                            class: "btn-sm", text: `${w} kg`, onClick: () => { weightInput.value = w.toFixed(3); }
                        }))
                    );
                    contentBox.appendChild(presets);
                } else {
                    contentBox.appendChild(el("p", {
                        class: "muted",
                        text: `Precio: ${money(product.bulkPricePerDisplayUnitCents)} por kg/unidad. El sistema calcula cuántos gramos exactos entregar.`
                    }));
                    contentBox.appendChild(el("div", { class: "field" },
                        el("label", { text: "Importe pedido por el cliente (S/)" }), moneyInput));
                    contentBox.appendChild(el("div", { class: "row-wrap" },
                        [0.50, 1.00, 1.50, 2.00, 2.80, 2.90, 5.00, 10.00].map(amt => el("button", {
                            class: "btn-sm coin-btn", text: `S/ ${amt.toFixed(2)}`, onClick: () => { moneyInput.value = amt.toFixed(2); }
                        }))
                    ));
                }
            };

            body.appendChild(el("div", { class: "muted", text: `Stock actual: ${formatStock(product.stockBaseUnits, product.baseUnit)}` }));
            body.appendChild(tabs);
            body.appendChild(contentBox);
            renderBody();
        }, [
            el("button", { text: "Cancelar", onClick: closeModal }),
            el("button", {
                class: "btn-emerald",
                text: "Agregar al carrito",
                onClick: async () => {
                    let req;
                    if (activeTab === "Presentation") {
                        const qty = parseInt(qtyInput.value, 10);
                        if (!qty || qty <= 0) { toast("Cantidad debe ser mayor a 0", "err"); return; }
                        req = { productId: product.id, presentationId: selectedPresId, mode: "Presentation", quantityOrBaseUnits: qty, requestedAmountCents: 0 };
                    } else if (activeTab === "BulkWeight") {
                        const val = parseFloat(String(weightInput.value).replace(",", "."));
                        if (!val || val <= 0) { toast("Peso/cantidad inválida", "err"); return; }
                        const baseUnits = (product.baseUnit === "Gram" || product.baseUnit === "Milliliter")
                            ? Math.round(val * 1000)
                            : Math.round(val);
                        req = { productId: product.id, presentationId: null, mode: "BulkWeight", quantityOrBaseUnits: baseUnits, requestedAmountCents: 0 };
                    } else {
                        const amtCents = toCents(moneyInput.value);
                        if (amtCents < 10) { toast("Mínimo S/ 0.10", "err"); return; }
                        req = { productId: product.id, presentationId: null, mode: "MoneyAmount", quantityOrBaseUnits: 0, requestedAmountCents: amtCents };
                    }
                    await addLineFromServerPreview(req);
                    closeModal();
                    const main = document.getElementById("main-view");
                    if (main) { clearEl(main); await renderPosView(main); }
                }
            })
        ]);
    }

    function renderCartPanel(panel, mainViewContainer) {
        const { settings } = appState.boot;
        clearEl(panel);

        panel.appendChild(el("div", { class: "card-title" },
            el("span", { text: "Ticket actual" }),
            appState.cart.length ? el("button", {
                class: "btn-sm btn-danger", text: "Vaciar",
                onClick: () => { appState.cart = []; renderCartPanel(panel, mainViewContainer); }
            }) : null
        ));

        const list = el("div", { class: "cart-items" });
        let subtotalCents = 0;
        if (!appState.cart.length) {
            list.appendChild(el("div", { class: "muted", style: "text-align:center;padding:30px 10px;", text: "Escanea un código o toca un producto para agregarlo." }));
        } else {
            appState.cart.forEach((item, idx) => {
                subtotalCents += item.preview.lineSubtotalCents;
                list.appendChild(el("div", { class: "cart-row" },
                    el("div", { class: "cart-row-top" },
                        el("div", {},
                            el("strong", { style: "font-size:13px;", text: item.preview.productName }),
                            el("div", { class: "muted", text: `${item.preview.presentationLabel} • x${item.preview.requestedCount}` })
                        ),
                        el("div", { class: "row", style: "gap:6px;" },
                            el("strong", { class: "num", style: "color:var(--emerald);", text: money(item.preview.lineSubtotalCents) }),
                            el("button", { class: "btn-ghost btn-sm", text: "✕", onClick: () => { appState.cart.splice(idx, 1); renderCartPanel(panel, mainViewContainer); } })
                        )
                    )
                ));
            });
        }
        panel.appendChild(list);

        const docSel = el("select", { onChange: (e) => { appState.posReceiptType = e.target.value; } },
            el("option", { value: "NotaVenta", text: "Nota de Venta", selected: appState.posReceiptType === "NotaVenta" }),
            el("option", { value: "Boleta", text: "Boleta Electrónica", selected: appState.posReceiptType === "Boleta" }),
            el("option", { value: "Factura", text: "Factura Electrónica", selected: appState.posReceiptType === "Factura" }),
            el("option", { value: "Proforma", text: "Proforma / Cotización", selected: appState.posReceiptType === "Proforma" }),
            el("option", { value: "Comanda", text: "Comanda", selected: appState.posReceiptType === "Comanda" })
        );
        const widthSel = el("select", { onChange: (e) => { appState.posPaperWidth = e.target.value; } },
            el("option", { value: "Thermal80mm", text: "80 mm", selected: appState.posPaperWidth === "Thermal80mm" }),
            el("option", { value: "Thermal58mm", text: "58 mm", selected: appState.posPaperWidth === "Thermal58mm" }),
            el("option", { value: "PageA4", text: "A4", selected: appState.posPaperWidth === "PageA4" }),
            el("option", { value: "PageA5", text: "A5", selected: appState.posPaperWidth === "PageA5" })
        );

        const custIn = el("input", { value: appState.posCustomerName, placeholder: "Cliente", onInput: (e) => { appState.posCustomerName = e.target.value; } });
        const docIn = el("input", { value: appState.posCustomerDoc, placeholder: "DNI / RUC", onInput: (e) => { appState.posCustomerDoc = e.target.value; } });
        const couponIn = el("input", { value: appState.posCouponCode, placeholder: "Cupón", onInput: (e) => { appState.posCouponCode = e.target.value; } });
        const discIn = el("input", { type: "number", min: "0", step: "0.10", value: (appState.posManualDiscountCents / 100).toFixed(2), placeholder: "Desc S/", onInput: (e) => { appState.posManualDiscountCents = toCents(e.target.value); renderSummary(); } });

        const metaGrid = el("div", { class: "grid-2", style: "gap:7px;" }, docSel, widthSel, custIn, docIn, couponIn, discIn);
        panel.appendChild(metaGrid);

        const summaryBox = el("div", { class: "cart-summary" });
        const renderSummary = () => {
            clearEl(summaryBox);
            const net = Math.max(0, subtotalCents - appState.posManualDiscountCents);
            summaryBox.appendChild(el("div", { class: "row", style: "justify-content:space-between;" },
                el("span", { class: "muted", text: "Subtotal productos" }),
                el("span", { class: "num", text: money(subtotalCents) })
            ));
            if (appState.posManualDiscountCents > 0) {
                summaryBox.appendChild(el("div", { class: "row", style: "justify-content:space-between;" },
                    el("span", { class: "muted", text: "Descuento manual" }),
                    el("span", { class: "num", text: "-" + money(appState.posManualDiscountCents) })
                ));
            }
            summaryBox.appendChild(el("div", { class: "total-big num" },
                el("span", { text: "TOTAL" }),
                el("span", { text: money(net) })
            ));
        };
        renderSummary();
        panel.appendChild(summaryBox);
        syncCustomerDisplay(appState.cart.length ? "Escaneando en caja..." : "En espera", false);

        panel.appendChild(el("button", {
            class: "btn-emerald",
            style: "width:100%;padding:12px;font-size:15px;",
            disabled: !appState.cart.length,
            text: appState.practiceMode
                ? `🎓 Simular Cobro ${money(Math.max(0, subtotalCents - appState.posManualDiscountCents))}`
                : `Cobrar ${money(Math.max(0, subtotalCents - appState.posManualDiscountCents))}`,
            onClick: () => openCheckoutModal(Math.max(0, subtotalCents - appState.posManualDiscountCents), mainViewContainer, null)
        }));
    }

    function openCheckoutModal(estimatedTotalCents, mainViewContainer, preLinkedAlert = null) {
        const { settings, exchangeRate, lexAlerts } = appState.boot;
        const rateMicros = exchangeRate.buyRateMicros || settings.manualUsdRateMicros || 3_750_000;
        const initialMethod = preLinkedAlert
            ? (preLinkedAlert.walletId.toLowerCase().includes("plin") ? "Plin" : "Yape")
            : "Cash";
        const payments = [
            preLinkedAlert
                ? {
                    method: initialMethod,
                    currency: "PEN",
                    tenderedCents: Math.min(preLinkedAlert.amountCents, estimatedTotalCents),
                    linkedAlertId: preLinkedAlert.id,
                    linkedAlertLabel: `${preLinkedAlert.walletLabel} ${money(preLinkedAlert.amountCents)} (${preLinkedAlert.senderName})`
                }
                : { method: "Cash", currency: "PEN", tenderedCents: estimatedTotalCents, linkedAlertId: null, linkedAlertLabel: null }
        ];
        if (preLinkedAlert && preLinkedAlert.amountCents < estimatedTotalCents) {
            payments.push({ method: "Cash", currency: "PEN", tenderedCents: estimatedTotalCents - preLinkedAlert.amountCents, linkedAlertId: null, linkedAlertLabel: null });
        }
        let selectedCreditId = appState.posCreditCustomerId;
        let submitting = false;

        const submitCheckoutNow = async () => {
            if (submitting) return;
            submitting = true;
            try {
                if (appState.practiceMode) {
                    let coveredPen = 0;
                    for (const p of payments) {
                        coveredPen += p.currency === "USD" ? Math.round((p.tenderedCents * rateMicros) / 1_000_000) : p.tenderedCents;
                    }
                    if (coveredPen < estimatedTotalCents) {
                        toast("El pago simulado no cubre el total.", "err");
                        return;
                    }
                    const changePen = Math.max(0, coveredPen - estimatedTotalCents);
                    appState.cart = [];
                    appState.posManualDiscountCents = 0;
                    closeModal();
                    await syncCustomerDisplay("¡Práctica Completada!", true);
                    toast(`🎓 Simulación exitosa! Vuelto: ${money(changePen)} (no afectó inventario ni caja)`);
                    const main = document.getElementById("main-view");
                    if (main) { clearEl(main); await renderPosView(main); }
                    return;
                }

                let pinOverride = null;
                if (appState.posManualDiscountCents > 0 && appState.boot.session.role === "Cashier") {
                    pinOverride = await promptMasterPin("Se aplicó un descuento manual. Ingresa PIN Maestro:");
                    if (!pinOverride) return;
                }
                const idempKey = crypto.randomUUID ? crypto.randomUUID() : `K-${Date.now()}-${Math.random()}`;
                const res = await api("checkout", {
                    idempotencyKey: idempKey,
                    receiptType: appState.posReceiptType,
                    paperWidth: appState.posPaperWidth,
                    customerName: appState.posCustomerName || "Público General",
                    customerDocument: appState.posCustomerDoc || "",
                    customerCreditId: selectedCreditId,
                    couponCode: appState.posCouponCode || null,
                    manualDiscountCents: appState.posManualDiscountCents,
                    masterPinOverride: pinOverride,
                    lines: appState.cart.map(c => c.req),
                    payments: payments.map(p => ({ method: p.method, currency: p.currency, tenderedCents: p.tenderedCents, linkedAlertId: p.linkedAlertId || null }))
                });
                appState.cart = [];
                appState.posCouponCode = "";
                appState.posManualDiscountCents = 0;
                appState.boot.openShift = await api("getOpenShift");
                closeModal();
                await syncCustomerDisplay("¡Pago Verificado!", true);
                showReceiptPostCheckoutModal(res.receipt, res.printableHtml);
                const main = document.getElementById("main-view");
                if (main) { clearEl(main); await renderPosView(main); }
            } catch (err) {
                toast(err.message, "err");
            } finally {
                submitting = false;
            }
        };

        showModal(appState.practiceMode ? `🎓 Simular Cobro ${money(estimatedTotalCents)}` : `Cobrar ${money(estimatedTotalCents)}`, (body) => {
            const payListEl = el("div", { style: "display:flex;flex-direction:column;gap:8px;" });
            const alertsLinkBox = el("div", { style: "display:flex;flex-direction:column;gap:6px;" });
            const statusLine = el("div", { style: "padding:10px;border-radius:9px;background:var(--bg-input);border:1px solid var(--border);" });

            const recomputeFooter = () => {
                clearEl(statusLine);
                let coveredPen = 0;
                for (const p of payments) {
                    if (p.currency === "USD") {
                        coveredPen += Math.round((p.tenderedCents * rateMicros) / 1_000_000);
                    } else {
                        coveredPen += p.tenderedCents;
                    }
                }
                const diff = coveredPen - estimatedTotalCents;
                statusLine.appendChild(el("div", { class: "row", style: "justify-content:space-between;" },
                    el("span", { text: "Total a cobrar:" }), el("strong", { class: "num", text: money(estimatedTotalCents) })
                ));
                statusLine.appendChild(el("div", { class: "row", style: "justify-content:space-between;" },
                    el("span", { text: "Entregado equiv. PEN:" }), el("strong", { class: "num", text: money(coveredPen) })
                ));
                statusLine.appendChild(el("div", { class: "row", style: "justify-content:space-between;margin-top:4px;font-size:15px;" },
                    el("span", { text: diff >= 0 ? "Vuelto al cliente:" : "Falta cubrir:" }),
                    el("strong", {
                        class: "num",
                        style: `color:${diff >= 0 ? "var(--emerald)" : "#fca5a5"};`,
                        text: money(Math.abs(diff))
                    })
                ));
                if (diff >= 10) {
                    const breakdown = formatChangeDenominationSuggestion(diff);
                    if (breakdown) {
                        statusLine.appendChild(el("div", { class: "change-breakdown-box num", text: breakdown }));
                    }
                }
            };

            const renderAlertsQuickLink = () => {
                clearEl(alertsLinkBox);
                const avail = (appState.incomingAlerts || []).filter(a =>
                    a.status === "Unassigned" && !payments.some(p => p.linkedAlertId === a.id)
                );
                if (!avail.length && !lexAlerts?.isConnected) return;
                if (lexAlerts?.isConnected && lexAlerts?.autoMatchCheckout) {
                    alertsLinkBox.appendChild(el("div", {
                        class: "pill pill-online",
                        style: "width:100%;justify-content:center;",
                        text: `⚡ Escuchando LexAlerts: si entra Yape/Plin por ${money(estimatedTotalCents)} se cobrará solo`
                    }));
                }
                if (avail.length > 0) {
                    const list = el("div", { class: "card", style: "padding:9px;background:var(--bg-input);border-color:var(--emerald);" },
                        el("div", { style: "font-weight:700;font-size:12px;color:#6ee7b7;margin-bottom:5px;", text: "Pagos recibidos en LexAlerts listos para vincular:" })
                    );
                    avail.slice(0, 3).forEach(al => {
                        list.appendChild(el("div", { class: "row", style: "justify-content:space-between;margin-top:4px;" },
                            el("span", { style: "font-size:12px;", text: `${al.walletLabel} ${money(al.amountCents)} — ${al.senderName}` }),
                            el("button", {
                                class: "btn-sm btn-emerald",
                                text: "Vincular",
                                onClick: () => {
                                    const method = al.walletId.toLowerCase().includes("plin") ? "Plin" : "Yape";
                                    if (payments.length === 1 && !payments[0].linkedAlertId && al.amountCents >= estimatedTotalCents) {
                                        payments[0] = {
                                            method, currency: "PEN", tenderedCents: al.amountCents,
                                            linkedAlertId: al.id,
                                            linkedAlertLabel: `${al.walletLabel} ${money(al.amountCents)} (${al.senderName})`
                                        };
                                    } else {
                                        payments.unshift({
                                            method, currency: "PEN", tenderedCents: al.amountCents,
                                            linkedAlertId: al.id,
                                            linkedAlertLabel: `${al.walletLabel} ${money(al.amountCents)} (${al.senderName})`
                                        });
                                    }
                                    renderAlertsQuickLink();
                                    renderPayments();
                                }
                            })
                        ));
                    });
                    alertsLinkBox.appendChild(list);
                }
            };

            const renderPayments = () => {
                clearEl(payListEl);
                payments.forEach((p, idx) => {
                    const rowBox = el("div", { class: "card", style: "padding:10px;background:var(--bg-input);" });
                    const mSel = el("select", {
                        disabled: Boolean(p.linkedAlertId),
                        onChange: (e) => { p.method = e.target.value; if (p.method !== "Cash") p.currency = "PEN"; renderPayments(); }
                    },
                        el("option", { value: "Cash", text: "💵 Efectivo", selected: p.method === "Cash" }),
                        el("option", { value: "Yape", text: "📱 Yape", selected: p.method === "Yape" }),
                        el("option", { value: "Plin", text: "💜 Plin", selected: p.method === "Plin" }),
                        el("option", { value: "Card", text: "💳 Tarjeta", selected: p.method === "Card" }),
                        el("option", { value: "BankTransfer", text: "🏦 Transferencia", selected: p.method === "BankTransfer" }),
                        settings.features.enableCreditFiados
                            ? el("option", { value: "CreditFiado", text: "📒 Fiado / Crédito", selected: p.method === "CreditFiado" })
                            : null
                    );

                    const curSel = el("select", {
                        disabled: !settings.features.enableUsdMultiCurrency || p.method !== "Cash" || Boolean(p.linkedAlertId),
                        onChange: (e) => { p.currency = e.target.value; recomputeFooter(); }
                    },
                        el("option", { value: "PEN", text: "PEN (S/)", selected: p.currency === "PEN" }),
                        settings.features.enableUsdMultiCurrency
                            ? el("option", { value: "USD", text: "USD (US$)", selected: p.currency === "USD" })
                            : null
                    );

                    const amtIn = el("input", {
                        type: "number", step: "0.10", min: "0",
                        disabled: Boolean(p.linkedAlertId),
                        value: (p.tenderedCents / 100).toFixed(2),
                        onInput: (e) => { p.tenderedCents = toCents(e.target.value); recomputeFooter(); }
                    });

                    rowBox.appendChild(el("div", { class: "grid-3", style: "gap:7px;" }, mSel, curSel, amtIn));

                    if (p.linkedAlertId) {
                        rowBox.appendChild(el("div", { class: "row", style: "justify-content:space-between;margin-top:6px;" },
                            el("span", { class: "pill pill-online", text: `✓ Verificado LexAlerts: ${p.linkedAlertLabel}` }),
                            el("button", {
                                class: "btn-sm btn-ghost", text: "Desvincular",
                                onClick: () => { p.linkedAlertId = null; p.linkedAlertLabel = null; renderAlertsQuickLink(); renderPayments(); }
                            })
                        ));
                    }

                    if (p.method === "Cash" && p.currency === "PEN" && !p.linkedAlertId) {
                        const coins = el("div", { class: "coin-grid", style: "margin-top:8px;" });
                        [10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000].forEach(c => {
                            coins.appendChild(el("button", {
                                class: "coin-btn num",
                                text: `+${(c / 100).toFixed(2)}`,
                                onClick: () => {
                                    p.tenderedCents += c;
                                    amtIn.value = (p.tenderedCents / 100).toFixed(2);
                                    recomputeFooter();
                                }
                            }));
                        });
                        coins.appendChild(el("button", {
                            class: "coin-btn", style: "border-color:var(--emerald);color:#6ee7b7;",
                            text: "Exacto",
                            onClick: () => {
                                p.tenderedCents = estimatedTotalCents;
                                amtIn.value = (p.tenderedCents / 100).toFixed(2);
                                recomputeFooter();
                            }
                        }));
                        rowBox.appendChild(coins);
                    }

                    if (p.method === "CreditFiado") {
                        const cs = appState.creditCustomers;
                        const cSel = el("select", {
                            style: "margin-top:8px;",
                            onChange: (e) => { selectedCreditId = Number(e.target.value) || null; }
                        },
                            el("option", { value: "", text: "-- Selecciona cliente registrado de Fiados --" }),
                            ...cs.map(c => el("option", { value: c.id, text: `${c.name} (Deuda: ${money(c.balanceCents)})`, selected: selectedCreditId === c.id }))
                        );
                        rowBox.appendChild(cSel);
                    }

                    if (payments.length > 1) {
                        rowBox.appendChild(el("button", {
                            class: "btn-danger btn-sm", style: "margin-top:6px;", text: "Quitar medio de pago",
                            onClick: () => { payments.splice(idx, 1); renderAlertsQuickLink(); renderPayments(); }
                        }));
                    }
                    payListEl.appendChild(rowBox);
                });
                recomputeFooter();
            };

            appState.activeCheckoutAutoMatchCb = async (incomingAlert) => {
                renderAlertsQuickLink();
                if (!lexAlerts?.autoMatchCheckout || submitting || appState.practiceMode) return;
                if (incomingAlert.status === "Unassigned" && incomingAlert.amountCents === estimatedTotalCents) {
                    const method = incomingAlert.walletId.toLowerCase().includes("plin") ? "Plin" : "Yape";
                    payments.length = 0;
                    payments.push({
                        method, currency: "PEN", tenderedCents: incomingAlert.amountCents,
                        linkedAlertId: incomingAlert.id,
                        linkedAlertLabel: `${incomingAlert.walletLabel} ${money(incomingAlert.amountCents)} (${incomingAlert.senderName})`
                    });
                    toast(`⚡ Auto-Match confirmado con ${incomingAlert.walletLabel} (${incomingAlert.senderName})`);
                    await submitCheckoutNow();
                }
            };

            syncCustomerDisplay(`Esperando pago ${money(estimatedTotalCents)}`, false);
            body.appendChild(alertsLinkBox);
            body.appendChild(payListEl);
            body.appendChild(el("button", {
                class: "btn-sm",
                text: "+ Agregar otro medio (Pago mixto)",
                onClick: () => { payments.push({ method: "Yape", currency: "PEN", tenderedCents: 0, linkedAlertId: null, linkedAlertLabel: null }); renderPayments(); }
            }));
            body.appendChild(statusLine);
            renderAlertsQuickLink();
            renderPayments();
        }, [
            el("button", { text: "Cancelar", onClick: closeModal }),
            el("button", {
                class: "btn-emerald",
                text: appState.practiceMode ? "Simular Ticket" : "Confirmar Venta e Imprimir",
                onClick: submitCheckoutNow
            })
        ]);
    }

    function showReceiptPostCheckoutModal(receipt, printableHtml) {
        const { settings } = appState.boot;
        showModal(`Venta Registrada • ${receipt.documentNumber}`, (body) => {
            body.appendChild(el("div", { class: "card", style: "background:var(--bg-input);" },
                el("div", { class: "total-big num" }, el("span", { text: "TOTAL COBRADO" }), el("span", { text: money(receipt.totalCents) })),
                receipt.changeBaseCents > 0
                    ? el("div", { class: "row", style: "justify-content:space-between;margin-top:6px;" },
                        el("span", { text: "Vuelto:" }), el("strong", { class: "num", style: "color:var(--sky);", text: money(receipt.changeBaseCents) }))
                    : null,
                receipt.sunatQrPayload
                    ? el("div", { class: "pill pill-local", style: "margin-top:8px;", text: `SUNAT UBL 2.1 generado (${receipt.sunatStatus})` })
                    : null
            ));
            body.appendChild(el("div", { class: "row-wrap" },
                el("button", {
                    class: "btn-primary",
                    text: "🖨️ Imprimir Ticket Directo (ESC/POS)",
                    onClick: async () => {
                        try {
                            await api("printReceipt", {
                                saleId: receipt.saleId,
                                paperWidth: appState.posPaperWidth,
                                printerName: settings.defaultPrinterName || "",
                                rawEscPos: true
                            });
                            toast("Ticket enviado a impresora térmica.");
                        } catch (err) { toast(err.message, "err"); }
                    }
                }),
                el("button", {
                    class: "btn-emerald",
                    text: "📄 Vista Previa / PDF / Windows Print",
                    onClick: async () => {
                        try {
                            await api("host:openPrintPreview", { html: printableHtml, title: receipt.documentNumber });
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            ));
        }, [el("button", { text: "Cerrar y Nueva Venta", onClick: closeModal })]);
    }

    // ==================== 2. CAJA / TURNO ====================
    async function renderCashView(container) {
        const shift = await api("getOpenShift");
        appState.boot.openShift = shift;
        const shifts = await api("listShifts", { limit: 25 });

        container.appendChild(el("div", { class: "view-header" }, el("h1", { text: "Caja y Turnos" })));

        if (!shift) {
            const p = el("input", { value: "0.00" });
            const u = el("input", { value: "0.00" });
            container.appendChild(el("div", { class: "card", style: "max-width:480px;" },
                el("h3", { style: "margin:0 0 8px 0;", text: "Sin turno activo" }),
                el("div", { class: "grid-2" },
                    el("div", { class: "field" }, el("label", { text: "Soles iniciales (S/)" }), p),
                    el("div", { class: "field" }, el("label", { text: "Dólares iniciales (US$)" }), u)
                ),
                el("button", {
                    class: "btn-primary", style: "margin-top:12px;", text: "Abrir Turno",
                    onClick: async () => {
                        try {
                            await api("openShift", { openingPenCents: toCents(p.value), openingUsdCents: toCents(u.value) });
                            toast("Turno abierto.");
                            await renderWorkspaceView();
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            ));
        } else {
            const kpis = el("div", { class: "grid-4" },
                statCard("Efectivo Esperado PEN", money(shift.expectedDrawerPenCents), "var(--emerald)"),
                statCard("Efectivo Esperado USD", money(shift.expectedDrawerUsdCents, "USD"), "var(--sky)"),
                statCard("Yape + Plin", money(shift.yapeCents + shift.plinCents), "#c084fc"),
                statCard("Tarjeta / Transf. / Fiado", money(shift.cardAndTransferCents + shift.creditFiadoCents), "var(--warn)")
            );
            container.appendChild(kpis);

            try {
                const cmp = await api("getShiftLexAlertsComparison", { shiftId: shift.shiftId });
                container.appendChild(el("div", { class: "card", style: "border-color:rgba(56,189,248,0.4);" },
                    el("div", { class: "card-title", text: "🔍 Arqueo Comparado Anti-Fraude (LexPOS vs Lex Alerts)" }),
                    el("div", { class: "grid-4" },
                        statCard("Alertas recibidas (Teléfono)", money(cmp.totalAlertsDigitalCents), "var(--sky)"),
                        statCard("Verificados LexAlerts en POS", money(cmp.totalVerifiedPosDigitalCents), "var(--emerald)"),
                        statCard("Declarados manualmente (Sin alerta)", money(cmp.totalUnverifiedPosDigitalCents), "var(--warn)"),
                        statCard(`Pagos sin asignar (${cmp.unassignedAlertsCount})`, money(cmp.unassignedAlertsCents), cmp.unassignedAlertsCount > 0 ? "#fca5a5" : "var(--text-muted)")
                    )
                ));
            } catch { }

            const movAmt = el("input", { type: "number", step: "0.10", placeholder: "Monto S/" });
            const movReason = el("input", { placeholder: "Motivo (ej. pago proveedor, sencillo)" });
            const closePen = el("input", { type: "number", step: "0.10", placeholder: "Efectivo contado PEN" });
            const closeUsd = el("input", { type: "number", step: "0.10", value: (shift.expectedDrawerUsdCents / 100).toFixed(2) });

            container.appendChild(el("div", { class: "grid-2" },
                el("div", { class: "card" },
                    el("div", { class: "card-title", text: "Movimientos manuales de caja (PEN)" }),
                    el("div", { class: "grid-2" }, movAmt, movReason),
                    el("div", { class: "row", style: "margin-top:10px;" },
                        el("button", {
                            class: "btn-emerald", text: "+ Ingreso",
                            onClick: async () => {
                                try {
                                    await api("cashMovement", { isCashIn: true, amountCents: toCents(movAmt.value), reason: movReason.value });
                                    toast("Ingreso registrado.");
                                    await renderWorkspaceView();
                                } catch (err) { toast(err.message, "err"); }
                            }
                        }),
                        el("button", {
                            class: "btn-danger", text: "- Egreso / Retiro",
                            onClick: async () => {
                                try {
                                    await api("cashMovement", { isCashIn: false, amountCents: toCents(movAmt.value), reason: movReason.value });
                                    toast("Egreso registrado.");
                                    await renderWorkspaceView();
                                } catch (err) { toast(err.message, "err"); }
                            }
                        })
                    )
                ),
                el("div", { class: "card" },
                    el("div", { class: "card-title", text: "Arqueo y Cierre de Turno" }),
                    el("div", { class: "grid-2" },
                        el("div", { class: "field" }, el("label", { text: "Conteo Soles (S/)" }), closePen),
                        el("div", { class: "field" }, el("label", { text: "Conteo Dólares (US$)" }), closeUsd)
                    ),
                    el("button", {
                        class: "btn-primary", style: "margin-top:10px;width:100%;", text: "Cerrar Caja Ahora",
                        onClick: async () => {
                            try {
                                await api("closeShift", { countedPenCents: toCents(closePen.value), countedUsdCents: toCents(closeUsd.value) });
                                toast("Turno cerrado y archivado.");
                                appState.boot.openShift = null;
                                await renderWorkspaceView();
                            } catch (err) { toast(err.message, "err"); }
                        }
                    })
                )
            ));
        }

        const tbl = el("div", { class: "tbl-wrap" },
            el("table", {},
                el("thead", {}, el("tr", {},
                    el("th", { text: "ID" }), el("th", { text: "Cajero" }), el("th", { text: "Apertura" }),
                    el("th", { text: "Ventas" }), el("th", { text: "Esperado PEN" }), el("th", { text: "Esperado USD" }), el("th", { text: "Estado" })
                )),
                el("tbody", {}, ...shifts.map(s => el("tr", {},
                    el("td", { text: `#${s.shiftId}` }),
                    el("td", { text: s.cashierName }),
                    el("td", { text: formatDate(s.openedAtEpochMs) }),
                    el("td", { class: "num", text: String(s.salesCount) }),
                    el("td", { class: "num", text: money(s.expectedDrawerPenCents) }),
                    el("td", { class: "num", text: money(s.expectedDrawerUsdCents, "USD") }),
                    el("td", {}, el("span", { class: `pill ${s.isOpen ? "pill-online" : ""}`, text: s.isOpen ? "Abierto" : "Cerrado" }))
                )))
            )
        );
        container.appendChild(el("div", { class: "card" }, el("div", { class: "card-title", text: "Historial de turnos" }), tbl));
    }

    function statCard(label, val, color = "var(--text)") {
        return el("div", { class: "card" },
            el("div", { class: "muted", text: label }),
            el("div", { class: "stat-val num", style: `color:${color};`, text: val })
        );
    }

    // ==================== 3. PRODUCTOS Y PRESENTACIONES ====================
    async function renderProductsView(container) {
        const list = await api("listProducts", { query: null, includeInactive: true });
        container.appendChild(el("div", { class: "view-header" },
            el("h1", { text: "Productos, Presentaciones y Excel" }),
            el("div", { class: "row-wrap" },
                el("button", {
                    class: "btn-sm",
                    text: "📥 Plantilla Excel (.xlsx)",
                    onClick: async () => {
                        try {
                            const res = await api("downloadExcelTemplate", {});
                            const saved = await api("host:saveFile", { suggestedFileName: res.suggestedFileName, filter: "Excel (*.xlsx)|*.xlsx", isBase64: true, content: res.base64 });
                            if (!saved.cancelled) toast("Plantilla adaptada a tu giro guardada.");
                        } catch (err) { toast(err.message, "err"); }
                    }
                }),
                el("button", {
                    class: "btn-sm btn-emerald",
                    text: "📤 Migrar / Importar Excel",
                    onClick: () => openExcelMigrationModal()
                }),
                el("button", {
                    class: "btn-sm",
                    text: "📊 Exportar Base (.xlsx)",
                    onClick: async () => {
                        try {
                            const res = await api("exportExcelWorkbook", {});
                            const saved = await api("host:saveFile", { suggestedFileName: res.suggestedFileName, filter: "Excel (*.xlsx)|*.xlsx", isBase64: true, content: res.base64 });
                            if (!saved.cancelled) toast("Base completa exportada a Excel (.xlsx).");
                        } catch (err) { toast(err.message, "err"); }
                    }
                }),
                appState.boot.hasUndoImportSnapshot ? el("button", {
                    class: "btn-sm btn-danger",
                    text: "↩️ Deshacer Importación",
                    onClick: async () => {
                        try {
                            await api("undoLastExcelImport", {});
                            toast("Catálogo restaurado al estado previo a la importación.");
                            await reloadBootstrap();
                        } catch (err) { toast(err.message, "err"); }
                    }
                }) : null,
                el("button", { class: "btn-primary", text: "+ Nuevo Producto", onClick: () => openProductEditorModal(null) })
            )
        ));

        const tbl = el("div", { class: "tbl-wrap" },
            el("table", {},
                el("thead", {}, el("tr", {},
                    el("th", { text: "SKU" }), el("th", { text: "Nombre" }), el("th", { text: "Stock" }),
                    el("th", { text: "Presentaciones y Precios" }), el("th", { text: "Modos" }), el("th", { text: "" })
                )),
                el("tbody", {}, ...list.map(p => el("tr", {},
                    el("td", { text: p.sku }),
                    el("td", { style: "font-weight:700;", text: p.name }),
                    el("td", { class: "num", text: formatStock(p.stockBaseUnits, p.baseUnit) }),
                    el("td", { text: p.presentations.map(pr => `${pr.name} (${pr.unitsPerPresentation}u): ${money(pr.priceCents)}`).join(" | ") }),
                    el("td", { text: [p.allowBulkWeight ? "Granel" : "", p.allowSellByMoneyAmount ? "Por S/" : ""].filter(Boolean).join(", ") || "Estándar" }),
                    el("td", {}, el("button", { class: "btn-sm", text: "Editar", onClick: () => openProductEditorModal(p) }))
                )))
            )
        );
        container.appendChild(tbl);
    }

    function openProductEditorModal(existing) {
        const draft = existing ? JSON.parse(JSON.stringify(existing)) : {
            id: null, sku: "", name: "", category: "General", baseUnit: "Unit",
            stockBaseUnits: 0, minStockBaseUnits: 5, averageCostPerBaseUnitMicros: 0,
            bulkPricePerDisplayUnitCents: 0, allowBulkWeight: false, allowSellByMoneyAmount: false,
            isTaxExempt: false, isActive: true, imageRelativePath: null,
            presentations: [{ id: 0, productId: 0, name: "Unidad", unitsPerPresentation: 1, priceCents: 100, barcode: "", isDefault: true, allowFractional: false }]
        };

        showModal(existing ? `Editar: ${existing.name}` : "Nuevo Producto", (body) => {
            const g = el("div", { class: "grid-2" });
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Nombre *" }), el("input", { value: draft.name, onInput: (e) => { draft.name = e.target.value; } })));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "SKU / Código interno" }), el("input", { value: draft.sku, onInput: (e) => { draft.sku = e.target.value; } })));
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Categoría" }), el("input", { value: draft.category, onInput: (e) => { draft.category = e.target.value; } })));
            const unitSel = el("select", { onChange: (e) => { draft.baseUnit = e.target.value; } },
                ["Unit", "Gram", "Milliliter", "Meter"].map(u => el("option", { value: u, text: baseUnitDisplayLabel(u), selected: draft.baseUnit === u }))
            );
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Unidad base" }), unitSel));

            if (!existing) {
                g.appendChild(el("div", { class: "field" }, el("label", { text: "Stock inicial (en unidad base: unidades o gramos)" }),
                    el("input", { type: "number", value: draft.stockBaseUnits, onInput: (e) => { draft.stockBaseUnits = parseInt(e.target.value || "0", 10); } })));
            }
            g.appendChild(el("div", { class: "field" }, el("label", { text: "Precio granel por 1 Kg / 1 L / 1 Unidad (S/)" }),
                el("input", { type: "number", step: "0.10", value: (draft.bulkPricePerDisplayUnitCents / 100).toFixed(2), onInput: (e) => { draft.bulkPricePerDisplayUnitCents = toCents(e.target.value); } })));
            body.appendChild(g);

            const chkBulk = el("input", { type: "checkbox", checked: draft.allowBulkWeight });
            chkBulk.addEventListener("change", () => { draft.allowBulkWeight = chkBulk.checked; });
            const chkAmt = el("input", { type: "checkbox", checked: draft.allowSellByMoneyAmount });
            chkAmt.addEventListener("change", () => { draft.allowSellByMoneyAmount = chkAmt.checked; });
            const chkAct = el("input", { type: "checkbox", checked: draft.isActive });
            chkAct.addEventListener("change", () => { draft.isActive = chkAct.checked; });

            body.appendChild(el("div", { class: "grid-3" },
                el("label", { class: "toggle-row" }, el("span", { text: "Permitir peso/granel" }), chkBulk),
                el("label", { class: "toggle-row" }, el("span", { text: "Vender por monto S/" }), chkAmt),
                el("label", { class: "toggle-row" }, el("span", { text: "Activo" }), chkAct)
            ));

            const presContainer = el("div", { style: "display:flex;flex-direction:column;gap:8px;" });
            const renderPresRows = () => {
                clearEl(presContainer);
                draft.presentations.forEach((pr, idx) => {
                    const row = el("div", { class: "grid-4", style: "gap:6px;align-items:center;" },
                        el("input", { placeholder: "Nombre (Blíster/Docena)", value: pr.name, onInput: (e) => { pr.name = e.target.value; } }),
                        el("input", { type: "number", min: "1", placeholder: "Unid. base", value: pr.unitsPerPresentation, onInput: (e) => { pr.unitsPerPresentation = parseInt(e.target.value || "1", 10); } }),
                        el("input", { type: "number", step: "0.10", min: "0", placeholder: "Precio S/", value: (pr.priceCents / 100).toFixed(2), onInput: (e) => { pr.priceCents = toCents(e.target.value); } }),
                        el("div", { class: "row", style: "gap:4px;" },
                            el("input", { placeholder: "Cod. barras", value: pr.barcode || "", onInput: (e) => { pr.barcode = e.target.value; } }),
                            draft.presentations.length > 1
                                ? el("button", { class: "btn-danger btn-sm", text: "✕", onClick: () => { draft.presentations.splice(idx, 1); renderPresRows(); } })
                                : null
                        )
                    );
                    presContainer.appendChild(row);
                });
            };
            renderPresRows();

            body.appendChild(el("div", { class: "row", style: "justify-content:space-between;" },
                el("strong", { text: "Presentaciones (Unidad, Blíster, Docena, Caja...)" }),
                el("button", { class: "btn-sm", text: "+ Presentación", onClick: () => { draft.presentations.push({ id: 0, productId: 0, name: "Docena", unitsPerPresentation: 12, priceCents: 1000, barcode: "", isDefault: false, allowFractional: false }); renderPresRows(); } })
            ));
            body.appendChild(presContainer);
        }, [
            el("button", { text: "Cancelar", onClick: closeModal }),
            el("button", {
                class: "btn-emerald",
                text: "Guardar Producto",
                onClick: async () => {
                    let pin = null;
                    if (existing && appState.boot.session.role === "Cashier") {
                        pin = await promptMasterPin("Editar precio/producto requiere PIN Maestro:");
                        if (!pin) return;
                    }
                    try {
                        await api("upsertProduct", {
                            productId: draft.id,
                            sku: draft.sku,
                            name: draft.name,
                            category: draft.category,
                            baseUnit: draft.baseUnit,
                            initialStockBaseUnits: draft.stockBaseUnits,
                            minStockBaseUnits: draft.minStockBaseUnits,
                            averageCostPerBaseUnitMicros: draft.averageCostPerBaseUnitMicros,
                            bulkPricePerDisplayUnitCents: draft.bulkPricePerDisplayUnitCents,
                            allowBulkWeight: draft.allowBulkWeight,
                            allowSellByMoneyAmount: draft.allowSellByMoneyAmount,
                            isTaxExempt: draft.isTaxExempt,
                            imageRelativePath: draft.imageRelativePath,
                            presentations: draft.presentations,
                            isActive: draft.isActive,
                            masterPinOverride: pin
                        });
                        toast("Producto guardado correctamente.");
                        closeModal();
                        await renderWorkspaceView();
                    } catch (err) { toast(err.message, "err"); }
                }
            })
        ]);
    }

    // ==================== 4. COMPRAS Y KARDEX ====================
    async function renderPurchasesView(container) {
        const [products, purchases, kardex] = await Promise.all([
            api("listProducts", { query: null, includeInactive: false }),
            api("listPurchases", { limit: 40 }),
            api("listKardex", { productId: null, limit: 80 })
        ]);

        container.appendChild(el("div", { class: "view-header" }, el("h1", { text: "Compras a Proveedores, Kardex y Reposición" })));

        try {
            const plan = await api("getReorderPlan", {});
            const planBox = el("div", { class: "card", style: "border-color:rgba(245,158,11,0.45);" },
                el("div", { class: "card-title" },
                    el("span", { text: `📋 Pedido Inteligente a Proveedor (${plan.items.length} producto${plan.items.length === 1 ? "" : "s"} bajo mínimo o por vencer)` }),
                    el("div", { class: "row-wrap" },
                        el("button", {
                            class: "btn-sm",
                            text: "📲 Copiar pedido WhatsApp",
                            onClick: async () => {
                                try {
                                    await navigator.clipboard.writeText(plan.whatsAppText);
                                    toast("Texto de pedido copiado al portapapeles.");
                                } catch {
                                    toast("No se pudo copiar automáticamente.", "err");
                                }
                            }
                        }),
                        el("button", {
                            class: "btn-sm btn-primary",
                            text: "📥 Orden Excel (.xlsx)",
                            onClick: async () => {
                                const saved = await api("host:saveFile", { suggestedFileName: plan.suggestedFileName, filter: "Excel (*.xlsx)|*.xlsx", isBase64: true, content: plan.workbookBase64 });
                                if (!saved.cancelled) toast("Orden de compra guardada en Excel.");
                            }
                        })
                    )
                )
            );
            if (plan.items.length > 0) {
                planBox.appendChild(el("div", { class: "muted", text: plan.items.slice(0, 6).map(x => `${x.productName} (${x.reason})`).join(" • ") }));
            } else {
                planBox.appendChild(el("div", { class: "muted", text: "Tu inventario está saludable: no hay faltantes críticos ni lotes venciendo en los próximos 30 días." }));
            }
            container.appendChild(planBox);
        } catch { }

        const supIn = el("input", { placeholder: "Proveedor *" });
        const docIn = el("input", { placeholder: "RUC Proveedor" });
        const invIn = el("input", { placeholder: "N° Factura / Guía" });
        const prodSel = el("select", {}, ...products.map(p => el("option", { value: p.id, text: `${p.name} (Stock: ${formatStock(p.stockBaseUnits, p.baseUnit)})` })));
        const qtyIn = el("input", { type: "number", min: "1", value: "10" });
        const costIn = el("input", { type: "number", min: "0", step: "0.10", value: "10.00" });
        const batchIn = el("input", { placeholder: "Lote (opcional)" });
        const expIn = el("input", { type: "date" });

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Registrar Ingreso de Mercadería" }),
            el("div", { class: "grid-3" }, supIn, docIn, invIn),
            el("div", { class: "grid-4", style: "margin-top:10px;" },
                el("div", { class: "field" }, el("label", { text: "Producto" }), prodSel),
                el("div", { class: "field" }, el("label", { text: "Cant. unidades base (unid. o gramos)" }), qtyIn),
                el("div", { class: "field" }, el("label", { text: "Costo total de la línea (S/)" }), costIn),
                el("div", { class: "field" }, el("label", { text: "Lote / Vencimiento" }), el("div", { class: "grid-2", style: "gap:5px;" }, batchIn, expIn))
            ),
            el("button", {
                class: "btn-primary", style: "margin-top:12px;", text: "Registrar Compra e Ingresar Stock",
                onClick: async () => {
                    try {
                        await api("recordPurchase", {
                            supplierName: supIn.value,
                            supplierDocument: docIn.value,
                            invoiceReference: invIn.value,
                            lines: [{
                                productId: Number(prodSel.value),
                                quantityBaseUnits: parseInt(qtyIn.value || "0", 10),
                                totalLineCostCents: toCents(costIn.value),
                                batchCode: batchIn.value || null,
                                expiryDateIso: expIn.value || null
                            }]
                        });
                        toast("Compra registrada y Kardex actualizado.");
                        await renderWorkspaceView();
                    } catch (err) { toast(err.message, "err"); }
                }
            })
        ));

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Últimas Compras" }),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {}, el("th", { text: "Fecha" }), el("th", { text: "Proveedor" }), el("th", { text: "Factura" }), el("th", { text: "Total" }))),
                    el("tbody", {}, ...purchases.map(pc => el("tr", {},
                        el("td", { text: formatDate(pc.createdAtMs) }),
                        el("td", { text: pc.supplierName }),
                        el("td", { text: pc.invoiceRef || "-" }),
                        el("td", { class: "num", text: money(pc.totalCostCents) })
                    )))
                )
            )
        ));

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Movimientos Kardex recientes" }),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {}, el("th", { text: "Fecha" }), el("th", { text: "Producto" }), el("th", { text: "Tipo" }), el("th", { text: "Delta" }), el("th", { text: "Saldo" }), el("th", { text: "Ref" }))),
                    el("tbody", {}, ...kardex.map(k => el("tr", {},
                        el("td", { text: formatDate(k.createdAtMs) }),
                        el("td", { text: k.productName }),
                        el("td", { text: k.movementType }),
                        el("td", { class: "num", text: (k.deltaBaseUnits > 0 ? "+" : "") + k.deltaBaseUnits }),
                        el("td", { class: "num", text: formatStock(k.balanceAfterBaseUnits, k.baseUnit) }),
                        el("td", { text: k.reference })
                    )))
                )
            )
        ));
    }

    // ==================== 5. FIADOS ====================
    async function renderFiadosView(container) {
        const list = await api("listCreditCustomers");
        container.appendChild(el("div", { class: "view-header" }, el("h1", { text: "Clientes y Cuentas Fiadas" })));

        const nameIn = el("input", { placeholder: "Nombre completo *" });
        const docIn = el("input", { placeholder: "DNI / RUC" });
        const phoneIn = el("input", { placeholder: "Teléfono / WhatsApp" });
        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Registrar nuevo cliente" }),
            el("div", { class: "grid-4" }, nameIn, docIn, phoneIn,
                el("button", {
                    class: "btn-primary", text: "Guardar Cliente",
                    onClick: async () => {
                        try {
                            await api("createCreditCustomer", { name: nameIn.value, document: docIn.value, phone: phoneIn.value });
                            toast("Cliente registrado.");
                            await renderWorkspaceView();
                        } catch (err) { toast(err.message, "err"); }
                    }
                }))
        ));

        container.appendChild(el("div", { class: "tbl-wrap" },
            el("table", {},
                el("thead", {}, el("tr", {}, el("th", { text: "Cliente" }), el("th", { text: "Doc." }), el("th", { text: "Teléfono" }), el("th", { text: "Saldo Deudor" }), el("th", { text: "" }))),
                el("tbody", {}, ...list.map(c => el("tr", {},
                    el("td", { style: "font-weight:700;", text: c.name }),
                    el("td", { text: c.document || "-" }),
                    el("td", { text: c.phone || "-" }),
                    el("td", { class: "num", style: `font-weight:700;color:${c.balanceCents > 0 ? "#fca5a5" : "var(--emerald)"};`, text: money(c.balanceCents) }),
                    el("td", {}, c.balanceCents > 0 ? el("button", {
                        class: "btn-sm btn-emerald", text: "Registrar Abono",
                        onClick: () => {
                            const amtIn = el("input", { type: "number", step: "0.10", value: (c.balanceCents / 100).toFixed(2) });
                            const noteIn = el("input", { placeholder: "Nota (Yape / Efectivo)" });
                            showModal(`Abono de ${c.name}`, (b) => {
                                b.appendChild(el("div", { class: "field" }, el("label", { text: "Monto a abonar (S/)" }), amtIn));
                                b.appendChild(el("div", { class: "field" }, el("label", { text: "Referencia" }), noteIn));
                            }, [
                                el("button", { text: "Cancelar", onClick: closeModal }),
                                el("button", {
                                    class: "btn-emerald", text: "Confirmar Abono",
                                    onClick: async () => {
                                        try {
                                            await api("recordCreditPayment", { customerId: c.id, amountCents: toCents(amtIn.value), note: noteIn.value });
                                            toast("Abono registrado.");
                                            closeModal();
                                            await renderWorkspaceView();
                                        } catch (err) { toast(err.message, "err"); }
                                    }
                                })
                            ]);
                        }
                    }) : null)
                )))
            )
        ));
    }

    // ==================== 6. REPORTES, CUPONES Y VENTAS ====================
    async function renderReportsView(container) {
        const now = Date.now();
        const startToday = new Date(); startToday.setHours(0, 0, 0, 0);
        const [report, recentSales, coupons] = await Promise.all([
            api("getSalesReport", { fromMs: startToday.getTime() - 30 * 86400_000, toMs: now }),
            api("listRecentSales", { limit: 40 }),
            appState.boot.session.role === "Admin" || appState.boot.session.role === "Supervisor"
                ? api("listCoupons")
                : Promise.resolve([])
        ]);

        container.appendChild(el("div", { class: "view-header" },
            el("h1", { text: "Reportes (30 días), Ventas y Cupones" }),
            el("button", {
                class: "btn-primary", text: "📥 Exportar Ventas CSV Seguro",
                onClick: async () => {
                    try {
                        const res = await api("exportSalesCsv", { fromMs: startToday.getTime() - 30 * 86400_000, toMs: now });
                        const saved = await api("host:saveFile", {
                            suggestedFileName: "LexPOS_Ventas.csv",
                            filter: "CSV (*.csv)|*.csv",
                            isBase64: false,
                            content: res.csv
                        });
                        if (!saved.cancelled) toast("CSV exportado con protección anti-inyección de fórmulas.");
                    } catch (err) { toast(err.message, "err"); }
                }
            })
        ));

        const kpi = el("div", { class: "grid-4" },
            statCard("Ventas Válidas", String(report.validSalesCount)),
            statCard("Ingresos Brutos", money(report.grossRevenueCents), "var(--emerald)"),
            statCard("Anuladas", String(report.voidedSalesCount), "#fca5a5"),
            report.estimatedProfitCents !== null
                ? statCard("Utilidad Estimada", money(report.estimatedProfitCents), "var(--sky)")
                : statCard("Descuentos Otorgados", money(report.discountCents))
        );
        container.appendChild(kpi);

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Últimos comprobantes emitidos" }),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {},
                        el("th", { text: "Comprobante" }), el("th", { text: "Fecha" }), el("th", { text: "Cliente" }),
                        el("th", { text: "Total" }), el("th", { text: "Estado" }), el("th", { text: "Acciones" })
                    )),
                    el("tbody", {}, ...recentSales.map(r => el("tr", {},
                        el("td", { style: "font-weight:700;", text: r.documentNumber }),
                        el("td", { text: formatDate(r.createdAtEpochMs) }),
                        el("td", { text: r.customerName }),
                        el("td", { class: "num", text: money(r.totalCents) }),
                        el("td", {}, el("span", { class: `pill ${r.isVoided ? "pill-danger" : "pill-online"}`, text: r.isVoided ? "Anulada" : "Válida" })),
                        el("td", { class: "row", style: "gap:6px;" },
                            el("button", {
                                class: "btn-sm", text: "Ver / Imprimir",
                                onClick: async () => {
                                    const full = await api("getReceipt", { saleId: r.saleId, paperWidth: appState.posPaperWidth });
                                    showReceiptPostCheckoutModal(full.receipt, full.printableHtml);
                                }
                            }),
                            !r.isVoided ? el("button", {
                                class: "btn-sm btn-danger", text: "Anular",
                                onClick: async () => {
                                    const pin = appState.boot.session.role === "Cashier" ? await promptMasterPin("Anular venta requiere PIN Maestro:") : null;
                                    if (appState.boot.session.role === "Cashier" && !pin) return;
                                    try {
                                        await api("voidSale", { saleId: r.saleId, reason: "Anulado desde historial", masterPinOverride: pin });
                                        toast("Venta anulada y stock devuelto al Kardex.");
                                        await renderWorkspaceView();
                                    } catch (err) { toast(err.message, "err"); }
                                }
                            }) : null
                        )
                    )))
                )
            )
        ));

        if (appState.boot.session.role === "Admin" || appState.boot.session.role === "Supervisor") {
            const cCode = el("input", { placeholder: "Código (ej. VERANO10)" });
            const cPct = el("input", { type: "number", placeholder: "% (ej. 10)", value: "10" });
            const cMax = el("input", { type: "number", placeholder: "Máx usos", value: "5" });
            container.appendChild(el("div", { class: "card" },
                el("div", { class: "card-title", text: "Cupones de un solo uso / límite atómico" }),
                el("div", { class: "grid-4" }, cCode, cPct, cMax,
                    el("button", {
                        class: "btn-primary", text: "Crear Cupón",
                        onClick: async () => {
                            try {
                                await api("createCoupon", { code: cCode.value, description: "Cupón promocional", percentBps: Math.round(Number(cPct.value || 0) * 100), fixedCents: 0, maxUses: parseInt(cMax.value || "1", 10) });
                                toast("Cupón creado.");
                                await renderWorkspaceView();
                            } catch (err) { toast(err.message, "err"); }
                        }
                    })),
                el("div", { class: "tbl-wrap", style: "margin-top:10px;" },
                    el("table", {},
                        el("thead", {}, el("tr", {}, el("th", { text: "Código" }), el("th", { text: "Descuento %" }), el("th", { text: "Usos" }), el("th", { text: "Estado" }))),
                        el("tbody", {}, ...coupons.map(cp => el("tr", {},
                            el("td", { style: "font-weight:700;", text: cp.code }),
                            el("td", { class: "num", text: `${(cp.percentBps / 100).toFixed(2)}%` }),
                            el("td", { class: "num", text: `${cp.usedCount} / ${cp.maxUses}` }),
                            el("td", {}, el("button", {
                                class: "btn-sm", text: cp.isActive ? "Activo (Desactivar)" : "Inactivo (Activar)",
                                onClick: async () => { await api("toggleCoupon", { couponId: cp.id, isActive: !cp.isActive }); await renderWorkspaceView(); }
                            }))
                        )))
                    )
                )
            ));
        }
    }

    // ==================== 7. SUNAT ====================
    async function renderSunatView(container) {
        const [cfg, queue] = await Promise.all([api("getSunatConfig"), api("listSunatQueue", { limit: 60 })]);
        const d = JSON.parse(JSON.stringify(cfg));
        let solPass = ""; let pfxPass = "";

        container.appendChild(el("div", { class: "view-header" },
            el("h1", { text: "SUNAT (Autogestionado por el Negocio)" }),
            el("span", { class: "pill pill-local", text: "Secretos cifrados con Windows DPAPI local" })
        ));

        const modeSel = el("select", { onChange: (e) => { d.mode = e.target.value; } },
            ["Disabled", "DirectLocalCdt", "ExternalOseApi"].map(m => el("option", { value: m, text: m, selected: d.mode === m }))
        );
        const envSel = el("select", { onChange: (e) => { d.environment = e.target.value; } },
            ["Beta", "Production"].map(m => el("option", { value: m, text: m, selected: d.environment === m }))
        );

        const pfxPathIn = el("input", { value: d.certificatePfxPath || "", placeholder: "Ruta local de certificado .pfx / .p12", onInput: (e) => { d.certificatePfxPath = e.target.value; } });

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Credenciales del Emisor y Series" }),
            el("div", { class: "grid-3" },
                el("div", { class: "field" }, el("label", { text: "Modo SUNAT" }), modeSel),
                el("div", { class: "field" }, el("label", { text: "Ambiente" }), envSel),
                el("div", { class: "field" }, el("label", { text: "RUC (Validado Módulo 11)" }), el("input", { value: d.ruc, onInput: (e) => { d.ruc = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: "Razón Social" }), el("input", { value: d.legalName, onInput: (e) => { d.legalName = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: "Serie Boletas" }), el("input", { value: d.boletaSeries, onInput: (e) => { d.boletaSeries = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: "Serie Facturas" }), el("input", { value: d.facturaSeries, onInput: (e) => { d.facturaSeries = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: "Usuario SOL Secundario" }), el("input", { value: d.solSecondaryUser, onInput: (e) => { d.solSecondaryUser = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: cfg.hasSolPasswordSaved ? "Clave SOL (guardada - deja vacío para mantener)" : "Clave SOL" }),
                    el("input", { type: "password", onInput: (e) => { solPass = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: cfg.hasCertificatePasswordSaved ? "Clave PFX (guardada)" : "Clave Certificado .PFX" }),
                    el("input", { type: "password", onInput: (e) => { pfxPass = e.target.value; } }))
            ),
            el("div", { class: "row", style: "margin-top:10px;" },
                pfxPathIn,
                el("button", {
                    text: "Elegir .PFX",
                    onClick: async () => {
                        const r = await api("host:pickPfxFile");
                        if (!r.cancelled) { d.certificatePfxPath = r.path; pfxPathIn.value = r.path; }
                    }
                }),
                el("button", {
                    class: "btn-primary", text: "Guardar Configuración SUNAT",
                    onClick: async () => {
                        try {
                            await api("saveSunatConfig", { settings: d, newSolPassword: solPass || null, newPfxPassword: pfxPass || null, newExternalToken: null });
                            toast("Configuración SUNAT protegida con DPAPI.");
                            await renderWorkspaceView();
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            )
        ));

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Cola de comprobantes UBL 2.1 generados" }),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {}, el("th", { text: "Documento" }), el("th", { text: "Cliente" }), el("th", { text: "Total" }), el("th", { text: "Estado" }), el("th", { text: "XML" }))),
                    el("tbody", {}, ...queue.map(q => el("tr", {},
                        el("td", { style: "font-weight:700;", text: q.documentNumber }),
                        el("td", { text: q.customerName }),
                        el("td", { class: "num", text: money(q.totalCents) }),
                        el("td", { text: q.status }),
                        el("td", {}, el("button", {
                            class: "btn-sm", text: "Guardar XML",
                            onClick: async () => {
                                await api("host:saveFile", { suggestedFileName: `${q.documentNumber}.xml`, filter: "XML (*.xml)|*.xml", isBase64: false, content: q.xmlPayload });
                                toast("XML UBL 2.1 guardado.");
                            }
                        }))
                    )))
                )
            )
        ));
    }

    // ==================== 8. ADMIN, USUARIOS, AUDITORÍA Y RESPALDOS ====================
    async function renderAdminSettingsView(container) {
        const s = JSON.parse(JSON.stringify(appState.boot.settings));
        const [users, audit] = await Promise.all([api("listUsers"), api("getAuditLog", { limit: 40 })]);
        let newPin = "";

        container.appendChild(el("div", { class: "view-header" },
            el("h1", { text: "Administración, Usuarios, Seguridad y Respaldos" })
        ));

        // Configuración Negocio & Modos
        const modeSel = el("select", { onChange: (e) => { s.accessMode = e.target.value; } },
            ["DirectNoUsers", "DirectWithMasterPin", "MultiUserRoles"].map(m => el("option", { value: m, text: m, selected: s.accessMode === m }))
        );
        const manualFxChk = el("input", { type: "checkbox", checked: s.useManualUsdRateOnly });
        manualFxChk.addEventListener("change", () => { s.useManualUsdRateOnly = manualFxChk.checked; });
        const usdChk = el("input", { type: "checkbox", checked: s.features.enableUsdMultiCurrency });
        usdChk.addEventListener("change", () => { s.features.enableUsdMultiCurrency = usdChk.checked; });
        const sunatChk = el("input", { type: "checkbox", checked: s.features.enableSunatModule });
        sunatChk.addEventListener("change", () => { s.features.enableSunatModule = sunatChk.checked; });

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Configuración General y Seguridad" }),
            el("div", { class: "grid-3" },
                el("div", { class: "field" }, el("label", { text: "Nombre del negocio" }), el("input", { value: s.businessName, onInput: (e) => { s.businessName = e.target.value; } })),
                el("div", { class: "field" }, el("label", { text: "Modo de Acceso" }), modeSel),
                el("div", { class: "field" }, el("label", { text: "Cambiar PIN Maestro (opcional)" }), el("input", { type: "password", placeholder: "Nuevo PIN", onInput: (e) => { newPin = e.target.value; } }))
            ),
            el("div", { class: "grid-3", style: "margin-top:10px;" },
                el("label", { class: "toggle-row" }, el("span", { text: "Aceptar pagos en USD" }), usdChk),
                el("label", { class: "toggle-row" }, el("span", { text: "Forzar modo 100% tasa manual USD" }), manualFxChk),
                el("label", { class: "toggle-row" }, el("span", { text: "Habilitar módulo SUNAT" }), sunatChk)
            ),
            el("button", {
                class: "btn-primary", style: "margin-top:12px;", text: "Guardar Cambios del Negocio",
                onClick: async () => {
                    try {
                        await api("saveStoreSettings", { settings: s, newMasterPin: newPin || null, clearMasterPin: false });
                        toast("Configuración actualizada.");
                        await reloadBootstrap();
                    } catch (err) { toast(err.message, "err"); }
                }
            })
        ));

        // Gestión de Usuarios
        const uName = el("input", { placeholder: "usuario *" });
        const uDisp = el("input", { placeholder: "Nombre visible" });
        const uRole = el("select", {},
            ["Cashier", "Supervisor", "Warehouse", "Admin"].map(r => el("option", { value: r, text: r }))
        );
        const uPass = el("input", { type: "password", placeholder: "Contraseña *" });

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Usuarios y Roles" }),
            el("div", { class: "grid-4", style: "margin-bottom:10px;" }, uName, uDisp, uRole,
                el("div", { class: "row", style: "gap:6px;" }, uPass,
                    el("button", {
                        class: "btn-emerald", text: "Crear",
                        onClick: async () => {
                            try {
                                await api("createUser", { username: uName.value, displayName: uDisp.value || uName.value, role: uRole.value, password: uPass.value });
                                toast("Usuario creado.");
                                await renderWorkspaceView();
                            } catch (err) { toast(err.message, "err"); }
                        }
                    }))),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {}, el("th", { text: "Usuario" }), el("th", { text: "Nombre" }), el("th", { text: "Rol" }), el("th", { text: "Estado" }), el("th", { text: "" }))),
                    el("tbody", {}, ...users.map(u => el("tr", {},
                        el("td", { style: "font-weight:700;", text: u.username }),
                        el("td", { text: u.displayName }),
                        el("td", { text: u.role }),
                        el("td", { text: u.isActive ? "Activo" : "Desactivado" }),
                        el("td", {}, el("button", {
                            class: "btn-sm", text: u.isActive ? "Desactivar" : "Activar",
                            onClick: async () => {
                                try {
                                    await api("updateUser", { userId: u.id, role: u.role, isActive: !u.isActive });
                                    toast("Estado actualizado.");
                                    await renderWorkspaceView();
                                } catch (err) { toast(err.message, "err"); }
                            }
                        }))
                    )))
                )
            )
        ));

        // Respaldo cifrado AES-GCM
        const bkPass = el("input", { type: "password", placeholder: "Contraseña del respaldo (mín. 6 caracteres)" });
        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Respaldo Cifrado Local (AES-GCM 256-bit)" }),
            el("div", { class: "row-wrap" },
                el("div", { style: "flex:1;min-width:220px;" }, bkPass),
                el("button", {
                    class: "btn-primary", text: "📦 Exportar Respaldo (.lexbak)",
                    onClick: async () => {
                        try {
                            const res = await api("exportBackup", { password: bkPass.value });
                            const saved = await api("host:saveFile", { suggestedFileName: res.suggestedFileName, filter: "Respaldo LexPOS (*.lexbak)|*.lexbak", isBase64: true, content: res.base64 });
                            if (!saved.cancelled) toast("Respaldo cifrado guardado con éxito.");
                        } catch (err) { toast(err.message, "err"); }
                    }
                }),
                el("button", {
                    class: "btn-danger", text: "♻️ Restaurar Respaldo (.lexbak)",
                    onClick: async () => {
                        try {
                            const r = await api("host:pickAndRestoreBackup", { password: bkPass.value });
                            if (!r.cancelled) { toast("Base de datos restaurada."); await reloadBootstrap(); }
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            )
        ));

        // Auditoría SHA-256
        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title", text: "Registro de Auditoría (Encadenado SHA-256)" }),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {}, el("th", { text: "Fecha" }), el("th", { text: "Actor" }), el("th", { text: "Acción" }), el("th", { text: "Detalle" }), el("th", { text: "Hash" }))),
                    el("tbody", {}, ...audit.map(a => el("tr", {},
                        el("td", { text: formatDate(a.timestampEpochMs) }),
                        el("td", { text: `${a.actorUsername} (${a.actorRole})` }),
                        el("td", { style: "font-weight:700;", text: a.action }),
                        el("td", { text: a.details }),
                        el("td", { style: "font-family:Consolas;font-size:11px;", text: (a.integrityChainHash || "").slice(0, 14) + "…" })
                    )))
                )
            )
        ));
    }

    function openExcelMigrationModal() {
        let loadedFile = null;
        let previewData = null;
        let columnMap = {};
        let conflictMode = "UpdatePricesAndAddStock";

        const fieldLabels = {
            Sku: "SKU",
            Name: "Nombre *",
            Category: "Categoría",
            BaseUnit: "Unidad Base",
            Stock: "Stock Actual",
            MinStock: "Stock Mínimo",
            Cost: "Costo Unit.",
            BulkPricePerUnit: "Precio Granel",
            AllowBulk: "Permitir Peso (SI/NO)",
            AllowMoneyAmount: "Venta x Monto (SI/NO)",
            IsTaxExempt: "Exonerado IGV (SI/NO)",
            Pres1Name: "Pres.1 Nombre",
            Pres1Units: "Pres.1 Unid.",
            Pres1Price: "Pres.1 Precio",
            Pres1Barcode: "Pres.1 Cód. Barras",
            Pres2Name: "Pres.2 Nombre",
            Pres2Units: "Pres.2 Unid.",
            Pres2Price: "Pres.2 Precio",
            Pres2Barcode: "Pres.2 Cód. Barras",
            Pres3Name: "Pres.3 Nombre",
            Pres3Units: "Pres.3 Unid.",
            Pres3Price: "Pres.3 Precio",
            Pres3Barcode: "Pres.3 Cód. Barras",
            BatchCode: "Lote Inicial",
            BatchExpiry: "Vencimiento (YYYY-MM-DD)"
        };

        showModal("Migración e Importación Inteligente (.xlsx / .csv)", (body) => {
            const stageEl = el("div", { style: "display:flex;flex-direction:column;gap:12px;" });
            const runPreview = async () => {
                if (!loadedFile) return;
                try {
                    const res = await api("previewExcelImport", {
                        fileName: loadedFile.name,
                        base64Data: loadedFile.base64,
                        columnMap: Object.keys(columnMap).length ? columnMap : null,
                        conflictMode
                    });
                    previewData = res;
                    columnMap = { ...res.suggestedMap };
                    renderStage();
                } catch (err) {
                    toast(err.message, "err");
                }
            };

            const renderStage = () => {
                clearEl(stageEl);

                const fileIn = el("input", { id: "excel-import-file", class: "file-picker-input", type: "file", accept: ".xlsx,.csv" });
                fileIn.addEventListener("change", () => {
                    const f = fileIn.files?.[0];
                    if (!f) return;
                    if (f.size > 8 * 1024 * 1024) { toast("El archivo supera los 8 MB.", "err"); return; }
                    const rd = new FileReader();
                    rd.onload = () => {
                        loadedFile = { name: f.name, base64: String(rd.result).split(",")[1] };
                        columnMap = {};
                        runPreview();
                    };
                    rd.readAsDataURL(f);
                });

                stageEl.appendChild(el("div", { class: "card", style: "background:var(--bg-input);" },
                    el("div", { class: "row-wrap", style: "justify-content:space-between;" },
                        el("div", {},
                            el("strong", { text: loadedFile ? `Archivo: ${loadedFile.name}` : "1. Selecciona tu archivo Excel (.xlsx) o CSV" }),
                            el("div", { class: "muted", text: "Soporta encabezados propios de otros sistemas, códigos largos sin notación científica y protección anti-XXE." })
                        ),
                        el("div", { class: "file-picker-wrap" },
                            fileIn,
                            el("label", { for: "excel-import-file", class: "file-picker-btn", text: "📂 Elegir Excel / CSV" })
                        )
                    )
                ));

                if (!previewData) return;

                const conflictSel = el("select", {
                    onChange: (e) => { conflictMode = e.target.value; runPreview(); }
                },
                    el("option", { value: "UpdatePricesAndAddStock", text: "Si ya existe: Actualizar precios y SUMAR nuevo stock", selected: conflictMode === "UpdatePricesAndAddStock" }),
                    el("option", { value: "UpdatePricesAndReplaceStock", text: "Si ya existe: Actualizar precios y REEMPLAZAR stock", selected: conflictMode === "UpdatePricesAndReplaceStock" }),
                    el("option", { value: "UpdatePricesOnlyKeepStock", text: "Si ya existe: Actualizar solo precios (mantener stock)", selected: conflictMode === "UpdatePricesOnlyKeepStock" }),
                    el("option", { value: "SkipExisting", text: "Si ya existe: Saltar / No modificar", selected: conflictMode === "SkipExisting" })
                );

                stageEl.appendChild(el("div", { class: "field" }, el("label", { text: "2. Regla para productos repetidos (por SKU o Nombre)" }), conflictSel));

                const mapperGrid = el("div", { class: "mapper-grid" });
                for (const tf of ["Name", "Sku", "Category", "BaseUnit", "Stock", "MinStock", "Cost", "Pres1Name", "Pres1Units", "Pres1Price", "Pres1Barcode", "AllowBulk", "AllowMoneyAmount", "Pres2Name", "Pres2Units", "Pres2Price", "BatchCode", "BatchExpiry"]) {
                    const sel = el("select", {
                        onChange: (e) => {
                            const val = parseInt(e.target.value, 10);
                            if (val < 0) delete columnMap[tf];
                            else columnMap[tf] = val;
                            runPreview();
                        }
                    },
                        el("option", { value: "-1", text: "(Ignorar / No está en archivo)", selected: columnMap[tf] === undefined }),
                        ...previewData.headers.map((h, i) => el("option", { value: String(i), text: `${h} (Col ${i + 1})`, selected: columnMap[tf] === i }))
                    );
                    mapperGrid.appendChild(el("div", { class: "field" }, el("label", { text: fieldLabels[tf] || tf }), sel));
                }
                stageEl.appendChild(el("details", { open: false },
                    el("summary", { style: "cursor:pointer;font-weight:700;margin-bottom:8px;", text: "Ajustar mapeo de columnas detectadas" }),
                    mapperGrid
                ));

                const dr = previewData.dryRun;
                stageEl.appendChild(el("div", { class: "grid-4" },
                    statCard("Filas leídas", String(dr.totalDataRows)),
                    statCard("Nuevos a crear", String(dr.toCreateCount), "var(--emerald)"),
                    statCard("Por actualizar", String(dr.toUpdateCount), "var(--sky)"),
                    statCard("Observaciones / Errores", String(dr.errors.length), dr.errors.length > 0 ? "#fca5a5" : "var(--text-muted)")
                ));

                if (dr.errors.length > 0) {
                    stageEl.appendChild(el("div", { class: "card", style: "border-color:var(--danger);background:var(--danger-bg);" },
                        el("div", { class: "row-wrap", style: "justify-content:space-between;" },
                            el("span", { style: "font-weight:700;color:#fca5a5;", text: `Primeras observaciones: ${dr.errors.slice(0, 3).map(e => `Fila ${e.rowNumber}: ${e.errorMessage}`).join(" | ")}` }),
                            dr.errorWorkbookBase64 ? el("button", {
                                class: "btn-sm btn-danger",
                                text: "📥 Descargar Filas con Error (.xlsx)",
                                onClick: async () => {
                                    await api("host:saveFile", { suggestedFileName: "Errores_Importacion.xlsx", filter: "Excel (*.xlsx)|*.xlsx", isBase64: true, content: dr.errorWorkbookBase64 });
                                }
                            }) : null
                        )
                    ));
                }

                stageEl.appendChild(el("button", {
                    class: "btn-emerald",
                    style: "padding:11px;font-size:14px;",
                    disabled: (dr.toCreateCount + dr.toUpdateCount) === 0,
                    text: `✔ Confirmar e Importar ${dr.toCreateCount + dr.toUpdateCount} productos (guarda punto de restauración)`,
                    onClick: async () => {
                        try {
                            const execRes = await api("executeExcelImport", {
                                fileName: loadedFile.name,
                                base64Data: loadedFile.base64,
                                columnMap,
                                conflictMode
                            });
                            appState.boot.hasUndoImportSnapshot = execRes.canUndoSnapshot;
                            toast(`Importación lista: ${execRes.createdCount} creados, ${execRes.updatedCount} actualizados.`);
                            closeModal();
                            await renderWorkspaceView();
                        } catch (err) { toast(err.message, "err"); }
                    }
                }));
            };

            body.appendChild(stageEl);
            renderStage();
        }, [el("button", { text: "Cerrar", onClick: closeModal })], true);
    }

    // ==================== 9. LEX ALERTS (ANDROID <-> PC LAN) ====================
    async function renderAlertsView(container) {
        const [laState, alerts, credits] = await Promise.all([
            api("getLexAlertsState"),
            api("listIncomingAlerts", { statusFilter: null, limit: 80 }),
            appState.boot.settings.features.enableCreditFiados ? api("listCreditCustomers") : Promise.resolve([])
        ]);
        appState.boot.lexAlerts = laState;
        appState.incomingAlerts = alerts || [];
        appState.unassignedAlertsCount = (alerts || []).filter(a => a.status === "Unassigned").length;
        refreshTopbarAlertsPill();

        container.appendChild(el("div", { class: "view-header" },
            el("h1", { text: "Lex Alerts en Vivo (Android ↔ PC Red Local)" }),
            el("span", {
                class: `pill ${laState.isConnected ? "pill-online" : (laState.isPaired ? "pill-warn" : "")}`,
                text: laState.connectionStatusText
            })
        ));

        const connectCard = el("div", { class: "card" });
        if (!laState.isPaired) {
            const discoveredBox = el("div", { style: "display:flex;flex-direction:column;gap:6px;" });
            const ipIn = el("input", { placeholder: "Automático (o IP celular ej. 192.168.1.45 o pega URI QR)" });
            const pinIn = el("input", { maxlength: "6", placeholder: "Código PIN de 6 dígitos que ves en tu celular" });
            const aliasIn = el("input", { value: "Caja PC Principal", placeholder: "Nombre de esta computadora" });

            connectCard.appendChild(el("div", { class: "card-title", text: "Conectar con Lex Alerts (Wi-Fi, Router sin Internet, Hotspot o Cable USB)" }));
            connectCard.appendChild(el("p", { class: "muted", text: "En tu celular abre Lex Alerts -> Cierre y Equipos Wi-Fi -> 'Conectar PC / Laptop (Lex Junior POS)'. Aquí solo escribe el código de 6 dígitos." }));
            connectCard.appendChild(el("div", { class: "row-wrap", style: "margin-bottom:8px;" },
                el("button", {
                    class: "btn-primary btn-sm",
                    text: "🔎 Buscar Lex Alerts en la red (Auto-Discovery)",
                    onClick: async () => {
                        clearEl(discoveredBox);
                        discoveredBox.appendChild(el("span", { class: "muted", text: "Buscando teléfonos en la red local..." }));
                        try {
                            const hosts = await api("discoverLexAlertsHosts", {});
                            clearEl(discoveredBox);
                            if (!hosts.length) {
                                discoveredBox.appendChild(el("span", { class: "muted", text: "No respondió ningún teléfono por UDP. Asegúrate que ambos estén en la misma red o escribe la IP del celular abajo." }));
                            } else {
                                hosts.forEach(h => {
                                    discoveredBox.appendChild(el("button", {
                                        class: "btn-sm",
                                        style: "justify-content:space-between;display:flex;width:100%;",
                                        text: `📱 ${h.alias} (${h.primaryIp}:${h.tcpPort}) — ${h.pairingOpen ? "PIN abierto ✓" : "En espera"}`,
                                        onClick: () => { ipIn.value = h.primaryIp; toast(`Seleccionado ${h.alias}`); }
                                    }));
                                });
                            }
                        } catch (err) { toast(err.message, "err"); }
                    }
                })
            ));
            connectCard.appendChild(discoveredBox);
            connectCard.appendChild(el("div", { class: "grid-3", style: "margin-top:8px;" },
                el("div", { class: "field" }, el("label", { text: "Código PIN 6 dígitos *" }), pinIn),
                el("div", { class: "field" }, el("label", { text: "IP o URI (vacío = Auto)" }), ipIn),
                el("div", { class: "field" }, el("label", { text: "Nombre de esta PC" }), aliasIn)
            ));
            connectCard.appendChild(el("button", {
                class: "btn-emerald",
                style: "margin-top:12px;",
                text: "🔗 Vincular Ahora con Lex Alerts",
                onClick: async () => {
                    try {
                        await api("pairLexAlerts", {
                            hostIpOrQrUri: ipIn.value.trim() || "auto",
                            port: 48720,
                            pin6: pinIn.value.trim(),
                            pcAlias: aliasIn.value.trim() || "Lex POS PC"
                        });
                        toast("¡Vinculado con Lex Alerts!");
                        await reloadBootstrap();
                        await navigateTo("/alerts");
                    } catch (err) { toast(err.message, "err"); }
                }
            }));
        } else {
            const chkVoicePc = el("input", { type: "checkbox", checked: laState.speakOnPc });
            const chkAutoMatch = el("input", { type: "checkbox", checked: laState.autoMatchCheckout });
            const chkChime = el("input", { type: "checkbox", checked: laState.pcVoiceChime !== false });
            const chkSecCode = el("input", { type: "checkbox", checked: laState.pcVoiceCode !== false });

            const selVoice = el("select", {});
            selVoice.appendChild(el("option", { value: "auto", text: "Auto (Español recomendado — Laura / Helena / Pablo)" }));
            (laState.availableVoices || []).forEach(v => {
                selVoice.appendChild(el("option", { value: v.tokenId, text: `${v.displayName} (${v.gender})` }));
            });
            selVoice.value = laState.pcVoiceName || "auto";

            const selRate = el("select", {});
            [
                { v: -2, t: "Pausada (-2)" },
                { v: -1, t: "Clara (-1)" },
                { v: 0, t: "Normal (0 · Recomendado)" },
                { v: 1, t: "Ágil (+1)" },
                { v: 2, t: "Rápida (+2)" }
            ].forEach(o => selRate.appendChild(el("option", { value: String(o.v), text: o.t })));
            selRate.value = String(laState.pcVoiceRate ?? 0);

            const selVol = el("select", {});
            [60, 80, 100].forEach(vol => selVol.appendChild(el("option", { value: String(vol), text: `${vol}%` })));
            selVol.value = String(laState.pcVoiceVolume ?? 100);

            const selStyle = el("select", {});
            [
                { v: "Balanced", t: "Equilibrado (Pago por Yape. 15 soles...)" },
                { v: "Short", t: "Corto (Yape, 15 soles...)" },
                { v: "Detailed", t: "Detallado (Pago recibido por Yape...)" }
            ].forEach(o => selStyle.appendChild(el("option", { value: o.v, text: o.t })));
            selStyle.value = laState.pcVoiceStyle || "Balanced";

            const savePrefs = async () => {
                try {
                    const updated = await api("setLexAlertsPrefs", {
                        speakOnPc: chkVoicePc.checked,
                        autoMatchCheckout: chkAutoMatch.checked,
                        pcVoiceName: selVoice.value || "auto",
                        pcVoiceRate: Number(selRate.value) || 0,
                        pcVoiceVolume: Number(selVol.value) || 100,
                        pcVoiceChime: chkChime.checked,
                        pcVoiceStyle: selStyle.value || "Balanced",
                        pcVoiceCode: chkSecCode.checked
                    });
                    appState.boot.lexAlerts = updated;
                    toast("Preferencias de voz Bluetooth y cobro guardadas.");
                } catch (err) { toast(err.message, "err"); }
            };
            chkVoicePc.addEventListener("change", savePrefs);
            chkAutoMatch.addEventListener("change", savePrefs);
            chkChime.addEventListener("change", savePrefs);
            chkSecCode.addEventListener("change", savePrefs);
            selVoice.addEventListener("change", savePrefs);
            selRate.addEventListener("change", savePrefs);
            selVol.addEventListener("change", savePrefs);
            selStyle.addEventListener("change", savePrefs);

            connectCard.appendChild(el("div", { class: "card-title" },
                el("span", { text: `Enlazado con: ${laState.principalAlias} (${laState.hostIp}:${laState.hostPort})` }),
                el("div", { class: "row-wrap" },
                    el("button", {
                        class: "btn-primary btn-sm",
                        text: "🔊 Probar \"Yape\" en PC",
                        onClick: async () => {
                            try {
                                const res = await api("testPcVoice", {});
                                toast(`Reproduciendo prueba Yape (${res.voiceStatus || "Español"})`);
                            } catch (err) { toast(err.message, "err"); }
                        }
                    }),
                    el("button", {
                        class: "btn-sm btn-danger", text: "Desvincular",
                        onClick: async () => {
                            await api("unpairLexAlerts", {});
                            toast("Desvinculado de Lex Alerts.");
                            await reloadBootstrap();
                            await navigateTo("/alerts");
                        }
                    })
                )
            ));
            connectCard.appendChild(el("div", { class: "grid-2" },
                el("label", { class: "toggle-row", style: "cursor:pointer;" },
                    el("span", { text: "🔊 Hablar pagos por voz / Bluetooth en esta laptop PC" }), chkVoicePc),
                el("label", { class: "toggle-row", style: "cursor:pointer;" },
                    el("span", { text: "⚡ Auto-Match al cobrar en caja por monto exacto" }), chkAutoMatch),
                el("label", { class: "toggle-row", style: "cursor:pointer;" },
                    el("span", { text: "🔔 Timbre previo anti-corte (despierta Bluetooth antes de hablar)" }), chkChime),
                el("label", { class: "toggle-row", style: "cursor:pointer;" },
                    el("span", { text: "🔐 Anunciar código de seguridad Yape de 3 dígitos" }), chkSecCode)
            ));
            connectCard.appendChild(el("div", { class: "grid-3", style: "margin-top:10px;" },
                el("div", { class: "field" }, el("label", { text: "Voz en Español (Windows)" }), selVoice),
                el("div", { class: "field" }, el("label", { text: "Velocidad y Estilo" }),
                    el("div", { class: "row-wrap", style: "gap:6px;" }, selRate, selStyle)),
                el("div", { class: "field" }, el("label", { text: "Volumen de locución" }), selVol)
            ));
            if (laState.voiceStatusText) {
                connectCard.appendChild(el("div", { class: "muted", style: "margin-top:6px;font-size:11.5px;", text: `Estado motor voz: ${laState.voiceStatusText}` }));
            }
        }
        container.appendChild(connectCard);

        container.appendChild(el("div", { class: "card" },
            el("div", { class: "card-title" },
                el("span", { text: "Bandeja en Vivo de Pagos Recibidos (decide cuáles son ventas)" }),
                el("button", { class: "btn-sm", text: "Actualizar", onClick: () => renderWorkspaceView() })
            ),
            el("div", { class: "tbl-wrap" },
                el("table", {},
                    el("thead", {}, el("tr", {},
                        el("th", { text: "Hora" }), el("th", { text: "Billetera" }), el("th", { text: "Cliente / Remitente" }),
                        el("th", { text: "Monto" }), el("th", { text: "Estado" }), el("th", { text: "Acción en Caja" })
                    )),
                    el("tbody", {}, ...(alerts || []).map(a => el("tr", {},
                        el("td", { text: formatDate(a.receivedAtMs) }),
                        el("td", { style: "font-weight:700;", text: a.securityCode ? `${a.walletLabel} (#${a.securityCode})` : a.walletLabel }),
                        el("td", { text: a.senderName }),
                        el("td", { class: "num", style: "font-weight:800;color:var(--emerald);", text: money(a.amountCents) }),
                        el("td", {}, el("span", {
                            class: `pill ${a.status === "Unassigned" ? "pill-warn" : (a.status === "IgnoredNonSale" ? "" : "pill-online")}`,
                            text: a.note || a.status
                        })),
                        el("td", {}, a.status === "Unassigned"
                            ? el("div", { class: "row-wrap", style: "gap:5px;" },
                                el("button", {
                                    class: "btn-sm btn-emerald",
                                    text: appState.cart.length > 0 ? "✔ Cobrar Carrito" : "Ir a POS",
                                    onClick: () => {
                                        if (appState.cart.length > 0) {
                                            const net = Math.max(0, appState.cart.reduce((s, c) => s + c.preview.lineSubtotalCents, 0) - appState.posManualDiscountCents);
                                            navigateTo("/pos").then(() => openCheckoutModal(net, document.getElementById("main-view"), a));
                                        } else {
                                            navigateTo("/pos");
                                        }
                                    }
                                }),
                                credits.length > 0 ? el("button", {
                                    class: "btn-sm",
                                    text: "📒 Abonar Fiado",
                                    onClick: () => {
                                        const cSel = el("select", {}, ...credits.filter(c => c.balanceCents > 0).map(c => el("option", { value: c.id, text: `${c.name} (Debe: ${money(c.balanceCents)})` })));
                                        if (!cSel.options.length) { toast("Ningún cliente tiene deuda pendiente.", "err"); return; }
                                        showModal(`Aplicar ${money(a.amountCents)} a Fiado`, (b) => {
                                            b.appendChild(el("p", { class: "muted", text: `Pago de ${a.senderName} vía ${a.walletLabel}` }));
                                            b.appendChild(el("div", { class: "field" }, el("label", { text: "Cliente con deuda" }), cSel));
                                        }, [
                                            el("button", { text: "Cancelar", onClick: closeModal }),
                                            el("button", {
                                                class: "btn-emerald", text: "Aplicar Abono",
                                                onClick: async () => {
                                                    try {
                                                        await api("actionIncomingAlert", { alertId: a.id, actionStatus: "AppliedToFiado", fiadoCustomerId: Number(cSel.value) });
                                                        toast("Abono aplicado y alerta conciliada.");
                                                        closeModal();
                                                        await renderWorkspaceView();
                                                    } catch (err) { toast(err.message, "err"); }
                                                }
                                            })
                                        ]);
                                    }
                                }) : null,
                                el("button", {
                                    class: "btn-sm btn-danger",
                                    text: "No es venta",
                                    onClick: async () => {
                                        await api("actionIncomingAlert", { alertId: a.id, actionStatus: "IgnoredNonSale", note: "No comercial" });
                                        toast("Marcado como pago no comercial.");
                                        await renderWorkspaceView();
                                    }
                                })
                            )
                            : el("span", { class: "muted", text: "Conciliado" }))
                    )))
                )
            )
        ));
    }

    (async () => {
        try {
            await reloadBootstrap();
        } catch (err) {
            clearEl(appRoot);
            appRoot.appendChild(el("div", { class: "boot-screen" },
                el("div", { class: "boot-card" },
                    el("h2", { style: "color:#fca5a5;", text: "Error iniciando Lex Junior POS" }),
                    el("p", { text: err.message })
                )
            ));
        }
    })();
})();
