using Microsoft.AspNetCore.Http.Extensions;

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

app.Run(context =>
{
    var request = context.Request;

    // Prevent a redirect loop if the destination host is bound here by mistake.
    if (string.Equals(request.Host.Host, "shevkunenko.ru", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;

        return context.Response.WriteAsync("Destination host must use its own application.");
    }

    var destination = "https://shevkunenko.ru" + request.GetEncodedPathAndQuery();

    context.Response.Redirect(destination, permanent: true);

    return Task.CompletedTask;
});

app.Run();
