# Neo.CodeGen (`neo-codegen`)

Neo.net 엔티티 정의 XML(`model/<이름>/*.entity.xml`) → DB 객체(SQL Server · PostgreSQL · MySQL · MariaDB) · C# 코드(Contracts · 서비스 · 저장소 · Minimal API) 생성기.

`dotnet new neo-solution` 으로 만든 저장소에는 `dotnet-tools.json` 에 프레임워크와 같은 버전으로 등록되어 있다.

```powershell
dotnet tool restore
dotnet neo-codegen generate model/Orders            # 생성 (+ model.lock.json 갱신)
dotnet neo-codegen generate model/Orders --check    # CI: 다시 생성한 결과가 디스크와 다르면 실패
dotnet neo-codegen validate model/Orders            # 검사만
```

새 서비스에 모델을 붙이려면 `./scripts/new-service.ps1 -Name Orders -Model`.

설계 · XML 형식 · 출력 설정: https://github.com/NeoLetsGitIt/Neo.net/blob/master/docs/ENTITY_CODEGEN.md
