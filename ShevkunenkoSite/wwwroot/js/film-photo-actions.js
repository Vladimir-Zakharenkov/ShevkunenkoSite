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
            alert("Ссылка скопирована.");
        } catch {
            prompt("Скопируйте ссылку:", url);
        }
    });

    // Добавление в закладки браузера.
    bookmarkButton?.addEventListener("click", (event) => {
        event.preventDefault();

        alert(
            "Для добавления фотографии в закладки нажмите:\n\n" +
            "Windows / Linux — Ctrl+D\n" +
            "macOS — Cmd+D\n\n" +
            "На смартфоне воспользуйтесь меню браузера."
        );
    });
})();
