using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>
/// 설정 파일 config.json 의 서버 주소. 기기의 파일(<see cref="Path"/>)이 먼저이고, 비었으면 앱에 담긴 기본값(res://config.json).
/// 화면에서 주소를 바꾸면 기기의 파일에 쓴다.
/// </summary>
public static class BoardConfig
{
    /// <summary>
    /// 안드로이드 Android/data/&lt;앱&gt;/files (파일 관리자 · PC 에서 고칠 수 있다), iOS 문서 폴더, PC 는 실행 파일 옆.
    /// 내보내지 않고 저장소에서 실행할 때는 user://.
    /// </summary>
    public static string Folder { get; } = FindFolder();

    public static string Path => Folder.PathJoin("config.json");

    public static Uri? Load()
    {
        if (!FileAccess.FileExists(Path))
        {
            // 처음 켰다 — 사람이 찾아 고칠 수 있게 빈 파일을 만들어 둔다
            Write("");
        }

        return Read(Path) ?? Read("res://config.json");
    }

    public static bool Save(Uri server) => Write(server.GetLeftPart(UriPartial.Authority));

    /// <summary>사람이 적은 주소 → 출처. 앞을 안 적으면 IP · 이름만 있는 주소는 http, 도메인은 https (웹의 server.ts 와 같다).</summary>
    public static Uri? Normalize(string? text)
    {
        var value = text?.Trim() ?? "";
        if (value.Length == 0) return null;
        if (!value.Contains("://"))
        {
            var host = value.Split('/', ':')[0];
            var local = value[0] == '[' || !host.Contains('.') || IPAddress.TryParse(host, out _);
            value = (local ? "http://" : "https://") + value;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri!.Host.Length > 0
            ? new Uri(uri.GetLeftPart(UriPartial.Authority))
            : null;
    }

    /// <summary>보드게임 서버가 맞는지 물어본다: 로그인 전이라 401 이 정답.</summary>
    public static async Task<bool> CheckAsync(Uri server)
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using var response = await http.GetAsync(new Uri(server, "api/board/games"));
            return response.StatusCode == HttpStatusCode.Unauthorized;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            GD.Print($"서버 확인 실패: {e.Message} {e.InnerException?.Message}");
            return false;
        }
    }

    private static Uri? Read(string path)
    {
        if (!FileAccess.FileExists(path)) return null;
        try
        {
            return Normalize(JsonSerializer.Deserialize(FileAccess.GetFileAsString(path).TrimStart('\uFEFF'), BoardJsonContext.Default.AppConfig)?.Server);
        }
        catch (JsonException e)
        {
            GD.PushWarning(Texts.Get("connect.read_failed", path, e.Message));
            return null;
        }
    }

    private static bool Write(string server)
    {
        DirAccess.MakeDirRecursiveAbsolute(Folder);
        using var file = FileAccess.Open(Path, FileAccess.ModeFlags.Write);
        return file is not null && file.StoreString($"{{\n  \"server\": \"{server}\"\n}}\n");
    }

    private static string FindFolder()
    {
        if (OS.HasFeature("android") && Engine.HasSingleton("AndroidRuntime"))
        {
            var context = Engine.GetSingleton("AndroidRuntime").Call("getApplicationContext").AsGodotObject();
            var folder = context?.Call("getExternalFilesDir", "").AsGodotObject()?.Call("getAbsolutePath").AsString();
            if (!string.IsNullOrEmpty(folder)) return folder;
        }

        return OS.HasFeature("template") && !OS.HasFeature("mobile") ? OS.GetExecutablePath().GetBaseDir() : OS.GetUserDataDir();
    }
}
