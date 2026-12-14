# ShevkunenkoRedirect
ASP.NET Core .NET 11. HTTP 301 to https://shevkunenko.ru, preserving encoded path and query string.

Run: dotnet run --launch-profile http
Test: curl.exe -I "http://localhost:5080/video/film.mp4?x=1"
Publish: dotnet publish -c Release -o ./publish
IIS: separate site, application pool No Managed Code, bind old host names only, install matching ASP.NET Core Hosting Bundle, configure HTTPS certificate for old host. Point site to published folder. Web SDK generates web.config on publish.
For testing use permanent: false (302), then switch to true (301). URL fragments are not sent to the server. For method-preserving redirects use Results.Redirect(destination, permanent: true, preserveMethod: true) (308) or set status and Location explicitly; standard Response.Redirect here uses 301.
