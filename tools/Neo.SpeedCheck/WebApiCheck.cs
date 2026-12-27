using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace Neo.SpeedCheck;

/// <summary>웹 API: 동시에 여럿이 쉬지 않고 요청한다 (앞 요청이 끝나면 바로 다음). Sample 서비스 · 메모리 SQLite.</summary>
internal static class WebApiCheck
{
    public static async Task<List<Result>> RunAsync(ServerProcess server, int clients, TimeSpan duration)
    {
        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = clients }) { BaseAddress = server.Url };
        var first = await http.GetFromJsonAsync<JsonElement>("api/products?size=20");
        var id = first.GetProperty("items")[0].GetProperty("id").GetString();
        var made = 0;

        (string Name, Func<Task<HttpResponseMessage>> Send)[] cases =
        [
            ("API 하나 읽기", () => http.GetAsync($"api/products/{id}")),
            ("API 목록 20개", () => http.GetAsync("api/products?size=20")),
            ("화면(MVC) 목록", () => http.GetAsync("Products")),
            ("API 추가", () => http.PostAsJsonAsync("api/products", new { name = $"속도 {Interlocked.Increment(ref made)}", price = 1000, stock = 1 })),
        ];

        var results = new List<Result>();
        foreach (var (name, send) in cases)
        {
            await LoadAsync(send, clients, TimeSpan.FromSeconds(1)); // 처음 컴파일되는 시간은 빼고
            results.Add((await LoadAsync(send, clients, duration)).Finish(name, duration));
        }

        return results;
    }

    private static async Task<Meter> LoadAsync(Func<Task<HttpResponseMessage>> send, int clients, TimeSpan duration)
    {
        var meter = new Meter();
        var started = Stopwatch.GetTimestamp();
        await Task.WhenAll(Enumerable.Range(0, clients).Select(_ => Task.Run(async () =>
        {
            while (Stopwatch.GetElapsedTime(started) < duration)
            {
                var at = Stopwatch.GetTimestamp();
                try
                {
                    using var response = await send();
                    if (response.IsSuccessStatusCode) meter.Add(at);
                    else meter.Error();
                }
                catch (HttpRequestException) { meter.Error(); }
            }
        })));
        return meter;
    }
}
