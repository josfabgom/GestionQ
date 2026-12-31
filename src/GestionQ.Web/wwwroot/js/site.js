// GestionQ Web - Global Client Helpers

// Uppercase enforcement for catalog/entity inputs, excluding sensitive/technical fields
document.addEventListener('input', function (e) {
    const el = e.target;
    if (!el || (el.tagName !== 'INPUT' && el.tagName !== 'TEXTAREA')) return;

    const type = (el.type || '').toLowerCase();
    if (type !== 'text' && el.tagName !== 'TEXTAREA') return;

    const name = (el.name || el.id || '').toLowerCase();
    if (
        el.dataset.noUppercase === 'true' ||
        name.includes('email') ||
        name.includes('mail') ||
        name.includes('password') ||
        name.includes('pass') ||
        name.includes('url') ||
        name.includes('host') ||
        name.includes('token') ||
        name.includes('key') ||
        name.includes('cmd') ||
        name === 'q'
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
