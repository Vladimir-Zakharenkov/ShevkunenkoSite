/*
 * TextInfo: безопасный предпросмотр текущего HTML.
 * Подключается после text-info-editor.js.
 * Не изменяет содержимое поля, настройки CKEditor и отправку формы.
 */
(() => {
    "use strict";

    function initPreview() {
        const source = document.getElementById("HtmlTextInput");
        const preview = document.getElementById("TextHtmlPreview");
        const apply = document.getElementById("TextHtmlApplyEditor");

        if (!source || !preview) return;

        // Разрешаем только открытие ссылок в новых вкладках.
        // Скрипты, доступ к админке, отправка форм и переходы в родительском
        // окне по-прежнему запрещены. Новые вкладки открываются без opener.
        preview.setAttribute("sandbox", "allow-popups allow-popups-to-escape-sandbox");

        let lastRendered = null;
        let timer = null;

        // Подключаем стили сайта к изолированному документу предпросмотра.
        // Ссылки абсолютные: они сохраняют корректный путь к CSS и его ресурсам.
        const stylesheets = Array.from(document.querySelectorAll('link[rel~="stylesheet"]'))
            .filter(link => !link.disabled && link.href)
            .map(link => ({ href: link.href, media: link.media }));

        const inlineStyles = Array.from(document.head.querySelectorAll("style"))
            .filter(style => !style.disabled)
            .map(style => ({ css: style.textContent, media: style.media }));

        function buildPreviewDocument(html) {
            const doc = document.implementation.createHTMLDocument("Предпросмотр HTML");
            doc.documentElement.lang = document.documentElement.lang || "ru";

            const charset = doc.createElement("meta");
            charset.setAttribute("charset", "utf-8");
            doc.head.prepend(charset);

            // Sandbox в iframe запрещает выполнение скриптов и доступ к форме
            // администратора. CSP дополнительно запрещает фреймы, скрипты,
            // отправку форм и подключение объектов внутри предпросмотра.
            const csp = doc.createElement("meta");
            csp.httpEquiv = "Content-Security-Policy";
            csp.content = [
                "default-src 'none'",
                "script-src 'none'",
                "style-src 'unsafe-inline' http: https:",
                "img-src data: http: https:",
                "font-src data: http: https:",
                "object-src 'none'",
                "frame-src 'none'",
                "form-action 'none'"
            ].join("; ");
            doc.head.appendChild(csp);

            const base = doc.createElement("base");
            base.href = document.baseURI;
            doc.head.appendChild(base);

            for (const item of stylesheets) {
                const link = doc.createElement("link");
                link.rel = "stylesheet";
                link.href = item.href;
                if (item.media) link.media = item.media;
                doc.head.appendChild(link);
            }

            for (const item of inlineStyles) {
                const style = doc.createElement("style");
                style.textContent = item.css;
                if (item.media) style.media = item.media;
                doc.head.appendChild(style);
            }

            const layout = doc.createElement("style");
            layout.textContent = [
                "html, body { margin: 0 !important; padding: 0 !important;",
                "  width: 100% !important; min-width: 0 !important;",
                "  min-height: 0 !important; height: auto !important;",
                "  background: transparent !important; }",
                "body { overflow-x: hidden; overflow-y: auto; }",
                ".text-html-preview-root { box-sizing: border-box; width: 100%;",
                "  max-width: 100%; margin: 0 !important; }",
                ".text-html-preview-root .descr { height: auto !important;",
                "  max-height: none !important; overflow: visible !important; }",
                ".text-html-preview-root img { max-width: 100%; height: auto; }"
            ].join("\n");
            doc.head.appendChild(layout);

            const page = doc.createElement("div");
            page.className = "bookpages text-html-preview-root";
            const content = doc.createElement("div");
            content.className = "descr lay1";

            if (html.trim()) {
                // template не вставляет введённую разметку в документ админки.
                // Удаляем активные элементы только в копии для предпросмотра.
                // Само поле HtmlTextInput остаётся в точности таким, как его ввёл пользователь.
                const template = doc.createElement("template");
                template.innerHTML = html;
                template.content.querySelectorAll(
                    "script, iframe, frame, frameset, object, embed, base, meta, link, form"
                ).forEach(element => element.remove());

                // Сохраняем классы и оформление <a>, включая .atext:hover.
                // Обычные ссылки открываем в новой вкладке, не закрывая редактор.
                // Небезопасные схемы (javascript:, data:, file: и т. п.)
                // не разрешаем в предпросмотре.
                template.content.querySelectorAll("a, area").forEach(link => {
                    const href = link.getAttribute("href")?.trim();
                    link.removeAttribute("target");
                    link.removeAttribute("download");
                    link.removeAttribute("ping");
                    link.removeAttribute("xlink:href");
                    link.removeAttribute("tabindex");

                    if (!href) {
                        link.removeAttribute("href");
                        return;
                    }

                    if (href.startsWith("#")) {
                        // Якорь внутри самого HTML-превью, а не страницы админки.
                        link.setAttribute("href", "about:srcdoc" + href);
                        link.setAttribute("target", "_self");
                        return;
                    }

                    try {
                        const url = new URL(href, document.baseURI);

                        if (url.protocol !== "http:" && url.protocol !== "https:") {
                            link.removeAttribute("href");
                            return;
                        }

                        link.setAttribute("href", url.href);
                        link.setAttribute("target", "_blank");
                        link.setAttribute("rel", "noopener noreferrer");
                    } catch {
                        link.removeAttribute("href");
                    }
                });

                content.appendChild(template.content);
            } else {
                const message = doc.createElement("p");
                message.className = "text-secondary";
                message.textContent = "HTML-текст отсутствует.";
                content.appendChild(message);
            }

            page.appendChild(content);
            doc.body.appendChild(page);
            return "<!doctype html>\n" + doc.documentElement.outerHTML;
        }

        function refreshPreview() {
            if (timer !== null) {
                window.clearTimeout(timer);
                timer = null;
            }

            const html = source.value;
            if (html === lastRendered) return;

            preview.srcdoc = buildPreviewDocument(html);
            lastRendered = html;
        }

        function schedulePreview() {
            if (timer !== null) window.clearTimeout(timer);
            timer = window.setTimeout(refreshPreview, 250);
        }

        // Ручное изменение HTML или событие input, которое отправляет CKEditor
        // после подтверждённого применения изменений.
        source.addEventListener("input", schedulePreview);
        source.addEventListener("change", refreshPreview);

        // Дополнительная синхронизация после обработчика кнопки:
        // работает и когда редактор присвоил source.value без события input.
        apply?.addEventListener("click", () => {
            queueMicrotask(refreshPreview);
        });

        // Начальный предпросмотр, в том числе после POST с ошибками валидации.
        refreshPreview();
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", initPreview, { once: true });
    } else {
        initPreview();
    }
})();
