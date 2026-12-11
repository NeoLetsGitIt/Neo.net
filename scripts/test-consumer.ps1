<#
.SYNOPSIS
    배포본(artifacts/)을 올리기 전에 "다른 저장소에서 쓰는 상황"을 그대로 시험한다.

.EXAMPLE
    ./scripts/pack-framework.ps1 -Version 1.2.0
    ./scripts/test-consumer.ps1  -Version 1.2.0

.NOTES
    임시 폴더에서:
      1) artifacts/nuget 의 Neo.Templates 를 설치하고 dotnet new neo-solution 으로 새 저장소를 만든다
      2) nuget.config 의 Neo 피드를 artifacts/nuget 폴더로 바꾼다 (GitHub Packages 대신)
      3) new-service.ps1 로 React+Expo 서비스, Blazor 서비스(-Model: 생성기 도구 neo-codegen, SP 저장소), 웹 없는 서비스(-Model -Data ef -Client -TsClient: EF 저장소 + C# · TS 클라이언트),
         예시 없는 서비스 둘(-NoSample: React+Expo+EF 빈 모델, Blazor+SP 빈 모델)을 만든다 (npm 은 artifacts/npm 묶음 사용)
      4) 마이그레이션 도우미 add-migration.ps1 (EF 서비스: 빈 마이그레이션 막기 · 필드 추가 → 4개 엔진 AddColumn · -Remove 로 되돌리기)
      5) .NET 빌드(경고=오류)·테스트, TS lint·typecheck·test·build
    끝나면 임시 폴더와 설치한 템플릿을 지운다 (-Keep 이면 남긴다).
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $root 'artifacts'
$templatePackage = Join-Path $artifacts "nuget/Neo.Templates.$Version.nupkg"
if (-not (Test-Path $templatePackage)) { throw "$templatePackage 이 없습니다. 먼저 ./scripts/pack-framework.ps1 -Version $Version" }

function Invoke-Step([string]$title, [scriptblock]$action) {
    Write-Host "==> $title" -ForegroundColor Cyan
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $action
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$title 실패 (exit $LASTEXITCODE)" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "neo-consumer-$([guid]::NewGuid().ToString('n').Substring(0, 8))"
New-Item -ItemType Directory $work | Out-Null
$repo = Join-Path $work 'Acme'
try {
    Invoke-Step 'Neo.Templates 설치' { dotnet new install $templatePackage --force | Out-Null }
    Invoke-Step 'dotnet new neo-solution' { dotnet new neo-solution -n Acme -o $repo }
    Set-Location $repo

    $nugetConfig = Get-Content nuget.config -Raw
    $feed = [regex]::Match($nugetConfig, 'https://nuget\.pkg\.github\.com/[a-z0-9-]+/index\.json').Value
    if (-not $feed) { throw 'nuget.config 에 GitHub Packages 피드가 없습니다.' }
    [IO.File]::WriteAllText((Join-Path $repo 'nuget.config'), $nugetConfig.Replace($feed, (Join-Path $artifacts 'nuget')))

    $newService = Join-Path $repo 'scripts/new-service.ps1'
    Invoke-Step '서비스: Orders (React + Expo)' { & $newService -Name Orders -Web react -Mobile expo -HttpPort 5310 -HttpsPort 7310 -LocalPackages $artifacts }
    Invoke-Step '서비스: Billing (Blazor + 엔티티 모델)' { & $newService -Name Billing -Web blazor -HttpPort 5311 -HttpsPort 7311 -SkipMigrations -Model -LocalPackages $artifacts }
    Invoke-Step '서비스: Memos (웹 없음 + 엔티티 모델, EF 저장소 + C# · TS 클라이언트)' { & $newService -Name Memos -Web none -HttpPort 5312 -HttpsPort 7312 -Model -Data ef -Client -TsClient -LocalPackages $artifacts }
    Invoke-Step '서비스: Tasks (React + Expo + 빈 엔티티 모델 EF, 예시 없음)' { & $newService -Name Tasks -Web react -Mobile expo -HttpPort 5313 -HttpsPort 7313 -Model -Data ef -NoSample -LocalPackages $artifacts }
    Invoke-Step '서비스: Notices (Blazor + 빈 엔티티 모델 SP, 예시 없음)' { & $newService -Name Notices -Web blazor -HttpPort 5314 -HttpsPort 7314 -SkipMigrations -Model -NoSample -LocalPackages $artifacts }
    Invoke-Step '생성기 도구: 다시 생성해도 같음' {
        foreach ($m in 'Billing', 'Memos', 'Tasks', 'Notices') {
            dotnet neo-codegen generate "model/$m" --check
            if ($LASTEXITCODE -ne 0) { break }
        }
    }
    Invoke-Step '예시 없음: Item · Note 가 없다' {
        $leftovers = Get-ChildItem src/Services/Tasks, src/Services/Notices, tests/Services/Neo.Tasks.Tests, tests/Services/Neo.Notices.Tests, clients/apps/tasks-web, clients/apps/tasks-mobile -Recurse -File -Include *.cs, *.razor, *.tsx, *.ts |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|Migrations)[\\/]' } |
            Select-String -CaseSensitive -List -Pattern '\bItem(s|Dto|Service|Routes)?\b|\bNote(s|Dto|Api|Service)?\b|/api/items'
        if ($leftovers) { throw "예시 코드가 남았습니다: $(($leftovers | ForEach-Object { $_.Path }) -join ', ')" }
    }
    Invoke-Step '생성 기능 (EF): 소유자 필드 · 목록 거르기 (in · range · null · exists) · nulls 정렬 · options · If-Match 필수(428) · 복합 PK · notBlank · enum 이름 — 마이그레이션 · API 등록 · API 테스트 · TS 클라이언트' {
        $model = Join-Path $repo 'model/Tasks/Tasks.entity.xml'
        $xml = [IO.File]::ReadAllText($model)
        $entities = @'
    <Enum name="CardPriority" type="uint8">
      <Value name="Low" value="0" />
      <Value name="Normal" value="1" />
      <Value name="High" value="2" />
    </Enum>
    <Entity id="1" name="Board" plural="Boards" description="보드 (사용자별)">
      <Field id="1" name="board_id"    type="int32" key="true" identity="true" />
      <Field id="2" name="owner_id"    type="string(450)" owner="true" />
      <Field id="3" name="name"        type="string(100)" notBlank="true" />
      <Field id="4" name="row_version" type="rowversion" />
      <Procedures>
        <Crud ops="Get,List,Insert,Update,Delete" />
        <List search="name" sort="name" options="name" />
      </Procedures>
      <Api mode="crud" route="boards" ifMatch="required" />
    </Entity>
    <Entity id="2" name="Card" plural="Cards" description="카드 (사용자별, 보드에 속함)">
      <Field id="1" name="card_id"  type="int32" key="true" identity="true" />
      <Field id="2" name="board_id" type="int32" />
      <Field id="3" name="owner_id" type="string(450)" owner="true" />
      <Field id="4" name="title"    type="string(200)" notBlank="true" minLength="2" />
      <Field id="5" name="is_done"  type="bool" />
      <Field id="6" name="priority" type="enum:CardPriority" />
      <Field id="7" name="due_date" type="date" nullable="true" />
      <Reference name="FK_Card_board" fields="board_id" entity="Board" onDelete="cascade" />
      <Procedures>
        <Crud ops="Get,List,Insert,Update,Delete" />
        <List filter="board_id:exists,is_done,priority:in,due_date:range:null" sort="due_date nulls last" />
      </Procedures>
      <Api mode="crud" route="cards" />
    </Entity>
    <Entity id="3" name="CardTag" plural="CardTags" description="카드 태그 (복합 키)">
      <Field id="1" name="card_id"  type="int32" key="true" />
      <Field id="2" name="tag"      type="string(30)" key="true" />
      <Field id="3" name="owner_id" type="string(450)" owner="true" />
      <Field id="4" name="color"    type="string(20)" nullable="true" />
      <Reference name="FK_CardTag_card" fields="card_id" entity="Card" onDelete="cascade" />
      <Procedures>
        <Crud ops="Get,List,Insert,Update,Delete" />
        <List filter="card_id" />
      </Procedures>
      <Api mode="crud" route="card-tags" />
    </Entity>

'@
        if (-not $xml.Contains('  </Domain>')) { throw 'Tasks.entity.xml 에 </Domain> 이 없습니다.' }
        [IO.File]::WriteAllText($model, $xml.Replace('  </Domain>', "$entities  </Domain>"), [Text.UTF8Encoding]::new($false))
        & (Join-Path $repo 'scripts/add-migration.ps1') -Service Tasks -Name AddBoards

        $program = Join-Path $repo 'src/Services/Tasks/Neo.Tasks.Web/Program.cs'
        $code = [IO.File]::ReadAllText($program)
        $mapAnchor = 'app.MapNeoAccountEndpoints();'
        if (-not $code.Contains($mapAnchor)) { throw "Program.cs 에 '$mapAnchor' 가 없습니다." }
        $usingAnchor = 'using Neo.Tasks.Infrastructure;'
        if (-not $code.Contains($usingAnchor)) { throw "Program.cs 에 '$usingAnchor' 가 없습니다." }
        $code = $code.Replace($usingAnchor, "$usingAnchor`nusing Neo.Tasks.Web;").Replace($mapAnchor, "$mapAnchor`napp.MapBoardApi();`napp.MapCardApi();`napp.MapCardTagApi();")
        [IO.File]::WriteAllText($program, $code, [Text.UTF8Encoding]::new($false))

        $test = @'
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Neo.Core.Paging;
using Neo.Identity.Contracts;
using Neo.Tasks.Contracts;

namespace Neo.Tasks.Tests;

/// <summary>
/// 소유자 필드(owner="true"): 다른 사용자의 행은 보이지 않고 (404), 남의 보드에 카드를 붙일 수 없다 (409).
/// 목록 거르기(List filter) · notBlank · minLength.
/// </summary>
public class OwnerApiTests : IClassFixture<TasksFactory>
{
    private readonly TasksFactory _factory;

    public OwnerApiTests(TasksFactory factory) => _factory = factory;

    private async Task<HttpClient> LoggedInClientAsync()
    {
        var client = _factory.CreateClient();
        var email = $"user-{Guid.NewGuid():N}@neo.test";
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = "Passw0rd!" });
        var token = await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = "Passw0rd!" }))
            .Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    [Fact]
    public async Task Each_user_sees_only_their_own_rows()
    {
        var alice = await LoggedInClientAsync();
        var bob = await LoggedInClientAsync();

        var created = await alice.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "alice board" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var board = (await created.Content.ReadFromJsonAsync<BoardDto>())!;
        Assert.Equal(HttpStatusCode.Created, (await alice.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = board.BoardId, Title = "first" })).StatusCode);

        Assert.Equal(1, (await alice.GetFromJsonAsync<PagedResult<BoardDto>>("/" + TasksRoutes.Boards))!.TotalCount);
        Assert.Equal(0, (await bob.GetFromJsonAsync<PagedResult<BoardDto>>("/" + TasksRoutes.Boards))!.TotalCount);
        Assert.Equal(0, (await bob.GetFromJsonAsync<PagedResult<CardDto>>("/" + TasksRoutes.Cards))!.TotalCount);

        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync("/" + TasksRoutes.Board(board.BoardId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(bob, HttpMethod.Put, TasksRoutes.Board(board.BoardId), board.RowVersion, new SaveBoardRequest { Name = "taken" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(bob, HttpMethod.Delete, TasksRoutes.Board(board.BoardId), board.RowVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await bob.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = board.BoardId, Title = "sneaky" })).StatusCode);
        // exists: 남의 보드로 거르면 빈 목록이 아니라 404
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/{TasksRoutes.Cards}?boardId={board.BoardId}")).StatusCode);

        Assert.Equal("alice board", (await alice.GetFromJsonAsync<BoardDto>("/" + TasksRoutes.Board(board.BoardId)))!.Name);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/" + TasksRoutes.Boards)).StatusCode);
    }

    [Fact]
    public async Task List_filters_and_request_validation()
    {
        var client = await LoggedInClientAsync();
        var first = (await (await client.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "first" })).Content.ReadFromJsonAsync<BoardDto>())!;
        var second = (await (await client.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "second" })).Content.ReadFromJsonAsync<BoardDto>())!;
        await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = first.BoardId, Title = "a1", Priority = CardPriority.High });
        await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = first.BoardId, Title = "a2", IsDone = true });
        await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = second.BoardId, Title = "b1" });

        async Task<long> CountAsync(string query) => (await client.GetFromJsonAsync<PagedResult<CardDto>>($"/{TasksRoutes.Cards}{query}"))!.TotalCount;
        Assert.Equal(3, await CountAsync(""));
        Assert.Equal(2, await CountAsync($"?boardId={first.BoardId}"));
        Assert.Equal(1, await CountAsync($"?boardId={first.BoardId}&isDone=false"));
        Assert.Equal(1, await CountAsync("?priority=2"));
        Assert.Equal(3, await CountAsync("?priority=0&priority=1&priority=2"));   // in: 여러 값
        Assert.Equal(1, await CountAsync($"?boardId={second.BoardId}"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/{TasksRoutes.Cards}?boardId=999999")).StatusCode);   // exists

        // 마감일: range · null 거르기, nulls last 정렬
        var today = new DateOnly(2030, 1, 10);
        await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = second.BoardId, Title = "late", DueDate = today.AddDays(5) });
        await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = second.BoardId, Title = "soon", DueDate = today });
        var ordered = await client.GetFromJsonAsync<PagedResult<CardDto>>($"/{TasksRoutes.Cards}?boardId={second.BoardId}");
        Assert.Equal(["soon", "late", "b1"], ordered!.Items.Select(c => c.Title));
        Assert.Equal(1, await CountAsync("?dueDateFrom=2030-01-01&dueDateTo=2030-01-12"));
        Assert.Equal(3, await CountAsync("?dueDateIsNull=true"));
        Assert.Equal(2, await CountAsync("?dueDateIsNull=false"));

        // options: 드롭다운 (키 · 이름, 이름순)
        var options = (await client.GetFromJsonAsync<List<BoardOption>>($"/{TasksRoutes.Boards}/options"))!;
        Assert.Equal(["first", "second"], options.Select(o => o.Name));
        Assert.Equal(first.BoardId, options[0].BoardId);

        // notBlank: 빈 문자열 · 공백만 → 400, minLength
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = first.BoardId, Title = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = first.BoardId, Title = "x" })).StatusCode);
    }

    [Fact]
    public async Task If_match_is_required_for_boards()   // <Api ifMatch="required"> → 428
    {
        var client = await LoggedInClientAsync();
        var board = (await (await client.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "versioned" })).Content.ReadFromJsonAsync<BoardDto>())!;

        Assert.Equal((HttpStatusCode)428, (await client.PutAsJsonAsync("/" + TasksRoutes.Board(board.BoardId), new SaveBoardRequest { Name = "blind" })).StatusCode);
        Assert.Equal((HttpStatusCode)428, (await client.DeleteAsync("/" + TasksRoutes.Board(board.BoardId))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Put, TasksRoutes.Board(board.BoardId), board.RowVersion, new SaveBoardRequest { Name = "renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(client, HttpMethod.Delete, TasksRoutes.Board(board.BoardId), board.RowVersion)).StatusCode);
    }

    [Fact]
    public async Task Composite_key_crud()   // CardTag (card_id, tag) → /card-tags/{cardId}/{tag}
    {
        var client = await LoggedInClientAsync();
        var board = (await (await client.PostAsJsonAsync("/" + TasksRoutes.Boards, new SaveBoardRequest { Name = "tags" })).Content.ReadFromJsonAsync<BoardDto>())!;
        var card = (await (await client.PostAsJsonAsync("/" + TasksRoutes.Cards, new SaveCardRequest { BoardId = board.BoardId, Title = "tagged" })).Content.ReadFromJsonAsync<CardDto>())!;

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/" + TasksRoutes.CardTags, new SaveCardTagRequest { CardId = card.CardId, Tag = "urgent", Color = "red" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/" + TasksRoutes.CardTags, new SaveCardTagRequest { CardId = card.CardId, Tag = "urgent" })).StatusCode);
        Assert.Equal("red", (await client.GetFromJsonAsync<CardTagDto>("/" + TasksRoutes.CardTag(card.CardId, "urgent")))!.Color);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/" + TasksRoutes.CardTag(card.CardId, "urgent"), new SaveCardTagRequest { CardId = card.CardId, Tag = "urgent", Color = "blue" })).StatusCode);
        Assert.Equal("blue", (await client.GetFromJsonAsync<CardTagDto>("/" + TasksRoutes.CardTag(card.CardId, "urgent")))!.Color);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/" + TasksRoutes.CardTag(card.CardId, "urgent"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/" + TasksRoutes.CardTag(card.CardId, "urgent"))).StatusCode);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string route, long rowVersion, object? body = null)
    {
        var message = new HttpRequestMessage(method, "/" + route);
        if (body is not null) message.Content = JsonContent.Create(body);
        message.Headers.TryAddWithoutValidation("If-Match", $"\"{rowVersion}\"");
        return client.SendAsync(message);
    }
}
'@
        [IO.File]::WriteAllText((Join-Path $repo 'tests/Services/Neo.Tasks.Tests/OwnerApiTests.cs'), $test, [Text.UTF8Encoding]::new($false))

        # API 가 바뀌었다 — 계약 파일을 갱신하고 (이때 사용자 분리 테스트도 돈다) TS 클라이언트를 다시 만든다
        $env:NEO_UPDATE_OPENAPI = '1'
        try { dotnet test tests/Services/Neo.Tasks.Tests -nologo -v minimal } finally { Remove-Item Env:NEO_UPDATE_OPENAPI }
        if ($LASTEXITCODE -ne 0) { throw 'Neo.Tasks.Tests 실패' }
        Push-Location clients
        try {
            npm run generate -w '@neo/tasks-api'
            if ($LASTEXITCODE -ne 0) { throw 'npm run generate 실패' }
            npx biome check --write packages/tasks-api | Out-Null
            # enum 이름 (x-enum-varnames) · If-Match 헤더 인자 (orval headers) · 거르기 쿼리 매개변수
            $ts = Get-Content packages/tasks-api/src/generated/tasks.ts -Raw
            foreach ($expected in 'Low: 0', 'High: 2', 'UpdateBoardHeaders', "'If-Match'?: string", 'boardId?: number', 'isDone?: boolean', 'priority?: CardPriority[]', 'dueDateIsNull?: boolean', 'getBoardOptions', 'getCardTag = async (cardId: number,') {
                if (-not $ts.Contains($expected)) { throw "생성 TS 클라이언트에 '$expected' 가 없습니다." }
            }
            if ($ts.Contains('NUMBER_0')) { throw '생성 TS enum 이 NUMBER_0 … 이름입니다 (x-enum-varnames 없음).' }
        }
        finally { Pop-Location }
    }
    Invoke-Step 'EF 저장소: 초기 마이그레이션에 생성 엔티티 테이블' {
        $missing = Get-ChildItem src/Services/Memos -Directory -Filter 'Neo.Memos.Migrations.*' | Where-Object { -not (Get-ChildItem $_.FullName -Recurse -Filter '*.cs' | Select-String -Pattern 'name: "Note"' -SimpleMatch -Quiet) }
        if ($missing) { throw "Note 테이블이 없는 마이그레이션: $($missing.Name -join ', ')" }
    }
    Invoke-Step '마이그레이션 도우미 (add-migration.ps1): 빈 마이그레이션 막기 · 필드 추가 · -Remove' {
        $addMigration = Join-Path $repo 'scripts/add-migration.ps1'
        $migrationFiles = { @(Get-ChildItem src/Services/Memos -Recurse -Filter '*.cs' | Where-Object { $_.FullName -match '[\\/]Migrations[\\/]' }) }
        $state = { & $migrationFiles | ForEach-Object { "$($_.FullName)|$((Get-FileHash $_.FullName).Hash)" } | Sort-Object }
        $before = & $state

        $blocked = $false
        try { & $addMigration -Service Memos -Name Nothing } catch { $blocked = $true }
        if (-not $blocked) { throw '바뀐 것이 없는데 마이그레이션이 만들어졌습니다.' }
        if (Compare-Object $before (& $state)) { throw '빈 마이그레이션을 막은 뒤 Migrations 폴더가 처음과 다릅니다.' }

        $model = Join-Path $repo 'model/Memos/Memos.entity.xml'
        $original = [IO.File]::ReadAllBytes($model); $xml = [IO.File]::ReadAllText($model)
        $anchor = 'description="동시성 토큰 — API 는 ETag / If-Match" />'
        if (-not $xml.Contains($anchor)) { throw "Memos.entity.xml 에 '$anchor' 가 없습니다 (템플릿이 바뀌었으면 이 단계를 고친다)." }
        [IO.File]::WriteAllText($model, $xml.Replace($anchor, "$anchor`n      <Field id=`"6`" name=`"tag`" type=`"string(20)`" nullable=`"true`" />"), [Text.UTF8Encoding]::new($false))
        & $addMigration -Service Memos -Name AddNoteTag
        foreach ($project in Get-ChildItem src/Services/Memos -Directory -Filter 'Neo.Memos.Migrations.*') {
            $added = Get-ChildItem (Join-Path $project.FullName 'Migrations') -Filter '*_AddNoteTag.cs'
            if (-not $added -or -not (Select-String -Path $added.FullName -Pattern 'AddColumn' -Quiet) -or -not (Select-String -Path $added.FullName -Pattern 'name: "tag"' -SimpleMatch -Quiet)) {
                throw "$($project.Name): AddNoteTag 마이그레이션에 tag 열 추가가 없습니다."
            }
        }

        & $addMigration -Service Memos -Remove
        if (Compare-Object $before (& $state)) { throw '-Remove 뒤 Migrations 폴더(스냅숏 포함)가 추가 전과 다릅니다.' }

        [IO.File]::WriteAllBytes($model, $original)
        dotnet neo-codegen generate model/Memos --allow-drop
        if ($LASTEXITCODE -eq 0) { dotnet neo-codegen generate model/Memos --check }
    }

    Invoke-Step '버전 올리기 (update-neo.ps1, 같은 버전): 한글 보존 · TS 설정 비교 · -UpdateClientConfig' {
        $update = Join-Path $repo 'scripts/update-neo.ps1'
        $out = & $update -Version $Version *>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { return }
        # Windows PowerShell 5.1 에서 UTF-8 을 코드 페이지로 읽어 다시 쓰면 한글 주석이 깨진다
        if (-not ([IO.File]::ReadAllText((Join-Path $repo 'Directory.Packages.props')).Contains('중앙 패키지 버전 관리'))) { throw 'Directory.Packages.props 의 한글 주석이 깨졌습니다.' }
        if ((Test-Path artifacts/neo-update) -or $out.Contains('템플릿과 다릅니다')) { throw "같은 버전인데 서비스 TS 설정이 템플릿과 다르다고 합니다:`n$out" }

        # 새 기능 설정이 빠진 저장소 흉내: orval headers 를 지우면 알려 주고, -UpdateClientConfig 가 되살린다
        $orval = Join-Path $repo 'clients/packages/orders-api/orval.config.ts'
        [IO.File]::WriteAllText($orval, ([IO.File]::ReadAllText($orval) -replace '(?m)^\s*headers: true,\r?\n', ''))
        $out = & $update -Version $Version *>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { return }
        if (-not $out.Contains('clients/packages/orders-api/orval.config.ts')) { throw "빠진 orval 설정을 알려 주지 않았습니다:`n$out" }
        if ($out.Contains('orders-api/src/fetcher.ts')) { throw "서식만 다른 파일까지 다르다고 합니다:`n$out" }
        Remove-Item artifacts/neo-update -Recurse -Force
        & $update -Version $Version -UpdateClientConfig *>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { return }
        if (-not ([IO.File]::ReadAllText($orval)).Contains('headers: true')) { throw '-UpdateClientConfig 가 orval 설정을 되살리지 않았습니다.' }
    }

    Invoke-Step '.NET 빌드 (경고=오류)' { dotnet build Acme.sln -c Release -p:TreatWarningsAsErrors=true -nologo -v minimal }
    Invoke-Step '.NET 테스트' { dotnet test Acme.sln -c Release --no-build -nologo }
    Invoke-Step 'C# 클라이언트 (-Client): Contracts · Client 가 netstandard2.1 · net10.0 으로 빌드, 생성 NoteApiClient' {
        foreach ($project in 'Neo.Memos.Contracts', 'Neo.Memos.Client') {
            foreach ($tfm in 'netstandard2.1', 'net10.0') {
                if (-not (Test-Path "src/Services/Memos/$project/bin/Release/$tfm/$project.dll")) { throw "$project ($tfm) 빌드 결과가 없습니다." }
            }
        }
        if (-not (Test-Path src/Services/Memos/Neo.Memos.Client/Generated/NoteApiClient.g.cs)) { throw '생성 NoteApiClient 가 없습니다.' }
    }
    Invoke-Step 'TS 클라이언트 (-TsClient): 생성 MemosApi.g.ts 가 배포본 @neoletsgitit/game-client 를 쓴다' {
        $generated = 'clients/packages/memos-game/src/generated/MemosApi.g.ts'
        if (-not (Test-Path $generated)) { throw '생성 MemosApi.g.ts 가 없습니다.' }
        if (-not (Select-String -Path $generated -SimpleMatch 'export class NoteApi' -Quiet)) { throw 'MemosApi.g.ts 에 NoteApi 가 없습니다.' }
        if (-not (Select-String -Path clients/packages/memos-game/package.json -SimpleMatch 'game-client' -Quiet)) { throw '@neo/memos-game 이 game-client 를 참조하지 않습니다.' }
        # 형식 검사는 아래 turbo typecheck 가 @neo/memos-game 도 한다
    }

    Set-Location (Join-Path $repo 'clients')
    Invoke-Step 'TS lint' { npm run lint }
    Invoke-Step 'TS typecheck · test · build' { npx turbo run typecheck test build --output-logs=errors-only }

    Write-Host ''
    Write-Host "통과: Neo.net $Version 배포본으로 만든 저장소가 빌드·테스트됩니다." -ForegroundColor Green
}
finally {
    Set-Location $root
    $ErrorActionPreference = 'Continue'
    dotnet new uninstall Neo.Templates 2>&1 | Out-Null
    if ($Keep) { Write-Host "남김: $repo" }
    else { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}
