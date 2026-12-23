(() => {
    const photo = document.querySelector(
        ".film-photo-image"
    );

    if (!photo) return;

    const shareButton = photo.querySelector(
        '[data-photo-action="share"]'
    );

    const bookmarkButton = photo.querySelector(
        '[data-photo-action="bookmark"]'
    );

    const shareLinkInput = document.getElementById(
        "shareLinkInput"
    );

    function getToast(id) {
        const element = document.getElementById(id);

        return element
            ? bootstrap.Toast.getOrCreateInstance(element)
            : null;
    }

    // Выделение ссылки при фокусировке для ручного копирования.
    shareLinkInput?.addEventListener("focus", () => {
        shareLinkInput.select();
    });

    // Поделиться фотографией.
    shareButton?.addEventListener("click", async () => {
        const url = window.location.href;
        const title = document.title;

        if (navigator.share) {
            try {
                await navigator.share({ title, url });
                return;
            } catch (error) {
                if (error.name === "AbortError") return;
            }
        }

        try {
            await navigator.clipboard.writeText(url);
        } catch {
            if (shareLinkInput) {
                shareLinkInput.value = url;
            }

            getToast("shareToast")?.hide();
            getToast("shareManualToast")?.show();

            return;
        }

        getToast("shareManualToast")?.hide();
        getToast("shareToast")?.show();
    });

    // Подсказка для добавления в закладки браузера.
    bookmarkButton?.addEventListener("click", (event) => {
        event.preventDefault();

        getToast("bookmarkToast")?.show();
    });
})();
