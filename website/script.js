// ═══════════════════════════════════════════════════════════════════════════
// LEX JUNIOR BROWSER v2.8.7 — MULTI-ROUTE WEBSITE & INTERACTIVE SIMULATOR
// ═══════════════════════════════════════════════════════════════════════════

document.addEventListener('DOMContentLoaded', () => {
  // 0. Selector de tema global (Claro por defecto, Oscuro opcional)
  const themeToggleBtn = document.getElementById('btn-theme-toggle');
  const metaThemeColor = document.getElementById('meta-theme-color');
  const THEME_STORAGE_KEY = 'lex_web_theme';

  const applySiteTheme = (theme, persist = false) => {
    const isDark = theme === 'dark';
    if (isDark) {
      document.documentElement.setAttribute('data-theme', 'dark');
    } else {
      document.documentElement.removeAttribute('data-theme');
    }
    if (metaThemeColor) {
      metaThemeColor.setAttribute('content', isDark ? '#0C0E14' : '#F7F8FC');
    }
    if (themeToggleBtn) {
      const ico = themeToggleBtn.querySelector('.theme-toggle-icon');
      const txt = themeToggleBtn.querySelector('.theme-toggle-text');
      if (ico) ico.textContent = isDark ? '☀️' : '🌙';
      if (txt) txt.textContent = isDark ? 'Claro' : 'Oscuro';
      themeToggleBtn.setAttribute('aria-pressed', String(isDark));
      themeToggleBtn.setAttribute('aria-label', isDark ? 'Cambiar a tema claro' : 'Cambiar a tema oscuro');
      themeToggleBtn.setAttribute('title', isDark ? 'Cambiar a tema claro' : 'Cambiar a tema oscuro');
    }
    if (persist) {
      try {
        localStorage.setItem(THEME_STORAGE_KEY, isDark ? 'dark' : 'light');
      } catch {
        // ignore storage errors
      }
    }
  };

  applySiteTheme(document.documentElement.getAttribute('data-theme') === 'dark' ? 'dark' : 'light', false);
  themeToggleBtn?.addEventListener('click', () => {
    const currentIsDark = document.documentElement.getAttribute('data-theme') === 'dark';
    applySiteTheme(currentIsDark ? 'light' : 'dark', true);
  });

  // 1. Router Cliente Multi-Ruta (#/inicio, #/funciones, #/lex-class, #/documentacion, #/faq, #/novedades)
  const routePages = document.querySelectorAll('.route-page');
  const navRouteLinks = document.querySelectorAll('.nav-route-link');
  const navLinksContainer = document.getElementById('nav-links');

  const routeTitles = {
    'inicio': 'Lex Junior — Catálogo Oficial de Apps Gratuitas y Sin Telemetría',
    'lex-alerts': 'Lex Alerts APK — Monitor de Cobros Yape y Plin por Voz | Lex Junior',
    'lex-pos': 'Lex Junior POS — Sistema de Ventas, Caja, SUNAT e Inventario 100% Local | Lex Junior',
    'lex-scolar': 'LexScolar — Gestión Escolar Local, Portería QR, WhatsApp y Portal 24/7 | Lex Junior',
    'funciones': 'Lex Junior Browser — Funciones y Perfiles de Privacidad A/B/C',
    'lex-sticker': 'LexSticker — Estudio de Stickers con Audio para WhatsApp | Lex Junior',
    'lex-class': 'Lex Junior Class — Academia Interactiva | Lex Junior',
    'documentacion': 'Documentación Oficial y Manual Técnico — Lex Junior',
    'faq': 'Preguntas y Respuestas (FAQ) — Lex Junior',
    'novedades': 'Novedades y Changelog — Lex Junior',
    'donaciones': 'Apoyar a Lex Junior — Donación Voluntaria por Yape'
  };

  const normalizeRoute = (rawHash) => {
    const clean = (rawHash || '').replace(/^#\/?/, '').trim().toLowerCase();
    if (!clean || clean === 'inicio' || clean === 'preview' || clean === 'catalogo') return 'inicio';
    if (clean === 'lex-alerts' || clean === 'lexalerts' || clean === 'alerts' || clean === 'pagos') return 'lex-alerts';
    if (clean === 'lex-pos' || clean === 'lexpos' || clean === 'pos' || clean === 'ventas') return 'lex-pos';
    if (clean === 'lex-scolar' || clean === 'lexscolar' || clean === 'scolar' || clean === 'colegio' || clean === 'escolar') return 'lex-scolar';
    if (clean === 'funciones' || clean === 'features' || clean === 'telemetry' || clean === 'browser') return 'funciones';
    if (clean === 'lex-sticker' || clean === 'lexsticker' || clean === 'sticker' || clean === 'stickers') return 'lex-sticker';
    if (clean === 'lex-class' || clean === 'lexclass' || clean === 'class') return 'lex-class';
    if (clean === 'documentacion' || clean === 'docs' || clean === 'specs') return 'documentacion';
    if (clean === 'faq' || clean === 'preguntas') return 'faq';
    if (clean === 'novedades' || clean === 'changelog') return 'novedades';
    if (clean === 'donaciones' || clean === 'donacion' || clean === 'apoyar' || clean === 'yape') return 'donaciones';
    return 'inicio';
  };

  const COUNTER_NAMESPACE = 'lexjunior-pages-dev';
  const COUNTER_ORIGINAL_KEY = 'web-original-visitas';
  const COUNTER_STICKER_KEY = 'lexsticker-visitas';
  const SESSION_ORIGINAL_FLAG = 'lex_visit_original_counted_v1';
  const SESSION_STICKER_FLAG = 'lex_visit_lexsticker_counted_v1';
  const COUNTER_CACHE_PREFIX = 'lex_counter_cache_v1_';
  const GH_CACHE_KEY = 'lex_gh_releases_metrics_v1';
  const GH_CACHE_TTL_MS = 180000;
  const numFmt = new Intl.NumberFormat('es-PE');

  const formatMetric = (val) => (typeof val === 'number' && Number.isFinite(val) && val >= 0 ? numFmt.format(val) : '—');

  const readCachedNumber = (storageKey) => {
    try {
      const raw = localStorage.getItem(storageKey);
      if (raw == null) return null;
      const n = Number(raw);
      return Number.isFinite(n) && n >= 0 ? n : null;
    } catch {
      return null;
    }
  };

  const writeCachedNumber = (storageKey, value) => {
    if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) return;
    try {
      localStorage.setItem(storageKey, String(value));
    } catch {
      // ignore storage errors
    }
  };

  let originalVisitsVal = readCachedNumber(`${COUNTER_CACHE_PREFIX}${COUNTER_ORIGINAL_KEY}`);
  let stickerVisitsVal = readCachedNumber(`${COUNTER_CACHE_PREFIX}${COUNTER_STICKER_KEY}`);
  let inFlightOriginalSync = false;
  let inFlightStickerSync = false;

  const renderVisitorUI = (activeRoute) => {
    const heroOriginal = document.getElementById('hero-site-visits-count');
    const footerOriginal = document.getElementById('footer-site-visits-count');
    const footerOriginalPill = document.getElementById('footer-site-visits-pill');
    const lsHero = document.getElementById('ls-hero-visits-count');
    const footerSticker = document.getElementById('footer-lexsticker-visits-count');
    const footerStickerPill = document.getElementById('footer-lexsticker-visits-pill');

    if (heroOriginal && originalVisitsVal !== null) {
      heroOriginal.textContent = formatMetric(originalVisitsVal);
    }
    if (footerOriginal && originalVisitsVal !== null) {
      footerOriginal.textContent = formatMetric(originalVisitsVal);
    }
    if (lsHero && stickerVisitsVal !== null) {
      lsHero.textContent = formatMetric(stickerVisitsVal);
    }
    if (footerSticker && stickerVisitsVal !== null) {
      footerSticker.textContent = formatMetric(stickerVisitsVal);
    }

    const isStickerRoute = activeRoute === 'lex-sticker';
    if (footerOriginalPill) {
      footerOriginalPill.style.display = isStickerRoute ? 'none' : 'inline-flex';
    }
    if (footerStickerPill) {
      footerStickerPill.style.display = isStickerRoute ? 'inline-flex' : 'none';
    }
  };

  const fetchAbacusCounter = async (key, shouldIncrement) => {
    const endpoint = shouldIncrement ? 'hit' : 'get';
    const url = `https://abacus.jasoncameron.dev/${endpoint}/${COUNTER_NAMESPACE}/${key}`;
    const res = await fetch(url, { cache: 'no-store' });
    if (!shouldIncrement && res.status === 404) {
      return 0;
    }
    if (!res.ok) {
      throw new Error(`HTTP ${res.status}`);
    }
    const payload = await res.json();
    const val = Number(payload?.value);
    if (!Number.isFinite(val) || val < 0) {
      throw new Error('Valor inválido de contador');
    }
    return val;
  };

  const syncVisitorCounterForRoute = (route) => {
    const isStickerRoute = route === 'lex-sticker';
    renderVisitorUI(route);

    if (isStickerRoute) {
      if (inFlightStickerSync) return;
      const alreadyCounted = (() => {
        try { return sessionStorage.getItem(SESSION_STICKER_FLAG) === '1'; } catch { return false; }
      })();
      if (alreadyCounted && stickerVisitsVal !== null) return;

      inFlightStickerSync = true;
      fetchAbacusCounter(COUNTER_STICKER_KEY, !alreadyCounted)
        .then((val) => {
          if (!alreadyCounted) {
            try { sessionStorage.setItem(SESSION_STICKER_FLAG, '1'); } catch { }
          }
          stickerVisitsVal = val;
          writeCachedNumber(`${COUNTER_CACHE_PREFIX}${COUNTER_STICKER_KEY}`, val);
          renderVisitorUI(normalizeRoute(window.location.hash));
        })
        .catch(() => {})
        .finally(() => {
          inFlightStickerSync = false;
        });
      return;
    }

    // Toda la web original (excepto LexSticker) comparte este contador independiente
    if (inFlightOriginalSync) return;
    const alreadyCounted = (() => {
      try { return sessionStorage.getItem(SESSION_ORIGINAL_FLAG) === '1'; } catch { return false; }
    })();
    if (alreadyCounted && originalVisitsVal !== null) return;

    inFlightOriginalSync = true;
    fetchAbacusCounter(COUNTER_ORIGINAL_KEY, !alreadyCounted)
      .then((val) => {
        if (!alreadyCounted) {
          try { sessionStorage.setItem(SESSION_ORIGINAL_FLAG, '1'); } catch { }
        }
        originalVisitsVal = val;
        writeCachedNumber(`${COUNTER_CACHE_PREFIX}${COUNTER_ORIGINAL_KEY}`, val);
        renderVisitorUI(normalizeRoute(window.location.hash));
      })
      .catch(() => {})
      .finally(() => {
        inFlightOriginalSync = false;
      });
  };

  const activateRoute = (routeName, scrollToTop = true) => {
    const targetRoute = routeTitles[routeName] ? routeName : 'inicio';

    routePages.forEach((page) => {
      const isMatch = page.dataset.routePage === targetRoute;
      page.classList.toggle('active', isMatch);
    });

    navRouteLinks.forEach((link) => {
      link.classList.toggle('active', link.dataset.route === targetRoute);
    });

    if (routeTitles[targetRoute]) {
      document.title = routeTitles[targetRoute];
    }

    if (navLinksContainer) {
      navLinksContainer.classList.remove('open');
    }

    syncVisitorCounterForRoute(targetRoute);

    if (scrollToTop) {
      window.scrollTo({ top: 0, behavior: 'smooth' });
    }
  };

  window.addEventListener('hashchange', () => {
    const route = normalizeRoute(window.location.hash);
    activateRoute(route, true);
  });

  document.querySelectorAll('[data-route-link]').forEach((el) => {
    el.addEventListener('click', (e) => {
      const target = el.getAttribute('data-route-link');
      if (target) {
        e.preventDefault();
        window.location.hash = `#/${target}`;
        activateRoute(target, true);
      }
    });
  });

  // Activar ruta inicial según el hash de la URL
  activateRoute(normalizeRoute(window.location.hash), false);

  // 2. Animaciones Reveal
  const revealItems = document.querySelectorAll('.reveal');
  if ('IntersectionObserver' in window) {
    const observer = new IntersectionObserver(
      (entries) => {
        entries.forEach((entry) => {
          if (entry.isIntersecting) {
            entry.target.classList.add('visible');
            observer.unobserve(entry.target);
          }
        });
      },
      { threshold: 0.1 }
    );
    revealItems.forEach((el) => observer.observe(el));
  } else {
    revealItems.forEach((el) => el.classList.add('visible'));
  }

  // 3. Menú móvil adaptable
  const mobileBtn = document.getElementById('mobile-menu-btn');
  if (mobileBtn && navLinksContainer) {
    mobileBtn.addEventListener('click', () => {
      navLinksContainer.classList.toggle('open');
    });
  }

  // 4. Reloj en vivo dentro de la vista "Nueva Pestaña"
  const clockEl = document.getElementById('live-demo-clock');
  const updateClock = () => {
    if (!clockEl) return;
    const now = new Date();
    const hh = String(now.getHours()).padStart(2, '0');
    const mm = String(now.getMinutes()).padStart(2, '0');
    clockEl.textContent = `${hh}:${mm}`;
  };
  updateClock();
  setInterval(updateClock, 15000);

  // 5. Simulador interactivo de vistas del navegador (incluyendo Lex Class y PDF Virtual)
  const viewMeta = {
    'view-newtab': {
      icon: '⚡',
      title: 'Nueva pestaña',
      url: 'lex://nueva-pestana',
      ads: '0 bloqueados'
    },
    'view-lexclass': {
      icon: '🎓',
      title: 'Lex Junior Class — Universo de Mundos',
      url: 'https://class.lex.local/index.html',
      ads: 'Local · Sin telemetría propia'
    },
    'view-tv': {
      icon: '📺',
      title: 'Lex Media — Reproductor Multimedia Personal',
      url: 'https://tv.lex.local/index.html',
      ads: 'Sin telemetría propia · Bajo demanda'
    },
    'view-youtube': {
      icon: '▶',
      title: 'YouTube — Concierto en Vivo 4K',
      url: 'https://www.youtube.com/watch?v=LexJunior4K',
      ads: '34 bloqueados'
    },
    'view-sniffer': {
      icon: '📥',
      title: 'Reproductor Multimedia — Episodio 5',
      url: 'https://reproductor.local/episodio-05',
      ads: '29 bloqueados'
    },
    'view-pip': {
      icon: '🗖',
      title: 'Transmisión en Vivo · Página Flotante',
      url: 'https://twitch.tv/lexjunior_live',
      ads: '18 bloqueados'
    },
    'view-pdf': {
      icon: '📑',
      title: 'Silabo_2026.pdf — Lex PDF Studio (Local y Virtual)',
      url: 'https://pdf.lex.local/viewer.html?file=https%3A%2F%2Funiversidad.edu%2FSilabo_2026.pdf',
      ads: 'Proxy Seguro · Anti-SSRF'
    },
    'view-incognito': {
      icon: '🕵️',
      title: 'Pestaña Privada (Incógnito)',
      url: 'lex://incognito-aislado',
      ads: 'Protección máxima'
    }
  };

  const tabs = document.querySelectorAll('.showcase-tab');
  const views = document.querySelectorAll('.bw-view');
  const tabIcon = document.getElementById('mock-tab-icon');
  const tabTitle = document.getElementById('mock-tab-title');
  const urlText = document.getElementById('mock-url-text');
  const adsCount = document.getElementById('mock-ads-count');

  const activateView = (viewId) => {
    tabs.forEach((t) => t.classList.toggle('active', t.dataset.view === viewId));
    views.forEach((v) => v.classList.toggle('active', v.id === viewId));
    const meta = viewMeta[viewId];
    if (meta) {
      if (tabIcon) tabIcon.textContent = meta.icon;
      if (tabTitle) tabTitle.textContent = meta.title;
      if (urlText) urlText.textContent = meta.url;
      if (adsCount) adsCount.textContent = meta.ads;
    }
  };

  tabs.forEach((tab) => {
    tab.addEventListener('click', () => activateView(tab.dataset.view));
  });

  const mockBtnTv = document.getElementById('mock-btn-tv');
  const mockBtnClass = document.getElementById('mock-btn-class');
  const mockBkClass = document.getElementById('mock-bk-class');
  const mockNtClassCard = document.getElementById('mock-nt-class-card');
  const mockBtnPip = document.getElementById('mock-btn-pip');
  const mockBtnVol = document.getElementById('mock-btn-vol');
  const mockBtnMedia = document.getElementById('mock-btn-media');

  if (mockBtnTv) mockBtnTv.addEventListener('click', () => activateView('view-tv'));
  if (mockBtnClass) mockBtnClass.addEventListener('click', () => activateView('view-lexclass'));
  if (mockBkClass) mockBkClass.addEventListener('click', () => activateView('view-lexclass'));
  if (mockNtClassCard) mockNtClassCard.addEventListener('click', () => activateView('view-lexclass'));
  if (mockBtnPip) mockBtnPip.addEventListener('click', () => activateView('view-pip'));
  if (mockBtnVol) mockBtnVol.addEventListener('click', () => activateView('view-youtube'));
  if (mockBtnMedia) mockBtnMedia.addEventListener('click', () => activateView('view-sniffer'));

  // 6. Selector de tema visual del navegador simulado
  const browserMockup = document.getElementById('browser-mockup');
  const themeButtons = document.querySelectorAll('.theme-pill');
  const setMockupTheme = (theme) => {
    if (!browserMockup) return;
    browserMockup.classList.remove('theme-classic', 'theme-dark', 'theme-light');
    const safeTheme = theme === 'dark' || theme === 'light' ? theme : 'classic';
    browserMockup.classList.add(`theme-${safeTheme}`);
    themeButtons.forEach((btn) => {
      const isActive = btn.dataset.theme === safeTheme;
      btn.classList.toggle('active', isActive);
      btn.setAttribute('aria-pressed', isActive ? 'true' : 'false');
    });
  };
  themeButtons.forEach((btn) => {
    btn.addEventListener('click', () => setMockupTheme(btn.dataset.theme));
  });
  setMockupTheme('classic');

  // 7. Slider interactivo del Amplificador de Volumen 300%
  const volSlider = document.getElementById('demo-vol-slider');
  const volLabel = document.getElementById('demo-vol-label');
  const navVolBadge = document.getElementById('mock-vol-badge');
  const presetBtns = document.querySelectorAll('.preset-btn');

  const setDemoVolume = (val) => {
    const pct = Math.max(0, Math.min(300, Number(val)));
    if (volSlider) volSlider.value = String(pct);
    if (volLabel) volLabel.textContent = `${pct}%`;
    if (navVolBadge) navVolBadge.textContent = `${pct}%`;
  };

  if (volSlider) {
    volSlider.addEventListener('input', (e) => setDemoVolume(e.target.value));
  }
  presetBtns.forEach((btn) => {
    btn.addEventListener('click', () => setDemoVolume(btn.dataset.vol));
  });

  // 8. Navegación lateral dentro de #/documentacion
  const docNavBtns = document.querySelectorAll('.doc-nav-btn');
  docNavBtns.forEach((btn) => {
    btn.addEventListener('click', () => {
      docNavBtns.forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      const targetId = btn.dataset.docTarget;
      const targetEl = targetId ? document.getElementById(targetId) : null;
      if (targetEl) {
        targetEl.scrollIntoView({ behavior: 'smooth', block: 'start' });
      }
    });
  });

  // 9. Buscador y filtro por categorías en #/faq
  const faqSearchInput = document.getElementById('faq-search-input');
  const faqCatPills = document.querySelectorAll('.faq-cat-pill');
  const faqItems = document.querySelectorAll('#faq-list .faq-item');
  let activeFaqCat = 'all';

  const filterFaq = () => {
    const q = (faqSearchInput ? faqSearchInput.value : '').trim().toLowerCase();
    faqItems.forEach((item) => {
      const cat = item.dataset.cat || 'general';
      const matchesCat = activeFaqCat === 'all' || cat === activeFaqCat;
      const text = (item.textContent || '').toLowerCase();
      const matchesQuery = !q || text.includes(q);
      const visible = matchesCat && matchesQuery;
      item.style.display = visible ? '' : 'none';
      if (q && visible) {
        item.open = true;
      }
    });
  };

  if (faqSearchInput) {
    faqSearchInput.addEventListener('input', filterFaq);
  }

  faqCatPills.forEach((pill) => {
    pill.addEventListener('click', () => {
      faqCatPills.forEach((p) => p.classList.remove('active'));
      pill.classList.add('active');
      activeFaqCat = pill.dataset.faqCat || 'all';
      filterFaq();
    });
  });

  // 10. Sincronización automática y métricas reales de descargas con GitHub Releases API
  const renderDownloadStats = (metrics) => {
    if (!metrics) return;
    const { version, sizeMb, totalDownloads, latestDownloads } = metrics;
    const navBadge = document.getElementById('nav-version-badge');
    const heroText = document.getElementById('hero-release-text');
    const metaLabel = document.getElementById('download-meta-label');
    const heroDlCount = document.getElementById('hero-downloads-count');
    const heroDlSub = document.getElementById('hero-downloads-sub');
    const footerDlCount = document.getElementById('footer-downloads-count');
    const footerDlLatest = document.getElementById('footer-downloads-latest');

    if (navBadge && version) navBadge.textContent = version;
    if (heroText && version) {
      heroText.textContent = `Lanzamiento Oficial ${version} · Windows 10 y 11 (64-bit)`;
    }
    if (metaLabel && version && sizeMb) {
      metaLabel.textContent = `Instalador Oficial Verificado SHA-256 (${version} · ${sizeMb} MB) · Gratis`;
    }
    if (heroDlCount && typeof totalDownloads === 'number') {
      heroDlCount.textContent = formatMetric(totalDownloads);
    }
    if (heroDlSub && version) {
      heroDlSub.textContent =
        typeof latestDownloads === 'number'
          ? `${version}: ${formatMetric(latestDownloads)} · Todas las versiones`
          : 'Todas las versiones · Windows x64';
    }
    if (footerDlCount && typeof totalDownloads === 'number') {
      footerDlCount.textContent = formatMetric(totalDownloads);
    }
    if (footerDlLatest && version && typeof latestDownloads === 'number') {
      footerDlLatest.textContent = `· ${version}: ${formatMetric(latestDownloads)}`;
    }
  };

  const readDownloadMetricsCache = () => {
    try {
      const raw = localStorage.getItem(GH_CACHE_KEY);
      return raw ? JSON.parse(raw) : null;
    } catch {
      return null;
    }
  };

  const writeDownloadMetricsCache = (metrics) => {
    try {
      localStorage.setItem(GH_CACHE_KEY, JSON.stringify(metrics));
    } catch {
      // ignore
    }
  };

  let downloadMetricsState = readDownloadMetricsCache();
  if (downloadMetricsState) {
    renderDownloadStats(downloadMetricsState);
  }

  document.querySelectorAll('a[href*="LexJuniorSetup.exe"]').forEach((link) => {
    link.addEventListener('click', () => {
      try {
        const lastClick = Number(sessionStorage.getItem('lex_last_dl_click_ts') || '0');
        const now = Date.now();
        if (now - lastClick < 4000) return;
        sessionStorage.setItem('lex_last_dl_click_ts', String(now));
      } catch { }

      if (downloadMetricsState && typeof downloadMetricsState.totalDownloads === 'number') {
        downloadMetricsState = {
          ...downloadMetricsState,
          totalDownloads: downloadMetricsState.totalDownloads + 1,
          latestDownloads:
            typeof downloadMetricsState.latestDownloads === 'number'
              ? downloadMetricsState.latestDownloads + 1
              : undefined,
          fetchedAt: Date.now(),
        };
        writeDownloadMetricsCache(downloadMetricsState);
        renderDownloadStats(downloadMetricsState);
      }
    });
  });

  const shouldFetchGitHub =
    !downloadMetricsState ||
    typeof downloadMetricsState.fetchedAt !== 'number' ||
    Date.now() - downloadMetricsState.fetchedAt > GH_CACHE_TTL_MS;

  if (shouldFetchGitHub) {
    fetch('https://api.github.com/repos/JuniorJhair/Lex-Junior/releases?per_page=100')
      .then((res) => (res.ok ? res.json() : null))
      .then((releases) => {
        if (!Array.isArray(releases) || releases.length === 0) return;

        let totalDownloads = 0;
        let latestBrowserRelease = null;
        let latestSetupAsset = null;

        releases.forEach((rel) => {
          if (!rel || rel.draft || !Array.isArray(rel.assets)) return;
          rel.assets.forEach((asset) => {
            if (asset && /^LexJuniorSetup.*\.exe$/i.test(asset.name || '')) {
              totalDownloads += Number(asset.download_count || 0);
            }
          });
          if (!latestBrowserRelease && !rel.prerelease && /^v\d/i.test(rel.tag_name || '')) {
            const matchSetup = rel.assets.find((a) => a && a.name === 'LexJuniorSetup.exe');
            if (matchSetup) {
              latestBrowserRelease = rel;
              latestSetupAsset = matchSetup;
            }
          }
        });

        if (!latestBrowserRelease) {
          latestBrowserRelease = releases[0];
          latestSetupAsset = latestBrowserRelease?.assets?.[0] || null;
        }

        const version = latestBrowserRelease?.tag_name || downloadMetricsState?.version || 'v2.8.7';
        const sizeMb = latestSetupAsset?.size
          ? (latestSetupAsset.size / (1024 * 1024)).toFixed(1)
          : downloadMetricsState?.sizeMb || null;
        const latestDownloads = latestSetupAsset
          ? Number(latestSetupAsset.download_count || 0)
          : undefined;

        downloadMetricsState = {
          version,
          sizeMb,
          totalDownloads,
          latestDownloads,
          fetchedAt: Date.now(),
        };
        writeDownloadMetricsCache(downloadMetricsState);
        renderDownloadStats(downloadMetricsState);
      })
      .catch(() => {
        // Silencioso si el usuario navega sin conexión o supera límite horario de API
      });
  }

  // Cargar metadatos de la Demo Comercial de LexPOS
  fetch('./updates/lexpos.json', { cache: 'no-store' })
    .then((r) => (r.ok ? r.json() : null))
    .then((m) => {
      if (!m) return;
      const lbl = document.getElementById('pos-demo-meta-label');
      if (lbl && m.sizeMb) {
        lbl.textContent = `Instalador Web Compacto (${m.fileName || 'LexPosDemoSetup.exe'} · ${m.sizeMb} MB · SHA-256) · Demo ${m.demoDays || 10} días / Pago Único`;
      }
    })
    .catch(() => {});

  // Cargar metadatos de la Demo Comercial de LexScolar
  fetch('./updates/lexscolar.json', { cache: 'no-store' })
    .then((r) => (r.ok ? r.json() : null))
    .then((m) => {
      if (!m) return;
      const lbl = document.getElementById('scolar-demo-meta-label');
      if (lbl && m.sizeMb) {
        lbl.textContent = `Instalador Web Compacto (${m.fileName || 'LexScolarDemoSetup.exe'} · ${m.sizeMb} MB · SHA-256) · Demo ${m.demoDays || 10}d / ${m.demoMaxStudents || 35} alumnos`;
      }
    })
    .catch(() => {});

  // 11. LexSticker — Simulador Interactivo, Tabs de Inicio y Guía Paso a Paso
  const lsJumpSim = document.getElementById('ls-btn-jump-sim');
  const lsJumpGuide = document.getElementById('ls-btn-jump-guide');
  if (lsJumpSim) {
    lsJumpSim.addEventListener('click', () => {
      document.getElementById('ls-simulator')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    });
  }
  if (lsJumpGuide) {
    lsJumpGuide.addEventListener('click', () => {
      document.getElementById('ls-steps-guide')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    });
  }

  const lsPresets = {
    lol: {
      emoji: '😂',
      caption: 'NO PUEDE SER',
      bg: 'radial-gradient(circle at 30% 25%, rgba(255,122,24,0.38), rgba(124,58,237,0.34))',
      notes: [523.25, 659.25, 783.99, 1046.5],
      webpBase: 195,
    },
    fire: {
      emoji: '🔥',
      caption: 'ÉPICO BRO',
      bg: 'radial-gradient(circle at 30% 25%, rgba(239,68,68,0.38), rgba(245,158,11,0.32))',
      notes: [440, 554.37, 659.25, 880],
      webpBase: 230,
    },
    cool: {
      emoji: '😎',
      caption: 'LISTO PA HOY',
      bg: 'radial-gradient(circle at 30% 25%, rgba(16,185,129,0.36), rgba(59,130,246,0.34))',
      notes: [392, 493.88, 587.33, 783.99],
      webpBase: 178,
    },
  };

  const lsAudioDescriptions = {
    none: '🔇 Sticker tradicional sin pista de audio (animado o estático hasta 10 s).',
    original: '🔊 Usa el audio original del video y sincronízalo con el deslizador de inicio.',
    upload: '🎵 Sube cualquier MP3, WAV, OGG o M4A, o extrae el audio desde otro video.',
    mic: '🎤 Graba tu propia voz o un efecto rápido en vivo con el micrófono.',
  };

  const lsSendDescriptions = {
    audioSticker: 'Envía el sticker con audio nativo embebido (audioStickerMessage): suena al tocarlo y puedes guardarlo en Favoritos.',
    stickerDirect: 'Adjunta el audio dentro de stickerMessage + audioMessage de forma directa.',
    dual: 'Universal: envía primero el sticker cuadrado y justo debajo la nota de voz Opus para 100 % de compatibilidad.',
  };

  const lsState = {
    preset: 'lol',
    userFileUrl: null,
    userKind: null,
    zoom: 100,
    panX: 0,
    panY: 0,
    maxCap: 5,
    start: 0.5,
    duration: 5.0,
    sound: 'original',
    sendMode: 'audioSticker',
    playing: false,
    playTimer: null,
    audioCtx: null,
  };

  const lsCropStage = document.getElementById('ls-crop-stage');
  const lsCropVisual = document.getElementById('ls-crop-visual');
  const lsCropImg = document.getElementById('ls-crop-user-img');
  const lsCropVideo = document.getElementById('ls-crop-user-video');
  const lsCropZoom = document.getElementById('ls-crop-zoom');
  const lsCropCoords = document.getElementById('ls-crop-coords');

  const lsWaVisual = document.getElementById('ls-wa-sticker-art');
  const lsWaImg = document.getElementById('ls-wa-user-img');
  const lsWaVideo = document.getElementById('ls-wa-user-video');
  const lsWaBubble = document.getElementById('ls-wa-bubble');
  const lsWaSoundBadge = document.getElementById('ls-wa-sound-badge');
  const lsWaSoundText = document.getElementById('ls-wa-sound-text');
  const lsWaDualNote = document.getElementById('ls-wa-dual-note');
  const lsWaToast = document.getElementById('ls-wa-fav-toast');

  const lsStartSlider = document.getElementById('ls-start-slider');
  const lsDurSlider = document.getElementById('ls-dur-slider');
  const lsStartLabel = document.getElementById('ls-start-label');
  const lsDurLabel = document.getElementById('ls-dur-label');
  const lsTrimWindow = document.getElementById('ls-trim-window');
  const lsTrimText = document.getElementById('ls-trim-text');

  const lsAudioHint = document.getElementById('ls-audio-hint');
  const lsAudioPill = document.getElementById('ls-audio-pill');
  const lsSendDesc = document.getElementById('ls-send-desc');
  const lsChipDim = document.getElementById('ls-chip-dim');
  const lsChipDur = document.getElementById('ls-chip-dur');
  const lsChipWebp = document.getElementById('ls-chip-webp');
  const lsChipAudio = document.getElementById('ls-chip-audio');
  const lsResetBtn = document.getElementById('ls-sim-reset-btn');

  const stopLsPlayback = () => {
    lsState.playing = false;
    if (lsState.playTimer) {
      clearTimeout(lsState.playTimer);
      lsState.playTimer = null;
    }
    if (lsWaBubble) lsWaBubble.classList.remove('playing');
    if (lsWaVideo && lsState.userKind === 'video') {
      lsWaVideo.muted = true;
    }
    if (lsWaSoundText) {
      lsWaSoundText.textContent = lsState.sound === 'none' ? '🔇 Sin audio' : '🔊 Toca para oír';
    }
  };

  const renderLsMedia = () => {
    const preset = lsPresets[lsState.preset] || lsPresets.lol;
    const transformVal = `translate(${lsState.panX}%, ${lsState.panY}%) scale(${(lsState.zoom / 100).toFixed(2)})`;

    if (lsState.userFileUrl) {
      if (lsCropVisual) lsCropVisual.style.display = 'none';
      if (lsWaVisual) lsWaVisual.style.display = 'none';
      if (lsResetBtn) lsResetBtn.style.display = 'inline-flex';

      const isImg = lsState.userKind === 'image';
      if (lsCropImg) {
        lsCropImg.style.display = isImg ? 'block' : 'none';
        if (isImg) {
          lsCropImg.src = lsState.userFileUrl;
          lsCropImg.style.transform = transformVal;
        }
      }
      if (lsWaImg) {
        lsWaImg.style.display = isImg ? 'block' : 'none';
        if (isImg) {
          lsWaImg.src = lsState.userFileUrl;
          lsWaImg.style.transform = transformVal;
        }
      }
      if (lsCropVideo) {
        lsCropVideo.style.display = !isImg ? 'block' : 'none';
        if (!isImg) {
          if (lsCropVideo.src !== lsState.userFileUrl) lsCropVideo.src = lsState.userFileUrl;
          lsCropVideo.style.transform = transformVal;
          lsCropVideo.play().catch(() => {});
        }
      }
      if (lsWaVideo) {
        lsWaVideo.style.display = !isImg ? 'block' : 'none';
        if (!isImg) {
          if (lsWaVideo.src !== lsState.userFileUrl) lsWaVideo.src = lsState.userFileUrl;
          lsWaVideo.style.transform = transformVal;
          lsWaVideo.play().catch(() => {});
        }
      }
    } else {
      if (lsResetBtn) lsResetBtn.style.display = 'none';
      if (lsCropImg) lsCropImg.style.display = 'none';
      if (lsWaImg) lsWaImg.style.display = 'none';
      if (lsCropVideo) lsCropVideo.style.display = 'none';
      if (lsWaVideo) lsWaVideo.style.display = 'none';

      const cardHtml = `
        <div class="ls-sticker-card-demo" style="background:${preset.bg}">
          <span class="ls-sticker-emoji">${preset.emoji}</span>
          <span class="ls-sticker-caption">${preset.caption}</span>
        </div>`;

      if (lsCropVisual) {
        lsCropVisual.style.display = 'flex';
        lsCropVisual.innerHTML = cardHtml;
        lsCropVisual.style.transform = transformVal;
      }
      if (lsWaVisual) {
        lsWaVisual.style.display = 'flex';
        lsWaVisual.innerHTML = cardHtml;
        lsWaVisual.style.transform = transformVal;
      }
    }

    if (lsCropCoords) {
      lsCropCoords.textContent = `Encuadre: ${lsState.zoom}% · X:${lsState.panX >= 0 ? '+' : ''}${Math.round(lsState.panX)} Y:${lsState.panY >= 0 ? '+' : ''}${Math.round(lsState.panY)}`;
    }
  };

  const renderLsControls = () => {
    const preset = lsPresets[lsState.preset] || lsPresets.lol;
    const totalTimeline = 10;
    const end = Math.min(totalTimeline, lsState.start + lsState.duration);
    const leftPct = (lsState.start / totalTimeline) * 100;
    const widthPct = Math.max(8, ((end - lsState.start) / totalTimeline) * 100);

    if (lsTrimWindow) {
      lsTrimWindow.style.left = `${leftPct}%`;
      lsTrimWindow.style.width = `${Math.min(100 - leftPct, widthPct)}%`;
    }
    if (lsTrimText) {
      lsTrimText.textContent = `${lsState.start.toFixed(1)}s – ${end.toFixed(1)}s`;
    }
    if (lsStartLabel) lsStartLabel.textContent = `${lsState.start.toFixed(1)} s`;
    if (lsDurLabel) lsDurLabel.textContent = `${lsState.duration.toFixed(1)} s`;

    if (lsAudioHint) lsAudioHint.textContent = lsAudioDescriptions[lsState.sound] || '';
    if (lsAudioPill) {
      lsAudioPill.textContent = lsState.sound === 'none' ? 'Sin pista de audio' : 'Opus 24 kbps';
    }
    if (lsSendDesc) lsSendDesc.textContent = lsSendDescriptions[lsState.sendMode] || '';

    const hasSound = lsState.sound !== 'none';
    if (lsWaSoundBadge) {
      lsWaSoundBadge.style.borderColor = hasSound ? 'rgba(16, 185, 129, 0.55)' : 'rgba(255, 255, 255, 0.2)';
    }
    if (lsWaSoundText && !lsState.playing) {
      lsWaSoundText.textContent = hasSound ? '🔊 Toca para oír' : '🔇 Sin audio';
    }

    if (lsWaDualNote) {
      lsWaDualNote.style.display = hasSound && lsState.sendMode === 'dual' ? 'block' : 'none';
      const secInt = String(Math.max(1, Math.round(lsState.duration))).padStart(2, '0');
      lsWaDualNote.textContent = `🎤 Nota de voz aparte (0:${secInt} · Modo Universal)`;
    }

    const estWebpKb = Math.min(485, Math.round((preset.webpBase * lsState.duration) / 5));
    const estAudioKb = hasSound ? Math.max(4, Math.round(lsState.duration * 3.4)) : 0;

    if (lsChipDim) lsChipDim.textContent = `📐 512×512 px`;
    if (lsChipDur) lsChipDur.textContent = `⏱️ ${lsState.duration.toFixed(1)} s`;
    if (lsChipWebp) lsChipWebp.textContent = `🖼️ WebP ~${estWebpKb} KB`;
    if (lsChipAudio) {
      lsChipAudio.textContent = hasSound ? `🔊 Opus ~${estAudioKb} KB` : '🔇 Sin audio';
    }
  };

  const playLsSynthSequence = () => {
    try {
      const AudioCtx = window.AudioContext || window.webkitAudioContext;
      if (!AudioCtx) return false;
      if (!lsState.audioCtx) lsState.audioCtx = new AudioCtx();
      if (lsState.audioCtx.state === 'suspended') lsState.audioCtx.resume();

      const ctx = lsState.audioCtx;
      const preset = lsPresets[lsState.preset] || lsPresets.lol;
      const notes =
        lsState.sound === 'mic'
          ? [330, 440, 392, 523.25]
          : lsState.sound === 'upload'
          ? [293.66, 369.99, 440, 587.33]
          : preset.notes;

      const now = ctx.currentTime;
      const stepDur = 0.13;
      for (let loop = 0; loop < 3; loop++) {
        notes.forEach((freq, idx) => {
          const t0 = now + loop * (notes.length * stepDur + 0.18) + idx * stepDur;
          const osc = ctx.createOscillator();
          const gain = ctx.createGain();
          osc.type = lsState.sound === 'mic' ? 'triangle' : 'sine';
          osc.frequency.setValueAtTime(freq, t0);
          gain.gain.setValueAtTime(0.001, t0);
          gain.gain.exponentialRampToValueAtTime(0.11, t0 + 0.02);
          gain.gain.exponentialRampToValueAtTime(0.001, t0 + stepDur - 0.01);
          osc.connect(gain);
          gain.connect(ctx.destination);
          osc.start(t0);
          osc.stop(t0 + stepDur);
        });
      }
      return true;
    } catch {
      return false;
    }
  };

  const handlePlayWaSticker = () => {
    if (!lsWaBubble) return;
    if (lsState.sound === 'none') {
      if (lsWaToast) {
        lsWaToast.textContent = '💡 Elige Sonido original, Subir audio o Grabar voz arriba para escucharlo.';
      }
      return;
    }

    if (lsState.playing) {
      stopLsPlayback();
      return;
    }

    lsState.playing = true;
    lsWaBubble.classList.add('playing');
    if (lsWaSoundText) lsWaSoundText.textContent = '🔊 Sonando (bucle 3x)...';
    if (lsWaToast) lsWaToast.textContent = '';

    if (lsState.userFileUrl && lsState.userKind === 'video' && lsState.sound === 'original' && lsWaVideo) {
      lsWaVideo.currentTime = lsState.start;
      lsWaVideo.muted = false;
      lsWaVideo.play().catch(() => {
        playLsSynthSequence();
      });
    } else {
      playLsSynthSequence();
    }

    lsState.playTimer = setTimeout(() => {
      stopLsPlayback();
    }, 2400);
  };

  if (lsWaBubble) {
    lsWaBubble.addEventListener('click', handlePlayWaSticker);
    lsWaBubble.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        handlePlayWaSticker();
      }
    });
  }

  document.querySelectorAll('.ls-preset-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      stopLsPlayback();
      document.querySelectorAll('.ls-preset-btn').forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      lsState.preset = btn.dataset.lsPreset || 'lol';
      if (lsState.userFileUrl) {
        URL.revokeObjectURL(lsState.userFileUrl);
        lsState.userFileUrl = null;
        lsState.userKind = null;
      }
      renderLsMedia();
      renderLsControls();
    });
  });

  const lsSimFile = document.getElementById('ls-sim-file');
  const lsSimUploadBtn = document.getElementById('ls-sim-upload-btn');
  if (lsSimUploadBtn && lsSimFile) {
    lsSimUploadBtn.addEventListener('click', () => lsSimFile.click());
    lsSimFile.addEventListener('change', (e) => {
      const file = e.target.files?.[0];
      e.target.value = '';
      if (!file) return;
      stopLsPlayback();
      if (lsState.userFileUrl) URL.revokeObjectURL(lsState.userFileUrl);
      lsState.userFileUrl = URL.createObjectURL(file);
      lsState.userKind = file.type.startsWith('video/') ? 'video' : 'image';
      lsState.panX = 0;
      lsState.panY = 0;
      lsState.zoom = 108;
      if (lsCropZoom) lsCropZoom.value = '108';
      renderLsMedia();
      renderLsControls();
    });
  }

  if (lsResetBtn) {
    lsResetBtn.addEventListener('click', () => {
      stopLsPlayback();
      if (lsState.userFileUrl) {
        URL.revokeObjectURL(lsState.userFileUrl);
        lsState.userFileUrl = null;
        lsState.userKind = null;
      }
      lsState.panX = 0;
      lsState.panY = 0;
      lsState.zoom = 100;
      if (lsCropZoom) lsCropZoom.value = '100';
      renderLsMedia();
      renderLsControls();
    });
  }

  if (lsCropZoom) {
    lsCropZoom.addEventListener('input', (e) => {
      lsState.zoom = Number(e.target.value) || 100;
      renderLsMedia();
    });
  }

  if (lsCropStage) {
    let dragging = null;
    lsCropStage.addEventListener('pointerdown', (e) => {
      dragging = { startX: e.clientX, startY: e.clientY, initPanX: lsState.panX, initPanY: lsState.panY };
      lsCropStage.setPointerCapture?.(e.pointerId);
    });
    lsCropStage.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      const dx = ((e.clientX - dragging.startX) / 220) * 35;
      const dy = ((e.clientY - dragging.startY) / 220) * 35;
      lsState.panX = Math.max(-28, Math.min(28, dragging.initPanX + dx));
      lsState.panY = Math.max(-28, Math.min(28, dragging.initPanY + dy));
      renderLsMedia();
    });
    const endDrag = () => {
      dragging = null;
    };
    lsCropStage.addEventListener('pointerup', endDrag);
    lsCropStage.addEventListener('pointercancel', endDrag);
  }

  document.querySelectorAll('.ls-cap-pill').forEach((btn) => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.ls-cap-pill').forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      lsState.maxCap = Number(btn.dataset.lsCap) || 5;
      if (lsDurSlider) {
        lsDurSlider.max = String(lsState.maxCap);
        if (lsState.duration > lsState.maxCap) {
          lsState.duration = lsState.maxCap;
          lsDurSlider.value = String(lsState.maxCap);
        }
      }
      if (lsState.start + lsState.duration > 10) {
        lsState.start = Math.max(0, 10 - lsState.duration);
        if (lsStartSlider) lsStartSlider.value = String(lsState.start);
      }
      renderLsControls();
    });
  });

  if (lsStartSlider) {
    lsStartSlider.addEventListener('input', (e) => {
      lsState.start = Number(e.target.value) || 0;
      renderLsControls();
    });
  }

  if (lsDurSlider) {
    lsDurSlider.addEventListener('input', (e) => {
      lsState.duration = Math.min(lsState.maxCap, Math.max(1, Number(e.target.value) || 5));
      renderLsControls();
    });
  }

  document.querySelectorAll('.ls-sound-card').forEach((card) => {
    card.addEventListener('click', () => {
      stopLsPlayback();
      document.querySelectorAll('.ls-sound-card').forEach((c) => c.classList.remove('active'));
      card.classList.add('active');
      lsState.sound = card.dataset.lsSound || 'original';
      renderLsControls();
    });
  });

  document.querySelectorAll('.ls-send-pill').forEach((pill) => {
    pill.addEventListener('click', () => {
      document.querySelectorAll('.ls-send-pill').forEach((p) => p.classList.remove('active'));
      pill.classList.add('active');
      lsState.sendMode = pill.dataset.lsSend || 'audioSticker';
      renderLsControls();
    });
  });

  const lsFavBtn = document.getElementById('ls-wa-fav-btn');
  if (lsFavBtn && lsWaToast) {
    lsFavBtn.addEventListener('click', () => {
      lsWaToast.textContent = '⭐ En tu WhatsApp mantén presionado el sticker → "Añadir a favoritos".';
    });
  }

  // Launch tabs (Laptop / Celular / Docker)
  document.querySelectorAll('.ls-launch-tab').forEach((tab) => {
    tab.addEventListener('click', () => {
      const target = tab.dataset.lsLaunch;
      document.querySelectorAll('.ls-launch-tab').forEach((t) => t.classList.remove('active'));
      document.querySelectorAll('.ls-launch-panel').forEach((p) => p.classList.remove('active'));
      tab.classList.add('active');
      document.querySelector(`.ls-launch-panel[data-ls-panel="${target}"]`)?.classList.add('active');
    });
  });

  // Copy command buttons
  document.querySelectorAll('.ls-copy-btn').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const txt = btn.dataset.copy || '';
      if (!txt) return;
      try {
        await navigator.clipboard.writeText(txt);
        const orig = btn.textContent;
        btn.textContent = '✅ Copiado';
        setTimeout(() => {
          btn.textContent = orig;
        }, 1600);
      } catch {
        // Fallback silencioso
      }
    });
  });

  // Interactive 5-step guide checklist
  const lsStepCards = document.querySelectorAll('.ls-step-card');
  const lsProgFill = document.getElementById('ls-guide-progress-fill');
  const lsProgText = document.getElementById('ls-guide-progress-text');

  const updateLsProgress = () => {
    const total = lsStepCards.length || 5;
    const doneCount = document.querySelectorAll('.ls-step-card.done').length;
    const pct = Math.round((doneCount / total) * 100);
    if (lsProgFill) lsProgFill.style.width = `${pct}%`;
    if (lsProgText) {
      lsProgText.textContent =
        doneCount === total
          ? '🎉 ¡5 de 5 completados — ya dominas LexSticker!'
          : `${doneCount} de ${total} pasos completados`;
    }
  };

  lsStepCards.forEach((card) => {
    card.addEventListener('click', (e) => {
      if (e.target.closest('code')) return;
      card.classList.toggle('done');
      updateLsProgress();
    });
  });

  renderLsMedia();
  renderLsControls();
  updateLsProgress();

  // 11. Catálogo de Aplicaciones Lex Junior (filtros por plataforma + salto suave)
  const catalogFilterPills = document.querySelectorAll('.catalog-filter-pill');
  const catalogCards = document.querySelectorAll('.catalog-card');
  catalogFilterPills.forEach((pill) => {
    pill.addEventListener('click', () => {
      const target = pill.dataset.catalogFilter || 'all';
      catalogFilterPills.forEach((p) => p.classList.remove('active'));
      pill.classList.add('active');
      catalogCards.forEach((card) => {
        const platforms = (card.dataset.platform || '').split(/\s+/);
        const show = target === 'all' || platforms.includes(target);
        card.classList.toggle('hidden-by-filter', !show);
      });
    });
  });

  const scrollToCatalog = () => {
    const go = () => document.getElementById('catalogo')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
    if (normalizeRoute(window.location.hash) !== 'inicio') {
      window.location.hash = '#/inicio';
      activateRoute('inicio', false);
      setTimeout(go, 80);
    } else {
      go();
    }
  };

  document.getElementById('btn-jump-catalog')?.addEventListener('click', scrollToCatalog);
  document.getElementById('btn-nav-catalog')?.addEventListener('click', scrollToCatalog);

  // 12. Botón copiar número Yape en apartado Donaciones (#/donaciones)
  const copyYapeBtn = document.getElementById('donate-copy-yape');
  if (copyYapeBtn) {
    copyYapeBtn.addEventListener('click', async () => {
      const phone = '+51 922 840 585';
      const orig = copyYapeBtn.textContent;
      let copied = false;
      try {
        await navigator.clipboard.writeText(phone);
        copied = true;
      } catch {
        try {
          const tmp = document.createElement('textarea');
          tmp.value = phone;
          tmp.style.position = 'fixed';
          tmp.style.opacity = '0';
          document.body.appendChild(tmp);
          tmp.select();
          copied = document.execCommand('copy');
          document.body.removeChild(tmp);
        } catch {
          copied = false;
        }
      }
      copyYapeBtn.textContent = copied ? '✅ Número copiado' : phone;
      setTimeout(() => {
        copyYapeBtn.textContent = orig;
      }, 2000);
    });
  }
});
