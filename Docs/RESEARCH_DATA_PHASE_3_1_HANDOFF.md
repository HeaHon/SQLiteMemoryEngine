# Phase 3.1 구현 지시서 — SQLite Document

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §9.2·§9.4, §16, §17.3.2·§17.4, §19다. 작업 전 [AGENTS.md](../AGENTS.md), [README.md](../README.md), [CLAUDE.md](../CLAUDE.md)와 현재 Git 상태를 확인한다. 이 지시서는 Phase 3.1의 구현 및 검증 기준이며, 아직 구현·생성·실행한 결과는 없다.

## 1. 범위와 호출 경로

- `V2StorageFormat.SQLite` × `DataShape.Document`를 추가한다. 기존 `SQLite × Relational`, `LiteDB × Document`와 함께 지원 조합은 세 개가 된다. `SQLite × Sparse`, `LiteDB × Relational`, `LiteDB × Sparse`는 계속 `Unsupported`로 처리한다.
- `CanonicalDataGenerator.Generate(spec)`의 같은 결과를 `V2DatasetBuilder.Build`에 전달한다. `IV2FormatBuilder`에 SQLite Document 구현을 연결하고 기존 `Build`·`VerifyPublished`·Manifest·staging·충돌 보호 경로를 사용한다.
- 기존 V2 Editor 창에는 SQLite Document 선택과 안내만 연결한다. 분포 다중 선택, `Generate All`, `Verify Existing` 등 Phase 3.6의 도구 확장은 후속 단계에 둔다. Phase 3.2~3.7, 연구 B·C·A 구현 및 브랜치 병합은 이번 범위 밖이다.
- 기존 A안 소스, V1 메뉴·생성기·데이터, `StreamingAssets/V2`에 발행된 파일, 기존 두 V2 저장 구조와 버전, Canonical 모델·생성기·해시 계약을 보존한다. 향후 구현 검증은 짧은 경로의 격리 Unity 프로젝트와 시스템 임시 출력 루트에서만 수행한다.

## 2. SQLite 물리 저장 계약

최초 `StorageSchemaVersion`은 `1`이다. 새 파일은 기존 경로 계약의 `V2/SQLite/Document/<RuntimeScale>/<DatasetId>/GameData_V2_<RuntimeScale>_<Complexity>_Document.{db,manifest.json}`에 발행한다. 물리 레이아웃만 추가하므로 논리 `DatasetId`, `CanonicalStateHash`, 논리·생성기·해시 버전은 기존 조합과 같다.

| 저장 대상 | 테이블과 키 | 저장 형식 |
| --- | --- | --- |
| Runtime Entity | `v2_entities`, `entity_id INTEGER PRIMARY KEY` | Entity당 한 행, `payload TEXT NOT NULL`에 단일 JSON 객체. `payload._id`와 `entity_id` 일치 |
| Master 12종 | `DocumentMapper.MasterCollections`의 이름으로 테이블 12개, `document_id` PK | 모델 레코드당 한 행, `payload TEXT NOT NULL`. 단일 키는 `INTEGER`, 복합 키는 기존 `DocumentMapper.CompositeId` 규칙의 `TEXT`를 사용한다. SQL 키, JSON `_id`, JSON 복합 키 구성 필드를 대조한다. 비활성 모델의 테이블도 0행으로 존재한다. |
| WorldState | `v2_world_state`, `id = 1` 한 행 | 기존 SQLite WorldState의 타입과 필드 계약을 재사용한다. Tick은 `INTEGER` Int64, Turn과 다음 ID는 `INTEGER` Int32, `random_state`는 길이 8의 little-endian `BLOB`이다. |
| 내부 메타 | `v2_artifact_meta`, `id = 1` 한 행 | `RelationalMapper.ArtifactMeta` 및 헤더 왕복 로직을 재사용한다. `Format=SQLite`, `Shape=Document`를 기록한다. |

- Entity JSON 필드명과 중첩 구조는 `DocumentMapper`를 따른다. 루트에 `_id`, `definition_id`, `entity_type`, `level`, `stats`, `transform`과 `inventory`, `equipment`, `statuses`, `skills`, `quests`, `relations`, `party_memberships`, `attributes` 배열을 유지한다. 예를 들어 HP는 `$.stats.current_hp`다. 해당 배열이 비어 있으면 `[]`를 저장한다. `transform`의 명시적 `null`과 키 누락은 구별한다. 관계는 `SourceId`의 문서에, 파티 멤버십은 해당 Entity의 문서에 둔다. 소유권은 실제 `_id`로 복원한다.
- 모든 테이블에 `STRICT`, PK 및 필요한 `NOT NULL` 제약을 적용한다. JSON 테이블은 `json_valid(payload)`, 루트 객체, `_id`의 JSON 타입과 SQL PK 일치를 검사한다. `CHECK`가 누락 키의 SQL `NULL`을 통과시키지 않도록 `IS` 또는 명시적 `COALESCE`를 사용한다. 복합 키 구성 필드 및 중첩 참조는 재개방 역변환과 `CanonicalStateValidator`에서 검사한다. [SQLite JSON 함수](https://www.sqlite.org/json1.html) · [SQLite STRICT 테이블](https://www.sqlite.org/stricttables.html)
- 확인할 물리 건수는 헤더 1 + Master 12 + Entity 1 + WorldState 1의 **테이블 15개**에 대한 실제 행 수다. 합계는 `MasterTotal + EntityState + 2`다. 중첩 배열은 복원 후 모델별 논리 건수에만 반영한다. Seed 42, S100, `FixedV1`의 예상 물리 합계는 C1 5,702, C2 13,602, C3 19,902행이다. §17.4의 기존 LiteDB Document 건수와 같은 문서 단위를 택한 데 따른 기대값이다.

## 3. JSON 타입과 매핑

기존 [DocumentMapper](../Assets/01.Scripts/Data/Mapping/DocumentMapper.cs)의 필드·소유권·복합 키 매핑을 재사용한다. 우선 그 매핑의 BSON 문서와 SQLite JSON 텍스트 사이에 SQLite Document 전용 변환을 둔다. 역방향에서 JSON 토큰을 확인한 후 필드 계약에 맞는 BSON 타입을 구성하고 `FromDocuments`로 복원한다. WorldState는 SQL 열에서 읽은 값을 기존 매핑과 같은 타입으로 전달한다. 새 패키지 도입이나 기존 두 Builder의 공통화는 이 단계에 필요하지 않다.

| 값 | 쓰기와 읽기 기준 |
| --- | --- |
| Int32·Int64 | JSON 정수 토큰으로 쓴다. 필드 계약으로 폭을 결정해 읽고 범위를 확인한다. ID·enum·수량은 Int32, `attributes[].int_value`는 값이 작아도 Int64다. 문자열·실수 토큰은 정수로 변환하지 않는다. Int64의 최솟값·최댓값을 `double`이나 SQL `REAL`을 거치지 않고 복원한다. |
| `float`·`double` | 유한값의 왕복 가능한 문화권 독립 JSON 실수 표기를 사용한다. 좌표는 Single을 정확히 확장해 쓰고 Double로 읽은 후 Single로 손실 없이 돌아오는지 확인한다. `attributes[].real_value`는 Double로 복원한다. `NaN`·무한대와 범위 초과를 거부하고, `-0/+0`의 해시 처리는 기존 Canonical 규칙을 따른다. |
| Boolean·속성 슬롯 | `stats.is_alive`는 JSON `true`/`false`다. `0`, `1`, 문자열과 구별한다. `EntityAttribute`는 기존 `value_type`과 `int_value`/`real_value`/`text_value`를 보존한다. Boolean 속성의 `int_value`는 Canonical 계약대로 0/1 정수 슬롯이다. |
| 문자열·null·누락 | 문자열을 날짜 등으로 자동 변환하지 않는다. 명시적 `null`, 필드 누락, `""`, 공백과 다국어를 구별한다. 타입 오류·필수 키 누락·중복 속성 키를 거부한다. 고립 UTF-16 surrogate는 자동 치환되기 전에 거부하고, 정상 보조 평면 문자와 문자 그대로의 이스케이프 표기는 보존한다. |
| `ulong RandomState` | WorldState의 별도 SQLite 열에서 정확히 8바이트 little-endian BLOB으로 보존한다. 상위 비트가 켜진 값도 부호 있는 정수나 JSON 숫자로 변환하지 않는다. |

Newtonsoft 사용 시 `DateParseHandling.None`, `FloatParseHandling.Double`, 문화권 독립 설정, `DuplicatePropertyNameHandling.Error`를 적용한다. JSON 구문 유효성과 필드 타입 검증을 각각 수행한다. `json_extract`의 SQL 결과는 경로 접근 확인에 사용하며, 역변환 시 부호·정수 폭·null 구분을 위해 실제 `payload`를 읽고 토큰을 검사한다. [Json.NET 날짜 파싱 설정](https://www.newtonsoft.com/json/help/html/P_Newtonsoft_Json_JsonReader_DateParseHandling.htm) · [Json.NET 중복 키 처리](https://www.newtonsoft.com/json/help/html/T_Newtonsoft_Json_Linq_DuplicatePropertyNameHandling.htm) · [SQLite JSON 함수](https://www.sqlite.org/json1.html)

## 4. 발행과 재개방

1. Unity가 실제 로드한 SQLite에서 `sqlite_version()`과 `json_valid`·`json_type`·`json_extract`·`json_each`의 동작을 확인한다. JSON 함수가 없으면 진단을 남기고 실패 처리한다.
2. 기존 SQLite Builder 패턴에 맞춰 SQL 파라미터·트랜잭션과 `journal_mode=DELETE`를 사용하고 배치 사이에 취소를 확인한다. 쓰기 연결을 완전히 닫은 뒤 staging DB를 새 읽기 전용 연결로 연다. 발행 후 `VerifyPublished`로 최종 경로도 새 연결에서 검증한다.
3. 재개방에서 SQLite 무결성과 예상 테이블·열 타입·PK·`STRICT`·필수 JSON 및 WorldState `CHECK`를 확인한다. 유효한 행을 그대로 둔 채 요구 제약만 제거한 파일을 거부해야 한다. 검사한 SQL 키와 실제 JSON 필드를 대조한 뒤 Canonical 데이터로 복원한다.
4. 공통 검증기가 DB 헤더·Manifest 요청·복원 상태의 불변 조건·모델별 논리 건수·실제 물리 건수·DB 크기를 대조한다. 복원한 Canonical 상태의 해시가 원본·DB 헤더·Manifest와 같아야 한다. JSON 텍스트, 머리말 값, 원본 객체는 복원 해시 계산을 대신할 수 없다.

## 5. 파일 변경 범위

| 대상 | 변경 |
| --- | --- |
| `Assets/01.Scripts/Builder/FormatBuilder/SqliteDocumentV2FormatBuilder.cs` | SQLite Document v1 전용 `IV2FormatBuilder` 추가 |
| `Assets/01.Scripts/Data/Mapping/SqliteDocumentMapper.cs` | SQLite JSON 변환과 타입 검사 추가. Canonical 필드 매핑은 기존 Mapper 재사용 |
| `Assets/01.Scripts/Builder/V2DatasetBuilder.cs` | `CreateBuilder`에 새 조합 등록. 기존 공통 발행·검증 흐름 재사용 |
| `Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs` | 기존 선택 목록과 안내에 `(SQLite, Document)`만 추가 |
| `Assets/01.Scripts/Editor/ResearchDataPhase31Validation.cs` | 신규 배치 검증 진입점 `RunPhase31` 추가 |
| `Assets/01.Scripts/Editor/ResearchDataPhase3Validation.cs` | `RunSupport`에서 SQLite Document를 지원 목록으로 옮긴다. 기존 두 조합의 스키마·무결성·발행 회귀는 유지한다. 경계 fixture 공유가 필요하면 접근 범위만 좁게 조정한다. |

새 Unity 파일의 `.meta`를 포함하고 기존 GUID를 보존한다. 기존 `RelationalMapper`·`DocumentMapper` 및 두 Builder를 변경해야 하는 경우, 재사용에 꼭 필요한 최소 변경과 기존 저장 형식에 영향이 없음을 보고한다.

## 6. 완료 검증 및 인계

| 확인 | 통과 조건 |
| --- | --- |
| S100 기본 매트릭스 | Seed 42, C1~C3 × FixedV1/WeightedV1의 SQLite Document 6개를 실제 파일로 발행한다. 각 요청의 같은 Canonical 결과를 기존 SQLite Relational·LiteDB Document에도 전달하고, 최종 파일을 재개방한 세 조합의 DatasetId·해시·논리 건수가 같아야 한다. 새 조합의 물리 행 수와 DB 바이트를 기록한다. FixedV1 S100/C2·C3은 §16.3 기준 해시도 대조한다. |
| 손으로 만든 fixture | `ResearchDataValidation.BuildFixture`의 C1~C3 및 Phase 3 `BoundaryFixture`를 사용한다. 소규모 fixture는 SQLite Document Builder 직접 쓰기·닫기·읽기로 검증하며 Scale 요건이 있는 `V2DatasetBuilder.Build`는 생성 데이터에 사용한다. 비연속 Entity·Inventory 키와 소유자, `long.MinValue`/`long.MaxValue`, 50억 Tick, 상위 비트 PRNG, 유한 실수·정확한 좌표, false/0/부재, null/빈 문자열/공백/유니코드·날짜 모양 문자열을 확인한다. |
| 실제 파일 SQL 접근 | `SqliteNativeConnection`과 sqlite-net의 읽기 전용 연결에서 같은 파일을 열어 PK·HP를 검증한다. `json_type`으로 Boolean·배열·누락과 null을 확인하고, `json_each`로 인벤토리 원소 수 또는 첫 키를 Canonical 데이터와 대조한다. |
| 변조 및 실패 | 별도 복제본에서 잘못된 JSON·중복 키·필수 키 누락·문자열 정수·범위 초과·수치 Boolean·고립 surrogate·SQL PK와 JSON `_id` 불일치·복합 키 불일치·8바이트가 아닌 WorldState BLOB을 각각 거부한다. 실제 JSON 값만 타입과 불변 조건을 만족하는 다른 값으로 수정한 경우 공통 검증에서 `Hash` 실패가 나야 한다. 제약 누락과 유효하지 않은 역변환은 `ReadBack` 또는 SQL 제약으로, 고아 참조는 Canonical 검증으로 검출한다. |
| Manifest와 DB 대조 | 복제본에서 Manifest의 Seed, 물리 행 수, DB 크기를 하나씩 바꿔 각각 `Manifest`, `Counts`, `Size` 검증에서 거부되는지 확인한다. 정상 파일의 원본 논리 Manifest에 물리 필드가 추가되지 않는지도 확인한다. |
| 발행과 메뉴 | 쓰기 중 및 발행 직전 취소, 최종 경로 충돌에 기존 파일이 보존되고 staging이 남지 않는지 확인한다. Editor의 SQLite + Document 선택이 한 조합을 반환하고 기존 두 조합을 계속 선택할 수 있는지 확인한다. |

Unity `6000.3.14f1`에서 `-batchmode -nographics -projectPath <격리 프로젝트> -executeMethod <진입점> -logFile <로그>`로 아래 메서드를 각각 실행한다. 성공 배치는 종료 코드 0과 실패 0을 기록한다. Phase 3의 지원 조합 검사가 갱신되므로 이전 통과 건수와 같을 필요는 없다.

- `ResearchDataPhase31Validation.RunPhase31`
- `ResearchDataPhase3Validation.RunPhase3`
- `ResearchDataPhase2Validation.RunPhase2`
- `ResearchDataValidation.RunPhase1`

인계 보고에 변경 파일, SQLite 런타임 버전과 JSON 함수 확인 결과, S100 6개 신규 묶음의 ID·해시·논리/물리 건수·크기, 배치별 로그 경로·통과/실패·종료 코드, 미실행 항목을 남긴다. S1K·S10K·S100K의 신규 조합을 포함한 Seed 42 전체 144개 검증은 §19의 Phase 3.7에 남는다. A안·V1 및 이미 존재하는 V2 출력이 작업 전후 동일한지도 확인한다.
