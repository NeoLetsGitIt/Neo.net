using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Neo.SpeedCheck;

/// <summary>빌드된 샘플 서버 하나를 빈 포트에 띄우고, 끝나면 끈다. 요청 제한과 로그는 끄고 잰다.</summary>
internal sealed class ServerProcess : IAsyncDisposable
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private readonly Process _process;

    private ServerProcess(Process process, Uri url) => (_process, Url) = (process, url);

    public Uri Url { get; }

    public double CpuSeconds { get { _process.Refresh(); return _process.TotalProcessorTime.TotalSeconds; } }

    public double MemoryMb { get { _process.Refresh(); return _process.WorkingSet64 / 1048576.0; } }

    /// <param name="project">저장소 루트 기준 프로젝트 폴더. 어셈블리 이름은 폴더 이름과 같다.</param>
    public static async Task<ServerProcess> StartAsync(string project, params (string Key, string Value)[] settings)
    {
        var folder = Path.Combine(Root(), project);
        var assembly = Path.Combine(folder, "bin", Configuration, $"net{Environment.Version.Major}.0", Path.GetFileName(project) + ".dll");
        var url = new Uri($"http://127.0.0.1:{FreePort()}/");
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(assembly);
        start.Environment["ASPNETCORE_URLS"] = url.GetLeftPart(UriPartial.Authority);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        start.Environment["Neo__Web__RateLimit__Enabled"] = "false";
        foreach (var (key, value) in settings) start.Environment[key] = value;

        var process = Process.Start(start)!;
        Neo.Samples.ProcessSpeed.UseAllCores(process);
        var output = new List<string>();
        void Keep(object sender, DataReceivedEventArgs e) { lock (output) if (e.Data is not null) output.Add(e.Data); }
        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var server = new ServerProcess(process, url);
        using var http = new HttpClient();
        for (var i = 0; i < 150 && !process.HasExited; i++)
        {
            try
            {
                if ((await http.GetAsync(new Uri(url, "health"))).IsSuccessStatusCode) return server;
            }
            catch (HttpRequestException) { }

            await Task.Delay(200);
        }

        await server.DisposeAsync();
        lock (output) throw new InvalidOperationException($"{project} 가 켜지지 않았습니다.\n{string.Join('\n', output.TakeLast(20))}");
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        await _process.WaitForExitAsync();
        _process.Dispose();
    }

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Neo.net.sln"))) return folder.FullName;
        throw new InvalidOperationException("저장소 안에서 실행하세요 (Neo.net.sln 을 찾지 못했습니다).");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
