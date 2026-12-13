using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Neo.Web;

namespace Neo.Framework.Tests;

/// <summary>
/// NeoExceptionHandler: 처리되지 않은 예외는 500. 오류 페이지(ExceptionHandlingPath)가 있으면 미들웨어가 처리기를 부르기 전에
/// Request.Path 를 그 경로로 바꾸므로 API 판단은 원래 경로로 해야 한다 (예전에는 API 예외가 오류 페이지로 넘어가 404 가 됐다).
/// </summary>
public sealed class ExceptionHandlerTests
{
    private static async Task<(HttpStatusCode Status, string? ContentType, string Body)> SendAsync(string? errorPage, string path, string? accept)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddNeoWeb(o => o.ErrorPagePath = errorPage);

        await using var app = builder.Build();
        app.UseNeoWeb();
        app.MapGet("/api/boom", (HttpContext _) => { throw new InvalidOperationException("boom"); });
        app.MapGet("/page/boom", (HttpContext _) => { throw new InvalidOperationException("boom"); });
        app.Map("/Error", () => Results.Content("<p>오류 화면</p>", "text/html"));
        await app.StartAsync();

        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accept is not null)
            request.Headers.TryAddWithoutValidation("Accept", accept);
        var response = await app.GetTestClient().SendAsync(request);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/Error", null)]
    [InlineData("/Error", "application/json")]
    [InlineData("/Error", "text/html")]
    [InlineData("/Missing", null)]          // 오류 페이지가 없는 서비스 — 예전에는 404
    [InlineData(null, "text/html")]
    public async Task Api_exceptions_are_500_problem_details(string? errorPage, string? accept)
    {
        var (status, contentType, _) = await SendAsync(errorPage, "/api/boom", accept);

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Equal("application/problem+json", contentType);
    }

    [Fact]
    public async Task Page_exceptions_go_to_the_error_page()
    {
        var (status, contentType, body) = await SendAsync("/Error", "/page/boom", "text/html");

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Equal("text/html", contentType);
        Assert.Contains("오류 화면", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_an_error_page_every_exception_is_problem_details()
    {
        var (status, contentType, _) = await SendAsync(null, "/page/boom", "text/html");

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Equal("application/problem+json", contentType);
    }
}
