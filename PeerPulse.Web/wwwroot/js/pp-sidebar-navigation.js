/* Navigation only: MVC/Razor still renders all report data. Load once in _Layout. */
(() => {
    'use strict';
    if (window.PeerPulseSidebarNavigation) return;
    const sections = new Set([
        'section-master', 'section-registration', 'section-kyc', 'section-industry',
        'section-addresses', 'section-filings', 'section-websocial',
        'subsection-web-overview', 'subsection-web-table', 'section-directors',
        'subsection-director-count', 'subsection-directors-list', 'section-charges',
        'subsection-charges-summary', 'subsection-charges-list', 'section-employees',
        'subsection-employees-kpi', 'subsection-employees-table',
        'subsection-establishment-details', 'subsection-establishment-status',
        'section-financials'
    ]);
    const storageKey = 'peerpulse:pending-report-section';
    const lifetimeMs = 10 * 60 * 1000;

    function remember(id) {
        if (!sections.has(id)) return;
        try { sessionStorage.setItem(storageKey, JSON.stringify({ id, at: Date.now() })); }
        catch { /* Navigation works even when browser storage is disabled. */ }
    }

    function takePending() {
        try {
            const text = sessionStorage.getItem(storageKey);
            sessionStorage.removeItem(storageKey);
            if (!text) return null;
            const value = JSON.parse(text);
            const age = Date.now() - value.at;
            return sections.has(value.id) && Number.isFinite(age) &&
                age >= 0 && age < lifetimeMs ? value.id : null;
        } catch { return null; }
    }

    function hashId() {
        try {
            const id = decodeURIComponent(location.hash.slice(1));
            return sections.has(id) ? id : null;
        } catch { return null; }
    }

    function reveal(id, focus = false) {
        if (!sections.has(id)) return false;
        const target = document.getElementById(id);
        if (!target) return false;
        // A child may be inside a closed native report section.
        let details = target.closest('details');
        while (details) {
            details.open = true;
            details = details.parentElement?.closest('details');
        }
        target.style.scrollMarginTop = '96px';
        requestAnimationFrame(() => requestAnimationFrame(() => {
            target.scrollIntoView({
                block: 'start',
                behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth'
            });
            if (focus) {
                if (!target.hasAttribute('tabindex')) {
                    target.setAttribute('tabindex', '-1');
                    target.addEventListener('blur', () => target.removeAttribute('tabindex'), { once: true });
                }
                target.focus({ preventScroll: true });
            }
        }));
        return true;
    }

    function arrive() {
        const url = new URL(location.href);
        // On Select Peers, keep the intended section through save-and-open.
        const requested = url.searchParams.get('reportSectionId');
        if (requested && sections.has(requested)) remember(requested);
        const isReportDocument = document.querySelector('.static-peer-report') !== null;
        const fromHash = hashId();
        if (isReportDocument) {
            const pending = takePending();
            const id = fromHash || pending;
            if (!id) return;
            if (reveal(id) && !fromHash) {
                url.hash = id;
                history.replaceState(history.state, '', url.href);
            }
        } else if (fromHash) {
            reveal(fromHash);
        }
    }

    document.addEventListener('click', event => {
        const anchor = event.target.closest?.('a[data-pp-report-section]');
        if (!anchor || event.defaultPrevented || event.button !== 0 ||
            event.ctrlKey || event.metaKey || event.shiftKey || event.altKey ||
            anchor.hasAttribute('download') || (anchor.target && anchor.target !== '_self')) return;
        const id = anchor.dataset.ppReportSection;
        if (!sections.has(id)) return;
        const url = new URL(anchor.href, location.href);
        if (url.origin !== location.origin) return;
        if (url.pathname === location.pathname && url.search === location.search &&
            document.getElementById(id)) {
            event.preventDefault();
            if (url.hash !== location.hash) history.pushState(history.state, '', url.href);
            reveal(id, true);
            return;
        }
        if (url.searchParams.get('reportSectionId') === id) remember(id);
        // Allow normal navigation, browser authentication and server authorization.
    });
    window.addEventListener('hashchange', () => { const id = hashId(); if (id) reveal(id); });
    window.addEventListener('popstate', () => { const id = hashId(); if (id) reveal(id); });
    window.addEventListener('pageshow', event => { if (event.persisted) arrive(); });
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', arrive, { once: true });
    else arrive();
    window.PeerPulseSidebarNavigation = Object.freeze({ reveal });
})();
