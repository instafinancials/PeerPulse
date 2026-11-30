(() => {
    'use strict';

    if (window.__peerPulseReportAccessInitialized) return;
    window.__peerPulseReportAccessInitialized = true;

    const purchaseDialog = () =>
        document.getElementById('pp-report-buy-dialog');

    function showPopup(
        title,
        message,
        purchase = true,
        action = 'Open account settings'
    ) {
        const dialog = purchaseDialog();
        const configuredUrl =
            dialog?.dataset.purchaseUrl || '/Account/Settings';

        const target = new URL(configuredUrl, location.origin);
        const safeUrl = target.origin === location.origin
            ? target.href
            : '/Account/Settings';

        if (window.Swal?.fire) {
            window.Swal.fire({
                icon: purchase ? 'info' : 'error',
                title,
                text: message,
                showCancelButton: purchase,
                cancelButtonText: 'Close',
                confirmButtonText: purchase ? action : 'OK'
            }).then(result => {
                if (result.isConfirmed && purchase) {
                    location.assign(safeUrl);
                }
            });

            return;
        }

        if (!dialog) {
            window.alert(message);
            return;
        }

        dialog.querySelector('#pp-buy-title').textContent = title;
        dialog.querySelector('#pp-buy-message').textContent = message;

        const link = dialog.querySelector('a');
        link.href = safeUrl;
        link.hidden = !purchase;
        link.textContent = action;

        if (!dialog.open) dialog.showModal();
    }

    document.addEventListener('click', event => {
        if (!(event.target instanceof Element)) return;

        const element = event.target;
        const opener = element.closest('[data-open-directorship]');

        if (opener) {
            const dialog = document.getElementById(
                opener.dataset.openDirectorship
            );

            if (dialog instanceof HTMLDialogElement && !dialog.open) {
                dialog.showModal();
            }
        }

        element
            .closest('[data-close-directorship]')
            ?.closest('dialog')
            ?.close();

        if (element.matches('[data-directorship-dialog]')) {
            const box = element.getBoundingClientRect();

            if (
                event.clientX < box.left ||
                event.clientX > box.right ||
                event.clientY < box.top ||
                event.clientY > box.bottom
            ) {
                element.close();
            }
        }

        const upgrade = element.closest('[data-report-upgrade]');

        if (upgrade) {
            event.preventDefault();

            const starter =
                upgrade.dataset.planCode?.toUpperCase() === 'STARTER';

            const feature =
                upgrade.dataset.upgradeFeature || 'This information';

            showPopup(
                starter ? 'Unlock more with Growth' : 'Section locked',
                `${feature} is locked on your current plan. ` +
                (
                    starter
                        ? 'Explore Growth to access more company insights.'
                        : 'Open account settings to review access options.'
                ),
                true,
                starter ? 'Upgrade to Growth' : 'View access options'
            );
        }

        const buy = element.closest('[data-report-buy]');

        if (buy) {
            event.preventDefault();

            const exhausted = buy.dataset.buyReason === 'allowance';
            const label = buy.dataset.buyLabel || 'This PDF';

            showPopup(
                exhausted
                    ? 'PDF allowance used'
                    : 'PDF locked on your plan',
                exhausted
                    ? `${label}: this PDF's included download allowance has been used. Review additional download options in account settings.`
                    : `${label}: your plan does not include these PDF downloads. Review upgrade or purchase options in account settings.`,
                true,
                exhausted
                    ? 'View download options'
                    : 'Upgrade / Purchase access'
            );
        }

        if (element.closest('[data-close-buy]')) {
            purchaseDialog()?.close();
        }
    });

    function updateDownloadRow(row, remaining) {
        row.dataset.remaining = String(remaining);
        row.dataset.locked = remaining <= 0 ? 'true' : 'false';

        const counter = row.querySelector('[data-download-count]');

        if (counter) {
            counter.textContent = counter.dataset.compact === 'true'
                ? `${remaining} left`
                : `${remaining} download(s) remaining`;
        }

        const help = row.querySelector('[data-download-help]');

        if (help) {
            help.textContent = remaining <= 0
                ? "This PDF's download allowance has been used."
                : '';
        }
    }

    document.addEventListener('submit', async event => {
        const form = event.target;

        if (
            !(form instanceof HTMLFormElement) ||
            !form.matches('[data-pdf-download]')
        ) {
            return;
        }

        event.preventDefault();

        const row = form.closest('[data-pdf-row]');
        const button =
            form.querySelector('[data-download-button]') ||
            form.querySelector('[data-download-label]');

        if (!row || !button) {
            showPopup(
                'Download unavailable',
                'Reload the report and try again.',
                false
            );
            return;
        }

        const label =
            button.querySelector('[data-download-label]') || button;

        if (row.dataset.locked === 'true') {
            showPopup(
                'Buy more downloads',
                'The allowance for this PDF is used. Open account settings to buy additional downloads.'
            );
            return;
        }

        if (button.disabled) return;

        button.disabled = true;

        const original = label.textContent;
        label.textContent = 'Preparing...';

        try {
            const endpoint = new URL(form.action, location.origin);

            if (endpoint.origin !== location.origin) {
                throw new Error('The download request was rejected.');
            }

            const token = form.querySelector(
                '[name="__RequestVerificationToken"]'
            )?.value;

            const response = await fetch(endpoint.href, {
                method: 'POST',
                body: new FormData(form),
                credentials: 'same-origin',
                cache: 'no-store',
                headers: {
                    Accept: 'application/json',
                    ...(token ? { 'X-CSRF-TOKEN': token } : {})
                }
            });

            if (response.status === 401 || response.redirected) {
                throw new Error(
                    'Your session expired. Sign in again and reload the report.'
                );
            }

            const contentType =
                response.headers.get('content-type') || '';

            if (!contentType.includes('application/json')) {
                throw new Error(
                    'The request could not be confirmed. Reload the report and check your allowance.'
                );
            }

            const result = await response.json();

            if (!response.ok) {
                if (
                    result.reason === 'limit_reached' ||
                    result.reason === 'unlock_required'
                ) {
                    updateDownloadRow(row, 0);
                }

                const purchase = [
                    'locked',
                    'unlock_required',
                    'limit_reached'
                ].includes(result.reason);

                showPopup(
                    purchase ? 'Buy access' : 'Download unavailable',
                    result.message ||
                    'The download could not be prepared.',
                    purchase
                );
                return;
            }

            const get = (camel, pascal) =>
                result[camel] ?? result[pascal];

            const nextToken = get(
                'nextIntentToken',
                'NextIntentToken'
            );

            const url = get('downloadUrl', 'DownloadUrl');

            const remaining = Number(
                get('remainingDownloads', 'RemainingDownloads')
            );

            if (
                typeof url !== 'string' ||
                typeof nextToken !== 'string' ||
                !nextToken ||
                !Number.isSafeInteger(remaining) ||
                remaining < 0
            ) {
                throw new Error(
                    'The download could not be confirmed. Retry the same button to check the existing request.'
                );
            }

            const target = new URL(url, location.origin);

            if (target.origin !== location.origin) {
                throw new Error('The download link was rejected.');
            }

            form.querySelector('[name="IntentToken"]').value =
                nextToken;

            updateDownloadRow(row, remaining);

            const anchor = document.createElement('a');
            anchor.href = target.href;

            document.body.appendChild(anchor);
            anchor.click();
            anchor.remove();
        } catch (error) {
            showPopup(
                'Unable to download',
                error.message ||
                'Retry the same button to check the existing request.',
                false
            );
        } finally {
            const locked = row.dataset.locked === 'true';

            button.disabled = false;
            label.textContent = locked
                ? 'Locked · Buy more'
                : original;

            const actionTitle = locked
                ? 'PDF locked: download allowance used. Buy more downloads.'
                : `Download PDF · ${row.dataset.remaining} download(s) remaining`;

            button.setAttribute('aria-label', actionTitle);
            button.setAttribute('title', actionTitle);

            button.querySelector('[data-download-icon]')
                ?.toggleAttribute('hidden', locked);

            button.querySelector('[data-buy-icon]')
                ?.toggleAttribute('hidden', !locked);
        }
    });

    let previousDetails = [];
    let previousStyles = [];

    window.addEventListener('beforeprint', () => {
        const report = document.querySelector('.static-peer-report');

        if (!report) return;

        previousDetails = [...report.querySelectorAll('details')]
            .map(item => [item, item.open]);

        previousDetails.forEach(([item]) => {
            item.open = true;
        });

        previousStyles = [];

        for (
            let item = report;
            item;
            item = item.parentElement
        ) {
            previousStyles.push([
                item,
                item.getAttribute('style')
            ]);

            const styles = {
                height: 'auto',
                'max-height': 'none',
                'min-height': '0',
                overflow: 'visible',
                'overflow-x': 'visible',
                'overflow-y': 'visible'
            };

            for (const [name, value] of Object.entries(styles)) {
                item.style.setProperty(name, value, 'important');
            }
        }
    });

    window.addEventListener('afterprint', () => {
        previousDetails.forEach(([item, open]) => {
            item.open = open;
        });

        previousStyles.forEach(([item, style]) => {
            if (style === null) {
                item.removeAttribute('style');
            } else {
                item.setAttribute('style', style);
            }
        });

        previousDetails = [];
        previousStyles = [];
    });
})();