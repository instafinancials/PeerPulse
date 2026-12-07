(() => {
    'use strict';
    const report = document.querySelector('[data-report-ui]');
    if (!report || report.dataset.uiReady === 'true') return;
    report.dataset.uiReady = 'true';
    const body = report.querySelector('[data-report-body]');
    if (!body) return;
    document.body.classList.add('pp-report-page');
    function configureReportViewport() {
        const main = report.closest('main');
        const ancestors = [];
        document.documentElement.classList.add('pp-report-viewport');
        for (let parent = report.parentElement; parent && parent !== document.body; parent = parent.parentElement) {
            ancestors.push(parent);
            parent.classList.add('pp-report-ancestor');
            // Widen only the report's main-content wrapper, never the dashboard's flex shell.
            const insideMain = main ? main.contains(parent) : parent === report.parentElement;
            const cap = getComputedStyle(parent).maxWidth;
            if (insideMain && cap && cap !== 'none' && cap !== '100%') parent.classList.add('pp-report-width-container');
        }
        const owner = ancestors.find(node => /^(auto|scroll)$/.test(getComputedStyle(node).overflowY));
        if (!owner) return; // Normal document layouts keep the browser's single vertical scrollbar.
        owner.classList.add('pp-report-scroll-owner');
        document.documentElement.classList.add('pp-report-inner-scroll');
        document.body.classList.add('pp-report-inner-scroll');
        for (let parent = owner.parentElement; parent && parent !== document.body; parent = parent.parentElement)
            parent.classList.add('pp-report-scroll-shell');
        function fitViewport() {
            const top = Math.max(0, owner.getBoundingClientRect().top);
            const height = Math.max(0, window.innerHeight - top);
            owner.style.setProperty('--pp-report-scroll-height', `${height}px`);
        }
        fitViewport();
        window.addEventListener('resize', fitViewport, { passive: true });
    }
    configureReportViewport();
    // These report blocks have been removed; keep the existing application navigation clean.
    document.querySelectorAll('aside a[href*="#"]').forEach(link => {
        let hash;
        try { hash = new URL(link.href, location.href).hash; } catch { return; }
        if (!['#section-comparison', '#subsection-web-table'].includes(hash)) return;
        const row = link.closest('li');
        (row && row.querySelectorAll('a').length === 1 ? row : link).classList.add('pp-removed-report-link');
    });
    const reducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches === true;
    const limiters = [];
    let nextId = 0;

    function limitRows(container, rows) {
        if (rows.length <= 5) return;
        if (!container.id) container.id = `pp-report-list-${++nextId}`;
        const extra = rows.slice(5);
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'pp-show-more no-print inline-flex items-center rounded-lg border border-blue-200 bg-blue-50 px-3 py-1.5 text-xs font-semibold text-brand-primary-blue dark:border-gray-700 dark:bg-gray-800 dark:text-blue-300';
        button.setAttribute('aria-controls', container.id);
        const state = { extra, button, expanded: false };
        function render() {
            extra.forEach(row => { row.hidden = !state.expanded; });
            button.textContent = state.expanded ? 'Show less' : `Show more (${extra.length})`;
            button.setAttribute('aria-expanded', String(state.expanded));
        }
        button.addEventListener('click', () => {
            state.expanded = !state.expanded;
            render();
            schedule();
        });
        const actions = document.createElement('div');
        actions.className = 'pp-list-actions no-print flex w-full items-center justify-end px-3 py-2';
        // Keep essential alignment even when a stale/missing stylesheet is being replaced.
        actions.style.display = 'flex';
        actions.style.justifyContent = 'flex-end';
        actions.style.alignItems = 'center';
        actions.style.width = '100%';
        actions.style.boxSizing = 'border-box';
        actions.style.padding = '8px 12px 12px';
        button.style.margin = '0';
        actions.appendChild(button);
        const table = container.closest('table');
        if (container.tagName === 'TBODY' && table) {
            const wrapper = table.closest('.pp-table-scroll') || table;
            wrapper.insertAdjacentElement('afterend', actions);
        } else container.insertAdjacentElement('afterend', actions);
        state.render = render;
        limiters.push(state);
        render();
    }

    let companies = [];
    try { companies = JSON.parse(report.dataset.companyNames || '[]'); }
    catch { companies = []; }
    if (!Array.isArray(companies)) companies = [];

    function sizeComparisonTable(table, count, span) {
        const metricValue = Number(table.dataset.companyColumnWidth), labelValue = Number(table.dataset.reportLabelWidth);
        const metric = Number.isFinite(metricValue) && metricValue >= 60 && metricValue <= 400 ? metricValue : 280;
        const label = Number.isFinite(labelValue) && labelValue >= 80 && labelValue <= 400 ? labelValue : 220;
        const width = label + count * metric * span;
        table.style.setProperty('--pp-metric-width', `${metric}px`);
        table.style.setProperty('--pp-label-width', `${label}px`);
        table.style.minWidth = `${width}px`;
        if (table.dataset.reportCompact === 'true') table.style.width = `${width}px`;
    }

    function comparisonColumnSpan(table, names) {
        // Only company matrices have a frozen label column. Detail-dialog and
        // Starter director tables use ordinary independent columns.
        if (table.classList.contains('pp-basic-table') || table.closest('dialog')) return 0;
        const cells = table.tHead?.rows[0]?.cells;
        if (!cells || cells.length < 2 || (cells[0].colSpan || 1) !== 1) return 0;
        const span = cells[1].colSpan || 1;
        // Razor identifies these matrices explicitly, including when names are
        // abbreviated or the surrounding page has older company-name metadata.
        if (table.dataset?.reportMatrix === 'true') {
            return [...cells].slice(1).every(cell => (cell.colSpan || 1) === span) ? span : 0;
        }
        if (!names.length || cells.length !== names.length + 1) return 0;
        const normalize = value => String(value ?? '').replace(/\s+/g, ' ').trim().toUpperCase();
        return names.every((name, index) => normalize(name) &&
            normalize(cells[index + 1].textContent).includes(normalize(name)) &&
            (cells[index + 1].colSpan || 1) === span) ? span : 0;
    }

    function freezeComparisonLabels(table) {
        const corner = table.tHead?.rows[0]?.cells[0];
        if (corner) corner.classList.add('pp-frozen-label');
        // A second EPFO header row starts with Employees, not a label cell.
        for (const section of table.tBodies) for (const row of section.rows) {
            const first = row.cells[0];
            if (!first) continue;
            if ((first.colSpan || 1) === 1 && row.cells.length > 1) {
                first.classList.add('pp-frozen-label');
            } else if (row.cells.length === 1 && first.colSpan > 1) {
                // Financial category/empty rows span the entire table. Keep their
                // text visible without treating that spanning cell as a column.
                first.classList.add('pp-full-span-cell');
                if (!first.querySelector('.pp-full-span-content')) {
                    const content = document.createElement('div');
                    content.className = 'pp-full-span-content';
                    content.append(...first.childNodes);
                    first.appendChild(content);
                }
            }
        }
    }

    function alignFloatingHeader(copy, original, tableLeft, clipLeft) {
        copy.style.transform = `translateX(${tableLeft - clipLeft}px)`;
        const first = copy.tHead?.rows[0]?.cells[0];
        const source = original.tHead?.rows[0]?.cells[0];
        if (!first || !source || !source.classList.contains('pp-frozen-label')) return;
        // The visual copy is translated manually; native sticky positioning here
        // would apply a second horizontal offset.
        first.style.setProperty('position', 'relative', 'important');
        first.style.setProperty('left', 'auto', 'important');
        first.style.transform = `translateX(${source.getBoundingClientRect().left - tableLeft}px)`;
    }

    function floatingHeaderLayout(rect, head, clip, content, viewportWidth, top) {
        const left = Math.max(0, clip.left, content.left);
        const right = Math.min(viewportWidth, clip.right, content.right);
        if (right <= left || head.height <= 0 || head.top > top || rect.top >= top || rect.bottom <= top) return null;
        const headerTop = Math.min(top, rect.bottom - head.height);
        return { left, width: right - left, top: headerTop, clipTop: top - headerTop };
    }

    // Add a company header to matrices that previously contained only body rows.
    // Real table markup remains the source of both data and column widths.
    const tables = [...body.querySelectorAll('table')];
    tables.forEach(table => {
        if (!table.tHead && !table.classList.contains('pp-basic-table') && !table.closest('dialog') && companies.length && table.tBodies[0]?.rows[0]?.cells.length === companies.length + 1) {
            const row = table.createTHead().insertRow();
            ['Comparison', ...companies].forEach(label => {
                const cell = document.createElement('th');
                cell.scope = 'col';
                cell.textContent = String(label);
                row.appendChild(cell);
            });
        }
        let wrapper = table.parentElement;
        if (!wrapper.matches('.overflow-x-auto,.pp-table-scroll,.pp-lock-table-wrap,.pp-kyc-wrap')) {
            wrapper = document.createElement('div');
            table.before(wrapper);
            wrapper.appendChild(table);
        }
        wrapper.classList.add('pp-table-scroll');
        wrapper.tabIndex = 0;
        wrapper.setAttribute('role', 'region');
        wrapper.setAttribute('aria-label', 'Comparison table; scroll horizontally for more companies');
        table.classList.add('pp-ui-table');
        // Also cover an existing/additional 1.5.x matrix in these report sections.
        if (table.closest('#section-industry,#section-addresses,#section-filings') &&
            !table.closest('dialog') && !table.parentElement.closest('table')) table.dataset.reportMatrix = 'true';
        const span = comparisonColumnSpan(table, companies);
        if (span) {
            table.classList.add('pp-comparison-table');
            table.dataset.companyColumnSpan = String(span);
            sizeComparisonTable(table, table.tHead.rows[0].cells.length - 1, span);
            freezeComparisonLabels(table);
        }
    });

    const kyc = document.getElementById('section-kyc');
    if (kyc) tables.forEach(table => {
        if (kyc.contains(table) || (kyc.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING)) {
            [...table.tBodies].forEach(tbody => limitRows(tbody, [...tbody.rows]));
        }
    });
    body.querySelectorAll('[data-limit-list],.pp-id-list').forEach(list => { if (!list.matches('[data-preserve-director-style]')) limitRows(list, [...list.children].filter(child => child.tagName !== 'TEMPLATE')); });

    // Keep additional company-card grids in a single scrollable row too.
    if (companies.length) body.querySelectorAll('[class*="grid-cols-"]').forEach(grid => {
        if (grid.closest('#section-directors')) return;
        const children = [...grid.children];
        if (children.length !== companies.length) return;
        const isCompanyGrid = children.every((child, index) => {
            const name = child.querySelector('h3,h4,h5');
            return name?.textContent.trim().toUpperCase() === String(companies[index]).trim().toUpperCase();
        });
        if (isCompanyGrid) {
            grid.classList.add('pp-company-lane');
            children.forEach(child => child.classList.add('pp-company-panel'));
        }
    });

    function layoutCompanyLane(lane) {
        lane.classList.add('pp-company-lane');
        Object.assign(lane.style, { display: 'flex', flexDirection: 'row', flexWrap: 'nowrap', gap: '16px', overflowX: 'auto', maxWidth: '100%', alignItems: 'stretch' });
        lane.tabIndex = 0;
        lane.setAttribute('role', 'region');
        if (!lane.getAttribute('aria-label')) lane.setAttribute('aria-label', 'Company comparison cards; scroll horizontally');
        const fallback = Number(lane.dataset.companyCardWidth) || (lane.classList.contains('pp-charge-lane') ? 420 : lane.classList.contains('pp-basic-director-lane') ? 440 : 350);
        const width = `var(--pp-company-card-width,min(${fallback}px,calc(100vw - 48px)))`;
        [...lane.children].filter(panel => panel.tagName !== 'TEMPLATE').forEach(panel => {
            panel.classList.add('pp-company-panel');
            Object.assign(panel.style, { flex: `0 0 ${width}`, minWidth: width, maxWidth: width, boxSizing: 'border-box' });
        });
    }
    body.querySelectorAll('[data-company-cards],.pp-company-lane').forEach(layoutCompanyLane);

    function addPastDirectorLink() {
        if (!document.getElementById('subsection-past-directors')) return;
        const links = [...document.querySelectorAll('aside a[href*="#"]')];
        const id = link => { try { return new URL(link.href, location.href).hash.slice(1); } catch { return ''; } };
        if (links.some(link => id(link) === 'subsection-past-directors')) return;
        const previous = links.find(link => ['subsection-directors-list', 'subsection-active-directors'].includes(id(link)));
        if (!previous) return;
        const link = document.createElement('a');
        const url = new URL(location.href); url.hash = 'subsection-past-directors';
        link.href = url.href;
        link.className = previous.className;
        link.textContent = '• 3.3 Past / Inactive Directors';
        link.dataset.reportPastLink = 'true';
        link.dataset.ppReportSection = 'subsection-past-directors';
        link.style.fontSize = '11px';
        link.style.lineHeight = '1.5';
        const row = previous.closest('li');
        if (row && row.querySelectorAll('a').length === 1) {
            const next = document.createElement('li'); next.className = row.className; next.appendChild(link); row.insertAdjacentElement('afterend', next);
        } else previous.insertAdjacentElement('afterend', link);
    }
    addPastDirectorLink();

    const codeDialog = document.getElementById('pp-code-dialog');
    let codeOpener = null;
    report.addEventListener('click', event => {
        if (!(event.target instanceof Element)) return;
        if (!window.PeerPulseReportLoader && event.target.closest('[data-report-print]')) window.print();
        if (!window.PeerPulseReportLoader && event.target.closest('[data-report-share]')) {
            const status = document.getElementById('report-action-status');
            if (navigator.share) navigator.share({ title: document.title, url: location.href }).catch(() => { });
            else if (navigator.clipboard?.writeText) navigator.clipboard.writeText(location.href)
                .then(() => { if (status) status.textContent = 'Report link copied. Access still requires sign-in and authorization.'; })
                .catch(() => { if (status) status.textContent = 'Copy this page address to share the report link.'; });
        }
        const opener = event.target.closest('[data-hsn-template]');
        if (opener && codeDialog) {
            const template = document.getElementById(opener.dataset.hsnTemplate);
            if (!(template instanceof HTMLTemplateElement)) return;
            codeDialog.querySelector('[data-code-content]').replaceChildren(template.content.cloneNode(true));
            codeOpener = opener;
            if (!codeDialog.open) codeDialog.showModal();
        }
    });
    codeDialog?.addEventListener('close', () => codeOpener?.focus());
    codeDialog?.addEventListener('click', event => {
        if (event.target !== codeDialog) return;
        const rect = codeDialog.getBoundingClientRect();
        if (event.clientX < rect.left || event.clientX > rect.right || event.clientY < rect.top || event.clientY > rect.bottom) codeDialog.close();
    });

    const bars = [...body.querySelectorAll('[data-report-bar]')];
    report.classList.add('pp-ui-ready');
    function revealBars() {
        if (reducedMotion || !('IntersectionObserver' in window)) {
            bars.forEach(bar => bar.classList.add('pp-bar-visible'));
            return;
        }
        // Observe stable tracks: transformed fills can start with zero visible width.
        const tracks = new Map();
        bars.forEach(bar => {
            const track = bar.parentElement || bar;
            if (!tracks.has(track)) tracks.set(track, []);
            tracks.get(track).push(bar);
        });
        const observer = new IntersectionObserver(entries => entries.forEach(entry => {
            if (!entry.isIntersecting) return;
            (tracks.get(entry.target) || []).forEach(bar => bar.classList.add('pp-bar-visible'));
            observer.unobserve(entry.target);
        }), { threshold: 0.01 });
        tracks.forEach((_, track) => observer.observe(track));
    }
    // Allow the collapsed state to paint before revealing the fills.
    requestAnimationFrame(() => requestAnimationFrame(revealBars));

    // A fixed visual copy avoids the sticky/overflow-x conflict on page scrolling.
    // It is inert and aria-hidden; the real, accessible table header stays in place.
    const floating = document.createElement('div');
    floating.className = 'pp-floating-table-header no-print';
    floating.hidden = true;
    floating.inert = true;
    floating.setAttribute('aria-hidden', 'true');
    document.body.appendChild(floating);
    let activeTable = null, activeWidth = 0, clone = null, pending = false;
    const navLinks = [...document.querySelectorAll('[data-report-toc] a[href*="#"],aside a[href*="#section-"],aside a[href*="#subsection-"]')];
    const targets = [];
    navLinks.forEach(link => {
        let target;
        try { target = document.getElementById(decodeURIComponent(new URL(link.href, location.href).hash.slice(1))); }
        catch { return; }
        if (target && report.contains(target) && !targets.includes(target)) targets.push(target);
    });

    function topOffset() {
        let offset = 0;
        for (let ancestor = report.parentElement; ancestor && ancestor !== document.body; ancestor = ancestor.parentElement) {
            if (/(auto|scroll)/.test(getComputedStyle(ancestor).overflowY) && ancestor.scrollHeight > ancestor.clientHeight) {
                offset = Math.max(offset, ancestor.getBoundingClientRect().top);
                break;
            }
        }
        document.querySelectorAll('[data-dashboard-header],header').forEach(header => {
            if (report.contains(header) || !header.getClientRects().length) return;
            const style = getComputedStyle(header), rect = header.getBoundingClientRect(), area = report.getBoundingClientRect();
            if ((style.position === 'fixed' || style.position === 'sticky') && rect.top <= offset + 1 &&
                rect.bottom > offset && rect.right > area.left && rect.left < area.right) offset = rect.bottom;
        });
        report.style.setProperty('--pp-report-top', `${Math.max(0, offset)}px`);
        return Math.max(0, offset);
    }

    const originalLinkStyles = new WeakMap();
    function markSectionLink(link, active) {
        const properties = ['backgroundColor', 'color', 'boxShadow', 'fontWeight'];
        if (!originalLinkStyles.has(link)) originalLinkStyles.set(link, Object.fromEntries(properties.map(property => [property, link.style[property]])));
        link.classList.toggle('pp-section-active', active);
        if (active) {
            const dark = document.documentElement.classList.contains('dark');
            Object.assign(link.style, { backgroundColor: dark ? '#172b49' : '#eaf2ff', color: dark ? '#bfdbfe' : '#124da1', boxShadow: 'inset 3px 0 #175cd3', fontWeight: '700' });
            link.setAttribute('aria-current', 'location');
        } else {
            Object.assign(link.style, originalLinkStyles.get(link));
            link.removeAttribute('aria-current');
        }
    }
    function currentReportTarget(items, top) {
        let current = null, closestTop = -Infinity;
        items.forEach(target => {
            if (!target.getClientRects().length) return;
            const position = target.getBoundingClientRect().top;
            if (position <= top + 110 && position > closestTop) { current = target; closestTop = position; }
        });
        return current || items.find(target => target.getClientRects().length) || null;
    }
    function refresh() {
        pending = false;
        const top = topOffset();
        const current = currentReportTarget(targets, top);
        navLinks.forEach(link => {
            const hash = new URL(link.href, location.href).hash;
            const section = document.getElementById(hash.slice(1));
            const globalParent = !link.closest('[data-report-toc]') && current && section?.contains(current);
            const active = current && (hash === `#${current.id}` || globalParent);
            markSectionLink(link, Boolean(active));
        });
        let candidate = null, layout = null;
        for (const table of tables) {
            if (!table.classList.contains('pp-comparison-table') || !table.tHead || !table.getClientRects().length) continue;
            const rect = table.getBoundingClientRect(), head = table.tHead.getBoundingClientRect();
            const wrapper = table.closest('.pp-table-scroll'), clip = wrapper.getBoundingClientRect();
            const port = { left: clip.left + wrapper.clientLeft, right: clip.left + wrapper.clientLeft + wrapper.clientWidth };
            const next = floatingHeaderLayout(rect, head, port, body.getBoundingClientRect(), window.innerWidth, top);
            if (next) { candidate = table; layout = next; }
        }
        if (!candidate) { floating.hidden = true; activeTable = null; return; }
        const rect = candidate.getBoundingClientRect();
        if (candidate !== activeTable || candidate.offsetWidth !== activeWidth) {
            activeTable = candidate; activeWidth = candidate.offsetWidth;
            clone = document.createElement('table');
            clone.className = candidate.className;
            clone.style.width = `${activeWidth}px`;
            clone.style.minWidth = `${activeWidth}px`;
            clone.style.tableLayout = 'fixed';
            [...candidate.children].filter(node => node.tagName === 'COLGROUP').forEach(group => clone.appendChild(group.cloneNode(true)));
            const head = candidate.tHead.cloneNode(true);
            head.removeAttribute('id');
            head.querySelectorAll('[id]').forEach(node => node.removeAttribute('id'));
            const originals = [...candidate.tHead.querySelectorAll('th,td')];
            head.querySelectorAll('th,td').forEach((cell, index) => {
                const width = `${originals[index].getBoundingClientRect().width}px`;
                for (const property of ['width', 'min-width', 'max-width']) cell.style.setProperty(property, width, 'important');
                cell.style.boxSizing = 'border-box';
            });
            clone.appendChild(head);
            floating.replaceChildren(clone);
        }
        alignFloatingHeader(clone, candidate, rect.left, layout.left);
        floating.style.top = `${layout.top}px`;
        floating.style.left = `${layout.left}px`;
        floating.style.width = `${layout.width}px`;
        floating.style.clipPath = `inset(${layout.clipTop}px 0 0 0)`;
        floating.hidden = false;
    }
    function schedule() { if (!pending) { pending = true; requestAnimationFrame(refresh); } }
    document.addEventListener('scroll', schedule, { capture: true, passive: true });
    window.addEventListener('resize', () => { activeTable = null; schedule(); }, { passive: true });
    report.addEventListener('toggle', schedule, true);
    window.addEventListener('hashchange', schedule);
    if ('MutationObserver' in window) new MutationObserver(schedule).observe(document.documentElement, { attributes: true, attributeFilter: ['class'] });
    window.addEventListener('pageshow', () => { activeTable = null; schedule(); });
    if ('ResizeObserver' in window) new ResizeObserver(() => { activeTable = null; schedule(); }).observe(body);
    document.addEventListener('click', event => {
        if (!(event.target instanceof Element) || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        const link = event.target.closest('a[href*="#"]');
        if (!link) return;
        let url;
        try { url = new URL(link.href, location.href); } catch { return; }
        if (url.origin !== location.origin || url.pathname !== location.pathname || url.search !== location.search) return;
        let target;
        try { target = document.getElementById(decodeURIComponent(url.hash.slice(1))); } catch { return; }
        if (!target || !report.contains(target)) return;
        event.preventDefault();
        for (let parent = target.parentElement; parent && parent !== report; parent = parent.parentElement) {
            if (parent.tagName === 'DETAILS') parent.open = true;
        }
        if (target.tagName === 'DETAILS') target.open = true;
        target.scrollIntoView({ behavior: reducedMotion ? 'auto' : 'smooth', block: 'start' });
        history.replaceState(null, '', url.hash);
        schedule();
    });
    function trimCompanyColumns(table, start, end, total) {
        table.querySelectorAll('colgroup').forEach(node => node.remove());
        const span = Number(table.dataset.companyColumnSpan || 1);
        const full = total * span;
        [...table.rows].forEach(row => {
            const cells = [...row.cells];
            const width = cells.reduce((sum, cell) => sum + cell.colSpan, 0);
            if (cells.length === 1 && width === full + 1) {
                cells[0].colSpan = (end - start) * span + 1;
                return;
            }
            const prefix = width === full + 1 ? 1 : width === full && table.tHead?.contains(row) ? 0 : null;
            if (prefix === null) return;
            let column = 0;
            cells.forEach(cell => {
                const first = column;
                column += cell.colSpan;
                if (prefix === 1 && first === 0) return;
                if (column <= prefix + start * span || first >= prefix + end * span) cell.remove();
            });
        });
    }
    let printHost = null;
    function buildPrintReport() {
        if (printHost) return;
        printHost = document.createElement('div');
        printHost.id = 'pp-print-report';
        const total = companies.length;
        const requested = Number(report.dataset.printGroupSize || 4);
        const size = Number.isSafeInteger(requested) ? Math.max(1, Math.min(4, requested)) : 4;
        for (let start = 0; start < total; start += size) {
            const end = Math.min(start + size, total);
            const group = document.createElement('section');
            group.className = 'pp-print-group static-peer-report';
            const heading = document.createElement('h1');
            heading.textContent = 'PeerPulse Company Comparison';
            const note = document.createElement('p');
            note.textContent = `Companies ${start + 1}–${end} of ${total} on this report page · ${report.dataset.currency || 'INR'} · ${report.dataset.scale || ''}`;
            group.append(heading, note);
            const content = body.cloneNode(true);
            content.querySelectorAll('.pp-comparison-table').forEach(table => trimCompanyColumns(table, start, end, total));
            content.querySelectorAll('.pp-company-lane,[data-company-cards]').forEach(lane => {
                const panels = [...lane.children];
                if (panels.length === total) panels.forEach((panel, index) => {
                    if (index < start || index >= end) panel.remove();
                });
            });
            content.querySelectorAll('.pp-chart-panel [data-limit-list]').forEach(list => {
                const rows = [...list.children];
                if (rows.length === total) rows.forEach((row, index) => {
                    if (index < start || index >= end) row.remove();
                });
            });
            content.querySelectorAll('.report-expand-label,.report-collapse-label').forEach(label => label.closest('.inline-flex')?.remove());
            content.querySelectorAll('.no-print,dialog,template,.pp-directorship-dialog,input').forEach(node => node.remove());
            content.querySelectorAll('[data-company-cards],.pp-company-lane,.pp-company-panel').forEach(node => { ['display', 'flex', 'min-width', 'max-width', 'width', 'overflow-x'].forEach(property => node.style.removeProperty(property)); });
            content.querySelectorAll('button').forEach(button => {
                const label = document.createElement('span');
                label.className = button.className;
                label.textContent = button.textContent;
                button.replaceWith(label);
            });
            content.querySelectorAll('[id]').forEach(node => node.removeAttribute('id'));
            content.querySelectorAll('details').forEach(node => { node.open = true; });
            group.appendChild(content);
            printHost.appendChild(group);
        }
        document.body.appendChild(printHost);
        document.body.classList.add('pp-report-printing');
    }
    function clearPrintReport() {
        document.body.classList.remove('pp-report-printing');
        printHost?.remove();
        printHost = null;
    }
    window.addEventListener('beforeprint', () => {
        limiters.forEach(state => state.extra.forEach(row => { row.hidden = false; }));
        buildPrintReport();
    });
    window.addEventListener('afterprint', () => { clearPrintReport(); limiters.forEach(state => state.render()); schedule(); });
    schedule();
})();
