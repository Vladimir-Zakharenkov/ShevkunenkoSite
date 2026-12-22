
namespace ShevkunenkoSite.Services.TagHelpers;

[HtmlTargetElement("div", Attributes = "pagination")]
public class PaginationOfItemsListTagHelper(
    IUrlHelperFactory helperFactory) : TagHelper
{
    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext? ViewContext { get; set; }

    [HtmlAttributeName("pagination")]
    public PagingInfoViewModel? Paging { get; set; }

    public string? AlbumCaption { get; set; }

    // Для FilmPhotoAlbum ключ URL может отличаться от заголовка альбома.
    [HtmlAttributeName("film-caption")]
    public string? FilmCaption { get; set; }

    [HtmlAttributeName("show-ai")]
    public bool? ShowAI { get; set; }

    private const string PhotoAlbumAction = "PhotoAlbum";
    private const string FilmPhotoAlbumAction = "FilmPhotoAlbum";

    private const int VisiblePagesAroundCurrent = 2;
    private const int PageJumpThreshold = 20;
    private const int PageUrlMarker = int.MaxValue;

    public override void Process(
        TagHelperContext context,
        TagHelperOutput output)
    {
        if (ViewContext is null
            || Paging is null
            || Paging.ItemsPerPage <= 0
            || Paging.TotalPages <= 1)
        {
            output.SuppressOutput();
            return;
        }

        ViewContext.ActionDescriptor.RouteValues.TryGetValue(
            "action", out string? descriptorAction);

        string actionName =
            ViewContext.RouteData.Values["action"]?.ToString()
            ?? descriptorAction
            ?? string.Empty;

        if (string.IsNullOrWhiteSpace(actionName))
        {
            output.SuppressOutput();
            return;
        }

        IUrlHelper urlHelper =
            helperFactory.GetUrlHelper(ViewContext);

        int totalPages = Paging.TotalPages;

        int currentPage = Math.Clamp(
            Paging.CurrentPage, 1, totalPages);

        int startPage = Math.Max(
            1, currentPage - VisiblePagesAroundCurrent);

        int endPage = (int)Math.Min(
            totalPages,
            (long)currentPage + VisiblePagesAroundCurrent);

        output.TagName = "nav";
        output.Attributes.Clear();

        output.Attributes.SetAttribute(
            "class",
            "d-flex flex-wrap justify-content-center " +
            "align-items-center p-2 mx-auto my-3");

        output.Attributes.SetAttribute(
            "aria-label", "Навигация по страницам");

        // Формирование адреса с сохранением маршрутов
        string? GetPageUrl(int pageNumber)
        {
            if (string.Equals(
                actionName,
                PhotoAlbumAction,
                StringComparison.OrdinalIgnoreCase))
            {
                return urlHelper.Action(actionName, new
                {
                    albumCaption = AlbumCaption,
                    pageNumber,
                    imageId = string.Empty
                });
            }

            if (string.Equals(
                actionName,
                FilmPhotoAlbumAction,
                StringComparison.OrdinalIgnoreCase))
            {
                // Приоритет: явный ключ -> текущий маршрут -> query string.
                // AlbumCaption оставляем как резерв для старых представлений.
                string? routeCaption =
                    ViewContext.RouteData.Values["filmCaption"]?.ToString();

                string queryCaption =
                    ViewContext.HttpContext.Request.Query["filmCaption"].ToString();

                string? filmCaption = !string.IsNullOrWhiteSpace(FilmCaption)
                    ? FilmCaption
                    : !string.IsNullOrWhiteSpace(routeCaption)
                        ? routeCaption
                        : !string.IsNullOrWhiteSpace(queryCaption)
                            ? queryCaption
                            : AlbumCaption;

                if (string.IsNullOrWhiteSpace(filmCaption))
                {
                    return null;
                }

                return urlHelper.Action(actionName, new
                {
                    filmCaption,
                    pageNumber,
                    imageId = string.Empty,
                    showAI = ShowAI ?? true
                });
            }

            return urlHelper.Action(actionName, new
            {
                searchString = Paging.SearchString ?? string.Empty,
                pageNumber,
                pageCard = Paging.PageCard
            });
        }

        // Создание кнопки страницы
        void AddPageLink(
            int pageNumber,
            string text,
            string? title = null)
        {
            string? url = GetPageUrl(pageNumber);
            TagBuilder link = new(url is null ? "span" : "a");

            if (url is not null)
            {
                link.Attributes["href"] = url;
            }
            else
            {
                link.Attributes["aria-disabled"] = "true";
                link.AddCssClass("disabled");
            }

            link.Attributes["title"] =
                title ?? $"Страница {pageNumber}";

            link.AddCssClass(
                "btn border border-1 border-secondary " +
                "rounded ten width60px mx-1 my-1 py-0");

            if (pageNumber == currentPage)
            {
                link.AddCssClass("btn-danger");

                link.Attributes["aria-current"] = "page";
            }
            else
            {
                link.AddCssClass("btn-outline-dark");
            }

            link.InnerHtml.Append(text);

            output.Content.AppendHtml(link);
        }

        // Многоточие между диапазонами
        void AddEllipsis()
        {
            TagBuilder dots = new("span");

            dots.AddCssClass(
                "mx-2 my-1 text-secondary");

            dots.Attributes["aria-hidden"] = "true";

            dots.InnerHtml.Append("…");

            output.Content.AppendHtml(dots);
        }

        // Кнопка назад
        if (currentPage > 1)
        {
            AddPageLink(
                currentPage - 1,
                "<<",
                "Предыдущая страница");
        }

        // Первая страница
        if (startPage > 1)
        {
            AddPageLink(1, "1");

            if (startPage > 2)
            {
                AddEllipsis();
            }
        }

        // Страницы вокруг текущей
        for (long i = startPage; i <= endPage; i++)
        {
            AddPageLink((int)i, i.ToString());
        }

        // Последняя страница
        if (endPage < totalPages)
        {
            if (endPage < totalPages - 1)
            {
                AddEllipsis();
            }

            AddPageLink(
                totalPages,
                totalPages.ToString());
        }

        // Кнопка вперёд
        if (currentPage < totalPages)
        {
            AddPageLink(
                currentPage + 1,
                ">>",
                "Следующая страница");
        }

        // Информация о количестве отображаемых элементов
        int totalItems = Paging.TotalItems;
        int itemsPerPage = Paging.ItemsPerPage;

        long firstItem = totalItems == 0
            ? 0
            : (long)(currentPage - 1) * itemsPerPage + 1;

        int lastItem = (int)Math.Min(
            (long)currentPage * itemsPerPage,
            totalItems);

        TagBuilder itemsInfo = new("div");

        itemsInfo.AddCssClass(
            "w-100 text-center text-secondary small mt-2");

        itemsInfo.InnerHtml.Append(
            $"Показано {firstItem}–{lastItem} из {totalItems}");

        output.Content.AppendHtml(itemsInfo);

        // Прямой переход на страницу при большом количестве страниц.
        if (totalPages > PageJumpThreshold)
        {
            string marker = PageUrlMarker.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            string? template = GetPageUrl(PageUrlMarker);
            string? checkUrl = GetPageUrl(PageUrlMarker - 1);

            // Проверяем, что заменяется именно номер страницы,
            // а остальные параметры маршрута остаются неизменными.
            if (template is not null
                && template.Split(marker, StringSplitOptions.None).Length == 2
                && template.Replace(marker, (PageUrlMarker - 1).ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                    StringComparison.Ordinal) == checkUrl)
            {
                TagBuilder jump = new("div");
                jump.AddCssClass("pagination-jump w-100 mt-3 text-center");
                jump.Attributes["data-page-url"] = template;
                jump.Attributes["data-page-marker"] = marker;
                jump.Attributes["data-total-pages"] = totalPages.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);

                string inputId = $"page-jump-{context.UniqueId}";
                string messageId = $"{inputId}-message";

                TagBuilder controls = new("div");
                controls.AddCssClass("d-flex flex-wrap justify-content-center align-items-center gap-2");

                TagBuilder label = new("label");
                label.Attributes["for"] = inputId;
                label.InnerHtml.Append("Перейти на страницу:");
                controls.InnerHtml.AppendHtml(label);

                TagBuilder input = new("input");
                input.TagRenderMode = TagRenderMode.SelfClosing;
                input.AddCssClass("form-control pagination-jump-input");
                input.Attributes["id"] = inputId;
                input.Attributes["type"] = "number";
                input.Attributes["min"] = "1";
                input.Attributes["max"] = jump.Attributes["data-total-pages"];
                input.Attributes["step"] = "1";
                input.Attributes["required"] = "required";
                input.Attributes["inputmode"] = "numeric";
                input.Attributes["value"] = currentPage.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                input.Attributes["aria-describedby"] = messageId;
                controls.InnerHtml.AppendHtml(input);

                TagBuilder button = new("button");
                button.Attributes["type"] = "button";
                button.Attributes["disabled"] = "disabled";
                button.AddCssClass("btn btn-outline-dark border border-1 border-secondary rounded ten pagination-jump-button");
                button.InnerHtml.Append("Перейти");
                controls.InnerHtml.AppendHtml(button);
                jump.InnerHtml.AppendHtml(controls);

                TagBuilder message = new("div");
                message.Attributes["id"] = messageId;
                message.Attributes["aria-live"] = "polite";
                message.AddCssClass("pagination-jump-message small text-secondary mt-2");
                message.InnerHtml.Append($"Допустимый диапазон: от 1 до {totalPages}");
                jump.InnerHtml.AppendHtml(message);
                output.Content.AppendHtml(jump);
            }
        }

    }
}
