"use strict";

function initRefPagination() {
    const pageSize = 10;
    const visiblePagesAroundCurrent = 2;
    document.querySelectorAll("[data-ref-pagination]").forEach(container => {
        if (container.dataset.paginationReady) return;
        const items = Array.from(container.children).filter(item => item.matches(".col, a"));
        if (items.length <= pageSize) return;
        container.dataset.paginationReady = "true";
        const totalPages = Math.ceil(items.length / pageSize);
        const panel = document.createElement("div");
        panel.className = "bg-dark-subtle my-4 block-shadow d-print-none";
        const heading = document.createElement("h2");
        heading.className = "text_shadow fs-3 p-0 mb-0 text-center";
        heading.textContent = "страницы связанных материалов";
        const nav = document.createElement("nav");
        nav.className = "d-flex flex-wrap justify-content-center align-items-center p-2 mx-auto my-3";
        nav.setAttribute("aria-label", "Страницы связанных материалов");
        const info = document.createElement("div");
        info.className = "small text-center text-secondary pb-2";
        info.setAttribute("aria-live", "polite");
        panel.append(heading, nav, info);
        container.after(panel);

        function show(page, focus = false) {
            page = Math.max(1, Math.min(totalPages, page));
            const start = (page - 1) * pageSize;
            const end = Math.min(start + pageSize, items.length);
            items.forEach((item, i) => item.classList.toggle("d-none", i < start || i >= end));
            nav.replaceChildren();
            function add(text, target, label = `Страница ${target}`) {
                const button = document.createElement("button");
                button.type = "button";
                const active = target === page;
                button.className = "btn border border-1 border-secondary rounded ten width60px mx-1 my-1 py-0 " + (active ? "btn-danger" : "btn-outline-dark");
                button.textContent = text;
                button.title = label;
                button.setAttribute("aria-label", label);
                if (active) button.setAttribute("aria-current", "page");
                button.addEventListener("click", () => show(target, true));
                nav.append(button);
            }
            function ellipsis() {
                const dots = document.createElement("span");
                dots.className = "mx-2 my-1 text-secondary";
                dots.setAttribute("aria-hidden", "true");
                dots.textContent = "…";
                nav.append(dots);
            }
            const first = Math.max(1, page - visiblePagesAroundCurrent);
            const last = Math.min(totalPages, page + visiblePagesAroundCurrent);
            if (page > 1) add("<<", page - 1, "Предыдущая страница");
            if (first > 1) {
                add("1", 1);
                if (first > 2) ellipsis();
            }
            for (let i = first; i <= last; i++) add(String(i), i);
            if (last < totalPages) {
                if (last < totalPages - 1) ellipsis();
                add(String(totalPages), totalPages);
            }
            if (page < totalPages) add(">>", page + 1, "Следующая страница");
            info.textContent = `Показано ${start + 1}–${end} из ${items.length}`;
            if (focus) nav.querySelector('[aria-current="page"]').focus({ preventScroll: true });
        }
        show(1);
    });
}
if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", initRefPagination, { once: true });
} else {
    initRefPagination();
}
