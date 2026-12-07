// ═══════════════════════════════════════════════════════════════════════════
// LEX JUNIOR BROWSER v2.8.8 — MULTI-ROUTE WEBSITE & INTERACTIVE SIMULATOR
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
      metaThemeColor.setAttribute('content', isDark ? '#0B0D1F' : '#DCEBFF');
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

  let onThemeEnteredHook = null;
  let entranceTimer = null;

  const scheduleEntranceCleanup = () => {
    clearTimeout(entranceTimer);
    entranceTimer = setTimeout(() => {
      document.documentElement.classList.remove('is-entering', 'entering-light', 'entering-dark');
    }, 1250);
  };

  const replayThemeEntrance = (isDark) => {
    const root = document.documentElement;
    if (!window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) {
      root.classList.remove('is-entering', 'entering-light', 'entering-dark');
      void root.offsetWidth;
      root.classList.add('is-entering', isDark ? 'entering-dark' : 'entering-light');
      scheduleEntranceCleanup();
    }
    if (typeof onThemeEnteredHook === 'function') {
      onThemeEnteredHook(isDark);
    }
  };

  applySiteTheme(document.documentElement.getAttribute('data-theme') === 'dark' ? 'dark' : 'light', false);
  scheduleEntranceCleanup();

  themeToggleBtn?.addEventListener('click', () => {
    const currentIsDark = document.documentElement.getAttribute('data-theme') === 'dark';
    const nextIsDark = !currentIsDark;
    applySiteTheme(nextIsDark ? 'dark' : 'light', true);
    replayThemeEntrance(nextIsDark);
  });

  // 1. Router Cliente Multi-Ruta
  const routePages = document.querySelectorAll('.route-page');
  const navRouteLinks = document.querySelectorAll('.nav-route-link');
  const navLinksContainer = document.getElementById('nav-links');

  const routeTitles = {
    'inicio': 'Lex Junior — Software Local, Apps Gratuitas y Sistemas Comerciales',
    'lex-alerts': 'Lex Alerts APK — Monitor de Cobros Yape y Plin por Voz | Lex Junior',
    'lex-pos': 'Lex Junior POS — Sistema de Ventas, Caja, SUNAT e Inventario 100% Local | Lex Junior',
    'lex-scolar': 'LexScolar — Gestión Escolar Local, Portería QR, WhatsApp y Portal 24/7 | Lex Junior',
    'funciones': 'Lex Junior Browser — Simulador, Descargas y Perfiles de Privacidad A/B/C',
    'lex-sticker': 'LexSticker — Estudio de Stickers con Audio para WhatsApp | Lex Junior',
    'lex-class': 'Lex Junior Class — Academia Interactiva | Lex Junior',
    'documentacion': 'Documentación Oficial y Manual Técnico — Lex Junior',
    'faq': 'Preguntas y Respuestas (FAQ) — Lex Junior',
    'novedades': 'Novedades y Changelog — Lex Junior'
  };

  let pendingModalAfterBoot = null;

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
    if (clean === 'donaciones' || clean === 'donacion' || clean === 'apoyar' || clean === 'yape') {
      pendingModalAfterBoot = 'apoyar';
      return 'inicio';
    }
    if (clean === 'contactar' || clean === 'contacto' || clean === 'soporte') {
      pendingModalAfterBoot = 'contactar';
      return 'inicio';
    }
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

    document.querySelectorAll('[data-dropdown].open').forEach((dd) => {
      dd.classList.remove('open');
      dd.querySelector('.nav-dropdown-trigger')?.setAttribute('aria-expanded', 'false');
    });

    syncVisitorCounterForRoute(targetRoute);

    if (scrollToTop) {
      window.scrollTo({ top: 0, left: 0, behavior: 'instant' });
      document.documentElement.scrollTop = 0;
      document.body.scrollTop = 0;
    }
  };

  window.addEventListener('hashchange', () => {
    const route = normalizeRoute(window.location.hash);
    activateRoute(route, true);
    if (pendingModalAfterBoot) {
      const m = pendingModalAfterBoot;
      pendingModalAfterBoot = null;
      openCatalogModal(m);
    }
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
  const closeAllNavDropdowns = () => {
    document.querySelectorAll('[data-dropdown].open').forEach((dd) => {
      dd.classList.remove('open');
      dd.querySelector('.nav-dropdown-trigger')?.setAttribute('aria-expanded', 'false');
    });
  };

  activateRoute(normalizeRoute(window.location.hash), false);

  document.querySelectorAll('[data-dropdown]').forEach((dropdown) => {
    const trigger = dropdown.querySelector('.nav-dropdown-trigger');
    trigger?.addEventListener('click', (e) => {
      e.stopPropagation();
      const wasOpen = dropdown.classList.contains('open');
      closeAllNavDropdowns();
      if (!wasOpen) {
        dropdown.classList.add('open');
        trigger.setAttribute('aria-expanded', 'true');
      }
    });
  });

  document.addEventListener('click', (e) => {
    if (!e.target.closest('[data-dropdown]')) {
      closeAllNavDropdowns();
    }
  });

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
    const catBrowserVer = document.getElementById('catalog-browser-ver');
    if (catBrowserVer && version) {
      catBrowserVer.textContent = sizeMb
        ? `${version} · ${sizeMb} MB · SHA-256`
        : `${version} · SHA-256 Verificado`;
    }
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

        const version = latestBrowserRelease?.tag_name || downloadMetricsState?.version || 'v2.8.8';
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
  let lexPosManifest = null;
  let lexScolarManifest = null;
  let lexAlertsManifest = null;

  fetch('./updates/lexpos.json', { cache: 'no-store' })
    .then((r) => (r.ok ? r.json() : null))
    .then((m) => {
      if (!m) return;
      lexPosManifest = m;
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
      lexScolarManifest = m;
      const lbl = document.getElementById('scolar-demo-meta-label');
      if (lbl && m.sizeMb) {
        lbl.textContent = `Instalador Web Compacto (${m.fileName || 'LexScolarDemoSetup.exe'} · ${m.sizeMb} MB · SHA-256) · Demo ${m.demoDays || 10}d / ${m.demoMaxStudents || 35} alumnos`;
      }
    })
    .catch(() => {});

  // Cargar metadatos de Lex Alerts APK
  fetch('./updates/lexalerts.json', { cache: 'no-store' })
    .then((r) => (r.ok ? r.json() : null))
    .then((m) => {
      if (!m) return;
      lexAlertsManifest = m;
      const sizeSpan = document.getElementById('la-apk-size-route');
      if (sizeSpan && m.sizeMb) {
        sizeSpan.textContent = String(m.sizeMb);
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

  // 11. Catálogo Ordenado: Filtros por grupo + Ventana Emergente Interactiva (Modal)
  const filterBtns = document.querySelectorAll('.catalog-filter-btn');
  const catalogGroups = document.querySelectorAll('[data-catalog-group]');

  filterBtns.forEach((btn) => {
    btn.addEventListener('click', () => {
      const filter = btn.dataset.catalogFilter || 'all';
      filterBtns.forEach((b) => {
        const isActive = b === btn;
        b.classList.toggle('active', isActive);
        b.setAttribute('aria-selected', String(isActive));
      });
      catalogGroups.forEach((grp) => {
        const groupKey = grp.dataset.catalogGroup;
        grp.hidden = filter !== 'all' && groupKey !== filter;
      });
    });
  });

  // Scroll suave desde Hero ("Explorar Catálogo de Apps ↓")
  document.getElementById('hero-explore-btn')?.addEventListener('click', (e) => {
    e.preventDefault();
    document.getElementById('catalogo')?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  });

  const copyTextReliable = async (value) => {
    try {
      await navigator.clipboard.writeText(value);
      return true;
    } catch {
      try {
        const tmp = document.createElement('textarea');
        tmp.value = value;
        tmp.style.position = 'fixed';
        tmp.style.opacity = '0';
        document.body.appendChild(tmp);
        tmp.select();
        const ok = document.execCommand('copy');
        document.body.removeChild(tmp);
        return ok;
      } catch {
        return false;
      }
    }
  };

  const modalBackdrop = document.getElementById('catalog-modal-backdrop');
  const modalBody = document.getElementById('catalog-modal-body');
  const modalCloseBtn = document.getElementById('catalog-modal-close');
  let lastModalOpener = null;

  const buildModalContent = (key) => {
    const browserVer = downloadMetricsState?.version || 'v2.8.8';
    const browserSize = downloadMetricsState?.sizeMb ? `${downloadMetricsState.sizeMb} MB` : 'Windows x64';
    const alertsVer = lexAlertsManifest?.version || 'v1.1.0';
    const alertsSize = lexAlertsManifest?.sizeMb || '2.6';
    const posSize = lexPosManifest?.sizeMb || '1.1';
    const scolarSize = lexScolarManifest?.sizeMb || '1.1';

    if (key === 'apoyar') {
      return `
        <div class="modal-badges">
          <span class="catalog-tag">💜 YAPE OFICIAL · PERÚ</span>
          <span class="catalog-tag tag-emerald">5 DE 7 APPS 100 % GRATIS</span>
        </div>
        <div class="modal-head">
          <div class="modal-icon">💜</div>
          <div>
            <h3 class="modal-title" id="catalog-modal-title">Apoyar al Ecosistema Lex Junior</h3>
          </div>
        </div>
        <p class="modal-lead">
          Hoy <strong>5 de 7 herramientas son 100 % gratuitas y sin publicidad invasiva</strong> (<strong>Lex Alerts</strong> —incluso conectándolo con Lex POS—, <strong>Lex Junior Browser</strong>, <strong>LexSticker Web</strong>, <strong>Lex Class</strong> y <strong>Lex Player</strong>), mientras que <strong>Lex Junior POS</strong> y <strong>LexScolar</strong> se financian como software comercial de pago único. Si nuestras apps gratuitas ayudan a tu negocio o estudios, tu aporte voluntario ayuda a mantener servidores y mejoras.
        </p>
        <div class="modal-yape-box">
          <div class="modal-yape-qr">
            <img src="assets/yape-qr-lexjunior.png" alt="QR oficial Yape de Junior Jhair Pacherrez Neira" />
          </div>
          <div class="modal-yape-info">
            <h4>Junior Jhair Pacherrez Neira</h4>
            <div class="modal-yape-phone">+51 922 840 585</div>
            <div class="modal-actions">
              <button type="button" class="btn btn-primary btn-sm" id="modal-copy-yape-btn">
                <span>📋 Copiar número Yape</span>
              </button>
              <a href="assets/yape-qr-lexjunior.png" class="btn btn-secondary btn-sm" download="Yape-LexJunior.png">
                <span>⬇ Guardar QR</span>
              </a>
            </div>
            <p class="modal-trust-note">QR interoperable válido desde Yape o Plin en Perú. Aporte 100 % voluntario.</p>
          </div>
        </div>
        <div class="modal-actions">
          <a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20acabo%20de%20realizar%20un%20aporte%20voluntario%20para%20Lex%20Junior." target="_blank" rel="noopener noreferrer" class="btn btn-secondary btn-sm">
            <span>💬 Avisar por WhatsApp</span>
          </a>
        </div>
      `;
    }

    if (key === 'contactar') {
      return `
        <div class="modal-badges">
          <span class="catalog-tag tag-emerald">ATENCIÓN DIRECTA · SIN INTERMEDIARIOS</span>
          <span class="catalog-tag">PERÚ · LIMA / TODAS LAS REGIONES</span>
        </div>
        <div class="modal-head">
          <div class="modal-icon">💬</div>
          <div>
            <h3 class="modal-title" id="catalog-modal-title">Contactar al Creador y Vendedor</h3>
          </div>
        </div>
        <p class="modal-lead">
          Comunícate directo con <strong>Junior Jhair Pacherrez Neira</strong> para solicitar tu licencia única de <strong>Lex Junior POS</strong> o <strong>LexScolar</strong>, resolver dudas técnicas o coordinar una demostración.
        </p>
        <div class="modal-contact-grid">
          <a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20deseo%20informaci%C3%B3n%20y%20cotizaci%C3%B3n%20de%20Lex%20Junior%20POS." target="_blank" rel="noopener noreferrer" class="btn btn-primary btn-lg">
            <span>🧾 Consultar por Lex Junior POS (WhatsApp)</span>
          </a>
          <a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20deseo%20informaci%C3%B3n%20de%20LexScolar%20para%20mi%20instituci%C3%B3n." target="_blank" rel="noopener noreferrer" class="btn btn-secondary btn-lg">
            <span>🏫 Consultar por LexScolar / Portal Escolar (WhatsApp)</span>
          </a>
          <a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20tengo%20una%20consulta%20sobre%20las%20aplicaciones%20Lex%20Junior." target="_blank" rel="noopener noreferrer" class="btn btn-secondary btn-lg">
            <span>💬 Soporte General / WhatsApp +51 922 840 585</span>
          </a>
          <a href="mailto:juniortopscr7@gmail.com?subject=Contacto%20Ecosistema%20Lex%20Junior" class="btn btn-secondary btn-lg">
            <span>📧 juniortopscr7@gmail.com</span>
          </a>
        </div>
        <p class="modal-trust-note">Licencias comerciales de pago único vinculadas al hardware, con respaldo local.</p>
      `;
    }

    const catalogItems = {
      'lex-alerts': {
        badges: [
          { text: `NUEVA · ANDROID 8.0+`, cls: 'tag-emerald' },
          { text: `${alertsVer} · EDICIÓN WEB`, cls: '' },
          { text: 'CONECTA CON LEX POS PC', cls: 'tag-purple' },
        ],
        iconHtml: '<img src="assets/lexalerts-logo.svg" alt="Lex Alerts" />',
        title: 'Lex Alerts — Avisos de Pagos por Voz',
        lead: 'Escucha al instante cobros de Yape, Plin, Bim, BBVA, BCP, Agora/Sip, Lemon Cash e Izipay con volumen Turbo anti-ruido, pronunciación peruana natural (RENIEC), widget en vivo, actualización directa in-app y conexión cifrada sin internet con Lex Junior POS y Multi-Caja.',
        bullets: [
          'Soporte completo para Yape, Plin, Bim Perú, BBVA, BCP, Lemon Cash e Izipay',
          'Volumen Turbo Mercado (+dB con protección en audífonos) y timbre nítido',
          'Actualización directa dentro de la app con firma SHA-256 y respaldo preventivo',
          'Diccionario fonético peruano (RENIEC), puente LAN con Lex POS y cierre PDF/Excel',
        ],
        primaryBtn: `<a href="./downloads/LexAlerts-v1.1.0.apk" class="btn btn-primary btn-lg" download><span>⬇ Descargar APK Web (${alertsSize} MB)</span></a>`,
        route: 'lex-alerts',
        routeLabel: 'Ver guía y detalles →',
        note: 'Firmado SHA-256 · Próximamente en Play Store · 100 % gratis (incluyendo puente LAN con Lex POS)',
      },
      'lex-browser': {
        badges: [
          { text: `WINDOWS 10 / 11 (64-BIT)`, cls: '' },
          { text: `${browserVer} · 100 % GRATIS`, cls: 'tag-emerald' },
          { text: 'SIN TELEMETRÍA PROPIA', cls: 'tag-purple' },
        ],
        iconHtml: '<img src="assets/logo.png" alt="Lex Junior Browser" />',
        title: 'Lex Junior Browser',
        lead: 'Navegador veloz sobre .NET 8 y WebView2 diseñado sin seguimiento ni cuentas obligatorias. Integra bloqueo nativo de anuncios en C#, editor PDF completo y herramientas multimedia bajo demanda.',
        bullets: [
          'Escudo LexShield Core (lex-shield.lex) con búsqueda O(1) y desbloqueo de reproductores',
          'Lex PDF Studio para documentos locales y URLs web (dibuja, resalta y firma sin pérdida)',
          'Amplificador de volumen hasta 300 %, página flotante PiP y extractor multimedia bajo demanda',
          'Perfiles de Privacidad A/B/C, bóveda cifrada DPAPI, PIN + Modo Invitado y +Lex integrado',
        ],
        primaryBtn: `<a href="https://github.com/JuniorJhair/Lex-Junior/releases/latest/download/LexJuniorSetup.exe" class="btn btn-primary btn-lg" download><span>⬇ Descargar para Windows (${browserSize})</span></a>`,
        route: 'funciones',
        routeLabel: 'Abrir simulador y descargas →',
        note: 'Actualizador con verificación criptográfica SHA-256 · Licencia GPL-3.0',
      },
      'lex-pos': {
        badges: [
          { text: 'COMERCIAL · PAGO ÚNICO', cls: 'tag-amber' },
          { text: 'DEMO GRATUITA 10 DÍAS', cls: 'tag-emerald' },
          { text: 'WINDOWS 10 / 11', cls: '' },
        ],
        iconHtml: '<img src="assets/pos.png" alt="Lex Junior POS" />',
        title: 'Lex Junior POS — Punto de Venta Multi-Rubro',
        lead: 'Sistema comercial 100 % local en SQLite para bodegas, farmacias, ferreterías, restaurantes y negocios generales. Funciona sin internet y recibe cobros de Lex Alerts en tiempo real.',
        bullets: [
          'Demo multi-rubro desde el arranque: elige Bodega, Farmacia, Ferretería, Restaurante o General',
          'Venta por unidad, blíster, caja, granel (kg/g/L/m) y monto exacto desde S/ 0.10 + lotes FEFO',
          'Ticketera 58mm/80mm/A4, Pantalla Cliente secundaria, Excel .xlsx masivo y XML UBL SUNAT',
          'Puente LAN cifrado Wi-Fi/USB con Lex Alerts Android para validar Yape/Plin con 1 clic',
        ],
        primaryBtn: `<a href="./downloads/LexPosDemoSetup.exe" class="btn btn-primary btn-lg" download><span>🧪 Descargar Demo 10 Días (${posSize} MB)</span></a>`,
        extraBtn: `<a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20deseo%20informaci%C3%B3n%20sobre%20la%20licencia%20%C3%BAnica%20de%20Lex%20Junior%20POS." target="_blank" rel="noopener noreferrer" class="btn btn-secondary btn-lg"><span>💬 Adquirir Licencia</span></a>`,
        route: 'lex-pos',
        routeLabel: 'Ver detalles completos →',
        note: 'Demo de 10 días o 150 ventas · Conserva tus datos si decides activar',
      },
      'lex-scolar': {
        badges: [
          { text: 'COMERCIAL · PAGO ÚNICO', cls: 'tag-amber' },
          { text: 'DEMO GRATUITA 10 DÍAS', cls: 'tag-emerald' },
          { text: 'COLEGIOS E INSTITUTOS', cls: '' },
        ],
        iconHtml: '<img src="assets/school.png" alt="LexScolar" />',
        title: 'LexScolar — Gestión Escolar, WhatsApp y Portal 24/7',
        lead: 'Control académico, asistencias por carnet QR con lectura por voz, cobro de pensiones, bot WhatsApp con horario configurable por el director y portal web independiente por institución.',
        bullets: [
          'Portería rápida con cámara QR o lector USB + anuncio de tardanzas y alertas por WhatsApp',
          'Horarios y plantillas de WhatsApp configurables directamente por la dirección del colegio',
          'Portal Web 24/7 por institución con Supabase gratuito + Cloudflare Pages (< 500 alumnos sin costo mensual)',
          'Pensiones, becas, libretas PDF bimestrales, respaldo .lxsbak y licencia única por equipo',
        ],
        primaryBtn: `<a href="./downloads/LexScolarDemoSetup.exe" class="btn btn-primary btn-lg" download><span>🧪 Descargar Demo 10 Días (${scolarSize} MB)</span></a>`,
        extraBtn: `<a href="https://wa.me/51922840585?text=Hola%20Junior%2C%20deseo%20informaci%C3%B3n%20sobre%20LexScolar." target="_blank" rel="noopener noreferrer" class="btn btn-secondary btn-lg"><span>💬 Solicitar Licencia</span></a>`,
        route: 'lex-scolar',
        routeLabel: 'Ver arquitectura escolar →',
        note: 'Demo de 10 días / hasta 35 alumnos · Base SQLite local con respaldos',
      },
      'lex-player': {
        badges: [
          { text: 'ANDROID TV / MÓVIL', cls: '' },
          { text: '100 % GRATIS', cls: 'tag-emerald' },
          { text: 'COMPLEMENTO +LEX', cls: 'tag-purple' },
        ],
        iconHtml: '📺',
        title: 'Lex Player APK — Reproductor Ligero de Listas',
        lead: 'Lanzador Android limpio sin publicidad invasiva ni cuentas obligatorias para reproducir tus listas M3U / VOD / Xtream, diseñado como complemento opcional de +Lex Media.',
        bullets: [
          'Compatible con Android TV, TV Box y teléfonos Android sin configuraciones complejas',
          'Sin anuncios en pantalla, sin rastreo de uso ni recolección de listas personales',
          'Ideal junto con Lex Media del navegador Lex Junior (credenciales protegidas por DPAPI)',
        ],
        primaryBtn: `<a href="https://github.com/JuniorJhair/Lex-Junior/releases/download/player-v1.1/LexJuniorPlayerSetup.exe" class="btn btn-primary btn-lg" download><span>⬇ Descargar Complemento v1.1</span></a>`,
        route: 'funciones',
        routeLabel: 'Ver módulo +Lex en Browser →',
        note: 'Descarga directa oficial alojada en GitHub Releases',
      },
      'lex-sticker': {
        badges: [
          { text: 'SOLO WEB · SIN INSTALAR', cls: 'tag-purple' },
          { text: '100 % GRATIS', cls: 'tag-emerald' },
        ],
        iconHtml: '<img src="assets/lexsticker-logo.png" alt="LexSticker" />',
        title: 'LexSticker — Estudio de Stickers con Audio para WhatsApp',
        lead: 'Crea stickers cuadrados animados o estáticos con pista de audio WebP + Opus directamente desde tu navegador de PC o celular, sin scripts locales ni programas adicionales.',
        bullets: [
          'Recorte visual 1:1 con zoom y encuadre sobre video, GIF o foto propia',
          'Elige audio original del video, archivo MP3/WAV o grabación en vivo con micrófono',
          'Incluye guía interactiva y simulador de prueba antes de enviar por WhatsApp',
        ],
        primaryBtn: `<a href="./lexsticker/" class="btn btn-sticker btn-lg"><span>🎙️ Abrir LexSticker Web →</span></a>`,
        route: 'lex-sticker',
        routeLabel: 'Ver guía y simulador →',
        note: 'Procesamiento en servidor público gratuito y sesiones aisladas por usuario',
      },
      'lex-class': {
        badges: [
          { text: 'ACADEMIA INTERACTIVA', cls: 'tag-purple' },
          { text: '100 % GRATIS · OFFLINE', cls: 'tag-emerald' },
        ],
        iconHtml: '🎓',
        title: 'Lex Junior Class — Universo de Aprendizaje',
        lead: 'Academia educativa incluida gratis dentro de Lex Junior Browser (✦ +Lex → 🎓 Lex Class o lex://class) para reforzar Matemáticas e Inglés paso a paso sin distracciones ni anuncios.',
        bullets: [
          'Matemáticas paso a paso en 5 niveles: aritmética posicional, fracciones y cálculo',
          'Inglés práctico + LexBook de vocabulario para primaria, secundaria y nivel pre',
          'Modo Práctica guiada, Exámenes cronometrados 0–20 y paisaje sonoro 100 % offline',
        ],
        primaryBtn: `<a href="https://github.com/JuniorJhair/Lex-Junior/releases/latest/download/LexJuniorSetup.exe" class="btn btn-primary btn-lg" download><span>⬇ Descargar con Lex Browser</span></a>`,
        route: 'lex-class',
        routeLabel: 'Ver ruta de estudio →',
        note: 'Incluida gratis dentro de Lex Junior Browser sin suscripciones',
      },
      documentacion: {
        badges: [
          { text: 'MANUAL OFICIAL', cls: 'tag-purple' },
          { text: '9 SECCIONES TÉCNICAS', cls: '' },
        ],
        iconHtml: '📚',
        title: 'Documentación Oficial y Referencia Técnica',
        lead: 'Consulta guías claras de instalación, verificación de firmas SHA-256, diferencias entre los Perfiles de Privacidad A/B/C, cifrado DPAPI, Lex POS y atajos de teclado.',
        bullets: [
          'Instalación limpia, actualización verificada SHA-256 y detección automática de WebView2',
          'Guía detallada de Lex PDF Studio (local y virtual con protección SSRF)',
          'Atajos de teclado completos y configuración recomendada para tiendas y colegios',
        ],
        primaryBtn: `<button type="button" class="btn btn-primary btn-lg" data-modal-route="documentacion"><span>📚 Abrir Documentación Completa →</span></button>`,
        route: null,
        routeLabel: '',
        note: 'Manual técnico actualizado del ecosistema Lex Junior',
      },
      faq: {
        badges: [
          { text: 'CENTRO DE AYUDA', cls: 'tag-purple' },
          { text: 'BUSCADOR INTEGRADO', cls: '' },
        ],
        iconHtml: '❓',
        title: 'Preguntas y Respuestas (FAQ)',
        lead: 'Encuentra respuestas directas sobre qué ocurre con tu base de datos al desinstalar, cómo probar las Demos gratuitas de 10 días, el puente LAN Yape/Plin y el aviso Windows SmartScreen.',
        bullets: [
          'Filtros por producto: Lex POS, Lex Alerts, Browser, Lex Class y LexSticker',
          'Explicación clara de Edición Web APK vs Google Play Store en Lex Alerts',
          'Detalles de conservación de datos al migrar de Demo 10 días a Licencia Única',
        ],
        primaryBtn: `<button type="button" class="btn btn-primary btn-lg" data-modal-route="faq"><span>❓ Ir a Preguntas Frecuentes →</span></button>`,
        route: null,
        routeLabel: '',
        note: '¿Tienes otra duda específica? Escríbenos directo desde Contactar',
      },
      novedades: {
        badges: [
          { text: 'CHANGELOG OFICIAL', cls: 'tag-purple' },
          { text: 'HISTORIAL TRANSPARENTE', cls: '' },
        ],
        iconHtml: '✨',
        title: 'Novedades y Historial de Versiones',
        lead: 'Revisa cada lanzamiento nuevo, mejora multi-rubro, parches de estabilidad y blindajes de seguridad en LexScolar, Lex Junior POS, Lex Junior Browser y Lex Alerts.',
        bullets: [
          'LexScolar v1.0.0 Demo: Bot WhatsApp configurable y portal Supabase + Cloudflare',
          'Lex Junior POS: Demo multi-rubro (5 rubros), lotes FEFO y cobro exacto con botones/manual',
          'Lex Junior Browser v2.8.8: descargas persistentes HTTP Range, anti-suspensión, historial en flechas ←/→ y retorno inteligente de pestaña',
        ],
        primaryBtn: `<button type="button" class="btn btn-primary btn-lg" data-modal-route="novedades"><span>✨ Ver Changelog Completo →</span></button>`,
        route: null,
        routeLabel: '',
        note: 'Registro cronológico de cambios reales y mejoras verificadas',
      },
    };

    const item = catalogItems[key];
    if (!item) return null;

    const badgesHtml = item.badges
      .map((b) => `<span class="catalog-tag ${b.cls}">${b.text}</span>`)
      .join('');
    const bulletsHtml = item.bullets.map((li) => `<li>${li}</li>`).join('');
    const routeBtnHtml = item.route
      ? `<button type="button" class="btn btn-secondary btn-lg" data-modal-route="${item.route}"><span>${item.routeLabel}</span></button>`
      : '';

    return `
      <div class="modal-badges">${badgesHtml}</div>
      <div class="modal-head">
        <div class="modal-icon">${item.iconHtml}</div>
        <div>
          <h3 class="modal-title" id="catalog-modal-title">${item.title}</h3>
        </div>
      </div>
      <p class="modal-lead">${item.lead}</p>
      <ul class="modal-bullets">${bulletsHtml}</ul>
      <div class="modal-actions">
        ${item.primaryBtn}
        ${item.extraBtn || ''}
        ${routeBtnHtml}
      </div>
      <p class="modal-trust-note">${item.note}</p>
    `;
  };

  const closeCatalogModal = () => {
    if (!modalBackdrop || modalBackdrop.hidden) return;
    modalBackdrop.hidden = true;
    modalBackdrop.setAttribute('aria-hidden', 'true');
    document.body.style.overflow = '';
    if (lastModalOpener && typeof lastModalOpener.focus === 'function') {
      lastModalOpener.focus();
      lastModalOpener = null;
    }
  };

  const openCatalogModal = (key, opener = null) => {
    if (!modalBackdrop || !modalBody) return;
    const html = buildModalContent(key);
    if (!html) return;

    lastModalOpener = opener;
    closeAllNavDropdowns();
    navLinksContainer?.classList.remove('open');

    modalBody.innerHTML = html;
    modalBackdrop.hidden = false;
    modalBackdrop.setAttribute('aria-hidden', 'false');
    document.body.style.overflow = 'hidden';

    modalBody.querySelectorAll('[data-modal-route]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const route = btn.getAttribute('data-modal-route');
        closeCatalogModal();
        if (route) {
          window.location.hash = `#/${route}`;
          activateRoute(route, true);
        }
      });
    });

    const modalYapeBtn = document.getElementById('modal-copy-yape-btn');
    if (modalYapeBtn) {
      modalYapeBtn.addEventListener('click', async () => {
        const phone = '+51 922 840 585';
        const ok = await copyTextReliable(phone);
        modalYapeBtn.innerHTML = ok ? '<span>✅ Número copiado</span>' : `<span>${phone}</span>`;
        setTimeout(() => {
          modalYapeBtn.innerHTML = '<span>📋 Copiar número Yape</span>';
        }, 2000);
      });
    }

    modalCloseBtn?.focus();
  };

  document.querySelectorAll('[data-modal-key]').forEach((card) => {
    card.addEventListener('click', () => openCatalogModal(card.dataset.modalKey, card));
    card.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        openCatalogModal(card.dataset.modalKey, card);
      }
    });
  });

  document.querySelectorAll('[data-open-modal]').forEach((trigger) => {
    trigger.addEventListener('click', (e) => {
      e.preventDefault();
      openCatalogModal(trigger.dataset.openModal, trigger);
    });
  });

  modalCloseBtn?.addEventListener('click', closeCatalogModal);
  modalBackdrop?.addEventListener('click', (e) => {
    if (e.target === modalBackdrop) closeCatalogModal();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      closeAllNavDropdowns();
      closeCatalogModal();
    }
  });

  if (pendingModalAfterBoot) {
    const m = pendingModalAfterBoot;
    pendingModalAfterBoot = null;
    setTimeout(() => openCatalogModal(m), 80);
  }

  // 12. Cielo interactivo senior:
  //     - Tema Claro (por defecto): cielo celeste suave, nubes blancas escultóricas, pajaritos y viento interactivo
  //     - Tema Oscuro: estrellas en los costados (centro limpio detrás del texto) y estrellas fugaces en marco
  const initAmbientSky = () => {
    const canvas = document.getElementById('ambient-sky-canvas');
    if (!canvas || window.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    let width = 0;
    let height = 0;
    let stars = [];
    let clouds = [];
    let cloudSprites = [];
    let birds = [];
    let meteors = [];
    let wisps = [];
    let rafId = null;
    let lastTime = performance.now();
    let introStartedAt = lastTime;
    let nextMeteorAt = lastTime + 2200;
    let companionMeteorAt = 0;
    let nextWispAt = lastTime + 1100;

    const pointer = { nx: 0, ny: 0, targetNx: 0, targetNy: 0, rawX: -999, rawY: -999 };
    window.addEventListener(
      'pointermove',
      (e) => {
        pointer.rawX = e.clientX;
        pointer.rawY = e.clientY;
        pointer.targetNx = width > 0 ? (e.clientX / width - 0.5) * 2 : 0;
        pointer.targetNy = height > 0 ? (e.clientY / height - 0.5) * 2 : 0;
      },
      { passive: true }
    );
    window.addEventListener(
      'mouseleave',
      () => {
        pointer.targetNx = 0;
        pointer.targetNy = 0;
        pointer.rawX = -999;
        pointer.rawY = -999;
      },
      { passive: true }
    );

    const makeCloudSprite = (variant) => {
      const cw = 360;
      const ch = 152;
      const off = document.createElement('canvas');
      off.width = cw;
      off.height = ch;
      const cctx = off.getContext('2d');
      if (!cctx) return off;

      const profiles = [
        [
          { x: 96, y: 92, r: 34 },
          { x: 142, y: 74, r: 44 },
          { x: 196, y: 66, r: 50 },
          { x: 248, y: 80, r: 40 },
          { x: 282, y: 96, r: 28 },
        ],
        [
          { x: 84, y: 94, r: 30 },
          { x: 132, y: 72, r: 46 },
          { x: 186, y: 78, r: 42 },
          { x: 236, y: 68, r: 44 },
          { x: 278, y: 90, r: 32 },
        ],
        [
          { x: 108, y: 96, r: 32 },
          { x: 158, y: 72, r: 48 },
          { x: 214, y: 78, r: 42 },
          { x: 264, y: 96, r: 30 },
        ],
        [
          { x: 92, y: 95, r: 28 },
          { x: 136, y: 80, r: 38 },
          { x: 188, y: 68, r: 46 },
          { x: 242, y: 82, r: 36 },
          { x: 284, y: 97, r: 26 },
        ],
      ];
      const domes = profiles[variant % profiles.length];

      const traceCloud = (offsetY = 0) => {
        cctx.beginPath();
        const first = domes[0];
        const last = domes[domes.length - 1];
        cctx.moveTo(first.x - first.r * 0.9, 108 + offsetY);
        for (let i = 0; i < domes.length; i++) {
          const d = domes[i];
          cctx.arc(d.x, d.y + offsetY, d.r, Math.PI * 0.92, Math.PI * 0.08, false);
        }
        cctx.lineTo(last.x + last.r * 0.85, 110 + offsetY);
        cctx.quadraticCurveTo(185, 122 + offsetY, first.x - first.r * 0.9, 108 + offsetY);
        cctx.closePath();
      };

      // Halo suave inferior celeste para dar volumen real
      cctx.save();
      cctx.filter = 'blur(8px)';
      traceCloud(6);
      cctx.fillStyle = 'rgba(138, 178, 228, 0.34)';
      cctx.fill();
      cctx.restore();

      // Silueta blanca principal con degradado limpio
      cctx.save();
      cctx.filter = 'blur(2.5px)';
      traceCloud(0);
      const grad = cctx.createLinearGradient(0, 22, 0, 120);
      grad.addColorStop(0, 'rgba(255, 255, 255, 0.98)');
      grad.addColorStop(0.62, 'rgba(250, 252, 255, 0.94)');
      grad.addColorStop(1, 'rgba(216, 232, 252, 0.86)');
      cctx.fillStyle = grad;
      cctx.fill();
      cctx.restore();

      return off;
    };

    const pickFlankStarCoord = (isCompact) => {
      if (isCompact) {
        const edgeSide = Math.random();
        if (edgeSide < 0.72) {
          const left = Math.random() < 0.5;
          return {
            x: left ? width * (0.02 + Math.random() * 0.16) : width * (0.82 + Math.random() * 0.16),
            y: height * (0.04 + Math.random() * 0.86),
            faintCenter: false,
          };
        }
        return {
          x: width * (0.18 + Math.random() * 0.64),
          y: height * (0.03 + Math.random() * 0.09),
          faintCenter: false,
        };
      }

      // En escritorio/tablet: ~92% en columnas laterales (0-24% y 76-100%) y franja superior/inferior
      const zone = Math.random();
      if (zone < 0.44) {
        return {
          x: width * (0.015 + Math.random() * 0.22),
          y: height * (0.05 + Math.random() * 0.88),
          faintCenter: false,
        };
      }
      if (zone < 0.88) {
        return {
          x: width * (0.765 + Math.random() * 0.22),
          y: height * (0.05 + Math.random() * 0.88),
          faintCenter: false,
        };
      }
      if (zone < 0.96) {
        return {
          x: width * (0.24 + Math.random() * 0.52),
          y: height * (0.02 + Math.random() * 0.095),
          faintCenter: false,
        };
      }
      return {
        x: width * (0.25 + Math.random() * 0.50),
        y: height * (0.85 + Math.random() * 0.12),
        faintCenter: true,
      };
    };

    const spawnBird = (fromEntrance = false, idx = 0) => {
      const goRight = fromEntrance ? idx % 2 === 0 : Math.random() > 0.35;
      const startX = fromEntrance
        ? width * (goRight ? 0.12 + idx * 0.06 : 0.88 - idx * 0.06)
        : goRight
          ? -35 - Math.random() * 70
          : width + 35 + Math.random() * 70;
      const bandTop = height * (0.08 + Math.random() * 0.24);
      birds.push({
        x: startX,
        y: bandTop,
        baseY: bandTop,
        vx: (goRight ? 1 : -1) * (0.75 + Math.random() * 0.55),
        vyBoost: 0,
        size: 7.5 + Math.random() * 4.5,
        phase: Math.random() * Math.PI * 2,
        flapSpeed: 0.0085 + Math.random() * 0.003,
        waveOffset: Math.random() * Math.PI * 2,
        alpha: 0.38 + Math.random() * 0.24,
        depth: 0.5 + Math.random() * 0.5,
      });
    };

    const spawnMeteor = (now, isCompanion = false, forceEdge = true) => {
      let sx;
      let sy;
      let vx;
      let vy;
      const rightFlank = Math.random() > 0.5;
      if (forceEdge && width >= 680) {
        if (rightFlank) {
          // Costado derecho: nace en x=74-84% y cruza hacia afuera-derecha sin invadir el texto central
          sx = width * (0.74 + Math.random() * 0.10);
          sy = height * (0.04 + Math.random() * 0.28);
          vx = 4.6 + Math.random() * 2.6;
          vy = 2.0 + Math.random() * 1.4;
        } else {
          // Costado izquierdo: nace en x=16-26% y cruza hacia afuera-izquierda sin invadir el texto central
          sx = width * (0.16 + Math.random() * 0.10);
          sy = height * (0.04 + Math.random() * 0.28);
          vx = -(4.6 + Math.random() * 2.6);
          vy = 2.0 + Math.random() * 1.4;
        }
      } else {
        sx = width * (rightFlank ? 0.68 : 0.14);
        sy = height * (0.02 + Math.random() * 0.10);
        vx = (rightFlank ? 1 : -1) * (4.2 + Math.random() * 2.2);
        vy = 1.6 + Math.random() * 1.1;
      }

      meteors.push({
        x: sx,
        y: sy,
        vx,
        vy,
        len: isCompanion ? 115 + Math.random() * 40 : 145 + Math.random() * 55,
        width: isCompanion ? 1.35 : 1.85,
        born: now,
        life: isCompanion ? 1250 + Math.random() * 280 : 1450 + Math.random() * 380,
      });
    };

    const spawnWisp = (now, isInitial = false) => {
      const sideBias = Math.random() < 0.72;
      const leftSide = Math.random() < 0.5;
      const x = sideBias
        ? width * (leftSide ? 0.04 + Math.random() * 0.22 : 0.72 + Math.random() * 0.22)
        : width * (0.28 + Math.random() * 0.44);
      const y = height * (isInitial ? 0.14 + Math.random() * 0.16 : 0.08 + Math.random() * 0.30);
      wisps.push({
        x,
        y,
        vx: (leftSide || !sideBias ? 1 : -1) * (2.5 + Math.random() * 1.4),
        vy: -0.25 + Math.random() * 0.5,
        len: 120 + Math.random() * 65,
        born: now,
        life: 1750 + Math.random() * 650,
      });
    };

    const buildScene = () => {
      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      width = window.innerWidth;
      height = window.innerHeight;
      canvas.width = Math.floor(width * dpr);
      canvas.height = Math.floor(height * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

      if (cloudSprites.length === 0) {
        cloudSprites = [0, 1, 2, 3].map((v) => makeCloudSprite(v));
      }

      const isCompact = width < 720;
      const starCount = isCompact ? 34 : 76;
      stars = Array.from({ length: starCount }, () => {
        const pt = pickFlankStarCoord(isCompact);
        return {
          x: pt.x,
          y: pt.y,
          r: pt.faintCenter ? 0.7 : 0.8 + Math.random() * 1.35,
          phase: Math.random() * Math.PI * 2,
          speed: 0.0008 + Math.random() * 0.0012,
          depth: 0.3 + Math.random() * 0.9,
          isSparkle: !pt.faintCenter && Math.random() < 0.18,
          faintCenter: pt.faintCenter,
        };
      });

      const cloudCount = isCompact ? 5 : 9;
      clouds = Array.from({ length: cloudCount }, (_, idx) => {
        const depth = 0.4 + (idx % 3) * 0.3;
        const scale = (isCompact ? 0.56 : 0.72 + depth * 0.34);
        const cw = 320 * scale;
        const ch = 135 * scale;
        // Posicionar nubes principalmente arriba y en los costados
        const yBand = idx % 2 === 0 ? height * (0.04 + Math.random() * 0.16) : height * (0.20 + Math.random() * 0.20);
        return {
          sprite: cloudSprites[idx % cloudSprites.length],
          x: (width / cloudCount) * idx + (Math.random() - 0.5) * 80,
          y: yBand,
          w: cw,
          h: ch,
          vx: (0.14 + Math.random() * 0.2) * depth,
          depth,
          alpha: (yBand < height * 0.15 ? 0.78 : 0.62) + Math.random() * 0.18,
        };
      });

      birds = [];
      const initialBirds = isCompact ? 2 : 4;
      for (let i = 0; i < initialBirds; i++) {
        spawnBird(true, i);
      }
    };

    const drawBird = (b, now, px, py) => {
      const bx = b.x + px * b.depth * 14;
      const by = b.y + Math.sin(now * 0.0015 + b.waveOffset) * 10 + py * b.depth * 10;
      // Alterna aleteos suaves con planeo natural
      const cycle = ((now * b.flapSpeed + b.phase) % (Math.PI * 4));
      const flap = cycle < Math.PI * 2 ? Math.sin(cycle * 2) * b.size * 0.52 : -b.size * 0.16;
      const wingW = b.size;

      ctx.save();
      ctx.strokeStyle = `rgba(54, 83, 130, ${b.alpha.toFixed(3)})`;
      ctx.lineWidth = 1.65;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(bx - wingW, by - flap);
      ctx.quadraticCurveTo(bx - wingW * 0.45, by - Math.abs(flap) * 0.55 - 2.2, bx, by);
      ctx.quadraticCurveTo(bx + wingW * 0.45, by - Math.abs(flap) * 0.55 - 2.2, bx + wingW, by - flap);
      ctx.stroke();
      ctx.restore();
    };

    onThemeEnteredHook = (isDark) => {
      const now = performance.now();
      introStartedAt = now;
      if (isDark) {
        meteors = [];
        setTimeout(() => {
          if (document.documentElement.getAttribute('data-theme') === 'dark') {
            spawnMeteor(performance.now(), false, true);
          }
        }, 160);
        nextMeteorAt = now + 2600;
      } else {
        wisps = [];
        spawnWisp(now, true);
        birds = [];
        const n = width < 720 ? 3 : 5;
        for (let i = 0; i < n; i++) spawnBird(true, i);
      }
    };

    // Disparar apertura inicial en la carga de página según tema
    if (document.documentElement.getAttribute('data-theme') === 'dark') {
      setTimeout(() => {
        if (document.documentElement.getAttribute('data-theme') === 'dark') {
          spawnMeteor(performance.now(), false, true);
        }
      }, 220);
    } else {
      spawnWisp(lastTime, true);
    }

    const render = (now) => {
      const dt = Math.min(Math.max((now - lastTime) / 16.667, 0.2), 2.5);
      lastTime = now;
      pointer.nx += (pointer.targetNx - pointer.nx) * 0.055;
      pointer.ny += (pointer.targetNy - pointer.ny) * 0.055;
      const px = pointer.nx;
      const py = pointer.ny;

      ctx.clearRect(0, 0, width, height);
      const isDark = document.documentElement.getAttribute('data-theme') === 'dark';
      const entranceFade = Math.min(Math.max((now - introStartedAt) / 750, 0.15), 1);

      if (isDark) {
        // Estrellas concentradas en los costados y bordes superiores
        for (let i = 0; i < stars.length; i++) {
          const s = stars[i];
          const sx = s.x + px * s.depth * 14;
          const sy = s.y + py * s.depth * 9;
          const pulse = 0.55 + 0.45 * Math.sin(now * s.speed + s.phase);
          const alpha = (s.faintCenter ? 0.10 + pulse * 0.08 : 0.22 + pulse * 0.54) * entranceFade;

          ctx.beginPath();
          ctx.arc(sx, sy, s.r, 0, Math.PI * 2);
          ctx.fillStyle = `rgba(226, 234, 255, ${alpha.toFixed(3)})`;
          ctx.fill();

          if (s.isSparkle) {
            const flare = s.r * 3.1 * (0.7 + pulse * 0.35);
            ctx.strokeStyle = `rgba(199, 210, 254, ${(alpha * 0.45).toFixed(3)})`;
            ctx.lineWidth = 0.85;
            ctx.beginPath();
            ctx.moveTo(sx - flare, sy);
            ctx.lineTo(sx + flare, sy);
            ctx.moveTo(sx, sy - flare);
            ctx.lineTo(sx, sy + flare);
            ctx.stroke();
          }
        }

        if (now >= nextMeteorAt && meteors.length < 2) {
          spawnMeteor(now, false, true);
          nextMeteorAt = now + 2800 + Math.random() * 2800;
          if (!companionMeteorAt && Math.random() < 0.30) {
            companionMeteorAt = now + 680 + Math.random() * 420;
          }
        }
        if (companionMeteorAt && now >= companionMeteorAt) {
          spawnMeteor(now, true, true);
          companionMeteorAt = 0;
        }

        for (let i = meteors.length - 1; i >= 0; i--) {
          const m = meteors[i];
          const elapsed = now - m.born;
          if (elapsed >= m.life) {
            meteors.splice(i, 1);
            continue;
          }
          const t = elapsed / m.life;
          const alpha = Math.pow(Math.sin(t * Math.PI), 0.78) * 0.88;
          const x2 = m.x + px * 10;
          const y2 = m.y + py * 6;
          const norm = Math.hypot(m.vx, m.vy) || 1;
          const tx = x2 - (m.vx / norm) * m.len;
          const ty = y2 - (m.vy / norm) * m.len;

          const grad = ctx.createLinearGradient(tx, ty, x2, y2);
          grad.addColorStop(0, 'rgba(165, 180, 252, 0)');
          grad.addColorStop(0.55, `rgba(199, 210, 254, ${(alpha * 0.45).toFixed(3)})`);
          grad.addColorStop(1, `rgba(255, 255, 255, ${alpha.toFixed(3)})`);

          ctx.strokeStyle = grad;
          ctx.lineWidth = m.width;
          ctx.lineCap = 'round';
          ctx.beginPath();
          ctx.moveTo(tx, ty);
          ctx.lineTo(x2, y2);
          ctx.stroke();

          ctx.beginPath();
          ctx.arc(x2, y2, m.width + 0.55, 0, Math.PI * 2);
          ctx.fillStyle = `rgba(255, 255, 255, ${alpha.toFixed(3)})`;
          ctx.fill();

          m.x += m.vx * dt;
          m.y += m.vy * dt;
        }
      } else {
        // Tema claro: nubes blancas definidas + aves en el cielo + viento suave interactivo
        for (let i = 0; i < clouds.length; i++) {
          const c = clouds[i];
          const drawX = c.x + px * c.depth * 22;
          const drawY = c.y + py * c.depth * 10;
          ctx.save();
          ctx.globalAlpha = c.alpha * entranceFade;
          ctx.drawImage(c.sprite, drawX - c.w * 0.5, drawY - c.h * 0.5, c.w, c.h);
          ctx.restore();

          c.x += c.vx * dt;
          if (c.x - c.w * 0.6 > width + 40) {
            c.x = -c.w * 0.65;
          }
        }

        // Viento pasando suavemente
        if (now >= nextWispAt && wisps.length < 2) {
          spawnWisp(now, false);
          nextWispAt = now + 3400 + Math.random() * 3200;
        }

        for (let i = wisps.length - 1; i >= 0; i--) {
          const w = wisps[i];
          const elapsed = now - w.born;
          if (elapsed >= w.life) {
            wisps.splice(i, 1);
            continue;
          }
          const t = elapsed / w.life;
          const alpha = Math.sin(t * Math.PI) * 0.62;
          const x2 = w.x + px * 12;
          const y2 = w.y + py * 8;
          const norm = Math.hypot(w.vx, w.vy) || 1;
          const tx = x2 - (w.vx / norm) * w.len;
          const ty = y2 - (w.vy / norm) * w.len;
          const cx = (tx + x2) * 0.5;
          const cy = (ty + y2) * 0.5 - 12;

          const grad = ctx.createLinearGradient(tx, ty, x2, y2);
          grad.addColorStop(0, 'rgba(255, 255, 255, 0)');
          grad.addColorStop(0.55, `rgba(255, 255, 255, ${(alpha * 0.72).toFixed(3)})`);
          grad.addColorStop(1, `rgba(255, 255, 255, ${alpha.toFixed(3)})`);

          ctx.strokeStyle = grad;
          ctx.lineWidth = 2.0;
          ctx.lineCap = 'round';
          ctx.beginPath();
          ctx.moveTo(tx, ty);
          ctx.quadraticCurveTo(cx, cy, x2, y2);
          ctx.stroke();

          w.x += w.vx * dt;
          w.y += w.vy * dt;
        }

        // Pajaritos volando alrededor y reaccionando sutilmente al cursor
        for (let i = birds.length - 1; i >= 0; i--) {
          const b = birds[i];
          if (pointer.rawX > 0) {
            const dist = Math.hypot(b.x - pointer.rawX, b.y - pointer.rawY);
            if (dist < 150) {
              b.vyBoost = -0.75;
            }
          }
          b.y += b.vyBoost * dt;
          b.vyBoost *= 0.94;
          b.x += b.vx * dt;

          drawBird(b, now, px, py);

          if (b.x < -120 || b.x > width + 120) {
            birds.splice(i, 1);
            spawnBird(false, i);
          }
        }
      }

      rafId = requestAnimationFrame(render);
    };

    const start = () => {
      if (rafId || document.hidden) return;
      lastTime = performance.now();
      rafId = requestAnimationFrame(render);
    };
    const stop = () => {
      if (rafId) {
        cancelAnimationFrame(rafId);
        rafId = null;
      }
    };

    buildScene();
    start();
    window.addEventListener('resize', buildScene);
    document.addEventListener('visibilitychange', () => (document.hidden ? stop() : start()));
  };

  initAmbientSky();
});
