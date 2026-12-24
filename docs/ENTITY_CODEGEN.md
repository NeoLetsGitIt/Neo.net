# 엔티티 정의 기반 코드 생성 (설계)

> 상태: **설계 확정, 구현 전** (2026-12). 구현하면서 바뀌는 내용은 이 문서를 먼저 고친다.

엔티티(데이터 형식)를 **XML 하나로 정의**하고, 그 정의에서 DB 객체(테이블·CRUD 저장 프로시저)와 C# 코드(Contracts·Repository·Service·REST 엔드포인트)를 생성한다.
OpenAPI 문서와 TS 클라이언트는 기존 파이프라인(Swashbuckle → 계약 테스트 → orval)이 이어서 만든다.

- 원칙: **정의는 한 곳에 · 생성 코드는 손대지 않음 · 기존 규칙과 자산을 그대로 따름**
- 첫 적용 대상: CommonDB 의 **Config** 도메인 → 프레임워크 패키지 `Neo.Config`

---

## 1. 배경: 기존 Model 스크립트와의 관계

`database/CommonDB.SQLServer/Model` 의 `xsd_Schema.xsd` 는 sys 카탈로그를 그대로 옮긴 **물리 스키마 스냅샷**이다.

| 기능 | 프로시저 |
|---|---|
| 추출 | `uspGetSchemaFromDB` → `DB_SCHEMA` XML (객체 17종, 종류별 평평한 목록) |
| 비교 | `uspCheckSchemaEquality*`, `uspCompareSchemaObject` (XML↔XML, XML↔DB) |
| 생성 | `uspCreateFullScriptFromXml` (의존 순서 phase + 실패 문장 재시도) |

이 XML 은 사람이 작성하는 정의로는 맞지 않는다.

- `object_id`, 바이트 단위 `max_length`(`nvarchar(10)` = 20) 같은 DB 내부 값이 들어 있다
- 컬럼·인덱스·테이블이 `table_name` 문자열로만 이어진다
- SP 는 CDATA 본문뿐이라 어떤 엔티티의 CRUD 인지 알 수 없다
- API 노출 범위나 C# 타입 정보를 담을 자리가 없다

그래서 **논리 정의(엔티티 XML)를 새 계층으로 두고**, 생성한 스크립트가 손으로 쓴 스키마와 같은지는 **dacpac 비교**로 확인한다 (기존 `DB_SCHEMA` XML 은 `object_id` 같은 DB 실행 값을 요구해 정의에서 만들 수 없다 — 실제 DB 드리프트 검사용으로 그대로 둔다).

```
model/<DB>/<도메인>/*.entity.xml   ← 진실의 원천 (사람이 작성)
        │  neo-codegen
        ├─▶ SQL Server  : 테이블 · CRUD SP (.g.sql) + .sqlproj <Build Include> ─▶ dacpac
        ├─▶ PostgreSQL / MySQL / MariaDB : schema/ · programmable/
        └─▶ C#          : Contracts · Repository · Service · 엔드포인트 (.g.cs)
                              └─▶ (기존) OpenAPI 계약 테스트 → clients/openapi/*.json → orval → TS 훅
```

---

## 2. 확정된 결정

| 항목 | 결정 | 이유 |
|---|---|---|
| 정의 원천 | 엔티티 XML (논리 정의) | 사람이 쓰고 리뷰할 수 있는 형식. `xsd_Schema` 는 검증용으로 유지 |
| 서버 프로토콜 | REST / OpenAPI | 기존 Minimal API + orval 파이프라인을 그대로 탄다 |
| 생성 범위 | 테이블 · CRUD SP · Contracts · Repository · Service · **엔드포인트** | 순수 CRUD 는 손코드 0 줄 |
| C++ | 생성하지 않음 | REST 에서 C++ 는 클라이언트 — 필요하면 OpenAPI 문서로 openapi-generator 사용 |
| 첫 호스트 | 프레임워크 패키지 `Neo.Config` | 설정은 여러 서비스가 공유 |
| 패키지 구성 | **3개** (Contracts / 코어 / Web) | 설정을 읽는 쪽에 ASP.NET 이 아닌 서버 프로세스가 있다 |
| 엔진 차이 | **Dialect 추상화** (`IProcedureDialect`) | 생성 코드는 엔진 중립 1벌, 엔진은 설정으로 고른다 |
| 이름 변경 | 필드마다 **안정 id** | SSDT 가 rename 을 drop + add 로 처리해 데이터가 사라지는 것을 막는다 |
| 에러 | **도메인 접두어 + 코드 번호** 하나로 4개 엔진 · `Result` · HTTP 통일 | 이미 쓰고 있는 `RETURN n` ↔ `SQLSTATE 'CF00n'` 규칙을 공식화 |
| 생성기 | C# dotnet 도구 (`tools/Neo.CodeGen`), Scriban 템플릿 | C#/SQL 파일을 써야 하므로 T-SQL(`xp_cmdshell`) 이 아닌 C# |

---

## 3. 엔티티 XML

### 3.1 예시 (Config 도메인)

전체 정의: [`model/CommonDB/Config/Config.entity.xml`](../model/CommonDB/Config/Config.entity.xml) (테이블 3개 · enum · 오류 코드 · 손으로 쓴 SP 연결 3개). 요약:

```xml
<Model xmlns="urn:neo:entity:1">
  <Domain name="Config" schema="dbo" errorPrefix="CF">
    <!-- 0 성공, 1 예외, 2 잘못된 인자, 3 데이터 없음 은 모든 도메인 공통. 4 부터 도메인이 정의 -->
    <Error code="4" kind="Conflict"   key="config.type_mismatch"/>
    <Error code="5" kind="Validation" key="config.ambiguous_channel"/>

    <Enum name="ConfigValueType" type="uint8">
      <Value name="Null" value="0"/> <Value name="String" value="1"/> …
    </Enum>

    <!-- server_type 은 응용 프로그램이 정하는 번호라 프레임워크에서 enum 으로 고정하지 않는다 -->
    <Entity id="1" name="ConfigServer" plural="ConfigServers" description="설정을 받는 서버">
      <Field id="1" name="config_server_id" type="int32" key="true" identity="true"/>
      <Field id="2" name="server_type"      type="uint8"/>
      <Field id="3" name="host_name"        type="string(100)"/>
      <Field id="4" name="server_no"        type="int32" nullable="true"/>
      <Field id="5" name="registered_time"  type="datetime(0)" default="now" api="read"/>

      <Unique name="UX_ConfigServer_host_name_server_type" fields="host_name,server_type" lookup="true"/>

      <Procedures>
        <Crud ops="Get,List,Insert,Update,Delete"/>
        <List search="host_name" sort="registered_time desc"/>
      </Procedures>

      <Api mode="crud" route="servers" read="policy:NeoConfig.Read" write="policy:NeoConfig.Write"/>
    </Entity>

    <Entity id="2" name="ConfigKeyValue">
      …
      <Field id="5"  name="full_key"  type="string(700)" collation="binary"/>
      <Field id="10" name="type_desc" type="string(6)">
        <Computed>CASE {type} WHEN 0 THEN 'null' … END</Computed>   <!-- {필드} 는 엔진별로 인용된다 -->
      </Field>
      <Field id="14" name="updated_by" type="sysname" default="current_user"/>
      <Check name="CK_ConfigKeyValue_type"><Expression>{type} BETWEEN 0 AND 5</Expression></Check>
    </Entity>

    <!-- 손으로 쓴 SP 연결: 시그니처는 .sql 에서 읽는다 (§6.3) -->
    <Proc ref="uspConfigGetValue" name="GetConfigValue" api="GET values" access="policy:NeoConfig.Read">
      <Bind param="ServerType" from="query"/>
      <Bind param="ConfigPath" from="query"/>
      …
      <Returns codes="3,5"/>                       <!-- 결과 = OUTPUT 파라미터 ( · ) -->
      <Engine engine="postgresql" result="row" map="value=Value,value_type=ValueType"/>
    </Proc>

    <Proc ref="uspConfigGetList" name="GetConfigList" api="GET values/list" access="policy:NeoConfig.Read">
      …
      <Result name="ConfigEntry" many="true">      <!-- 결과 행: 열 이름은 SP 의 SELECT 와 대조한다 -->
        <Column name="full_key" type="string(700)"/>
        <Column name="value"    type="string(max)" nullable="true"/>
        …
      </Result>
    </Proc>
  </Domain>
</Model>
```

[`tools/Neo.CodeGen/Schema/Entity.xsd`](../tools/Neo.CodeGen/Schema/Entity.xsd) 로 구조를 검사하고 (모델 파일의 `xsi:schemaLocation` → VS IntelliSense), 의미 검사는 생성기가 한다 ([tools/Neo.CodeGen/README.md](../tools/Neo.CodeGen/README.md)).

### 3.2 필드 속성

| 속성 · 자식 | 뜻 |
|---|---|
| `id` | **바뀌지 않는 번호.** 한 번 정하면 재사용·변경 금지. rename 판단의 기준. 엔티티에도 있다 |
| `name` | 논리 이름 = DB 컬럼 이름 (snake_case). 대상별 이름은 규칙으로 만든다 (§4) |
| `type` | 논리 타입 — 길이 · 정밀도는 괄호 안에 (`string(100)`, `decimal(18,2)`, `datetime(3)`) (§5) |
| `key` / `identity` / `nullable` | DB 제약 |
| `default` | 엔진별로 바뀌는 기본값: `now` (= `utcnow`, 언제나 UTC) · `current_user` · `client_host` · `newid` |
| `defaultValue` | 고정 기본값 (타입에 맞는지 검사한다, 예: `defaultValue=""`) |
| `collation` | `binary` — 대소문자 구분 바이트 비교 (BIN2 / `COLLATE "C"` / utf8mb4_bin) |
| `<Computed engine?>` | 계산 컬럼 식. `{필드}` 자리표시자. 엔진마다 다르면 `engine` 을 붙여 여러 개 |
| `<DbType engine>` | 그 엔진에서만 물리 타입을 덮어쓴다 |
| `notBlank` | 문자열: 빈 문자열 · 공백만인 값을 요청 검증에서 막는다 (400, `[Required]` — 생략하면 `""` 도 통과하는 `[Required(AllowEmptyStrings = true)]`). nullable 이 아닌 필드만 |
| `minLength` | 문자열 최소 길이 (요청 검증 400, `[MinLength(n)]`). null 은 검사하지 않는다. OpenAPI 의 `minLength` 로도 나간다 |
| `owner` | `true` 면 **소유자 필드** — 로그인 사용자별 데이터 (§3.4, EF · 저장 프로시저 모드 모두) |
| `api` | `read` · `write` · `read,write` · `none` — Dto / Request 에 넣을지. 생략하면 identity · 계산 컬럼은 `read`, 소유자 필드는 `none`, 나머지는 `read,write` |
| `apiName` / `csName` | 규칙과 다른 이름이 필요할 때만 덮어쓴다 (DB 를 rename 해도 JSON 이름 유지 등) |

`<Api>` 의 `read` · `write` 를 생략하면 `authenticated` (로그인 필요) 다 (§7.3).

`notBlank` · `minLength` 는 문자열 필드에만 (`NEO2010`), `minLength` 는 최대 길이 이하. 요청 검증이라 `api=write` 가 아니면 경고. 오류 메시지는 요청의 언어(Accept-Language)로 나간다 — `ValidationErrors.AddDataAnnotations` 가 DataAnnotations 기본 메시지를 `neo.validation.value_*` (예: "값을 입력하세요." · "50자 이하로 입력하세요.", 필드 이름 없이 — 화면이 필드 옆에 보여 준다)로 바꾼다. 특성에 `ErrorMessage` 를 직접 준 손코드 요청은 그 메시지를 쓴다.

**목록 (`<List>`)**: `search` (검색어 `q` 로 찾을 문자열 필드 — 대소문자 무시 부분 일치), `sort` (정렬), `filter` (거르기), `options` (드롭다운 목록).

- **`sort`**: `sort="is_done,due_date nulls last,priority desc"` — 필드마다 `desc` 와 `nulls first` · `nulls last` 를 붙인다. 엔진마다 NULL 의 기본 순서가 다르므로 (SQL Server · MySQL 은 맨 앞, PostgreSQL 은 맨 뒤) nullable 열은 적어 두는 것이 좋다 — SQL Server `CASE WHEN … IS NULL`, PostgreSQL `NULLS LAST`, MySQL `(열 IS NULL)`, EF `OrderBy(x => x.열 == null)` 로 같게 만든다. null 을 허용하지 않는 필드에 쓰면 경고. 마지막에 키로 순서를 고정한다
- **`filter`**: 필드마다 `필드[:연산…]` (연산을 생략하면 `eq`). 쿼리 매개변수 · 서비스 · 저장소 `ListAsync(…)` 인자 · SP 파라미터가 모두 같은 순서로 생긴다 (MySQL 은 search 뒤 · 소유자 · offset 앞 — 위치로 부른다). 값을 주지 않은 매개변수는 거르지 않는다

  | 연산 | 쿼리 매개변수 | 조건 | 쓸 수 있는 타입 |
  |---|---|---|---|
  | `eq` | `?listId=3` | 같은 값 | 정수 · bool · enum · guid · date · 길이가 정해진 문자열 |
  | `in` | `?priority=1&priority=2` (C# 배열, TS `number[]`) | 그중 하나 (비면 거르지 않음) | 정수 · enum (EF 모드는 guid · 문자열도). `eq` · `exists` 와 함께 쓸 수 없다 — `in` 하나로 한 값도 거른다 |
  | `range` | `?dueDateFrom=&dueDateTo=` | `>=` · `<=` (양 끝 포함) | 정수 · date · datetime · datetimeoffset · decimal (시각 · decimal 은 `eq` 대신 이것) |
  | `null` | `?dueDateIsNull=true` | `IS NULL` (`false` 면 `IS NOT NULL`) | nullable 필드 |
  | `exists` | `?listId=3` (`eq` 와 같음) | 같은 값 + **부모가 없으면 404** (빈 목록 대신) | 단일 필드 `<Reference>` 의 외래 키, 부모에 Crud `Get` |

  예: `filter="list_id:exists,is_done,priority:in,due_date:range:null"` → `ListAsync(search, int? listId, bool? isDone, TodoPriority[]? priority, DateOnly? dueDateFrom, DateOnly? dueDateTo, bool? dueDateIsNull, page)`. `exists` 는 서비스가 부모 저장소의 `GetAsync` 로 먼저 확인한다 — 부모에 소유자 필드가 있으면 남의 부모도 404. SP 의 `in` 은 쉼표로 이은 숫자 문자열 (`@PriorityIn NVARCHAR(4000)` → `STRING_SPLIT` / `string_to_array(…)::smallint[]` / `FIND_IN_SET`). 계산 컬럼 · 소유자 필드 · `q` · `page` · `size` 같은 목록 매개변수와 겹치는 이름 불가 (`NEO2016`)
- **`options`**: `<List options="name" />` 면 드롭다운용 `GET {route}/options` (operationId `Get<엔티티>Options`) 가 생긴다 → `[{ listId, name }]` (`<엔티티>Option` = 키 + 표시 필드, `filter` 매개변수도 받는다). 목록과 같은 정렬 · 소유자 범위이고 한 번에 최대 500건 (`PageRequest.MaxSize`) — 넘으면 400 `neo.error.too_many_options` (검색 · 페이지가 있는 목록 API 를 쓰라는 뜻). 단일 key 엔티티만, 표시 필드는 `api` 에 `read`

### 3.3 외래 키 (`<Reference>`)

```xml
<Entity id="1" name="Note" plural="Notes">
  <Field id="1" name="note_id"   type="int32" key="true" identity="true" />
  <Field id="6" name="folder_id" type="int32" nullable="true" />
  <Field id="7" name="parent_id" type="int32" nullable="true" />
  <Reference name="FK_Note_Folder" fields="folder_id" entity="Folder" />                       <!-- onDelete 기본 restrict -->
  <Reference name="FK_Note_Parent" fields="parent_id" entity="Note" onDelete="restrict" />     <!-- 자기 참조 -->
</Entity>
```

- 위치: `<Unique>` 뒤, `<Index>` 앞. `fields` 는 참조하는 쪽 필드 (쉼표로 여럿), 대상은 `entity` 의 **키** (순서대로)
- `onDelete`: `restrict` (기본 — 참조하는 행이 있으면 지울 수 없다) · `cascade` (함께 지운다) · `setNull` (참조 필드를 NULL 로)
- **검사** (`NEO2023`): 대상은 **같은 도메인**의 엔티티 (도메인 사이는 서비스 경계 — 참조하지 않는다) · 키 개수와 타입이 같다 · 참조 필드는 계산 컬럼 · `rowversion` 이 아니다 · `setNull` 은 nullable 이고 키가 아닌 필드 · 자기 참조는 `restrict` 만 · 한 테이블로 가는 `cascade` / `setNull` 길이 둘 이상이거나 순환이면 오류 (SQL Server 1785 를 미리 막는다). 이름은 DB 객체 이름으로 중복을 검사한다
- **자동 인덱스**: 참조 필드로 **시작하는** 키 · 유니크 · 인덱스가 없으면 `IX_<테이블>_<필드…>` 를 만든다 (SQL Server 는 외래 키에 인덱스를 자동으로 만들지 않는다 — 지울 때 · 조인 때 전체 검색). EF 규칙과 같은 이름이다
- **SQL 파일**:
  - SQL Server: 외래 키마다 `<이름>.g.sql` (`ALTER TABLE … ADD CONSTRAINT … ON DELETE NO ACTION | CASCADE | SET NULL`, `restrict` = `NO ACTION`). 배포 순서는 테이블 → 외래 키 → SP (SSDT 는 알아서 정렬한다)
  - PostgreSQL / MySQL / MariaDB: 도메인마다 `schema/zz_<도메인>_foreign_keys.g.sql` — 테이블 파일 안에 두면 이름 순서로 읽는 Atlas (`file://schema`) 가 아직 없는 테이블을 참조하게 된다. `zz_` 로 모든 테이블 뒤에 읽힌다 (`ON DELETE RESTRICT | CASCADE | SET NULL`)
- **위반 → `Conflict("reference")` (409)**, 메시지 키 `neo.error.reference`:
  - SP 모드: dialect 가 바꾼다 (§9 표). SQL Server 547 은 CHECK 위반과 같은 번호라 메시지(`FOREIGN KEY` · `REFERENCE`)로 가른다 — CHECK 위반은 400 `check`. 생성 SP 의 CATCH 는 2601 · 2627 · 547 을 오류 로그 없이 다시 던진다
  - EF 모드: `EfStore.IsReferenceViolation` 이 같은 오류 + SQLite (확장 코드 787, `ON DELETE RESTRICT` 는 1811 + `FOREIGN KEY` 메시지) 를 알아본다
- **EF 모드**: 탐색 속성 없이 `b.HasOne<FolderEntity>().WithMany().HasForeignKey(x => x.FolderId).HasConstraintName("FK_Note_Folder").OnDelete(DeleteBehavior.Restrict)` — 엔티티는 Dto 와 같은 평평한 모양 그대로. 추가 · 변경은 `add-migration.ps1` 로 (§11.5)

### 3.4 사용자별 데이터 (소유자 필드 `owner`)

```xml
<Entity id="1" name="TodoList" plural="TodoLists">
  <Field id="1" name="list_id"  type="int32" key="true" identity="true" />
  <Field id="2" name="owner_id" type="string(450)" owner="true" />
  <Field id="3" name="name"     type="string(100)" />
  ...
</Entity>
<Entity id="2" name="TodoItem" plural="TodoItems">
  <Field id="1" name="item_id"  type="int32" key="true" identity="true" />
  <Field id="2" name="list_id"  type="int32" />
  <Field id="3" name="owner_id" type="string(450)" owner="true" />
  <Reference name="FK_TodoItem_list" fields="list_id" entity="TodoList" onDelete="cascade" />
  ...
</Entity>
```

필드 하나에 `owner="true"` 를 두면 그 엔티티의 데이터는 **로그인한 사람마다 따로** 다. 생성 저장소(EF · 저장 프로시저)가 **소유자 범위** `IOwnerScope` (Neo.Core — 기본은 로그인 사용자 `ICurrentUser.UserId`, 회원 ID = JWT `sub` · 쿠키의 NameIdentifier 클레임)로:

- **추가**: 소유자 필드에 로그인 사용자 ID 를 넣는다 (요청에는 없다)
- **조회 · 목록 · 유니크 조회 · 수정 · 삭제**: 그 사용자의 행만 다룬다. 남의 행은 **없는 행과 같게 404** (있는지 알려 주지 않는다)
- **부모도 소유자 필드가 있는 외래 키**: 추가 · 수정할 때 요청의 외래 키가 로그인 사용자의 부모를 가리키는지 확인한다. 남의 부모면 **외래 키 위반과 같은 409** `reference` (EF `EfStore.ReferenceViolation()`, SP 공통 코드 409). null 이면 검사하지 않는다
- 로그인하지 않았고 범위도 없는 호출은 `Unauthorized` — API 는 로그인을 요구하므로 HTTP 로는 401 이 먼저 난다
- **자동 인덱스** `IX_<테이블>_<필드>` — 모든 조회가 소유자로 거르므로. 소유자 필드로 시작하는 키 · 유니크 · 인덱스가 있으면 만들지 않는다 (예: 사용자마다 이름이 겹치지 않게 `<Unique fields="owner_id,name">`)
- 응답(Dto)에는 기본으로 넣지 않는다 (`api="none"`) — 호출한 사람 자신이므로. 필요하면 `api="read"`

**검사** (`NEO2024`): 문자열 타입 (`string(450)` 권장 — ASP.NET Identity 회원 ID 길이, `(max)` 불가) · key · identity · nullable · 계산 컬럼 · `rowversion` · 기본값 불가 · 엔티티에 하나 · `api="write"` 불가 (`NEO2010`) · `<Api>` 의 `read` / `write` 에 `public` 불가 (로그인이 필요하다) · `lookup` 유니크에 소유자 필드 불가 (조회가 이미 거른다). 소유자 필드가 있는 부모를 가리키는데 자신에게 없으면 경고 — 자식 목록이 모두에게 보이고 남의 부모에 붙일 수 있다.

**범위 바꾸기 (`IOwnerScope`)** — 손코드가 잠시 다른 범위로 생성 저장소를 쓴다 (`using` 이 끝나면 돌아간다, 겹치면 안쪽이 이긴다):

```csharp
using (owners.All()) { … }        // 관리자 화면 · 집계: 모든 사용자의 행 (거르지 않음 — 권한 검사는 부르는 쪽이 한다). 추가는 못 한다
using (owners.As(userId)) { … }   // 시드 · 백그라운드 작업 · 예약 작업: 그 사용자로 조회 · 추가
```

관리자 API 는 생성하지 않는다 — 손코드 엔드포인트에 `RequireRole("Admin")` 을 걸고 그 안에서 `All()` 로 생성 서비스를 부른다.

**가입 훅 (`INeoUserCreatedHandler`, Neo.Identity)** — 회원 가입(비밀번호 · 소셜 첫 로그인) 직후 그 회원의 범위(`As(회원 ID)`) 안에서 불린다. 사용자별 처음 데이터(기본 목록 등)를 여기서 만든다 — 앱 시작 시드는 로그인한 사람이 없어 소유자 엔티티에 넣을 수 없다. 등록: `services.AddScoped<INeoUserCreatedHandler, MyHandler>()` (여럿 가능). 예외는 기록만 하고 가입은 성공한다.

**저장 프로시저 모드**: 조회 · 목록 · 수정 · 삭제 SP 의 마지막 파라미터가 소유자 (`@OwnerId … = NULL` / `p_owner_id … DEFAULT NULL` / MySQL 은 위치 — 목록은 offset 앞), 조건은 `(@OwnerId IS NULL OR owner_id = @OwnerId)` — NULL 은 모든 사용자 범위. 추가 SP 는 소유자가 꼭 있어야 하고 (없으면 2), 남의 부모를 가리키면 409 (`RETURN 409` / `<접두어>409` · `MYSQL_ERRNO 50409`). C# 저장소가 `IOwnerScope` 의 값을 넘긴다.

**기존 테이블에 소유자 필드를 더할 때** (EF): 마이그레이션은 기존 행의 소유자를 빈 문자열로 채워 아무에게도 보이지 않게 된다. `add-migration.ps1` 이 알려 주고, `-OwnerDefault <회원 ID>` 면 그 행을 그 회원 것으로 바꾸는 `UPDATE` 를 엔진마다 넣는다.

### 3.6 액션 (`<Action>`) — CRUD 가 아닌 업무 API

클릭 반영 · 구매 · 보상 수령처럼 테이블 CRUD 로 나타나지 않는 API 는 **모양만 모델에 적고 동작은 손코드**로 쓴다.
생성기가 경로 · 입력 검증 · 인증 · 멱등 키 · 요청 제한 · OpenAPI 와 C# · TS 클라이언트를 맞춰 주므로, 손코드는 업무 한 메서드만 남는다.
엔티티 없이 액션만 있는 도메인도 된다 (예: [`samples/Clicker/model`](../samples/Clicker/model/Clicker.entity.xml) — 저장소 · 연결 · 등록 파일은 만들지 않는다).

```xml
<Action name="Purchase" api="POST purchases" idempotency="required" rateLimit="purchase" access="authenticated"
        description="물건 사기 — 골드 차감 + 물건 지급을 한 작업으로">
  <Input name="PurchaseRequest">
    <Field name="item_code" type="string(32)" notBlank="true" />
    <Field name="count"     type="int32" min="1" max="99" />
  </Input>
  <Output name="PurchaseResultDto">            <!-- many="true" 면 목록 (IReadOnlyList / 배열) -->
    <Field name="gold"  type="int64" description="남은 골드" />
    <Field name="owned" type="int64" />
  </Output>
  <Returns codes="3,409" />                    <!-- OpenAPI 문제 응답 (도메인 · 공통 오류 코드) -->
</Action>
```

| 속성 · 자식 | 뜻 |
|---|---|
| `name` | operationId · 메서드 이름 (C# `PurchaseAsync`, TS `purchase`). 엔티티 operationId 와도 겹치면 안 된다 (`NEO2011`) |
| `api` | `메서드 경로` — 경로는 도메인 접두어(`api/<도메인>`) 아래, **경로 매개변수 없음** (값은 입력에). `GET` · `DELETE` 의 입력은 쿼리 문자열, 나머지는 JSON 본문 |
| `access` | `public` · `authenticated` (기본) · `policy:이름` — 엔티티 `<Api>` 와 같다 |
| `idempotency` | `none` (기본) · `optional` · `required` → `RequireIdempotency` (Neo.Web). 키는 구현 메서드 인자로 온다 (원장 참조 ID 로 쓰기). `GET` 에는 못 쓴다 |
| `rateLimit` | `Neo:Web:RateLimit:Policies` 의 정책 이름 → `RequireRateLimiting` |
| `<Input>` · `<Output>` | `name` 이 C# 형식 · TS 인터페이스 이름 (액션마다 따로, 엔티티 Dto 와 겹치면 `NEO2001`). 필드는 `name` (snake_case → C# PascalCase · JSON camelCase) · `type` (§5, `rowversion` 제외) · `nullable` · `description` |
| 입력 검증 | `notBlank` · `minLength` (문자열) · `min` · `max` (숫자) + 문자열 길이 · enum → DataAnnotations. 엔드포인트가 구현을 부르기 전에 검사해 400 + 필드 오류. 출력에는 쓸 수 없다 (`NEO2026`) |

생성 파일:

| 출력 | 파일 |
|---|---|
| `contracts` | 입력 클래스 (`[Required]` · `[StringLength]` · `[Range]` …, 폼 · 쿼리 바인딩을 위해 `get; set;`) · 출력 레코드 · `<도메인>ActionRoutes` (경로 상수) |
| `application` (서비스) · `core` (패키지) | `I<도메인>Actions` — `Task<Result<출력>> PurchaseAsync(PurchaseRequest request, string idempotencyKey, CancellationToken)` (출력이 없으면 `Task<Result>` → 204) |
| `web` | `<도메인>ActionApi.Map<도메인>Actions()` — 검증 → 구현 → `NeoResults.From` (Result → ProblemDetails), `WithName` · 인증 · 멱등 키 · 요청 제한 · `Produces` |
| `client` | `<도메인>ActionsClient` (`neo.<도메인>Actions().PurchaseAsync(req, key)`) — 입력 · 출력을 `<도메인>ClientJsonContext` 에 넣어 리플렉션 없이 (IL2CPP · AOT) |
| `tsClient` | `<도메인>Actions` · `<도메인>ActionRoutes` 상수 · 입력 · 출력 인터페이스, `create<도메인>Api(neo).actions` |

손코드는 인터페이스를 구현해 등록하고, 엔드포인트를 올린다:

```csharp
public sealed class ClickerActions(ICurrentUser user, ILedgerService ledger) : IClickerActions
{
    public async Task<Result<PurchaseResultDto>> PurchaseAsync(PurchaseRequest request, string idempotencyKey, CancellationToken ct)
    {
        var item = ClickerShop.Items.FirstOrDefault(i => i.Code == request.ItemCode);
        if (item is null) return Error.NotFound("clicker.item", "…");                       // 404
        var result = await ledger.ApplyAsync(new LedgerOperation(user.UserId!, "clicker.purchase", idempotencyKey, […]), ct);
        if (result.IsFailure) return result.Error;                                          // 잔액 부족 409
        return Result.Success(new PurchaseResultDto(…));
    }
}

builder.Services.AddScoped<IClickerActions, ClickerActions>();
app.MapClickerActions();
```

- 서비스 템플릿 (`-Model`, 예시 포함): `CountNotes` (`GET notes/count`, 공개, 쿼리 입력) 와 구현 `Application/StarterActions.cs` · 테스트가 들어 있다
- 입력 · 출력 형식은 액션마다 새로 만든다 — 엔티티 Dto 를 그대로 돌려주고 싶으면 손코드 엔드포인트를 쓴다 (다음 단계 후보: `<Output entity="…">`)

---

## 4. 이름 규칙

논리 이름 하나에서 대상별 이름을 만든다. 기존 코드의 규칙을 그대로 따른다.

| 대상 | 규칙 | 예 |
|---|---|---|
| SQL Server 테이블 | Pascal | `ConfigServer` |
| SQL Server 컬럼 | snake (논리 이름 그대로) | `host_name` |
| SQL Server SP 파라미터 | `@` + Pascal | `@HostName` |
| SQL Server 제약 | `PK_<테이블>`, `UX_<테이블>_<컬럼…>`, `DF_<테이블>_<컬럼>` | `DF_ConfigServer_registered_time` |
| CRUD SP (SQL Server) | `usp<도메인><작업><명사>` — 명사 = 엔티티 이름에서 도메인 접두어를 뺀 것 | `uspConfigGetServer`, `uspConfigListServers` |
| PostgreSQL / MySQL | 전부 snake, 파라미터는 `p_` | `config_server`, `usp_config_get_server`, `p_host_name` |
| C# 속성 | Pascal | `HostName` |
| operationId | `<작업><엔티티>` (List 는 복수형) | `GetConfigServers`, `CreateConfigServer` |

- CRUD SP 이름은 기존 수동 SP(`uspConfigGetValue`, `uspConfigRegisterServer`)의 `usp + 도메인 + 동사 + 명사` 순서에 맞춘 것이다
- 복수형은 추측하지 않고 `plural` 로 적는다
- 생성기는 operationId 가 서비스 안에서 겹치지 않는지 검사한다

---

## 5. 타입

| 논리 타입 | SQL Server | PostgreSQL | MySQL / MariaDB | C# |
|---|---|---|---|---|
| `bool` | BIT | BOOLEAN | TINYINT(1) | bool |
| `uint8` | TINYINT | SMALLINT + CHECK (0~255) | TINYINT UNSIGNED | byte |
| `int16` / `int32` / `int64` | SMALLINT / INT / BIGINT | 같은 이름 | 같은 이름 | short / int / long |
| `decimal(p,s)` | DECIMAL(p,s) | NUMERIC(p,s) | DECIMAL(p,s) | decimal |
| `string(n)` | NVARCHAR(n) | VARCHAR(n) | VARCHAR(n) (utf8mb4) | string |
| `string(max)` | NVARCHAR(MAX) | TEXT | LONGTEXT | string |
| `datetime(p)` | DATETIME2(p) | TIMESTAMPTZ(p) | DATETIME(p) | DateTime |
| `sysname` | SYSNAME | VARCHAR(128) | VARCHAR(288) (`USER()` = 계정@호스트) | string |
| `guid` | UNIQUEIDENTIFIER | UUID | CHAR(36) | Guid |
| `binary(n)` | VARBINARY(n) | BYTEA | VARBINARY(n) | byte[] |
| `json` | NVARCHAR(MAX) + ISJSON 검사 | JSONB | JSON | string |
| `enum:<이름>` | 기반 타입 + CHECK | 기반 타입 + CHECK | 기반 타입 + CHECK | C# enum |
| `rowversion` | ROWVERSION (읽을 때 `CAST(… AS BIGINT)`) | BIGINT DEFAULT 1 (수정마다 + 1) | BIGINT DEFAULT 1 (수정마다 + 1) | long |
| (nullable) | NULL | NULL | NULL | `T?` |

- `default="now"` 같은 논리 값은 엔진별로 바뀐다 (`SYSUTCDATETIME()` / `now()` / `(UTC_TIMESTAMP(p))`, `date` 는 `CAST(SYSUTCDATETIME() AS DATE)` / `(now() AT TIME ZONE 'utc')::date` / `(UTC_DATE())`). `current_user` · `client_host` 는 PostgreSQL `session_user` · `host(inet_client_addr())`, MySQL 은 테이블 기본값 없이 생성 프로시저가 `USER()` 로 채운다
- 엔진만의 타입은 필드의 `<DbType engine="…">` 로 덮어쓴다 (예: MySQL · MariaDB 의 경로 열 `VARCHAR(500)` — InnoDB 인덱스 키 3072 바이트 제한)
- **시각은 UTC 로 저장한다** (docs/ARCHITECTURE.md 의 "DB 에는 UTC 저장" 과 같다):
  - `now` · `utcnow` 는 같은 UTC 시계 — 세션 · 서버 시간대와 상관없다 (MySQL `CURRENT_TIMESTAMP` 는 세션 지역 시각이라 쓰지 않는다)
  - 생성 C# 은 `datetime` 을 `DateTimeKind.Utc` 로 읽는다 — SqlClient · MySqlConnector 는 Unspecified 로 읽으므로 `DateTime.SpecifyKind`, PostgreSQL `timestamptz` 는 Npgsql 이 이미 Utc
  - 손으로 쓴 프로시저도 UTC (`SYSUTCDATETIME()` / `now()` / `UTC_TIMESTAMP(p)`), C# 에서 넘기는 `DateTime` 도 UTC 여야 한다
  - 이름에 `…Utc` 접미사는 붙이지 않는다 (모든 시각이 UTC 다)
  - 이미 쌓인 지역 시각 데이터는 바꾸지 않는다 — 운영 DB 가 있으면 시간대만큼 옮기는 데이터 마이그레이션을 따로 쓴다
- 엔진별 대응은 `database/CommonDB.PostgreSQL/README.md` 의 객체 대응표를 기준으로 하고, 생성기 설정 파일 한 곳에 둔다
- Enum 은 JSON 에서 **숫자**로 주고받는다 (플래그 값의 비트 연산 때문)
---

## 6. 생성 대상

### 6.1 DB

| 산출물 | 위치 |
|---|---|
| 테이블 · 제약 · 인덱스 · `MS_Description` | `database/CommonDB.SQLServer/<도메인>/Generated/*.g.sql` |
| CRUD SP | 같은 폴더 |
| PostgreSQL / MySQL / MariaDB 테이블 · 제약 · 인덱스 · COMMENT | 각 프로젝트의 `schema/<테이블>.g.sql` (Atlas 비교 기준) |
| PostgreSQL / MySQL / MariaDB CRUD | 각 프로젝트의 `programmable/<함수>.g.sql` (DbUp 2단계 — 손으로 쓴 `010_…` 스크립트 뒤에 실행) |

- **SQL Server 배포·diff 는 SSDT(dacpac) 가 맡는다.** 생성기는 `CREATE` 문만 쓴다
- **다른 엔진의 마이그레이션은 지금처럼** 사람이 만들고 검토한다: `database/scripts/verify.ps1 -Engine <엔진> -NewMigration <이름>` (= `atlas migrate diff`, 비교용 빈 DB 는 스크립트가 만들고 지운다). `-SchemaCheck` 는 migrations/ 를 적용한 결과가 생성 schema/ 와 같은지 확인한다 (다르면 실패)
- 생성 함수 · 프로시저의 규칙: 결과는 행 (PostgreSQL `RETURNS SETOF <테이블>` / MySQL `SELECT`), 단건 조회 · 수정은 없으면 0행, 목록은 `total_count` 열 (OUTPUT `@TotalCount` 대신), 삭제 대상 없음 · 잘못된 인자는 SQLSTATE `<접두어>003` / `002`. PostgreSQL 파라미터는 `DEFAULT` 가 있어 보내지 않은 인자는 기본값, MySQL 은 기본값이 없어 모든 입력을 순서대로 받고 NULL 이면 `COALESCE` 로 기본값
- PostgreSQL · MySQL 생성 파일은 BOM 없는 UTF-8 이다 (Atlas 가 BOM 을 읽지 못한다). SQL Server · C# 는 BOM 을 붙인다
- 생성 SP 는 기존 템플릿을 따른다: 에러 코드 블록, `SET NOCOUNT, XACT_ABORT ON`, TRY/CATCH → `uspLogErrorHandle`, `RETURN` 코드, IDENTITY 는 OUTPUT
- 단, **유니크 키 위반(2601 · 2627)은 오류 로그에 남기지 않고 `THROW` 로 다시 던진다** — 예상된 업무 오류라서 dialect 가 `Conflict` 로 바꾼다 (§9). 외래 키가 걸린 엔티티는 외래 키 위반(547)도 같다 (§3.3)
- 기본값은 테이블 안에 `CONSTRAINT DF_… DEFAULT` 로 쓴다 (손코드의 `ALTER TABLE … ADD CONSTRAINT` 와 dacpac 상 같은 객체). enum 필드는 `CK_<테이블>_<컬럼> IN (…)` 검사 제약이 자동으로 붙는다 (같은 이름의 `Check` 가 있으면 생략)

CRUD 작업:

| 작업 | 내용 |
|---|---|
| `Get` | PK 로 단건 (없으면 `RETURN 3`) |
| `Get<Unique>` | `lookup="true"` 인 유니크 키로 단건 (예: `uspConfigGetServerByHostNameServerType`) |
| `List` | `OFFSET/FETCH` + 전체 건수, `search` · `sort` 지정 가능 |
| `Insert` | IDENTITY 값을 OUTPUT 으로 |
| `Update` | PK 로 갱신, 대상 없으면 `RETURN 3` (`rowversion` 필드가 있으면 버전이 다를 때 `RETURN 412`, §6.6) |
| `Delete` | PK 로 삭제, 대상 없으면 `RETURN 3` (버전이 다르면 412) |
| (선택) `Upsert`, TVP 일괄 처리 | XML 로 켠다 |

### 6.2 C# (`Neo.Config` 3개 프로젝트)

| 프로젝트 | 생성 | 손코드 | 참조 |
|---|---|---|---|
| `Neo.Config.Contracts` | `ConfigServerDto` (record), `SaveConfigServerRequest` (class + set), `ConfigRoutes`, enum, 손으로 쓴 SP 의 결과 레코드(`ConfigEntry` 등) · 요청(`SetConfigValueRequest` 등) | — | 없음 (Blazor / MAUI 도 참조) |
| `Neo.Config` | `ConfigProcedures` (ProcedureCall 기술자 · 오류 코드), `ConfigDataSource`, `IConfigServerRepository` + 구현, `IConfigServerService` + `ConfigServerService` (internal partial, 훅), `IConfigStoredProcedures` + 구현 (손으로 쓴 SP, §6.3), DI 등록 | 훅 구현(비즈니스 검증 · 이벤트), `IConfiguration` 공급자 (§6.4), `AddNeoConfig(connectionName)`, 도메인 오류 문구 (`Localization/`) | Neo.Data |
| `Neo.Config.Web` | `MapConfigServerApi()`, `MapConfigProcedureApi()` | 커스텀 엔드포인트, `MapNeoConfigApi()`, `AddNeoConfigPolicies()` | Neo.Web |
| `Neo.Config.Client` (선택 출력 `client`, §11.6) | `ConfigServerApiClient`, `ConfigClientJsonContext`, `neo.ConfigServers()` | — | Neo.Client, Neo.Config.Contracts |

- Contracts 는 `netstandard2.1;net10.0` 이다 — Unity · Godot 클라이언트(`Neo.Config.Client`)가 같은 Dto 를 쓴다. 생성 경로는 `FormattableString.Invariant` 로 만든다 (netstandard2.1 에 `string.Create(IFormatProvider, …)` 가 없다)
- Dto 는 `api` 에 `read` 가 있는 필드, Request 는 `write` 가 있는 필드로 만든다
- Repository 는 결과 행을 **열 이름으로 직접 읽는 매퍼**(`r.GetFieldValue<T>(r.GetOrdinal("host_name"))`)를 생성한다 — 리플렉션 · 전역 Dapper 설정 없이 snake_case 열 ↔ PascalCase 속성을 잇는다
- Repository 메서드는 `DbTransaction?` 을 받는다 (트랜잭션 안에서 호출), Service 는 받지 않는다
- `NOT NULL` · 길이 제약은 Request 의 `[Required]` · `[MaxLength(n)]` 이 되고, 기존 `RequiredPropertiesSchemaFilter` 를 거쳐 OpenAPI 의 `required` · `maxLength` 로 이어진다
- Web 을 따로 두는 이유: 설정을 읽는 서버 프로세스(워커 등)가 ASP.NET 공유 런타임 · Swashbuckle · JwtBearer 없이 `Neo.Config` 만 참조할 수 있어야 한다 (`dotnet/runtime` 이미지로 배포 가능)

### 6.3 손으로 쓴 SP 연결

- XML 에는 **연결 정보만** 적는다 (`<Proc ref="…">`)
- 시그니처(파라미터 · 타입 · OUTPUT · 기본값 유무)는 `Microsoft.SqlServer.TransactSql.ScriptDom` 으로 `.sql` 을 파싱해 얻는다 → SP 를 고쳐도 XML 과 어긋나지 않는다. 찾는 곳: `neo-codegen.json` 의 `sqlserverSource`, 없으면 `sqlserverProject` 가 있는 폴더 (`bin` · `obj` · `*.g.sql` 제외)
- 대조 (`NEO2018`, 오류면 생성하지 않는다):
  - Bind 한 파라미터가 SP 에 없음 · 대소문자 다름 · OUTPUT 임
  - 기본값 없는 입력 파라미터에 Bind 가 없음 (api 가 있을 때 — 엔드포인트에서 부를 수 없다)
  - `Result` 의 열이 결과를 돌려주는 SELECT 의 열 이름에 없음 (SELECT 를 찾지 못하면 경고)
  - `exclude` 가 기본값 있는 입력 파라미터가 아님
  - 경고: SP 가 돌려주는 코드(`@ERROR_*` 선언값 · `RETURN n`, 3 이상)가 `Returns` 에 없음 / 그 반대, 결과 행이 있는데 `Result` 가 없음
- 결과: `<Result many? name?>` + `<Column>` → 결과 행 레코드 (`entity="…"` 면 그 엔티티 Dto · 매퍼), `Result` 가 없으면 OUTPUT 파라미터 레코드 (`<이름>Result`), 둘 다 없으면 204
- C# (`I<도메인>StoredProcedures`): **모든 입력 파라미터**를 받는다 — 기본값 없는 것은 필수 인자, 있는 것은 `null` 기본 인자이고 `null` 이면 보내지 않아 SP 기본값이 쓰인다. 워커처럼 HTTP 없이 부르는 쪽이 Bind 하지 않은 인자도 넘길 수 있다. `exclude` 한 파라미터(예: 다른 결과를 돌려주는 `@Debug`)는 넘기지 않는다
- 엔드포인트 (`Map<도메인>ProcedureApi`): Bind 한 파라미터만 받는다 (`route` · `query` 는 인자, `body` 는 `<이름>Request` 클래스로 묶어 DataAnnotations 검사). 권한은 `access`, `Returns` 는 `ProducesProblem` 이 된다
- 손으로 쓴 SP 의 `RAISERROR(…, 16, 1); RETURN n;` 은 SqlClient 가 예외로 올리지만 결과 코드 · OUTPUT 은 채워져 있다 → dialect 의 `Raised` 가 사용자 메시지만 담긴 예외를 알아보고 코드를 읽어 (PostgreSQL · MySQL 은 SQLSTATE `CF00n`) 실행기가 2 → 400(SP 메시지가 detail) · 3 → 404 · 4~ → 도메인 오류로 바꾼다. 코드가 0 이거나 없으면 그대로 던진다
- 다른 엔진의 이름은 ref 의 snake_case (`uspConfigGetValue` → `usp_config_get_value`), 파라미터는 `p_` + snake (`p_config_path`). 엔진마다 다른 부분은 `<Engine>` 으로 덮어쓴다:
  - `name` — 그 엔진의 실제 이름이 규칙과 다를 때 → 기술자의 `NameOverrides`
  - `result="row"` (+ `map="열=SQL Server 파라미터,…"`) — SQL Server 는 `OUTPUT` + `RETURN 3` 인데 그 엔진은 결과 행 하나를 돌려줄 때 (`uspConfigGetValue` ↔ PostgreSQL · MySQL `usp_config_get_value` 의 `channel, value_type, value, source`) → 기술자의 `RowOutputs`: OUTPUT 값을 행의 열에서 읽고, **행이 없으면 404** (`RETURN 3` 에 해당)
  - 손으로 쓴 다른 엔진 스크립트 안의 차이 (PostgreSQL 함수 `ufn_config_server` ↔ MySQL `ufn_config_server_id`, 함수 ↔ 프로시저) 는 그 엔진 스크립트끼리만 부르므로 XML 에 적지 않는다
- 생성기는 SQL Server 에는 있고 다른 엔진의 `programmable/` 에는 없는 SP 를 경고한다 (`NEO2019` — `FUNCTION` / `PROCEDURE <이름>(` 을 찾는다)

### 6.4 `IConfiguration` 공급자 (손코드, `Neo.Config/Configuration`)

워커 · 웹 앱이 CommonDB 설정을 일반 설정(`IConfiguration` · `IOptions<T>` · `IOptionsMonitor<T>`)으로 읽는다. 생성 코드 `IConfigStoredProcedures.GetConfigListAsync` (`uspConfigGetList`, 재귀 · 값 노드만) 위의 손코드라 엔진과 상관없다.

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddNeoConfig(o =>
{
    o.ServerType = 1;                                   // 필수
    o.Database = s => s.AddNeoSqlServerConnection(builder.Configuration.GetConnectionString("CommonDB")!, "CommonDB");
    o.ConnectionName = "CommonDB";
    o.Path = "/worker";                                 // 기본 "/" (전부)
    o.ReloadInterval = TimeSpan.FromMinutes(1);         // 기본 null (시작할 때 한 번)
});
builder.Services.Configure<WorkerSettings>(builder.Configuration.GetSection("worker"));
```

- 키: 경로 그대로 — `/worker/batch` → `worker:batch` (`Path` 를 줘도 앞부분을 떼지 않는다). `list` (JSON 배열) → `worker:targets:0` · `…:1`, 배열 안의 객체 → `…:0:x`. `null` → null. 객체 노드는 키가 아니다
- 값: `HostName` (기본 `Environment.MachineName`) 의 지역 값이 있으면 지역, 없으면 전역 (`null` 이면 전역만). 비밀(secret) 값도 실제 값으로 읽는다 (`revealSecrets: true`, §6.5)
- 채널: `Channel` 이 null 이면 모든 채널 — 같은 경로가 두 채널에 있으면 어느 값인지 정할 수 없어 실패한다
- 경로가 없으면 (아직 등록한 설정 없음, `RETURN 3`) 빈 설정. 그 밖의 오류는 시작 실패 — `Optional = true` 면 빈 설정으로 계속
- 다시 읽기: `ReloadInterval` 마다, 값이 **바뀌었을 때만** 변경 알림. 실패하면 이전 값을 두고 `OnReloadError` 로 알린다. `ReloadNowAsync()` 로 바로 다시 읽을 수 있다
- 앱 DI 보다 먼저 읽어야 하므로 공급자가 `Database` 로 작은 서비스 공급자를 따로 만든다 (설정 루트를 dispose 하면 함께 정리). 나중에 더한 공급자가 이기므로 파일 · 환경 변수보다 DB 를 우선하려면 마지막에 부른다

### 6.5 비밀 값 (`secret`, 손으로 쓴 SP)

설정 값 타입 `ConfigValueType.Secret = 6` (`type_desc` `'secret'`). 값은 아무 문자열이고, **API 로는 나가지 않는다**.

| 동작 | 규칙 |
|---|---|
| 표시 · 해제 | `SetValue` 의 `Secret` (API 본문 `secret`): `true` 비밀로 표시, `false` 해제 (값 모양으로 타입), 없음 = 지금 상태 유지. 전역에서 표시 · 해제하면 남아 있는 지역 값(`resetLocal: false`)도 따른다 (해제하면 `string`) |
| 문서 다시 등록 | `ImportJson` 은 지금 비밀인 경로(그 서버 또는 전역)의 값을 다시 비밀로 둔다 — JSON 에는 표시할 방법이 없다 |
| 조회 | `GetValue` · `GetList` 는 `RevealSecrets` (기본 0) 가 아니면 값을 `NULL` 로 (객체 JSON 안에서는 `null`). `RevealSecrets` 는 Bind 하지 않아 **엔드포인트로는 넘길 수 없다** — C# (`revealSecrets: true`) · `IConfiguration` 공급자만 실제 값을 읽는다 |
| 변경 결과 · 로그 | `SetValue` 결과의 `old_value` / `new_value` 는 비밀이면 `NULL`. `LogConfigRequest.value` 에도 남기지 않는다 (비밀이 든 문서를 등록하면 문서 원문 대신 `NULL`) |

- 가리는 곳은 **응답**이다. DB 에는 평문으로 저장되므로 DB 접근 권한 · 백업은 따로 지켜야 한다 (저장 암호화는 범위 밖)
- 이 규칙 전에 남은 `LogConfigRequest` 행에는 원문이 있을 수 있다
- 가린 값을 그대로 되돌려 쓰는 사고를 막으려고 가림 문자(`******`) 대신 `NULL` 을 쓴다 — `SetValue` 는 `NULL` 값을 받지 않는다

### 6.6 동시성 (`rowversion` → ETag / If-Match → 412)

엔티티에 `type="rowversion"` 필드를 하나 두면 켜진다 (ConfigServer: `<Field id="6" name="row_version" type="rowversion" />`). 없는 엔티티의 출력은 그대로다.

| 층 | 규칙 |
|---|---|
| 필드 | 엔티티에 하나만. key · identity · nullable · 계산 컬럼 · 기본값 · `<DbType>` 을 줄 수 없고 `api` 는 `read` (적지 않으면 read). 요청 DTO · Insert 에는 없다 |
| 컬럼 | SQL Server `ROWVERSION` (DB 가 바꾼다 — 손으로 쓴 SP 의 UPDATE 도 자동) / 그 밖 `BIGINT NOT NULL DEFAULT 1`, 생성 Update 가 `+ 1`. **손으로 쓴 SP 가 행을 바꾸면 직접 올린다** (예: `usp_config_register_server` 는 `server_no` 가 바뀔 때만) |
| SP | Update · Delete 의 마지막 파라미터 `@RowVersion BIGINT = NULL` / `p_row_version bigint DEFAULT NULL` / `IN p_row_version BIGINT`. NULL 이면 검사하지 않는다. 바뀐 행이 없을 때 행이 있으면 **412** (`RETURN 412` / SQLSTATE `<접두어>412`, `MYSQL_ERRNO 50412`), 없으면 지금처럼 3 · 0행 |
| C# | Dto 에 `long RowVersion`. Repository · Service 의 `UpdateAsync(key, request, long? rowVersion = null, …)` · `DeleteAsync(key, long? rowVersion = null, …)`. 불일치는 `Error.VersionMismatch()` (`ErrorType.PreconditionFailed`, 코드 `version_mismatch`) |
| HTTP | GET (PK · 유니크 조회) · POST 응답에 `ETag: "<rowVersion>"`. PUT · DELETE 는 `If-Match` 헤더: 맞으면 처리, 다르면 **412** ProblemDetails, 형식이 틀리면 400, `W/"n"` 도 받는다 |
| 클라이언트 | orval 은 `headers: true` 로 헤더 인자를 만든다 (모든 SDK · 템플릿 `orval.config.ts` 에 켜져 있다): `updateConfigServer(id, body, { "If-Match": ifMatch(dto.rowVersion) })` — `ifMatch` · `isVersionMismatch` (412) 는 `@neo/client`. 훅은 `mutate({ id, data, headers })`. 응답 본문의 `rowVersion` 이 곧 ETag 다 |

- **`If-Match` 는 기본으로 선택이다.** 없거나 `*` 면 검사하지 않아 기존 클라이언트는 그대로 동작한다 (마지막에 쓴 쪽이 이긴다). `<Api ifMatch="required">` 면 PUT · DELETE 에 버전이 없을 때 **428** `if_match_required` (`NeoResults.PreconditionRequired`) — 덮어쓰기를 막아야 하는 엔티티에. `rowversion` 필드가 필요하다
- 화면: `useServerErrors({ onVersionMismatch: () => item.refetch() })` (@neo/react) 면 412 에서 다시 받고 `neo.ui.version_reloaded` 문구를 보인다 — 화면마다 412 를 가로채던 코드를 대신한다
- 버전 값은 불투명하다: SQL Server 는 DB 전체 카운터라 1 씩 늘지 않는다. 같음 · 다름만 비교한다
- 목록 (`List`) 응답에는 ETag 를 붙이지 않는다 — 각 항목의 `rowVersion` 을 쓴다
- 412 는 공통 코드라 도메인 `<Error>` 에 쓸 수 없다 (§8)

---

## 7. 엔드포인트

### 7.1 모양

| 작업 | HTTP | operationId → orval 훅 |
|---|---|---|
| List | `GET /api/config/servers?q=&page=&size=` (+ `<List filter>` 매개변수) → `PagedResult<ConfigServerDto>` | `GetConfigServers` → `useGetConfigServers` |
| Options | `GET /options` (`<List options>`, §3.2) → `ConfigServerOption[]` | `GetConfigServerOptions` |
| Get | `GET /{id}` | `GetConfigServer` |
| Get by unique | `GET /by-host-name-server-type/{hostName}/{serverType}` | `GetConfigServerByHostNameServerType` |
| Create | `POST` → 201 + Location | `CreateConfigServer` |
| Update | `PUT /{id}` | `UpdateConfigServer` |
| Delete | `DELETE /{id}` → 204 | `DeleteConfigServer` |

- 라우트 제약(`{id:int}` 등)은 키 타입에서 정한다. **복합 PK** 는 키 순서대로 `/{itemId:int}/{tag}` (서비스 · 저장소 · 훅도 키 인자 여럿). 키 타입은 int16 · int32 · int64 · guid · string
- `<Api mode="none | readonly | crud">` 로 엔티티별 생성 수준을 고른다
- `ops` 에서 작업을 빼면 그 작업만 손으로 쓸 수 있다

### 7.2 확장 지점 (생성 코드는 수정 금지)

```csharp
// ConfigServerApi.g.cs (생성) — 그룹을 돌려준다
public static RouteGroupBuilder MapConfigServerApi(this IEndpointRouteBuilder app) { … return group; }

// 손코드 — 같은 그룹에 추가
var group = app.MapConfigServerApi();
group.MapPost("{id:int}/ping", …).WithName("PingConfigServer");
```

```csharp
// ConfigServerService.g.cs (생성) 가 부르는 훅. 구현하지 않으면 컴파일러가 지운다
partial void OnValidate(SaveConfigServerRequest request, ValidationErrors errors);  // DataAnnotations 검사 뒤 → 오류가 있으면 400
partial void OnCreated(ConfigServerDto created);                                   // 이벤트 · 감사
partial void OnUpdated(ConfigServerDto updated);
partial void OnDeleting(int configServerId, ref Error? veto);                      // 삭제 거부
partial void OnDeleted(int configServerId);
```

### 7.3 보안 기본값

설정 값에는 비밀(연결 문자열 · 키)이 있을 수 있으므로 **조회도 기본으로 인증을 요구한다** (Heroes 의 "조회 공개" 와 반대).

```csharp
builder.Services.AddNeoSqlServerConnection(cs, "CommonDB");   // 엔진 = 이 연결의 공급자
builder.Services.AddNeoConfig("CommonDB");
builder.Services.AddNeoConfigPolicies();                      // NeoConfig.Read · NeoConfig.Write = 로그인 필요 (기본 정의)
builder.Services.AddAuthorizationBuilder()                    // 더 엄격하게: 같은 이름으로 다시 정의 (나중 정의가 이긴다)
    .AddPolicy("NeoConfig.Write", p => p.RequireRole("admin"));

app.MapNeoConfigApi();                                        // api/config/servers …
```

- 정책 **이름**은 XML 의 `read="policy:NeoConfig.Read"` 그대로 쓰고, 정책의 **내용**은 소비자가 정한다 (이름을 바꾸는 옵션은 두지 않는다 — ASP.NET 의 정책 모델 그대로)
- 경로 접두어(`api/config`)는 `ConfigRoutes` 상수로 고정한다 — 클라이언트(Blazor · MAUI)가 같은 상수를 쓰므로 서버만 바꾸면 어긋난다

---

## 8. 에러: 코드 하나로 4개 엔진과 HTTP 를 통일

기존 SP 는 이미 같은 번호를 쓴다: SQL Server `RETURN 2` ↔ PostgreSQL `ERRCODE = 'CF002'` ↔ MySQL `SIGNAL SQLSTATE 'CF002'` (`MYSQL_ERRNO 50002`). 이를 규칙으로 정한다.

| 코드 | 뜻 | `Error` | HTTP |
|---|---|---|---|
| 0 | 성공 | — | 200 / 201 / 204 |
| 1 | 예외 | (그대로 던짐) | 500 |
| 2 | 잘못된 인자 | `Validation` | 400 |
| 3 | 데이터 없음 | `NotFound` | 404 |
| 409 | 참조 위반 — 남의 부모 (소유자 필드, §3.4) | `Conflict` (`reference`) | 409 |
| 412 | 행 버전 불일치 (`rowversion`, §6.6) | `PreconditionFailed` | 412 |
| 4~999 (409 · 412 제외) | 도메인 정의 (`<Error code kind key>`) | XML 에 적은 종류 | 종류에 따름 |

`<Error>` 한 줄에서 생성기가 만드는 것:

- SQL Server `RETURN n` / PostgreSQL `ERRCODE = '<접두어>nnn'` / MySQL `SQLSTATE '<접두어>nnn'`, `MYSQL_ERRNO 50000 + n` (nnn = 세 자리, 예: 003 · 412)
- Repository 의 `Result.Failure(Error.<종류>(key, …))`
- 엔드포인트의 `.ProducesProblem(<상태>)` → OpenAPI 에 그대로 실린다
- 메시지 키의 기본 ko / en 리소스 항목

---

## 9. Dialect 추상화

생성 코드는 엔진을 모른다. 엔진 차이는 `Neo.Data.<엔진>` 의 dialect 가 흡수한다.

```csharp
// Neo.Data (Neo.Data.Procedures)
public sealed record ProcedureCall(
    string Domain,                         // "Config"
    string Name,                           // "GetServer" → 엔진별 실제 이름은 dialect 가 만든다
    string Schema,                         // "dbo"
    IReadOnlyList<ProcParam> Parameters,   // 논리 이름(snake_case) · DbType · 방향 · 크기
    ErrorDomain Errors,                    // 접두어 "CF", 코드 4~ → (ErrorType, 메시지 키)
    string? Subject = null)                // "찾을 수 없음" 메시지의 대상 (ConfigServer)
{
    public IReadOnlyDictionary<DbProvider, string>? NameOverrides { get; init; }   // 손으로 쓴 SP 의 엔진별 이름 (<Engine name>)
    public IReadOnlyDictionary<DbProvider, IReadOnlyDictionary<string, string>>? RowOutputs { get; init; }   // <Engine result="row">: OUTPUT → 열, 0행 = NotFound
    public string SnakeName(DbProvider provider);                                   // PostgreSQL · MySQL 이름: usp_config_get_server
}

public interface IProcedureExecutor        // 생성 Repository 가 부른다
{
    Task<Result> ExecuteAsync(ProcedureCall call, ProcArgs args, ProcOptions? options = null, CancellationToken ct = default);
    Task<Result<T>> QuerySingleAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, …);   // 0행 → NotFound
    Task<Result<IReadOnlyList<T>>> QueryAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, …);
}

public interface IProcedureDialect         // Neo.Data.<엔진> 이 연결 등록 때 함께 등록
{
    DbProvider Provider { get; }
    bool OutputsInRow { get; }                                             // OUTPUT 을 첫 결과 행의 같은 이름 열에서 읽는다 (PostgreSQL · MySQL)
    void Prepare(DbCommand command, ProcedureCall call, ProcArgs args);    // 이름 · 파라미터 (인자가 없는 입력은 기본값을 쓰게 한다)
    int Complete(DbCommand command, ProcedureCall call, ProcArgs args);    // 결과 코드 + OUTPUT 값 → args (코드가 없는 엔진은 0)
    Error? Translate(DbException exception, ProcedureCall call);           // 유니크 위반 → Conflict
    RaisedCode? Raised(DbException exception, DbCommand command, ProcedureCall call, ProcArgs args);
                                                                           // 프로시저가 알린 코드 + 메시지: RAISERROR 뒤 RETURN n / SQLSTATE CF00n (§6.3)
    string Describe(DbCommand command);                                    // Debug 로그 (값은 넣지 않는다)
}
```

- 처음 안의 `ISqlExecutor.CallAsync` 대신 **별도 `IProcedureExecutor`** 로 두었다 — 기존 `ISqlExecutor` 구현을 깨지 않고, 결과 코드 · OUTPUT · 매퍼를 한곳에서 다룬다. Dapper 대신 ADO.NET `DbCommand` 를 직접 쓴다 (OUTPUT · RETURN 값을 결과 행을 다 읽은 뒤 읽어야 하고, 매퍼는 생성 코드가 준다)
- 결과 코드: 0 성공 · 2 → `Validation` (SP 가 메시지를 알렸으면 그 메시지) · 3 → `NotFound` · 4~ → `ErrorDomain` 정의 (문구는 오류 키의 지역화 문구 — Neo.Config 는 `Localization/neo-config.*.json`) · 1 과 모르는 코드 → `NeoException` (500)
- PostgreSQL · MySQL · MariaDB 는 공통 기반 `SqlStateProcedureDialect` (SQLSTATE → 코드, OUTPUT 은 결과 행) 를 쓰고, MySQL · MariaDB 는 그 위의 `CallProcedureDialect` (`CALL`) 를 쓴다 — 엔진 패키지에는 드라이버 예외(유니크 위반)만 남는다

| 담당 | SQL Server | PostgreSQL | MySQL / MariaDB |
|---|---|---|---|
| 이름 | `dbo.uspConfigGetServer` | `usp_config_get_server` | 같음 |
| 파라미터 | `@ConfigServerId` | `p_config_server_id` | 같음 |
| 호출 | `CommandType.StoredProcedure` | `SELECT * FROM fn(p_x => @p_x, …)` — 보낸 인자만 (나머지는 함수 DEFAULT) | `CALL proc(@p_a, @p_b, …)` — 모든 입력을 순서대로, 없으면 NULL |
| 출력 | OUTPUT 파라미터 | 첫 결과 행의 같은 이름 열 | 같음 |
| 도메인 에러 n | RETURN 값 (RAISERROR 예외 뒤에도 읽는다) | SQLSTATE `CF00n` (`RAISE … ERRCODE`) | SQLSTATE `CF00n` (`SIGNAL`) |
| 유니크 위반 → `Conflict` | 2627 / 2601 | 23505 | 1062 |
| 외래 키 위반 → `Conflict("reference")` (§3.3) | 547 (메시지에 `FOREIGN KEY` · `REFERENCE`) | 23503 | 1451 / 1452 (옛 1216 / 1217) |
| 단건 없음 → `NotFound` | `RETURN 3` | 0행 (`RowOutputs` 가 있으면 `ExecuteAsync` 도) | 같음 |

- PostgreSQL 의 문자열 인자는 타입을 정하지 않고(`Unknown`) 보낸다 → 함수 파라미터 타입(`text` · `varchar` · `json`)으로 해석된다 (`text` → `json` 은 암시 변환이 없다). `byte` 는 `smallint` 로

- 생성 코드는 `static readonly ProcedureCall` 기술자를 만들고 `IProcedureExecutor` 만 부른다
- 각 `Neo.Data.<엔진>` 의 기존 등록 메서드가 dialect 도 등록한다 → 소비자는 설정으로 엔진을 고른다
- `InTransactionAsync` 안에서도 부를 수 있게 `DbTransaction` 을 받는다
- 실행 시 조립되는 SQL 은 dialect 가 Debug 로그로 남긴다 (디버깅 보완)

---

## 10. 스키마 진화

### 10.1 이름 변경

XML 에서 이름만 바꾸고 다시 생성하면 SSDT 와 Atlas 는 **컬럼 삭제 + 추가** 로 본다 → 데이터 손실. 생성기가 이름 변경을 미리 기록해 막는다.

- 생성기는 직전 결과(`model.lock.json`, 커밋함)와 비교해 **id 는 같고 이름이 다르면 rename** 으로 판단한다 (필드 → 컬럼, 엔티티의 테이블 이름 → 테이블)
- `generate` 가 같은 실행에서 기록하고 잠금 파일을 갱신하므로 **한 번만** 기록된다. 되돌리는 rename 은 새 기록이다. `--check` 는 기록할 것이 남았으면 실패한다
- **SQL Server**: `.refactorlog` 에 `Rename Refactor` 항목 (테이블 먼저, 컬럼은 새 테이블 이름으로 · 계산 컬럼은 `SqlComputedColumn`). SSDT 배포가 `sp_rename` 으로 바꾸고 대상 DB 의 `__RefactorLog` 에 기록한다
  - 프로젝트에 **켜진** `<RefactorLog Include>` 가 하나면 거기에, 없으면 `neo-codegen.refactorlog` 를 만들고 등록한다 (주석 처리한 항목은 SSDT 가 읽지 않으므로 무시 — CommonDB 의 손 기록 `CommonDB.refactorlog` 는 주석 처리되어 있어 그대로 둔다)
  - SSDT 는 refactorlog 를 **하나만** 읽는다 (둘이면 한쪽 항목이 dacpac 의 `refactor.xml` 에서 빠진다 — VS 2026 로 확인). 켜진 것이 둘 이상이면 rename 때 오류, 평소에는 경고 (`NEO2020`)
  - Key 는 직전 잠금 파일 + 변경으로 정한 GUID (같은 변경을 다시 써도 중복되지 않는다)
- **PostgreSQL · MySQL · MariaDB**: `migrations/<시각>_neo_rename.sql` (`ALTER TABLE … RENAME COLUMN` / PostgreSQL `ALTER TABLE … RENAME TO` / MySQL `RENAME TABLE`) + `atlas.sum` 갱신 (`atlas migrate hash` 와 같은 결과 — 테스트가 저장소의 atlas.sum 으로 확인한다). DbUp 은 다음 배포에서 이 파일만 새로 실행한다
  - 남은 차이(이름에서 나온 제약 · 인덱스 이름 등)는 `verify.ps1 -NewMigration <이름>` 이 다음 마이그레이션으로 만든다 (데이터는 그대로)
- 손으로 쓴 SP · 함수가 옛 컬럼 이름을 쓰고 있으면 직접 고친다 (SQL Server 는 dacpac 빌드 경고 SQL71502, 다른 엔진은 호출 때 실패)
- id 가 사라지면 삭제 → 경고를 내고 명시적 확인(`--allow-drop`)을 요구한다
- API 쪽은 `apiName` 으로 JSON 이름을 유지할 수 있다 (DB rename ≠ API breaking change)

확인 (단계 7): 저장소 복사본에서 `ConfigServer.registered_time` → `created_time` 으로 바꾸고 다시 생성 → SQL Server 는 dacpac + `SqlPackage /p:BlockOnPossibleDataLoss=true`, 다른 엔진은 `verify.ps1 -SchemaCheck` 로 다시 배포 → 4개 엔진 모두 같은 행이 새 컬럼에 남고 옛 컬럼은 없음.

### 10.2 패키지 버전과 스키마 버전

`Neo.Config` 버전과 배포된 CommonDB 스키마가 어긋날 수 있다.

- 버전 = **엔진마다** 생성한 DB 스크립트(테이블 · CRUD)의 해시 (SHA-256 앞 16자리). 그 엔진 출력이 바뀔 때만 바뀐다
- DB 쪽: 생성 프로시저 `usp<도메인>SchemaVersion` / `usp_<도메인>_schema_version` 이 결과 열 `schema_version` 하나로 돌려준다 — 다른 생성 객체와 함께 배포되므로 따로 관리할 데이터가 없다
- C# 쪽: `<도메인>Schema.Version` (엔진 → 해시) + `VersionCall`. 생성한 `Add<도메인>Generated` 가 `AddNeoSchemaVersionCheck` 로 시작 검사를 등록한다
- 시작할 때 (`IHostedService`) 도메인의 연결로 버전 프로시저를 불러 비교한다. 어긋나거나 프로시저가 없으면 기본은 **경고 로그**, `services.SetNeoSchemaVersionMode(SchemaVersionMode.Fail)` 이면 시작 실패, `Off` 면 검사하지 않는다
- 통합 테스트는 `Fail` 로 돌린다 — 배포한 스크립트와 패키지가 같은 생성 결과라는 확인

---

## 11. 생성기

### 11.1 실행

```powershell
# Neo.net 저장소: 소스를 그대로 실행
dotnet run --project tools/Neo.CodeGen -- generate model/CommonDB/Config          # 생성 (+ .sqlproj · model.lock.json 갱신)
dotnet run --project tools/Neo.CodeGen -- generate model/CommonDB/Config --check  # CI: 다시 생성했을 때 차이가 있으면 실패

# dotnet new neo-solution 으로 만든 저장소: dotnet 도구 (dotnet-tools.json 의 neo.codegen)
dotnet tool restore
dotnet neo-codegen generate model/Orders
```

- 생성기는 NuGet 도구 `Neo.CodeGen` (명령 `neo-codegen`) 으로 배포한다. `pack-framework.ps1` 이 프레임워크(`Neo.*`)와 **같은 버전**으로 묶고, neo-solution 템플릿의 `dotnet-tools.json` 에 넣는다 (버전 자리 `0.0.0-neo` → `dotnet new` 가 `neoVersion` 으로). `update-neo.ps1` 이 이 파일을 새 템플릿에서 다시 가져오므로 프레임워크를 올리면 생성기도 함께 오르고, 모델이 있으면 바로 다시 생성한다
- neo-solution 의 CI 는 `model/*/neo-codegen.json` 이 있으면 `dotnet neo-codegen generate model/<서비스> --check` 로 생성 결과가 커밋과 같은지 확인한다

이후는 기존 흐름 그대로 (엔드포인트가 바뀌었을 때):

```powershell
$env:NEO_UPDATE_OPENAPI = "1"; dotnet test tests/Framework/Neo.Config.Tests --filter Openapi_contract   # clients/openapi/neo-config.json 갱신
cd clients; npm run generate -w @neo/config-api                                              # orval → clients/packages/neo-config-api
```

- 계약 문서는 서비스와 같은 Swagger 설정(`AddNeoWeb`)에 `MapNeoConfigApi` 만 올린 테스트 서버에서 받는다 — DB 없이 (가짜 저장소). `servers` 는 빼고 들여쓰기 2칸 · LF 로 정리한다
- `ConfigOpenApiContractTests` 의 두 테스트: 파일과 같은지 (`Openapi_contract_for_ts_clients_is_up_to_date`), 클라이언트가 기대는 모양 — operationId 11개, 목록 인자 `q` · `page` · `size` 와 `PagedResult`, NOT NULL → `required`, 길이 → `maxLength`, 오류 응답 (`Contract_has_the_shape_the_ts_client_relies_on`)
- 패키지 이름은 `@neo/config-api` (폴더 `clients/packages/neo-config-api`), 요청 함수는 `neoConfigFetch` (`@neo/client` 의 `neoFetch` — 주소 · 인증 · 언어는 앱의 `configureNeoClient`). `src/generated/` 는 CI 가 다시 만들어 비교한다

### 11.2 출력 설정

모델 폴더마다 `neo-codegen.json` 을 둔다. 서비스(4계층 프로젝트)와 패키지(3개 프로젝트)는 출력 경로가 다르다. C# 출력 이름은 레이아웃에 맞아야 한다 — `package` 는 `contracts` · `core` · `web`, `service` 는 `contracts` · `application` · `infrastructure` · `web` (어긋나면 `NEO1005`). 경로는 `root` 기준이고 `root` 는 이 파일이 있는 폴더 기준이다 (기본 `.`).

```json
{
  "layout": "package",
  "namespace": "Neo.Config",
  "outputs": {
    "contracts":  "src/Framework/Config/Neo.Config.Contracts/Generated",
    "core":       "src/Framework/Config/Neo.Config/Generated",
    "web":        "src/Framework/Config/Neo.Config.Web/Generated",
    "sqlserver":  "database/CommonDB.SQLServer/Config/Generated",
    "sqlserverProject": "database/CommonDB.SQLServer/CommonDB.SQLServer.sqlproj",
    // "sqlserverSource": 손으로 쓴 SP(.sql)를 찾을 폴더 — 없으면 sqlserverProject 가 있는 폴더
    "postgresql": "database/CommonDB.PostgreSQL",
    "mysql":      "database/CommonDB.MySql",
    "mariadb":    "database/CommonDB.MariaDB",
    "client":     "src/Framework/Client/Neo.Config.Client/Generated",  // 선택 — C# API 클라이언트 (§11.6)
    "tsClient":   "clients/packages/neo-config-api/src/game/generated"  // 선택 — TS API 클라이언트 (§11.7) · 액션 (§3.6) 포함
  }
}
```

`client` · `tsClient` 는 두 레이아웃 모두 쓸 수 있는 선택 출력이다 — 없으면 클라이언트를 만들지 않는다 (기존 모델은 그대로).

### 11.3 생성 파일 관리

- 생성 파일은 **커밋한다** (리뷰에서 diff 를 보기 위해). CI 는 `--check` 로 정의와 생성 결과가 같은지 확인한다
- 이름은 `*.g.sql` / `*.g.cs`, 폴더는 `Generated/`, 파일 첫 줄에 "자동 생성 — 수정 금지" 주석
- `CommonDB.SQLServer.sqlproj` 는 **구형(SSDT) 형식을 유지**한다. 파일을 `<Build Include>` 로 하나씩 등록하므로, **생성기가 `Generated/*.g.sql` 항목을 프로젝트 파일에 추가 · 삭제한다** (생성 파일만 건드리고 손으로 등록한 항목 · 서식 · 줄바꿈은 그대로 둔다). 손으로 등록한 스크립트가 생성 객체와 이름이 같으면(예: `Config\ConfigServer.sql` ↔ `ConfigServer.g.sql`) `NEO2017` 로 멈추고 아무것도 쓰지 않는다
- `Generated/` 폴더는 생성기 소유다 — 더 이상 만들지 않는 `*.g.sql` 은 지운다
- PostgreSQL · MySQL · MariaDB 는 출력 폴더의 `schema/` · `programmable/` 안 `*.g.sql` 만 생성기 소유다 — 손으로 쓴 스크립트(`010_…sql`) · `migrations/` 는 건드리지 않는다
- SDK 스타일(`Microsoft.Build.Sql`) 전환은 2026-12 에 시도했다가 되돌렸다: 빌드 결과(dacpac)는 같았지만 **Visual Studio 2026 은 SDK 스타일 SQL 프로젝트를 지원하지 않아** 솔루션 탐색기에 파일이 보이지 않았다 (SDK 스타일 편집은 VS 2022 미리 보기 구성 요소 · VS Code · 명령줄만 가능). VS 가 지원하면 다시 검토한다

### 11.4 서비스 레이아웃 (`layout: "service"`) 과 `new-service.ps1 -Model`

서비스(`src/Services/<이름>`)의 4계층에 맞춰 나눠 만든다. 안쪽 계층(Application)은 바깥(Infrastructure)을 모른다.

| 출력 | 네임스페이스 | 파일 |
|---|---|---|
| `contracts` | `<ns>.Contracts` | Dto · `Save…Request` · `<도메인>Routes` · enum (패키지와 같음) |
| `application` | `<ns>.Application` | `<엔티티>Service` (partial, 훅) · `I<엔티티>Repository` · `I<도메인>StoredProcedures` · `<도메인>GeneratedServices` (`internal Add<도메인>GeneratedApplication` — 서비스 등록) |
| `infrastructure` | `<ns>.Infrastructure` | `<도메인>Procedures` · `<도메인>DataSource` · `<도메인>Schema` · `<엔티티>Repository` · `<도메인>StoredProcedures` · `<도메인>GeneratedServices` (`Add<도메인>GeneratedInfrastructure` — 저장소 · SP 구현 · 스키마 버전 검사 등록) |
| `web` | `<ns>.Web` | `Map<엔티티>Api` · `Map<도메인>ProcedureApi` (`using <ns>.Application;`) |

패키지 레이아웃은 `core` 한 곳에 인터페이스와 구현을 한 파일로 두는 기존 출력 그대로다.

`"data"`: 데이터 접근 방식 — `"procedures"` (기본, 아래 설명) 또는 `"ef"` (EF Core 저장소, §11.5).

**새 서비스에 모델 붙이기** (Neo.net 저장소는 `tools/Neo.CodeGen` 소스로, neo-solution 저장소는 도구 `dotnet neo-codegen` 으로 생성한다 — §11.1):

```powershell
./scripts/new-service.ps1 -Name Orders -Model                    # 오류 접두어: 이름 앞 두 글자 (OR)
./scripts/new-service.ps1 -Name Orders -Model -ErrorPrefix OD    # 직접 지정 (대문자 + 대문자·숫자)
./scripts/new-service.ps1 -Name Orders -Model -Data ef           # EF 저장소 모드 (§11.5) — 아래 SP · database/ 설명 대신
./scripts/new-service.ps1 -Name Orders -Model -Data ef -NoSample # 예시 Note 없이 빈 모델로 시작 (엔티티를 더한 뒤 생성 · Program.cs 에 app.Map<엔티티>Api())
```

- 템플릿(`dotnet new neo-service --model true --errorPrefix …`)이 `model/<이름>/` (`neo-codegen.json` · 예시 `<이름>.entity.xml` — `Note` 엔티티: 문자열 · 긴 글 · UTC 시각 · `rowversion`, CRUD + API (읽기 공개 · 쓰기 로그인)) 를 만들고, 스크립트가 바로 생성기를 돌린다
- `-NoSample`(템플릿 `--sample false`)이면 `<이름>.entity.xml` 에 엔티티가 없다 (주석으로 예시만). 엔티티가 없는 도메인도 생성기가 등록 메서드(`Add<이름>Generated*`, SP 모드는 `<이름>DataSource` · 스키마 버전 확인)를 만들므로 처음부터 빌드된다
- 연결 코드는 템플릿에 들어 있다: Application `DependencyInjection` → `Add<이름>GeneratedApplication()`, Infrastructure → `new <이름>DataSource(DbConnectionNames.Default)` + `Add<이름>GeneratedInfrastructure()` (EF 공급자 등록이 같은 연결 이름과 `IProcedureExecutor` 를 이미 등록한다), Web → `app.MapNoteApi()`
- 테스트 `NotesApiTests` 는 가짜 저장소로 실제 파이프라인(인증 · 검증 · ETag/If-Match → 412)을 확인한다 — SqliteMemory 에서는 생성 SP 를 부를 수 없다
- **DB 스크립트는 EF 마이그레이션과 따로 배포한다**: `database/<이름>/SQLServer` (`*.g.sql`), `database/<이름>/{PostgreSQL,MySql,MariaDB}` (`schema/` · `programmable/`). EF 예시(`Neo.<이름>.Migrations.*`)와 같은 DB 에 공존한다
- SQL Server 생성 SP 의 CATCH 는 `dbo.uspLogErrorHandle` 을 부른다. 서비스 DB 에는 CommonDB 가 없으므로 템플릿이 `database/<이름>/SQLServer/uspLogErrorHandle.sql` (손코드, `<이름>ErrorLog` 테이블에 기록) 을 함께 둔다 — **생성 SP 보다 먼저 배포**한다. 이미 그 프로시저가 있으면(CommonDB 와 같은 DB) 아무것도 바꾸지 않는다. 다른 엔진의 생성 SQL 은 의존성이 없다
- 엔티티를 고친 뒤: `dotnet neo-codegen generate model/<이름>` (Neo.net 저장소: `dotnet run --project tools/Neo.CodeGen -- generate model/<이름>`), CI 는 `--check`
- `dotnet-tools.json` 에 `neo.codegen` 이 없는 예전 neo-solution 저장소는 `-Model` 이 멈추고 안내한다 — `update-neo.ps1` 로 프레임워크를 올리면 들어온다

### 11.5 EF 저장소 모드 (`"data": "ef"`)

서비스 레이아웃에서 `neo-codegen.json` 에 `"data": "ef"` 를 두면 같은 XML 로 저장 프로시저 대신 **EF Core** 저장소를 만든다 (기본은 `"procedures"` — 지금까지의 SP 생성). Contracts · Application · Web 출력(Dto · 서비스 훅 · API · ETag)은 두 모드가 같다 — 바뀌는 것은 Infrastructure 와 DB 배포 방식뿐이다.

| | `procedures` (기본) | `ef` |
|---|---|---|
| Infrastructure | `<도메인>Procedures` · `DataSource` · `Schema` · SP 저장소 | `<엔티티>Entity` (엔티티 + `IEntityTypeConfiguration`) · EF 저장소 |
| 테이블 | 생성 SQL (`database/<이름>/…`) 을 따로 배포 | EF 마이그레이션 (`Neo.<이름>.Migrations.*`) |
| 엔진 | 4개 엔진, SqliteMemory 불가 | 4개 엔진 + SqliteMemory (테스트가 실제 저장소로 돈다) |

- **설정**: `layout: "service"` 에서만 쓸 수 있고, SQL 출력(`sqlserver` · `sqlserverProject` · `sqlserverSource` · `postgresql` · `mysql` · `mariadb`)은 둘 수 없다 (`NEO1005`)
- **생성 파일** (Infrastructure): `<엔티티>Entity.g.cs` — `public sealed partial class <엔티티>Entity` + `internal partial <엔티티>EntityConfiguration` (`ToTable` · 테이블 설명 → `HasComment`, 키, 열 이름 = XML 필드 이름, identity → `ValueGeneratedOnAdd`, 길이 · 정밀도, 유니크 · 인덱스 → `HasDatabaseName` · 내림차순). `<엔티티>Repository.g.cs` — `I<엔티티>Repository` 를 `DbContext` 로 구현 (같은 인터페이스, `transaction` 인자는 `UseTransactionAsync` 로 같은 트랜잭션에 참여)
- **엔티티가 Domain 이 아니라 Infrastructure 에 있는 이유**: enum 필드는 Contracts 의 enum 을 쓰는데 Domain 은 Contracts 를 참조하지 않는다. 생성 엔티티는 저장용(영속성) 모델이고, 도메인 규칙은 Application 서비스 훅에 둔다
- **DbContext 등록은 필요 없다**: `NeoDbContext` / `NeoIdentityDbContext` 가 자기 어셈블리의 `IEntityTypeConfiguration` 을 모두 적용하므로 서비스 DbContext(같은 Infrastructure 어셈블리)가 생성 구성을 그대로 찾는다
- **동작 규칙** (SP 저장소와 같게):
  - `rowversion` → 모든 엔진에서 `BIGINT` 동시성 토큰. 저장소가 추가 때 1, 수정 때 +1 로 올리고 `If-Match` 값과 다르면 `VersionMismatch` (412). 저장 중 동시성 예외도 412
  - 유니크 위반 → `Conflict("duplicate")` (409) — `EfStore.IsDuplicateKey` (분류표는 저장 프로시저와 함께 쓰는 `Neo.Data.Sql.DbErrors`) 가 엔진별 오류 (SQL Server 2601/2627, SQLSTATE 23505, MySQL/MariaDB 1062, SQLite 2067/1555) 를 알아본다
  - 외래 키 (`<Reference>`, §3.3) → `HasOne<대상>().WithMany()` (탐색 속성 없음), 위반은 `Conflict("reference")` (409, `EfStore.IsReferenceViolation`)
  - 소유자 필드 (`owner="true"`, §3.4) → 저장소가 `IOwnerScope` 를 받아 추가 때 채우고 모든 조회를 거른다 (`All()` 범위면 거르지 않음). 남의 부모를 가리키는 외래 키는 409
  - 기본값 `now` / `newid` 는 저장소가 채운다 (UTC). 읽을 때 시각은 `DateTimeKind.Utc`
  - 목록: 검색 열은 소문자 `Contains`, 거르기 연산 (`in` → 배열 `Contains`, `range`, `null`), 정렬 (nulls first · last) + 키로 순서 고정, `Skip`/`Take` + 전체 개수
  - CHECK 위반 → `Validation("check")` (400, `EfStore.IsCheckViolation` — SQL Server 547 CHECK · SQLSTATE 23514 · MySQL 3819/4025 · SQLite 275)
  - 프레임워크 도우미: `Neo.Data.EntityFramework.EfStore` (`UseTransactionAsync` · `TrySaveChangesAsync` · `NotFound` · `ReferenceViolation` · `IsDuplicateKey`)
- **쓸 수 없는 정의** (`NEO2022`, EF 모델 하나로 4개 엔진을 표현할 수 없는 것): `<Proc>` (손으로 쓴 SP), `<Check>`, 계산 컬럼, `<DbType>`, `collation`, 기본값 `current_user` / `client_host` — 오류. 인덱스 `include` 열은 경고 (만들지 않음). 필요하면 아래 손코드 훅에서 더한다
- **손코드 훅 `ConfigureCustom`**: 생성 구성은 `Configure` 의 마지막에 `partial void ConfigureCustom(EntityTypeBuilder<<엔티티>Entity> b)` 를 부른다. Infrastructure 에 같은 이름의 `partial class <엔티티>EntityConfiguration` 를 두고 구현하면 XML 로 쓸 수 없는 것(CHECK 제약 · 계산 컬럼 · 엔진별 타입 · collation)을 EF API 로 더할 수 있다 — 구현하지 않으면 호출은 컴파일러가 지운다. 엔진마다 SQL 이 다르면 `NeoModelConventions.CurrentProvider` (`DbProvider.SqlServer` · `PostgreSql` · `MySql` · `MariaDb` · `SqliteMemory`) 로 고른다 — 엔진별 마이그레이션 프로젝트도 이 값으로 만들어지므로 4개 엔진 마이그레이션에 각자의 식이 들어간다. 템플릿 `--modelData ef` 는 빈 구현(`NoteEntityConfiguration.cs`, 주석 예시)을 둔다:

  ```csharp
  internal sealed partial class NoteEntityConfiguration
  {
      partial void ConfigureCustom(EntityTypeBuilder<NoteEntity> b)
      {
          var titleNotBlank = NeoModelConventions.CurrentProvider switch
          {
              DbProvider.SqlServer => "LEN([title]) > 0",
              DbProvider.PostgreSql => "btrim(title) <> ''",
              DbProvider.MySql or DbProvider.MariaDb => "CHAR_LENGTH(TRIM(title)) > 0",
              _ => "length(trim(title)) > 0",   // SqliteMemory (테스트)
          };
          b.ToTable(t => t.HasCheckConstraint("CK_Note_title_not_blank", titleNotBlank));
      }
  }
  ```

  계산 컬럼은 XML 에서 빼고 partial 엔티티에 속성을 더한 뒤 `HasComputedColumnSql` 로 (Dto · API 에는 실리지 않는다 — 손코드 조회에서 쓴다). 바꾼 뒤에는 `add-migration.ps1`. CHECK 위반은 400 `check` (`neo.error.check`) 이다 — 필드별 메시지가 필요하면 서비스 훅 `OnValidate` 로 먼저 막는다
- **엔티티를 고친 뒤**: `./scripts/add-migration.ps1 -Service <이름> -Name <마이그레이션>` — 생성 → 4개 엔진 `dotnet ef migrations add` 를 한 번에 한다. 바뀐 것이 없어 모든 엔진이 비면 지우고 멈추고 (`-AllowEmpty` 면 남김), 필드 · 엔티티를 지웠으면 `-AllowDrop` (생성기 `--allow-drop`). `-Remove` 는 엔진마다 마지막 마이그레이션을 DB 접속 없이 되돌린다 (스냅숏은 앞 마이그레이션의 대상 모델로 — EF 결과와 같음). 생성기는 마이그레이션을 만들지 않는다 — 바뀐 모델을 EF 가 비교한다
- **새 서비스**: `./scripts/new-service.ps1 -Name Memos -Model -Data ef` (템플릿 `--modelData ef`). `database/<이름>/` 와 `uspLogErrorHandle.sql` 은 만들지 않고, 초기 마이그레이션에 `Note` 테이블이 들어가며, `NotesApiTests` 는 가짜 대신 생성 EF 저장소로 SqliteMemory 에서 돈다

### 11.6 C# API 클라이언트 출력 (`client`)

`outputs.client` 를 두면 `<Api>` 가 있는 엔티티마다 [Neo.Client](ARCHITECTURE.md#65-게임앱-클라이언트-sdk-neoclient--neoclientrealtime) 기반 클라이언트를 만든다 (Unity · Godot · .NET 앱 · 봇). 네임스페이스 `<ns>.Client`, 파일:

| 파일 | 내용 |
|---|---|
| `<엔티티>ApiClient.g.cs` | `public sealed partial class <엔티티>ApiClient(NeoClient)` — API 의 작업만: `ListAsync(q, 거르기…, page, size)` → `ApiResult<ApiPage<Dto>>`, `ListOptionsAsync(거르기…)`, `GetAsync(키…)`, `Get<유니크>Async`, `CreateAsync(req)`, `UpdateAsync(키…, req, long? rowVersion)`, `DeleteAsync(키…, long? rowVersion)` |
| `<도메인>ClientJsonContext.g.cs` | STJ 소스 생성 컨텍스트 (Dto · Request · `ApiPage<Dto>` · options 목록) — 리플렉션 없이 (IL2CPP · NativeAOT, `AllowReflectionSerialization = false` 에서도) |
| `<도메인>NeoClientExtensions.g.cs` | `neo.ConfigServers()` 같은 확장 메서드 (복수형 이름) |

```csharp
var servers = neo.ConfigServers();
var page = await servers.ListAsync(q: "web", page: 1, size: 20);                  // ApiResult<ApiPage<ConfigServerDto>>
var saved = await servers.UpdateAsync(id, SaveConfigServerRequest.From(dto), dto.RowVersion);
if (saved.Error?.IsVersionMismatch == true) { /* 412 — 다시 읽기 */ }
var quests = await neo.Quests().ListAsync(isDone: false, difficulty: [Difficulty.Hard], dueTimeFrom: now);
```

- **거르기** (`<List filter>`): 값 → `T?`, `in` → `IEnumerable<T>?` (같은 이름 반복), `range` → `<이름>From` · `<이름>To`, `null` → `<이름>IsNull`, `exists` → 부모 키. 서버 쿼리 이름 그대로 `NeoQuery` 가 invariant 로 만든다 (시각 `O`, enum 숫자, bool 소문자)
- **동시성**: `rowversion` 이 있을 때만 `rowVersion` 인자가 생기고 `If-Match` 로 보낸다. `ApiResult.Version` 은 응답 ETag. `ifMatch="required"` 인데 빼면 428
- **인증**: 세션(`neo.Auth`) 토큰을 그대로 쓴다. 오류는 다른 SDK 호출과 같은 `ApiError` (`Field("title")`, 401 · 403 · 404 · 409)
- **대상 프레임워크**: 클라이언트 프로젝트는 `netstandard2.1;net10.0`, 참조하는 Contracts 도 같은 두 대상이어야 한다. `date`(`DateOnly`) 필드는 netstandard2.1 에 없어 **`NEO2025` 경고** — 그 Contracts 는 net10.0 만 되므로 `datetime` 으로 바꾸거나 엔진 클라이언트를 쓰지 않는다
- 손코드 확장: `partial class <엔티티>ApiClient` 에 메서드를 더하고 `Neo.SendAsync(method, path, body, 요청 JsonTypeInfo, 응답 JsonTypeInfo, options)` 로 부른다. 손으로 쓴 SP API (`Map<도메인>ProcedureApi`) 는 생성하지 않는다
- **새 서비스**: `./scripts/new-service.ps1 -Name Orders -Model -Data ef -Client` (템플릿 `--client true`) — `src/Services/Orders/Neo.Orders.Client` 와 Contracts 다중 대상(`IsExternalInit` 폴리필 · netstandard 용 `System.Text.Json` · `System.ComponentModel.Annotations`)을 만들고 `neo-codegen.json` 에 `client` 를 넣는다. EF + 예시면 `NotesClientTests` (생성 클라이언트로 CRUD · 검색 · 412 · 400) 가 함께 생긴다. `-Client` 없이 만든 서비스는 Contracts 가 `net10.0` 그대로다 (기존 `date` 필드가 깨지지 않게)


### 11.7 TS API 클라이언트 출력 (`tsClient`)

`outputs.tsClient` 를 두면 도메인마다 [`@neo/game-client`](ARCHITECTURE.md#66-ts-게임앱-sdk-neogame-client) 기반 TS 파일 `<도메인>Api.g.ts` 하나를 만든다 (Cocos Creator · 웹 게임 · Node 봇).
§11.6 C# 클라이언트와 **같은 계약**이다 — 경로, 쿼리 이름, JSON 이름(camelCase), enum 숫자, `If-Match`. React 웹 · Expo 앱은 계속 OpenAPI → orval 을 쓴다 (§6.4 — 이 출력은 React 없이 부를 때).

| 내용 | 모양 |
|---|---|
| enum | `export const Difficulty = { Easy: 0, Hard: 2 } as const` + 같은 이름의 형식 (flags 는 `number`) |
| Dto · 요청 · options | `interface QuestDto`, `interface SaveQuestRequest` (nullable · 기본값 있는 필드는 `?`), `toSaveQuestRequest(dto)`, `interface QuestOption` |
| 거르기 | `interface QuestFilter` (`<List filter>` 가 있을 때만): 값 `T \| null`, `in` → `readonly T[]`, `range` → `<이름>From` · `<이름>To` (`Date \| string`), `null` → `<이름>IsNull` |
| `<엔티티>Api` | `list({ q, ...거르기, page, size })` → `ApiResult<ApiPage<Dto>>`, `listOptions(거르기)`, `get(키…)`, `get<유니크>(…)`, `create(req)`, `update(키…, req, rowVersion?)`, `delete(키…, rowVersion?)` — API 모드가 허용하는 작업만. 문자열 키는 `encodeURIComponent` |
| `create<도메인>Api(neo)` | 모든 `<엔티티>Api` 를 복수형 camelCase 이름으로 (`api.quests`) · `<복수형>Route` 상수 |

```ts
import { NeoClient } from "@neo/game-client";
import { createGameyApi, Difficulty, toSaveQuestRequest } from "@neo/gamey-game";

const { quests } = createGameyApi(neo);
const page = await quests.list({ q: "dragon", isDone: false, difficulty: [Difficulty.Hard], dueTimeFrom: new Date() });
const saved = await quests.update(q.questId, { ...toSaveQuestRequest(q), isDone: true }, q.rowVersion);
if (saved.error?.isVersionMismatch) { /* 412 — 다시 읽기 */ }
```

- 줄 끝은 C# 출력처럼 CRLF, BOM 없음 (`--check` 는 줄 끝 차이를 보지 않는다 — 저장소는 LF 로 체크아웃된다). `generated/` 는 biome 검사에서 빠진다
- 생성 파일이 `import ... from "@neo/game-client"` 를 하므로 그 패키지에서 `@neo/game-client` 를 의존성(또는 peer)으로 둔다
- 예: `model/CommonDB/Config` → `@neo/config-api/game` (`createConfigApi(neo).configServers`, vitest 3개). React 용 orval SDK(루트 `@neo/config-api`)와 한 패키지에 같이 있고, `@tanstack/react-query` peer 는 선택이 됐다
- **새 서비스**: `./scripts/new-service.ps1 -Name Orders -Model -Data ef -TsClient` (템플릿 `--tsClient true`, `--model` 필요) — `clients/packages/orders-game` (`@neo/orders-game`, `export * from "./generated/OrdersApi.g"`) 와 `neo-codegen.json` 의 `tsClient` 를 만든다. `-Web` · `-Mobile` 없이도 `clients/` 에 npm install 을 한다

---

## 12. 구현 로드맵

| 단계 | 내용 | 완료 기준 |
|---|---|---|
| 0 | ~~`.sqlproj` SDK 스타일 전환~~ — **보류** (VS 2026 미지원, §11.3). 대신 생성기가 `<Build Include>` 를 관리 (단계 2 에 포함) | — |
| 1 | `Entity.xsd`, 모델 로더, 검증 (id · 이름 · operationId 중복), `model.lock.json` — **완료** (`tools/Neo.CodeGen`, 테스트 64개) | Config 엔티티 XML 이 오류 없이 로드됨 |
| 2 | SQL Server 출력: 테이블 · CRUD SP · `.sqlproj` 의 `<Build Include>` 갱신, `generate --check` — **완료** (손코드 Config 테이블 3개를 생성 결과로 교체, 테스트 76개) | 생성 스크립트로 만든 dacpac 이 손코드 dacpac 과 같음 (테이블 · 제약 · 인덱스 전부 일치, 추가는 CRUD SP 6개와 `MS_Description` 4개) |
| 3 | `IProcedureDialect` (SQL Server) + `Neo.Config.*` 3개 프로젝트 + `ConfigServer` 전 계층 — **완료** (`Neo.Data.Procedures`, `SqlServerProcedureDialect`, `src/Framework/Config`, C# 생성 · 테스트: 생성기 83개, `Neo.Config.Tests` 13개) | 엔드포인트로 CRUD 동작 — 실제 SQL Server 에서 추가 · 조회 · 유니크 조회 · 중복 409 · 목록(검색 · 페이지) · 수정 · 삭제 · 404 확인 |
| 4 | 손으로 쓴 SP 연결 (ScriptDom) — **완료** (`uspConfigGetValue` · `GetList` · `SetValue` · `ImportJson` · `DeleteLocal` → `api/config/values…`, `IConfigStoredProcedures`, 테스트: 생성기 99개, `Neo.Config.Tests` 14개) | 엔드포인트 동작 — 실제 SQL Server 에서 문서 등록 · 값 조회(값 · 객체 노드) · 목록 · 전역/지역 변경 · 지역 삭제 · 400(SP 메시지) · 404 · 409(타입 불일치) 확인. 시그니처 불일치(파라미터 · OUTPUT · 결과 열 · 코드) 검출 |
| 5 | PostgreSQL / MySQL / MariaDB 출력 + dialect, `database/scripts/verify.ps1` 연동 — **완료** (`schema/*.g.sql` · `programmable/*.g.sql` 생성 (BOM 없음), `SqlStateProcedureDialect` · PostgreSQL · MySQL · MariaDB dialect, 결과 행 OUTPUT (`RowOutputs`), NEO2019, `verify.ps1 -SchemaCheck -NewMigration -Test`, 테스트: 생성기 111개, `Neo.Config.Tests` 29개) | 4개 엔진 스모크 테스트 통과 — SQL Server (`NEO_IT_SQLSERVER`) · PostgreSQL 17 · MySQL 8.4 · MariaDB 11.4 에서 같은 시나리오 (CRUD · 설정 값 엔드포인트) 통과, 3개 엔진은 `verify.ps1 -Engine All -SchemaCheck -Test` 로 배포 · 스모크 · `migrations/` ≡ `schema/` 확인 |
| 6 | OpenAPI 계약 테스트 + `clients/packages/neo-config-api` (orval) — **완료** (`ConfigOpenApiContractTests` → `clients/openapi/neo-config.json`, `@neo/config-api` (`neoConfigFetch`), `.gitignore` 의 NuGet 규칙이 숨기던 `clients/packages/*` 되살림, 테스트: `Neo.Config.Tests` 31개) | `useGetConfigServers` 생성 — 엔드포인트 11개 모두 훅 (조회 5 · 변경 6) · 타입 생성, `tsc` 통과, 다시 생성해도 같음 |
| 7 | rename → `.refactorlog` 자동 기록, 스키마 버전 검사 — **완료** (`RenameEmitter`: `.refactorlog` · `migrations/<시각>_neo_rename.sql` + `atlas.sum`, `NEO2020`, `SchemaVersionEmitter` · `<도메인>Schema` · `SchemaVersionCheckService`, 테스트: 생성기 121개, `Neo.Config.Tests` 37개) | 필드 이름을 바꿔도 데이터 보존 — 4개 엔진에서 `registered_time` → `created_time` 후 같은 행이 남음 (SQL Server 는 `BlockOnPossibleDataLoss` 로 배포 · `__RefactorLog` 기록, 다른 엔진은 마이그레이션 1개 + `migrations/ ≡ schema/`), 스키마 버전 DB = 패키지 |
| 후속 | `IConfiguration` 공급자 (손코드, §6.4) — **완료** (`NeoConfigConfigurationProvider` · `AddNeoConfig(IConfigurationBuilder, …)`: 경로 → 키, list → 배열, 지역 값 우선, 주기적 다시 읽기 (값이 바뀔 때만 알림), 테스트: `Neo.Config.Tests` 48개) | 워커가 `builder.Configuration.AddNeoConfig()` 로 설정을 읽음 |
| 후속 | 서비스 레이아웃 + `new-service.ps1 -Model` (§11.4) — **완료** (`layout: "service"` 4계층 출력, 템플릿 `model/Starter` · 연결 코드 · `NotesApiTests` · `uspLogErrorHandle.sql`, 테스트: 생성기 141개) | 새 서비스가 만들자마자 생성 · 빌드(`-warnaserror`) · 테스트 통과, 생성 SQL Server 스크립트가 빈 DB 에 배포되고 오류가 `<이름>ErrorLog` 에 기록됨 |
| 후속 | 생성기 배포 (§11.1) — **완료** (NuGet 도구 `Neo.CodeGen` · `pack-framework.ps1`, neo-solution `dotnet-tools.json` · CI `--check` · `update-neo.ps1` 다시 생성, `new-service.ps1 -Model` 이 도구 사용) | `test-consumer.ps1`: 패키지로 만든 neo-solution 저장소에서 `-Model` 서비스가 생성 · 빌드 · 테스트 통과, 다시 생성해도 같음 |
| 후속 | EF 저장소 모드 (§11.5) — **완료** (`"data": "ef"`: `<엔티티>Entity` · `IEntityTypeConfiguration` · EF 저장소, `EfStore`, `NEO2022`, 템플릿 `--modelData ef` · `new-service.ps1 -Data ef`, 테스트: 생성기 155개) | `-Data ef` 서비스가 생성 · 빌드 · 4개 엔진 초기 마이그레이션 생성, 실제 SQL Server · PostgreSQL 17 · MySQL 8.4 · MariaDB 11.4 에서 `Migrate` 후 API 테스트 6개 통과 (CRUD · 검색 · ETag 412 · 삭제). `test-consumer.ps1`: 패키지로 만든 neo-solution 저장소에서도 `-Data ef` 서비스가 생성 · 마이그레이션(4개 엔진에 `Note` 테이블) · 빌드 · 테스트 통과, 다시 생성해도 같음 |
| 후속 | 마이그레이션 도우미 `scripts/add-migration.ps1` (§11.5) — **완료** (생성 → 4개 엔진 `migrations add`, 빈 마이그레이션 막기 · `-AllowEmpty` · `-AllowDrop` · `-Engines`, `-Remove` (DB 접속 없음), neo-solution 에 배포 · `update-neo.ps1` 이 갱신) | EF 서비스에서 필드 추가 → 4개 엔진 `AddColumn` 마이그레이션, 실제 4개 엔진에서 `Migrate` 후 테스트 통과. `-Remove` 뒤 스냅숏이 모델과 같음 (다시 추가하면 빈 마이그레이션), 추가 → 되돌리기 후 스냅숏 바이트 단위 동일. 모델 없는 Heroes 에서 빈 마이그레이션 막힘. `test-consumer.ps1`: 패키지로 만든 neo-solution 저장소의 EF 서비스에서도 빈 마이그레이션 막힘 · 필드 추가 → 4개 엔진 `AddColumn` · `-Remove` 뒤 Migrations 폴더 바이트 단위 동일 |
| 후속 | 외래 키 `<Reference>` (§3.3) — **완료** (같은 도메인 · `onDelete` restrict/cascade/setNull, `NEO2023` (cascade 경로 · 1785 포함), 자동 `IX_` 인덱스, SQL Server `FK_*.g.sql` · 다른 엔진 `zz_<도메인>_foreign_keys.g.sql`, SP · EF 모드 모두 위반 → 409 `reference`, 테스트: 생성기 168개) | 생성 SQL 을 실제 4개 엔진에 배포 → 위반 오류 (547 · 23503 · 1452/1451) · cascade 확인, Atlas 가 `zz_` 파일까지 읽어 외래 키 · 인덱스 해석 (PostgreSQL · MySQL). 시험 서비스로 API 끝까지: SP 모드 4개 엔진, EF 모드 SqliteMemory + 4개 엔진 — 없는 폴더 · 메모가 있는 폴더 삭제 → 409, 비운 뒤 삭제 → 204 |
| 후속 | 목록 거르기 `<List filter>` · 요청 검증 `notBlank` · `minLength` (§3.2) — **완료** (쿼리 매개변수 → 서비스 → EF 저장소 `Where` · SP 3개 엔진 파라미터, `NEO2016` · `NEO2010`, TS: enum 이름 `x-enum-varnames` (`EnumNamesSchemaFilter`) · orval `headers: true` + `@neo/client` `ifMatch`, 테스트: 생성기 195개) | `test-consumer.ps1`: 패키지로 만든 저장소의 EF 서비스에서 `?boardId=&isDone=&priority=` 거르기 · 공백 이름 · 짧은 제목 400, 생성 TS 에 `Low: 0` · `'If-Match'` 헤더 인자 · 거르기 매개변수 |
| 후속 | 사용자별 데이터 — 소유자 필드 `owner` (§3.4) — **완료** (EF 모드: 추가 때 로그인 사용자 ID, 조회 · 수정 · 삭제를 소유자로 거름 (남의 행 404), 남의 부모를 가리키는 외래 키 409, 자동 `IX_` 인덱스, `NEO2024`, SP 모드는 오류, 테스트: 생성기 185개) | `test-consumer.ps1`: 패키지로 만든 neo-solution 저장소의 EF 서비스에 소유자 엔티티 2개 (보드 · 카드) → `add-migration.ps1` · API 등록 · 빌드(`-warnaserror`), 두 사용자 API 테스트 — 남의 목록 0건 · 조회 · 수정 · 삭제 404 · 남의 보드에 카드 409 · 로그인 없이 401 |
| 후속 | 목록 · 소유자 · 동시성 보강 — **완료** (거르기 연산 `in` · `range` · `null` · `exists` (부모 없으면 404), 정렬 `nulls first` · `last`, 드롭다운 `options`, `ifMatch="required"` → 428, 복합 PK CRUD, 소유자 필드를 SP 모드에서도 (공통 코드 409), `IOwnerScope` (`All` · `As`) · 가입 훅 `INeoUserCreatedHandler`, CHECK 위반 400, `add-migration.ps1 -OwnerDefault`, 템플릿 `AddNeoDatabase` (Neo.Data.Providers) · 예시 없으면 Domain 프로젝트 없음, `update-neo.ps1` 이 로컬 tgz 경로도 갱신, `useServerErrors` `onVersionMismatch`, 테스트: 생성기 212개) | 생성기 테스트 (EF · 3개 엔진 SQL 문자열), `test-consumer.ps1` 의 EF 서비스, 예제 앱 NeoTodo 에 적용 (가입 훅으로 기본 목록, `options` 드롭다운, `exists` · `nulls last`) |
| 후속 | EF 모드 손코드 확장 지점 (§11.5) — **완료** (생성 구성 `partial` + `ConfigureCustom` 훅, `NeoModelConventions.CurrentProvider` (MySQL · MariaDB 구분), `NEO2022` 메시지가 훅을 안내, 템플릿 `--modelData ef` 에 빈 구현 · 주석 예시, 테스트: 생성기 171개) | 시험 EF 서비스에서 훅으로 엔진별 CHECK 제약 → `add-migration.ps1` 의 4개 엔진 마이그레이션에 각자의 식 (MySQL · MariaDB 도 다름), SqliteMemory + 실제 4개 엔진에서 공백 제목이 CHECK 위반으로 거부됨 |
| 후속 | C# API 클라이언트 출력 `client` (§11.6) — **완료** (`<엔티티>ApiClient` · 소스 생성 컨텍스트 · 확장 메서드, `NEO2025`, Neo.Client `ApiPage<T>` · `NeoQuery` · 요청 `JsonTypeInfo` `SendAsync`, `Neo.Config.Contracts` netstandard2.1 + 예시 `Neo.Config.Client`, 템플릿 `--client` · `new-service.ps1 -Client`, 테스트: 생성기 221개, `Neo.Config.Tests` 생성 클라이언트 3개) | 실제 엔드포인트로 생성 클라이언트 CRUD · 검색 · 412 · 400 · 401 (Config), 시험 EF 서비스에서 거르기 왕복 (bool · `in` · `range` · `null` · options · 428), `-Client` 서비스 (EF · SP · 예시 없음) 생성 · 빌드(`-warnaserror`) · 테스트, `test-consumer.ps1` 의 EF 서비스가 `-Client` 로 두 대상 빌드 |
| 후속 | TS API 클라이언트 출력 `tsClient` (§11.7) — **완료** (`<도메인>Api.g.ts`: enum · Dto · 요청 · 거르기 형식 + `@neo/game-client` 기반 `<엔티티>Api`, 예시 `@neo/config-api/game`, 템플릿 `--tsClient` · `new-service.ps1 -TsClient`, `model.lock.json` 비교가 줄 끝 무시 (Windows 체크아웃의 `--check`), 테스트: 생성기 228개 · config-api vitest 3개) | 시험 EF 서비스(`-TsClient`)를 실제 서버로 띄워 생성 TS 클라이언트 왕복 — 거르기(bool · `in` · `range` · `null`) · options · 428 · 412 · 404 · 400 필드 오류, 거르기 많은 모델의 생성 파일 `tsc` 통과, 새 체크아웃에서 `generate --check` 같음 |
| 후속 | 액션 `<Action>` (§3.6) — **완료** (입력 클래스 · 출력 레코드 · `<도메인>ActionRoutes` · `I<도메인>Actions` · `Map<도메인>Actions` (검증 · 인증 · 멱등 키 · 요청 제한) · C# `<도메인>ActionsClient` · TS `<도메인>Actions`, 액션만 있는 도메인, `NEO2026`, Neo.Client 응답 없는 `SendAsync<TRequest>`, 템플릿 예시 `CountNotes`, 테스트: 생성기 269개) | Neo Clicker 의 클릭 · 구매를 액션으로 바꿔 샘플 테스트 · Godot 시나리오 29/29 (생성 클라이언트 · 400 필드 오류 · 404 · 409 · 멱등 키), 예시 모델이 커밋과 같은지 테스트, `-Model -Data ef -Client -TsClient` · `-Model` (SP) 서비스 생성 · 빌드(`-warnaserror`) · 테스트 (count 액션 포함), 생성 TS `tsc` 통과 |

---

## 13. 미정 항목

지금은 없다 (EF 서비스는 §11.5 로 끝났다).
