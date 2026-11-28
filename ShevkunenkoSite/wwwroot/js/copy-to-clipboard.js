// Копирование текста в буфер обмена с визуальной обратной связью
function copyToClipboard(text, button) {
    if (!navigator.clipboard) {
        // Fallback для старых браузеров / HTTP
        const textarea = document.createElement('textarea');
        textarea.value = text;
        textarea.style.position = 'fixed';
        textarea.style.opacity = '0';
        document.body.appendChild(textarea);
        textarea.select();
        try {
            document.execCommand('copy');
            showCopiedState(button);
        } catch (e) {
            console.error('Ошибка копирования:', e);
            alert('Не удалось скопировать в буфер обмена');
        }
        document.body.removeChild(textarea);
        return;
    }

    navigator.clipboard.writeText(text).then(function () {
        showCopiedState(button);
    }).catch(function (err) {
        console.error('Ошибка копирования:', err);
        alert('Не удалось скопировать в буфер обмена');
    });
}

function showCopiedState(button) {
    const originalHtml = button.innerHTML;

    button.innerHTML = '<i class="bi bi-check-lg"></i>';
    button.classList.remove('btn-outline-secondary');
    button.classList.add('btn-outline-success');

    setTimeout(function () {
        button.innerHTML = originalHtml;
        button.classList.remove('btn-outline-success');
        button.classList.add('btn-outline-secondary');
    }, 1500);
}