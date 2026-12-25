using System.Collections.Generic;

namespace NeoBoard;

/// <summary>게임마다 직접 그린 작은 그림(72×72 SVG 조각)과 규칙 요약. 글자는 Godot 의 SVG 가 그리지 못해 선으로 그린다.</summary>
public static class GameArt
{
    public static readonly Dictionary<string, string> Icons = new()
    {
        ["tile-rummy"] = Back("d9ead3") + "<rect x='10' y='22' width='24' height='34' rx='5' fill='#fffaf0' stroke='#c9b98f'/><rect x='38' y='16' width='24' height='34' rx='5' fill='#fffaf0' stroke='#c9b98f'/><path d='M16 31 H28 L20 48' fill='none' stroke='#d64545' stroke-width='4'/><path d='M50 24 a4.5 4.5 0 1 1 -0.1 0 Z M50 33 a5 5 0 1 1 -0.1 0 Z' fill='none' stroke='#2f7ed8' stroke-width='3.5'/>",
        ["fruit-bell"] = Back("fde3cf") + "<path d='M16 48 a20 20 0 0 1 40 0 z' fill='#e8b73a'/><rect x='11' y='48' width='50' height='7' rx='3.5' fill='#7a5a18'/><circle cx='36' cy='25' r='5' fill='#7a5a18'/><path d='M54 18 l7 -5 M58 27 l8 -1' stroke='#d64545' stroke-width='3'/>",
        ["gem-merchant"] = Back("dfe3f7") + "<g stroke='#fff' stroke-width='1.5' stroke-linejoin='round'><path d='M18 28 L28 16 H46 L56 28 L37 58 Z' fill='#3f6fd8'/><path d='M18 28 H56 M28 16 L32 28 L37 58 L42 28 L46 16' fill='none'/></g>",
        ["secret-code"] = Back("e4e4e4") + "<rect x='11' y='18' width='24' height='38' rx='4' fill='#23272e'/><rect x='38' y='18' width='24' height='38' rx='4' fill='#fff' stroke='#99aaaa'/><path d='M18 32 a5 5 0 1 1 7 5 q-2 1 -2 4' fill='none' stroke='#fff' stroke-width='3'/><circle cx='23' cy='46' r='2' fill='#fff'/><path d='M52 47 V28 L44 41 H56' fill='none' stroke='#23272e' stroke-width='3'/>",
        ["color-cards"] = Back("f6e1ea") + "<g stroke='#fff' stroke-width='2.5'><rect x='14' y='18' width='22' height='36' rx='5' fill='#e0a100' transform='rotate(-16 25 36)'/><rect x='38' y='18' width='22' height='36' rx='5' fill='#d64545' transform='rotate(16 49 36)'/><rect x='26' y='15' width='22' height='36' rx='5' fill='#2e9e5b'/></g>",
        ["plane-spin"] = Back("d5ecf7") + "<circle cx='36' cy='38' r='22' fill='none' stroke='#8bb9cf' stroke-width='3' stroke-dasharray='5 5'/><g transform='rotate(-18 40 20)'><rect x='22' y='15' width='34' height='11' rx='5.5' fill='#d64545'/><rect x='35' y='6' width='9' height='29' rx='4' fill='#f08a5d'/><rect x='20' y='11' width='6' height='17' rx='3' fill='#f08a5d'/></g>",
        ["bug-chase"] = Back("efe6d2") + "<path d='M22 26 l-9 -5 M20 37 h-10 M22 48 l-9 6 M50 26 l9 -5 M52 37 h10 M50 48 l9 6' stroke='#5a3a1e' stroke-width='3'/><ellipse cx='36' cy='38' rx='15' ry='20' fill='#8a5a2b'/><circle cx='36' cy='17' r='8' fill='#5a3a1e'/><path d='M36 24 V57' stroke='#5a3a1e' stroke-width='2'/>",
        ["dice-casino"] = Back("f7e7c0") + "<rect x='14' y='20' width='32' height='32' rx='7' fill='#d64545' transform='rotate(-10 30 36)'/><circle cx='22' cy='29' r='3.4' fill='#fff'/><circle cx='30' cy='36' r='3.4' fill='#fff'/><circle cx='38' cy='43' r='3.4' fill='#fff'/><rect x='42' y='34' width='20' height='20' rx='5' fill='#2f7ed8'/><circle cx='52' cy='44' r='3' fill='#fff'/>",
        ["wild-shootout"] = Back("f3d9b8") + "<ellipse cx='36' cy='44' rx='27' ry='7' fill='#6d4320'/><path d='M20 43 q2 -24 10 -22 q6 4 12 0 q8 -2 10 22 z' fill='#8f5a2c'/><path d='M20 39 q16 6 32 0' stroke='#d64545' stroke-width='4' fill='none'/>",
        ["castle-roads"] = Back("cfe3bd") + "<path d='M8 60 q22 -4 28 -16' stroke='#f7f3e6' stroke-width='7' fill='none'/><path d='M22 44 V20 h6 v5 h5 v-5 h7 v5 h5 v-5 h6 v24 z' fill='#b5744a'/><path d='M32 44 v-8 a4.5 4.5 0 0 1 9 0 v8 z' fill='#5a3a1e'/>",
    };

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
    };

    private static string Back(string color) => $"<rect width='72' height='72' rx='14' fill='#{color}'/>";
}
