using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>그림 원본은 웹의 clients/apps/board-web/src/art.ts 이고, 그곳의 art-export.mjs 가 art.json 을 만든다.</summary>
public static class GameArt
{
    private static readonly Dictionary<string, Texture2D> Textures = new();
    private static readonly JsonElement Source = JsonDocument.Parse(FileAccess.GetFileAsString("res://art.json")).RootElement;

    /// <summary>게임마다 다른 배경 (위 · 아래 색).</summary>
    public static (Color Top, Color Bottom) Backdrop(string game)
    {
        var themes = Source.GetProperty("themes");
        var pair = themes.TryGetProperty(game, out var found) ? found : themes.GetProperty("lobby");
        return (new Color(pair[0].GetString()!), new Color(pair[1].GetString()!));
    }

    /// <summary>SVG → 그림. 같은 것은 한 번만 만든다. 색을 주면 {c} · {l} · {d} (그 색, 밝은 색, 어두운 색) 자리에 넣는다.</summary>
    public static Texture2D Get(string id, Color? color = null, float pixels = 256)
    {
        var key = color is { } k ? id + k.ToHtml(false) : id;
        if (Textures.TryGetValue(key, out var made)) return made;
        var drawing = Source.GetProperty("drawings").GetProperty(id);
        var box = drawing.GetProperty("box").GetString()!;
        var body = drawing.GetProperty("body").GetString()!;
        if (color is { } c)
        {
            body = body.Replace("{c}", "#" + c.ToHtml(false)).Replace("{l}", "#" + c.Lerp(Colors.White, 0.35f).ToHtml(false)).Replace("{d}", "#" + c.Lerp(new Color("1e1e1e"), 0.3f).ToHtml(false));
        }

        var size = box.Split(' ').Skip(2).Select(int.Parse).ToArray();
        var image = new Image();
        image.LoadSvgFromString($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{box}\" width=\"{size[0]}\" height=\"{size[1]}\">{body}</svg>", pixels / size.Max());
        image.FixAlphaEdges(); // 가장자리에 검은 테가 끼지 않게
        image.GenerateMipmaps(); // 작게 그려도 거칠지 않게
        return Textures[key] = ImageTexture.CreateFromImage(image);
    }
}
