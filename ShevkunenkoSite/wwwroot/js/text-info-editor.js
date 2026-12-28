// CKEditor 5.49.3.1 только для TextInfo (AddText и EditText).
// "GPL" — ключ из официального примера. Использовать только при соблюдении GPL;
// в остальных случаях укажите действительный ключ лицензии на self-hosted CKEditor.
document.addEventListener("DOMContentLoaded", () => {
    const licenseKey = "GPL";

    const source = document.getElementById("HtmlTextInput");
    const panel = document.getElementById("TextHtmlVisualPanel");
    const host = document.getElementById("TextHtmlCkEditor");
    const open = document.getElementById("TextHtmlOpenEditor");
    const apply = document.getElementById("TextHtmlApplyEditor");
    const cancel = document.getElementById("TextHtmlCancelEditor");
    const status = document.getElementById("TextHtmlEditorStatus");
    if (!source || !panel || !host || !open || !apply || !cancel || !status) return;

    let editor = null;
    let baseline = "";
    let active = false;
    let loading = false;

    function setStatus(message) {
        status.textContent = message;
    }

    function createConfig(ck) {
        // По возможности сохраняем набор инструментов старой сборки.
        const pluginNames = [
            "Essentials", "Paragraph", "Autoformat", "Bold", "Italic",
            "BlockQuote", "Heading", "Image", "ImageCaption", "ImageStyle",
            "ImageToolbar", "ImageUpload", "PictureEditing", "Indent",
            "Link", "List", "ListProperties", "MediaEmbed", "PasteFromOffice",
            "Table", "TableToolbar", "TextTransformation",
            "GeneralHtmlSupport", "SourceEditing"
        ];
        const plugins = pluginNames.map(name => {
            if (typeof ck[name] !== "function") throw new Error("CKEditor: отсутствует плагин " + name);
            return ck[name];
        });

        // Разрешаем оформление, но не подстановку произвольных HTML-атрибутов.
        // GHS не заменяет проверку HTML на сервере.
        const textStyles = [
            "color", "background-color", "font-family", "font-size", "font-weight",
            "font-style", "text-decoration", "text-align", "text-indent",
            "text-transform", "line-height", "white-space", "vertical-align",
            "margin", "margin-top", "margin-right", "margin-bottom", "margin-left",
            "padding", "padding-top", "padding-right", "padding-bottom", "padding-left",
            "width", "max-width", "min-width", "height", "max-height", "min-height",
            "border", "border-width", "border-style", "border-color", "border-radius"
        ];

        return {
            attachTo: host,
            licenseKey,
            language: "ru",
            plugins,
            toolbar: {
                items: [
                    "heading", "|", "bold", "italic", "link",
                    "bulletedList", "numberedList", "|", "outdent", "indent", "|",
                    "uploadImage", "blockQuote", "insertTable", "mediaEmbed", "|",
                    "undo", "redo", "|", "sourceEditing"
                ],
                shouldNotGroupWhenFull: false
            },
            image: {
                toolbar: [
                    "imageStyle:inline", "imageStyle:block", "imageStyle:side",
                    "|", "toggleImageCaption", "imageTextAlternative"
                ]
            },
            table: {
                contentToolbar: ["tableColumn", "tableRow", "mergeTableCells"]
            },
            list: {
                properties: {
                    styles: true,
                    startIndex: true,
                    reversed: true
                }
            },
            link: {
                decorators: {
                    addCssClass: {
                        mode: "manual",
                        label: "Добавить класс atext",
                        defaultValue: true,
                        // В современной версии используем собственное поле classes декоратора.
                        classes: ["atext"]
                    }
                }
            },
            htmlSupport: {
                allow: [
                    {
                        name: /^(p|div|span|section|article|h[1-6]|blockquote|strong|em|b|i|u|s|sub|sup|small|mark|pre|code|br|hr|figure|figcaption|ul|ol|li|dl|dt|dd|table|caption|thead|tbody|tfoot|tr|td|th)$/,
                        classes: true,
                        attributes: ["title", "id", "lang", "dir", "aria-label"],
                        styles: textStyles
                    },
                    {
                        name: "a",
                        // GHS сохраняет все остальные классы; atext принадлежит
                        // только декоратору, чтобы его можно было снять переключателем.
                        classes: [/^(?!atext$).+/],
                        attributes: ["title", "id", "target", "rel", "lang", "dir", "aria-label"],
                        styles: textStyles
                    },
                    {
                        name: "img",
                        classes: true,
                        attributes: ["title", "id", "alt", "width", "height", "loading"],
                        styles: textStyles
                    },
                    {
                        name: /^(td|th)$/,
                        attributes: ["colspan", "rowspan", "scope", "headers"]
                    }
                ],
                disallow: [
                    { name: /^(script|object|embed|iframe|form|input|button|textarea|select|style|link|meta|base)$/ },
                    { name: /.*/, attributes: [/^on/i, "srcdoc"] }
                ]
            }
        };
    }

    function leaveSourceMode() {
        // Если пользователь нажал «Исходный код» внутри редактора, возвращаем
        // обычный режим перед повторным открытием; getData() учтёт его изменения.
        if (editor && editor.plugins.has("SourceEditing")) {
            const plugin = editor.plugins.get("SourceEditing");
            if (plugin.isSourceEditingMode) plugin.isSourceEditingMode = false;
        }
    }

    function closePanel() {
        active = false;
        panel.hidden = true;
        panel.classList.add("d-none");
        source.hidden = false;
        source.classList.remove("d-none");
        open.hidden = false;
        open.classList.remove("d-none");
    }

    function applyChanges() {
        if (!editor || !active) return true;
        if (editor.plugins.has("PendingActions") && editor.plugins.get("PendingActions").hasAny) {
            setStatus("Дождитесь завершения операций CKEditor, затем сохраните текст.");
            return false;
        }

        try {
            // Без предупреждения: сравниваем с исходной нормализованной версией.
            const edited = editor.getData();
            leaveSourceMode();
            if (edited !== baseline) {
                source.value = edited;
                source.dispatchEvent(new Event("input", { bubbles: true }));
            }
            closePanel();
            setStatus("Изменения подготовлены. Нажмите «Сохранить» для записи в БД.");
            return true;
        } catch (error) {
            console.error("TextInfo CKEditor:", error);
            setStatus("Не удалось применить изменения. Проверьте HTML-код в редакторе.");
            return false;
        }
    }

    open.addEventListener("click", async () => {
        if (loading || active) return;
        loading = true;
        open.disabled = true;
        try {
            const ck = window.CKEDITOR;
            if (!ck || typeof ck.ClassicEditor !== "function") {
                throw new Error("Новая сборка CKEditor не загружена.");
            }
            panel.hidden = false;
            panel.classList.remove("d-none");

            if (!editor) {
                editor = await ck.ClassicEditor.create(createConfig(ck));
                host.dataset.ghsEnabled = String(editor.plugins.has("GeneralHtmlSupport"));
            }

            leaveSourceMode();
            editor.setData(source.value);
            baseline = editor.getData();
            active = true;
            source.hidden = true;
            source.classList.add("d-none");
            open.hidden = true;
            open.classList.add("d-none");
            setStatus("Визуальный режим. Изменения не заменят исходный HTML до применения или сохранения.");
        } catch (error) {
            console.error("TextInfo CKEditor:", error);
            closePanel();
            setStatus("Не удалось запустить CKEditor. Проверьте подключение файлов и лицензии. HTML можно редактировать вручную.");
        } finally {
            loading = false;
            open.disabled = false;
        }
    });

    apply.addEventListener("click", applyChanges);
    cancel.addEventListener("click", () => {
        if (editor && active && editor.getData() !== baseline &&
            !window.confirm("Отменить несохранённые изменения визуального редактора?")) return;
        leaveSourceMode();
        closePanel();
        setStatus("Исходный HTML не изменён.");
    });

    const form = source.form;
    if (form) {
        form.addEventListener("submit", event => {
            if (loading || (active && !applyChanges())) {
                event.preventDefault();
            }
        });
    }
});
