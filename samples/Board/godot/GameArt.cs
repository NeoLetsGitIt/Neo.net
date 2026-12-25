using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>그림과 규칙 요약. 그림 원본은 웹의 clients/apps/board-web/src/art.ts 이고, 그곳의 art-export.mjs 가 art.json 을 만든다.</summary>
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

    public static readonly Dictionary<string, string[]> Rules = new()
    {
        ["tile-rummy"] = new[]
        {
            "같은 숫자에 색이 다른 3~4장, 또는 같은 색의 이어지는 숫자 3장 이상이 한 세트입니다.",
            "첫 등록은 내 패만으로 합이 30 이상이어야 합니다.",
            "등록한 뒤에는 바닥의 타일을 옮겨 새 세트를 만들 수 있습니다. 차례를 마칠 때 모든 세트가 완성돼 있어야 합니다.",
            "내려놓을 것이 없으면 한 장 가져갑니다. 별(조커)은 아무 타일이나 대신합니다.",
            "타일을 먼저 다 비우면 이깁니다. 남은 타일은 숫자만큼, 조커는 30점 감점입니다.",
        },
        ["fruit-bell"] = new[]
        {
            "차례가 되면 내 더미에서 한 장을 뒤집습니다. 5초가 지나면 자동으로 뒤집힙니다.",
            "펼쳐진 맨 위 카드들에서 어느 과일이든 정확히 5개가 되면 종을 치세요.",
            "맞으면 펼쳐진 카드를 모두 가져오고, 틀리면 다른 사람에게 한 장씩 줍니다.",
            "뒤집을 카드가 없으면 탈락합니다. 셋 이상으로 시작했다면 둘만 남은 뒤의 첫 정답 종으로 끝나고, 카드가 많은 사람이 이깁니다.",
        },
        ["gem-merchant"] = new[]
        {
            "한 차례에 하나: 서로 다른 보석 3개, 같은 보석 2개(4개 이상 남았을 때), 카드 예약(황금 1개 받음), 카드 구입.",
            "산 카드는 그 색 보석을 영원히 1개씩 깎아 줍니다. 황금은 아무 보석이나 대신합니다.",
            "토큰은 10개까지만 가질 수 있습니다.",
            "카드 색을 모아 조건을 채우면 귀족이 찾아와 3점을 줍니다.",
            "누군가 15점이 되면 그 라운드까지만 하고, 점수가 가장 높은 사람이 이깁니다.",
        },
        ["secret-code"] = new[]
        {
            "타일은 왼쪽부터 작은 숫자 순서이고, 같은 숫자면 검은 타일이 왼쪽입니다. 조커(-)는 아무 데나 놓습니다.",
            "차례가 되면 한 장 뽑아 내 줄에 끼우고, 상대 타일 하나의 숫자를 맞혀 보세요.",
            "맞히면 그 타일이 공개되고 더 추리하거나 멈출 수 있습니다. 틀리면 방금 뽑은 내 타일이 공개됩니다.",
            "타일이 모두 공개되면 탈락, 마지막까지 남으면 이깁니다.",
        },
        ["color-cards"] = new[]
        {
            "버린 카드와 색 또는 숫자(기호)가 같은 카드를 냅니다. 낼 것이 없으면 한 장 뽑습니다.",
            "금지 표시는 다음 사람 건너뛰기, 화살표는 방향 바꾸기, +2는 두 장 받고 건너뛰기입니다.",
            "만능 카드는 색을 정하고, +4는 지금 색 카드가 없을 때만 냅니다.",
            "두 장 남았을 때 내기 전에 '한 장!'을 외치세요. 잊으면 다른 사람이 잡아 두 장 벌칙을 줍니다.",
        },
        ["plane-spin"] = new[]
        {
            "비행기가 원을 돕니다. 내 채 앞에 왔을 때 화면을 눌러 튕기세요.",
            "정확히 가운데서 칠수록 높이 멀리 날아가 다른 사람들을 건너뜁니다.",
            "못 튕기면 비행기가 내 코인을 하나 떨어뜨립니다. 헛치면 잠깐 채를 쓸 수 없습니다.",
            "코인 3개를 모두 잃으면 탈락, 마지막까지 남으면 이깁니다.",
        },
        ["bug-chase"] = new[]
        {
            "벌레가 식탁 위를 스스로 기어다닙니다. 막힌 곳은 지나가지 못합니다.",
            "내 차례에 주사위가 가리키는 식기 하나를 눌러 90도 돌립니다. '아무 식기나'가 나오면 무엇이든 됩니다.",
            "벌레가 내 색 모서리로 들어오면 1점, 먼저 5번 잡으면 이깁니다.",
            "7초 안에 고르지 않으면 아무거나 하나가 돌아갑니다.",
        },
        ["dice-casino"] = new[]
        {
            "차례마다 남은 주사위를 모두 굴리고, 나온 눈 하나를 골라 그 눈의 주사위를 모두 그 번호 카지노에 놓습니다.",
            "모두 주사위를 다 쓰면 카지노마다 주사위가 많은 순서로 큰 지폐부터 가져갑니다.",
            "개수가 같은 사람끼리는 서로 지워져 아무것도 받지 못합니다.",
            "4라운드 뒤 돈이 가장 많은 사람이 이깁니다.",
        },
        ["wild-shootout"] = new[]
        {
            "보안관만 정체를 밝힙니다. 보안관과 부관은 무법자와 배신자를 모두 쓰러뜨리면, 무법자는 보안관을 쓰러뜨리면, 배신자는 마지막에 혼자 남으면 이깁니다.",
            "차례에 두 장을 뽑고 원하는 만큼 카드를 씁니다. 총격은 한 차례에 한 번, 사거리 안의 사람에게만.",
            "총격을 받으면 회피로 피하거나 생명 1을 잃습니다. 맥주는 생명 1을 회복합니다.",
            "차례가 끝날 때 손패는 생명 수만큼만 남깁니다.",
            "무법자를 쓰러뜨리면 카드 세 장, 보안관이 부관을 쏘면 카드를 모두 잃습니다. 술통, 감옥, 다이너마이트 판정은 자동입니다.",
        },
        ["castle-roads"] = new[]
        {
            "타일을 이웃한 변의 그림이 모두 맞게 놓습니다. 같은 자리를 다시 누르면 돌아갑니다.",
            "방금 놓은 타일에 말을 하나 놓을 수 있습니다. 이어진 곳에 이미 말이 있으면 안 됩니다.",
            "완성하면 도시는 타일과 방패마다 2점, 길은 타일마다 1점, 수도원은 9점이고 말이 돌아옵니다.",
            "들판에 놓은 말은 끝까지 남아, 들판에 닿은 완성 도시마다 3점을 줍니다.",
            "끝나면 미완성 도시, 길, 수도원은 타일마다 1점입니다. 말이 가장 많은 사람이 점수를 얻습니다.",
        },
        ["pinball-draw"] = new[]
        {
            "맨 앞사람이 이름(2~10개), 뽑을 수, 상품이나 벌칙을 적고 시작합니다. 혼자서도 여러 이름을 적어 할 수 있습니다.",
            "공들이 결승선까지 경주합니다. 정한 대로 먼저 또는 늦게 들어온 공이 뽑힙니다.",
            "앞선 공은 꿀단지에 붙잡히거나 버섯에 튕기고, 뒤처진 공은 가끔 로켓을 탑니다. 결승선 앞의 문에서는 모두 모여 다시 출발합니다.",
            "코스는 매번 바뀌고, 어느 공이 누구 것인지는 서버가 제비로 정해 모두의 확률이 같습니다.",
        },
        ["ladder-draw"] = new[]
        {
            "맨 앞사람이 이름(2~10개)과 결과를 같은 수만큼 적고 시작합니다. 결과가 놓이는 자리는 서버가 고르게 섞습니다.",
            "내 동물을 누르면 출발합니다. 적어 넣은 이름은 준비한 사람이 출발시키고, ‘모두 출발’도 할 수 있습니다.",
            "첫 사람이 출발하면 구름이 걷히고 사다리가 보입니다. 누구에게나 모든 결과의 확률이 같습니다.",
        },
    };
}
