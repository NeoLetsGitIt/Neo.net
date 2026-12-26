using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neo.Framework.Tests;

/// <summary>
/// 프레임워크 폴더 구조와 그룹 간 의존 방향을 지킨다 (docs/ARCHITECTURE.md §1.1).
/// 새 프로젝트를 잘못된 그룹에 두거나, 안쪽 그룹이 바깥 그룹을 참조하면 여기서 실패한다.
/// </summary>
public sealed partial class FrameworkStructureTests
{
    /// <summary>그룹 → 참조해도 되는 그룹. 의존은 항상 위(Core) 쪽으로만 향한다.</summary>
    private static readonly Dictionary<string, string[]> AllowedGroups = new()
    {
        ["Core"] = ["Core"],
        ["Data"] = ["Core", "Data"],
        ["Business"] = ["Core", "Data", "Business"],
        ["Integration"] = ["Core", "Integration"],
        ["Presentation"] = ["Core", "Data", "Integration", "Presentation"],
        ["Identity"] = ["Core", "Data", "Integration", "Presentation", "Identity"],
        ["Config"] = ["Core", "Data", "Presentation", "Config"],
        ["Economy"] = ["Core", "Data", "Integration", "Presentation", "Economy"],
        ["Ai"] = ["Core", "Data", "Integration", "Presentation", "Ai"],
        ["Testing"] = ["Core", "Data", "Business", "Testing"],

        // 존 서버 (MMORPG 월드) — 기능 모듈. 입장 · 원장 연결(M3 · M4)을 위해 Identity · Economy 까지 허용
        ["World"] = ["Core", "Data", "Integration", "Presentation", "Identity", "Economy", "World"],

        // 게임·앱 클라이언트 SDK (netstandard2.1 — Unity). 서버 그룹(net10)은 참조할 수 없다 — Contracts 만 (아래 규칙)
        ["Client"] = ["Client"],
    };

    /// <summary>
    /// 그룹 규칙의 예외 — 이 프로젝트 하나만 더 참조할 수 있다. 아웃박스는 DB 와 이벤트 버스를 잇는 것이 일이다 (Integration 은 Data 를 모르므로 순환은 없다).
    /// </summary>
    private static readonly HashSet<(string Project, string Reference)> AllowedProjects = [("Neo.Data.Outbox", "Neo.Infrastructure")];

    private static readonly string Root = FindRoot();
    private static readonly string FrameworkDir = Path.Combine(Root, "src", "Framework");

    [Fact]
    public void Every_framework_project_lives_in_a_known_group_folder()
    {
        foreach (var csproj in Directory.EnumerateFiles(FrameworkDir, "*.csproj", SearchOption.AllDirectories).Where(IsSource))
        {
            var parts = Path.GetRelativePath(FrameworkDir, csproj).Split(Path.DirectorySeparatorChar);
            var name = Path.GetFileNameWithoutExtension(csproj);

            // src/Framework/<그룹>/<프로젝트>/<프로젝트>.csproj
            Assert.True(parts.Length == 3 && parts[1] == name,
                $"{Path.GetRelativePath(Root, csproj)} 는 src/Framework/<그룹>/{name}/{name}.csproj 위치여야 합니다.");
            Assert.True(AllowedGroups.ContainsKey(parts[0]),
                $"{name} 의 그룹 '{parts[0]}' 이 규칙에 없습니다 — FrameworkStructureTests.AllowedGroups 와 ARCHITECTURE §1.1 에 추가하세요.");
        }
    }

    [Fact]
    public void Framework_groups_reference_only_inner_groups()
    {
        var projects = LoadProjects();
        var violations = new List<string>();

        foreach (var p in projects.Values)
        {
            foreach (var reference in p.References)
            {
                if (!projects.TryGetValue(reference, out var target))
                {
                    violations.Add($"{p.Name} → {reference}: 프레임워크 밖(서비스·테스트)을 참조할 수 없습니다.");
                    continue;
                }

                // *.Contracts · *.Protocol 은 의존성이 없는 공유 묶음이라 어느 그룹에서든 참조할 수 있다
                // (예: Neo.App → Neo.Identity.Contracts, 앞으로 Neo.Client.World → Neo.World.Protocol)
                if (target.IsShared || AllowedGroups[p.Group].Contains(target.Group) || AllowedProjects.Contains((p.Name, target.Name)))
                {
                    continue;
                }

                violations.Add($"{p.Group}/{p.Name} → {target.Group}/{target.Name}");
            }
        }

        Assert.True(violations.Count == 0, "허용되지 않은 그룹 의존:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void Contracts_projects_have_no_project_references()
    {
        foreach (var p in LoadProjects().Values.Where(p => p.IsShared))
        {
            Assert.True(p.References.Count == 0, $"{p.Name} 은 앱·서버가 함께 쓰므로 다른 프로젝트를 참조하지 않아야 합니다.");
        }
    }

    [Fact]
    public void Framework_solution_filter_lists_every_packable_project()
    {
        using var slnf = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "Neo.Framework.slnf")));
        var listed = slnf.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray()
            .Select(e => Path.GetFileNameWithoutExtension(e.GetString()!.Replace('\\', '/')))
            .ToHashSet();

        var missing = LoadProjects().Values.Where(p => p.IsPackable && !listed.Contains(p.Name)).Select(p => p.Name).ToList();

        Assert.True(missing.Count == 0, "Neo.Framework.slnf 에 빠진 프레임워크 프로젝트: " + string.Join(", ", missing));
    }


    [Fact]
    public void Client_projects_target_netstandard_and_net10_and_reference_only_netstandard_projects()
    {
        // Unity 는 .NET Standard 2.1 어셈블리만 받는다. 클라이언트 SDK 가 net10 프로젝트를 참조하면 패키지는 만들어져도 Unity 에서 못 쓴다.
        // net10.0 도 함께 대상에 둔다: Contracts 의 init 속성은 대상마다 메타데이터가 달라(IsExternalInit 폴리필) .NET 앱에서 섞이면 깨진다.
        var projects = LoadProjects();
        foreach (var p in projects.Values.Where(p => p.Group == "Client"))
        {
            Assert.True(p.TargetFrameworks.Order().SequenceEqual(["net10.0", "netstandard2.1"]), $"{p.Name} 은 netstandard2.1;net10.0 을 대상으로 해야 합니다 (지금: {string.Join(";", p.TargetFrameworks)}).");
            foreach (var reference in p.References)
            {
                var target = projects[reference];
                Assert.True(target.TargetFrameworks.Contains("netstandard2.1"),
                    $"{p.Name} → {target.Name}: 참조 대상도 netstandard2.1 을 대상에 넣어야 합니다 (Contracts 는 <TargetFrameworks>netstandard2.1;net10.0</TargetFrameworks>).");
            }
        }
    }

    private sealed record ProjectInfo(string Name, string Group, IReadOnlyList<string> References, bool IsPackable, IReadOnlyList<string> TargetFrameworks)
    {
        public bool IsContracts => Name.EndsWith(".Contracts", StringComparison.Ordinal);

        /// <summary>*.Contracts(DTO) · *.Protocol(패킷) — 서버와 클라이언트 SDK 가 함께 쓰는, 의존성 없는 묶음.</summary>
        public bool IsShared => IsContracts || Name.EndsWith(".Protocol", StringComparison.Ordinal);
    }

    private static Dictionary<string, ProjectInfo> LoadProjects() =>
        Directory.EnumerateFiles(FrameworkDir, "*.csproj", SearchOption.AllDirectories)
            .Where(IsSource)
            .Select(path =>
            {
                var text = File.ReadAllText(path);
                var group = Path.GetRelativePath(FrameworkDir, path).Split(Path.DirectorySeparatorChar)[0];
                var references = ProjectReference().Matches(text)
                    .Select(m => Path.GetFileNameWithoutExtension(m.Groups[1].Value.Replace('\\', '/')))
                    .ToList();
                var packable = !text.Contains("<IsPackable>false</IsPackable>", StringComparison.OrdinalIgnoreCase);
                // 프로젝트에 대상이 없으면 build/Neo.Common.props 의 net10.0
                var frameworks = TargetFrameworksElement().Match(text) is { Success: true } m
                    ? m.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    : ["net10.0"];
                return new ProjectInfo(Path.GetFileNameWithoutExtension(path), group, references, packable, frameworks);
            })
            .ToDictionary(p => p.Name);

    private static bool IsSource(string path) =>
        !path.Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Neo.net.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Neo.net.sln 을 찾을 수 없습니다.");
    }

    [GeneratedRegex(@"<ProjectReference\s+Include=""([^""]+)""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"<TargetFrameworks?>([^<]+)</TargetFrameworks?>")]
    private static partial Regex TargetFrameworksElement();
}
