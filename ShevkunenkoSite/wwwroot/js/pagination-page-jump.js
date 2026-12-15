(() => {
    'use strict';

    function initialize() {
        document.querySelectorAll('.pagination-jump').forEach(block => {
            const input = block.querySelector('.pagination-jump-input');
            const button = block.querySelector('.pagination-jump-button');
            const message = block.querySelector('.pagination-jump-message');
            const total = Number(block.dataset.totalPages);
            const template = block.dataset.pageUrl;
            const marker = block.dataset.pageMarker;
            if (!input || !button || !message || !template || !marker ||
                !Number.isSafeInteger(total) || total < 1) return;

            function validate() {
                const value = input.value;
                const page = Number(value);
                const valid = input.validity.valid && /^\d+$/.test(value) &&
                    Number.isSafeInteger(page) && page >= 1 && page <= total;
                button.disabled = !valid;
                input.classList.toggle('is-invalid', !valid);
                input.setAttribute('aria-invalid', String(!valid));
                message.classList.toggle('text-danger', !valid);
                message.classList.toggle('text-secondary', valid);
                message.textContent = valid
                    ? `Допустимый диапазон: от 1 до ${total}`
                    : `Введите целое число от 1 до ${total}`;
                return valid ? page : null;
            }

            function navigate() {
                const page = validate();
                if (page === null) return;
                const url = new URL(template.replace(marker, String(page)), document.baseURI);
                if (url.origin === window.location.origin) window.location.assign(url.href);
            }

            input.addEventListener('input', validate);
            input.addEventListener('change', validate);
            input.addEventListener('keydown', event => {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    navigate();
                }
            });
            button.addEventListener('click', navigate);
            validate();
        });
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initialize, { once: true });
    } else {
        initialize();
    }
})();
