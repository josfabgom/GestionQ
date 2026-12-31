// GestionQ Web - Global Client Helpers (v3)

(function () {
    // 1. Uppercase enforcement for catalog/entity inputs, excluding sensitive/technical fields
    document.addEventListener('input', function (e) {
        const el = e.target;
        if (!el || (el.tagName !== 'INPUT' && el.tagName !== 'TEXTAREA')) return;

        const type = (el.type || '').toLowerCase();
        if (type !== 'text' && el.tagName !== 'TEXTAREA') return;

        const name = (el.name || el.id || '').toLowerCase();
        if (
            el.dataset.noUppercase === 'true' ||
            el.dataset.tableFilter ||
            el.closest('.gq-search-box') ||
            name.includes('email') ||
            name.includes('mail') ||
            name.includes('password') ||
            name.includes('pass') ||
            name.includes('url') ||
            name.includes('host') ||
            name.includes('token') ||
            name.includes('key') ||
            name.includes('cmd') ||
            name === 'q' ||
            name === 'search'
        ) {
            return;
        }

        const start = el.selectionStart;
        const end = el.selectionEnd;
        const oldVal = el.value;
        const newVal = oldVal.toUpperCase();

        if (oldVal !== newVal) {
            el.value = newVal;
            if (start !== null && end !== null) {
                el.setSelectionRange(start, end);
            }
        }
    });

    // 2. Normalize text (accent-insensitive search helper)
    function normalizeText(str) {
        return (str || '')
            .toString()
            .normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '')
            .toLowerCase()
            .trim();
    }

    // 3. Unified Search Box (.gq-search-box) clear button + instant client table filtering (data-table-filter)
    function initSearchBoxes() {
        document.querySelectorAll('.gq-search-box').forEach(box => {
            const input = box.querySelector('input');
            const clearBtn = box.querySelector('.gq-search-clear');
            if (!input) return;

            const syncHasValue = () => {
                box.classList.toggle('has-value', input.value.trim().length > 0);
            };
            syncHasValue();

            input.addEventListener('input', syncHasValue);

            if (clearBtn) {
                clearBtn.addEventListener('click', function () {
                    input.value = '';
                    syncHasValue();
                    input.dispatchEvent(new Event('input', { bubbles: true }));
                    if (input.dataset.clearReloadUrl) {
                        window.location.href = input.dataset.clearReloadUrl;
                    } else if (!input.dataset.tableFilter && input.form) {
                        input.form.submit();
                    } else {
                        input.focus();
                    }
                });
            }
        });

        // Client-side instant table filtering: <input data-table-filter="#myTable" data-filter-count="#countEl" />
        document.querySelectorAll('[data-table-filter]').forEach(input => {
            const targetSelector = input.getAttribute('data-table-filter');
            const countSelector = input.getAttribute('data-filter-count');
            const applyFilter = () => {
                const table = document.querySelector(targetSelector);
                if (!table) return;
                const tbody = table.querySelector('tbody');
                if (!tbody) return;
                const term = normalizeText(input.value);
                const rows = tbody.querySelectorAll('tr:not(.gq-no-match-row)');
                let visibleCount = 0;

                rows.forEach(row => {
                    const rowText = normalizeText(row.textContent);
                    const match = !term || rowText.includes(term);
                    row.style.display = match ? '' : 'none';
                    if (match) visibleCount++;
                });

                let noMatchRow = tbody.querySelector('tr.gq-no-match-row');
                if (visibleCount === 0 && rows.length > 0) {
                    if (!noMatchRow) {
                        const colCount = table.querySelectorAll('thead th').length || 6;
                        noMatchRow = document.createElement('tr');
                        noMatchRow.className = 'gq-no-match-row';
                        noMatchRow.innerHTML = `<td colspan="${colCount}" style="text-align:center; padding: 1.75rem; color: var(--text-muted);"><i class="fa-solid fa-magnifying-glass" style="opacity:0.4; margin-right:6px;"></i>Sin coincidencias para "<strong></strong>"</td>`;
                        tbody.appendChild(noMatchRow);
                    }
                    noMatchRow.querySelector('strong').textContent = input.value.trim();
                    noMatchRow.style.display = '';
                } else if (noMatchRow) {
                    noMatchRow.style.display = 'none';
                }

                if (countSelector) {
                    const cEl = document.querySelector(countSelector);
                    if (cEl) cEl.textContent = `${visibleCount} de ${rows.length}`;
                }
            };

            input.addEventListener('input', applyFilter);
            if (input.value) applyFilter();
        });
    }

    // 4. Keyboard shortcut '/' to focus primary search input on the page
    document.addEventListener('keydown', function (e) {
        if (e.key !== '/' || e.ctrlKey || e.metaKey || e.altKey) return;
        const tag = (document.activeElement?.tagName || '').toUpperCase();
        if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || document.activeElement?.isContentEditable) return;

        const searchInput =
            document.querySelector('[data-primary-search="true"]') ||
            document.querySelector('.gq-search-box input') ||
            document.querySelector('#searchInput') ||
            document.querySelector('input[name="q"]');

        if (searchInput) {
            e.preventDefault();
            searchInput.focus();
            searchInput.select();
        }
    });

    // 5. Unified SweetAlert2 Confirmation for forms with data-confirm="..."
    document.addEventListener('submit', function (e) {
        const form = e.target;
        if (!form || form.tagName !== 'FORM') return;

        const confirmMsg = form.getAttribute('data-confirm');
        if (confirmMsg && form.dataset.confirmed !== 'true') {
            e.preventDefault();
            const title = form.getAttribute('data-confirm-title') || 'Confirmar acción';
            const btnText = form.getAttribute('data-confirm-btn') || 'Sí, confirmar';
            if (typeof Swal !== 'undefined') {
                Swal.fire({
                    title: title,
                    text: confirmMsg,
                    icon: 'warning',
                    showCancelButton: true,
                    confirmButtonColor: '#ef4444',
                    cancelButtonColor: '#64748b',
                    confirmButtonText: btnText,
                    cancelButtonText: 'Cancelar'
                }).then(result => {
                    if (result.isConfirmed) {
                        form.dataset.confirmed = 'true';
                        form.requestSubmit ? form.requestSubmit() : form.submit();
                    }
                });
            } else if (window.confirm(confirmMsg)) {
                form.dataset.confirmed = 'true';
                form.submit();
            }
            return;
        }

        // 6. Anti double-click loading state on POST forms (opt-out with data-no-loading="true")
        const method = (form.getAttribute('method') || 'get').toLowerCase();
        if (method !== 'post' || form.dataset.noLoading === 'true') return;
        if (form.dataset.submitting === 'true') {
            e.preventDefault();
            return;
        }
        form.dataset.submitting = 'true';

        const submitter = e.submitter || form.querySelector('button[type="submit"], input[type="submit"]');
        if (submitter && !submitter.disabled) {
            submitter.disabled = true;
            if (submitter.tagName === 'BUTTON') {
                submitter.dataset.origHtml = submitter.innerHTML;
                const isIconOnly = submitter.innerText.trim().length === 0;
                submitter.innerHTML = isIconOnly
                    ? '<i class="fa-solid fa-spinner fa-spin"></i>'
                    : '<i class="fa-solid fa-spinner fa-spin"></i> Procesando...';
            }
            // Safety fallback restore if navigation is cancelled (e.g. file download)
            setTimeout(() => {
                form.dataset.submitting = 'false';
                if (submitter.disabled) {
                    submitter.disabled = false;
                    if (submitter.dataset.origHtml) submitter.innerHTML = submitter.dataset.origHtml;
                }
            }, 8000);
        }
    });

    document.addEventListener('DOMContentLoaded', initSearchBoxes);
})();
