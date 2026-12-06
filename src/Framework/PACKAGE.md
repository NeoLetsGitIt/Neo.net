# Neo.net framework

Neo.net 프레임워크 패키지입니다. 계층형(.NET) 서비스를 만들 때 쓰는 공통 기반으로, 결과 타입, 데이터 접근, 회원, 웹 파이프라인, 관측성 등을 담고 있습니다.

새 저장소는 템플릿으로 시작하는 것을 권장합니다:

```bash
dotnet new install Neo.Templates
dotnet new neo-solution -n Acme -o Acme
cd Acme
./scripts/new-service.ps1 -Name Orders
```

모든 `Neo.*` 패키지는 같은 버전으로 함께 올립니다 (`Directory.Packages.props` 의 `NeoVersion`).

문서: https://github.com/NeoLetsGitIt/Neo.net/blob/master/docs/DISTRIBUTION.md
