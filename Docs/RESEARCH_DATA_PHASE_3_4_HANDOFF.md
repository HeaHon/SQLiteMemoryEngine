# Phase 3.4 구현 지시서 — SQLite Sparse

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §9.3~9.4, §16.3~16.5, §17, §19다. 작업 전 [AGENTS.md](../AGENTS.md), [README.md](../README.md), [CLAUDE.md](../CLAUDE.md), Git 작업 트리와 인덱스를 확인한다. Phase 3.3은 Unity `6000.3.14f1`에서 105개를 통과했다. Seed 42 S100 여섯 요청의 메모리 왕복 해시와 모델별 건수가 기준과 일치했고, 기본 모델 이름 목록의 쓰기가 차단되어 기존 Relational Mapper의 테이블·열·SQL이 보존됨을 검증했다. [Phase 3.3 배치와 기준](RESEARCH_DATA_DESIGN.md#165-unity-배치-검증)

## 1. 범위와 발행 계약

- `IV2FormatBuilder`를 구현하는 `SqliteSparseV2FormatBuilder`를 추가하고 `V2DatasetBuilder.CreateBuilder`에 `(SQLite, Sparse)`를 등록한다. `Build`와 `VerifyPublished`의 공통 발행 경로를 쓴다. 새 조합의 첫 `StorageSchemaVersion`은 `1`로 둔다. 논리 SchemaVersion, GeneratorVersion, CanonicalHashFormatVersion, DatasetId 규칙과 해시 형식은 유지한다.
- 기존 V2 Editor의 Shape 선택에 `Sparse` 플래그와 SQLite 조합만 추가한다. `SQLite + Sparse`는 한 조합, `LiteDB + Sparse`는 빈 선택, 전체 선택은 다섯 조합이다. 지원 안내도 갱신한다. 분포 다중 선택, 전체 매트릭스 생성과 별도 검증 UI는 Phase 3.6 범위다.
- 경로는 `<outputRoot>/V2/SQLite/Sparse/<RuntimeScale>/<DatasetId>/GameData_V2_<RuntimeScale>_<Complexity>_Sparse.{db,manifest.json}`이다. 기존 버전의 Relational·Document 경로와 물리 스키마를 유지한다. 검증에 사용할 DB와 Manifest는 격리 프로젝트와 짧은 임시 출력 루트에서만 발행·복제·변조한다.
- 기존 A안, V1 메뉴·생성기·쿼리·데이터, `Assets/StreamingAssets`의 기존 V2 발행물과 `.meta`를 보존한다. 신규 Unity 스크립트의 `.meta`는 Unity로 만들고 기존 GUID와 사용자가 준비한 스테이징을 유지한다. LiteDB Sparse는 계속 `Unsupported`다. Phase 3.5 이후, 144개 전수 발행, 런타임 연구 및 병합은 범위 밖이다.

## 2. 저장 구조

| 구성 | 파일 계약 |
| --- | --- |
| 헤더 | `RelationalMapper.ArtifactMeta` DDL과 헤더 행 계약 재사용. `v2_artifact_meta` 한 행, `id=1`, `Format=SQLite`, `Shape=Sparse` |
| 기본 모델 22개 | `SparseMapper.BaseTableNames` 순서로 기존 Relational의 이름·열·DDL을 재사용한다. 의존 순서, 복합 PK·FK·UNIQUE, `STRICT`를 유지한다. C1/C2 비활성 모델의 테이블도 생성하고 행 목록은 비워 둔다. |
| Typed EAV | `v2_entity_attribute`를 아래 Sparse 전용 정의로 생성한다. C3 속성 하나를 한 행으로 기록한다. C1/C2에는 빈 테이블을 둔다. |

기본 테이블 정의는 Relational에서 내부적으로 가져온다. Sparse의 공개 API에는 읽기 전용 이름 목록 계약을 유지하고, `RelationalMapper.DataTables`나 그 열 배열을 수정하지 않는다. EAV는 같은 논리 모델명 및 물리 건수 키를 사용하고 저장 열은 아래 계약을 따른다. 초기 스키마에 EAV 보조 인덱스를 추가하지 않는다. 엔티티별 읽기는 복합 PK의 첫 열을 사용한다.

```sql
CREATE TABLE v2_entity_attribute (
    entity_id    INTEGER NOT NULL CHECK (entity_id BETWEEN 1 AND 2147483647),
    attribute_id INTEGER NOT NULL CHECK (attribute_id BETWEEN 1 AND 2147483647),
    value_type   INTEGER NOT NULL CHECK (value_type IN (0, 1, 2, 3)),
    int_value    INTEGER,
    real_value   REAL,
    text_value   TEXT,
    bool_value   INTEGER,
    PRIMARY KEY (entity_id, attribute_id),
    FOREIGN KEY (entity_id) REFERENCES v2_entity_state (entity_id),
    CHECK (
        (value_type = 0 AND int_value IS NOT NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL)
        OR (value_type = 1 AND int_value IS NULL AND real_value IS NOT NULL
            AND real_value BETWEEN -1.7976931348623157e308 AND 1.7976931348623157e308
            AND text_value IS NULL AND bool_value IS NULL)
        OR (value_type = 2 AND int_value IS NULL AND real_value IS NULL AND text_value IS NOT NULL AND bool_value IS NULL)
        OR (value_type = 3 AND int_value IS NULL AND real_value IS NULL AND text_value IS NULL
            AND bool_value IS NOT NULL AND bool_value IN (0, 1))
    )
) STRICT
```

| 태그 | SQLite 활성 열 | Sparse 값 |
| --- | --- | --- |
| `0` Integer | `int_value`의 INTEGER, 부호 있는 64비트 | `long` |
| `1` Real | `real_value`의 REAL, 유한 Double | `double` |
| `2` Text | `text_value`의 TEXT, 빈 문자열 포함 | `string` |
| `3` Boolean | `bool_value`의 INTEGER, `0` 또는 `1` | `bool` |

- 활성 슬롯 하나만 채우고 다른 세 열은 SQL `NULL`로 둔다. SQLite의 `CHECK`가 결과 `NULL`을 통과시킬 수 있으므로 활성 열의 `IS NOT NULL`과 비활성 열의 `IS NULL`이 모두 필요하다. 값 `0L`, `0d`, `false`, 빈 문자열은 각각 행으로 남는다. 키가 없으면 행이 없고 활성 `NULL`은 거부한다. `FromSparse`가 기존 Canonical 비활성 슬롯을 0 또는 `null`로 복원한다.
- 양수 Int32 복합 키, FK와 실제 Entity 존재를 보존한다. 같은 Attribute ID를 다른 Entity가 사용하는 것은 유효하다. 예약 키 `EntityAttribute.LootTableAttributeId=5`의 양수 Int32 Integer 및 LootTable 그룹 존재, C1/C2 가변 속성 금지와 기타 모델의 논리 참조는 `SparseMapper.FromSparse`와 기존 Canonical 검증기로 확인한다. 생성기 전용 키 목록이나 Entity당 8개 규칙은 일반 읽기 유효성에 사용하지 않는다.
- 적재된 SQLite 저장 클래스와 값으로 타입을 판정한다. `Convert.*`나 SQL 텍스트 숫자 파싱을 통해 타입 오류를 숨기지 않는다. SQLite affinity가 손실 없이 저장 타입을 맞추는 SQL 입력 표기는 검증 기준과 구분한다. Tick은 `long`, 기본 정수 필드는 범위를 확인해 `int`, 기본 Boolean은 0/1에서 `bool`, 좌표는 기존 정확한 Single 규칙을 적용한다. `RandomState`는 little-endian 8바이트 BLOB을 유지한다. Text는 정상 Unicode·빈 문자열·앞뒤 공백을 그대로 왕복하고, 바이트 길이를 보존하는 바인딩·읽기를 사용한다. Canonical이 허용하는 내장 U+0000을 잘라내거나 잘못된 Unicode를 대체 문자로 복구하지 않는다. 기존 helper가 길이 또는 엄격 디코딩을 보장하지 않는 곳에는 Sparse 경로에 한정해 보완한다.

## 3. 쓰기와 실제 재개방 순서

1. `Write`는 `SparseMapper.ToSparse(data)`를 거쳐 원본 상태와 가변 값을 검증한다. 새 파일의 연결에서 트랜잭션 전에 `foreign_keys=ON` 적용을 확인하고 `journal_mode=DELETE`를 적용한다. 트랜잭션에서 헤더, 부모에서 자식 순서의 기본 행, EAV를 준비된 문장으로 삽입한다. 기존 배치 진행 콜백·취소 확인, 실패 롤백, statement 및 연결 해제를 보존한다. 공통 staging과 충돌 보호를 재사용한다.
2. 쓰기 연결을 닫고 `Read`가 실제 파일을 별도 `ReadOnly` 연결로 연다. `PRAGMA integrity_check`의 `ok`와 `PRAGMA foreign_key_check`의 빈 결과를 확인한다. 기본 22개·헤더·EAV의 컬럼 순서·선언형·nullability·PK/FK/UNIQUE·`STRICT` 및 EAV CHECK를 확인한다. 데이터가 유효한 상태에서 제약만 제거한 파일도 거부해야 한다. SQLite Document처럼 `sqlite_schema`를 쓰기와 같은 기대 DDL에서 비교하면 CHECK 누락까지 확인할 수 있다. 버전 1에 허용할 객체를 명확히 두고, 정상 PK/UNIQUE가 만드는 내부 인덱스를 허용한다. 헤더는 기존 읽기 계약으로 한 건을 파싱한다.
3. SQLite INTEGER의 `long`을 기본 행의 `int`·`bool`로 되돌리는 위치를 컬럼별로 명시한다. EAV는 `ORDER BY entity_id, attribute_id`로 읽고 태그·저장 클래스·활성/비활성 열 조합을 검사한 뒤 `SparseAttributeValue`를 만든다. 키를 추가할 때 중복을 진단하고 덮어쓰지 않는다. 기본 행과 EAV로 새 `SparseDataSet`을 만들어 `SparseMapper.FromSparse`에 전달한다. 원본 객체, 생성기 재호출 결과나 내부 헤더 해시를 복원 결과처럼 반환하지 않는다.
4. `V2ReadBack.PhysicalCounts`는 실제 읽은 행을 테이블별로 센다. 기대 건수는 `v2_artifact_meta=1`, 기본 22개는 해당 논리 모델 건수, `v2_entity_attribute=LogicalRecordCounts.EntityAttribute`이며 0건 테이블도 포함한다. 저장 수단은 달라도 기존 SQLite Relational 건수 매핑을 그대로 사용할 수 있다. `VerifyDb`와 `VerifyPublished`의 기존 요청·헤더·논리/물리 건수·분포·초기 PRNG·크기 검증을 재사용한다. 발행 전 staging 파일을 재개방하고 발행 후에는 DB와 Manifest를 다시 읽어 `CanonicalStateHash.Compute(restored)`를 원본 및 기준과 대조한다.

## 4. 검증 계획

| 검증 | 통과 조건 |
| --- | --- |
| S100 Seed 42 여섯 요청 | C1~C3 × FixedV1/WeightedV1을 공통 `Build`로 임시 발행하고 반환 뒤 `VerifyPublished`를 별도로 호출한다. 같은 요청의 기존 네 조합과 DatasetId·Canonical 해시·모델별 논리 건수가 같다. 기존 기준 해시 및 아래 건수를 대조하고 DB 본체의 실제 크기·물리 테이블별 건수를 확인한다. C1의 두 프로파일은 해시가 같아도 DatasetId와 경로는 다르다. |
| 수동·경계 fixture | `ResearchDataValidation.BuildFixture` C1~C3와 `ResearchDataPhase3Validation.BoundaryFixture`를 재사용한다. 비연속 Entity/Inventory ID, 복합 키, 50억 Tick, 상위 비트 PRNG, 정확한 좌표, HP 0/false, Int64 경계, `double.Epsilon`과 유한 최대 크기, 빈 문자열·공백·Unicode와 내장 U+0000을 확인한다. 초기 난수·건수 조건이 생성 요청과 다른 수동 fixture는 저수준 `Write` 후 연결을 닫고 `Read`로 검증한다. |
| 키 존재와 값 슬롯 | 같은 미예약 키로 부재·`Integer(0L)`·`Real(0d)`·`Boolean(false)`·`Text("")`를 각각 실제 파일에 저장한다. DB의 행 존재 여부, `typeof()`와 비활성 SQL NULL, Sparse 경유 후 Canonical 필드와 해시를 대조한다. 각 상태는 자기 원본 해시와 같고 다섯 해시는 서로 다르다. 같은 Attribute ID를 가진 별도 Entity의 행도 두 건을 유지한다. |
| 쓰기 제약 | EAV에 고아 Entity, 중복 키, 범위 밖 ID, 알 수 없는 태그, 활성 NULL/두 활성 값, 잘못된 저장 클래스, Boolean `2`, 비유한 Real을 시도해 거부를 확인한다. 기본 모델의 대표 FK도 확인한다. 부적합 타입은 SQLite가 합법적으로 affinity 변환하는 숫자 문자열과 구분한다. |
| 재개방 시 제약 누락 | 정상 발행물을 각 사례별 임시 루트로 복사한다. 유효한 기존 행을 보존하고 EAV PK, FK, STRICT, 활성/비활성 CHECK 중 하나씩 제거한 새 테이블 정의로 교체한다. EAV 컬럼 정의 변경이나 기본 테이블 제약 누락도 대표 사례를 둔다. `VerifyPublished`가 `ReadBack`에서 테이블/제약을 지적하는지 확인한다. `integrity_check`나 건수만으로 성공 판정하지 않는다. |
| 재개방 시 데이터 변조 | 제약을 우회해 만든 고아·잘못된 슬롯, C1/C2의 속성 행, 예약 키 5가 없는 LootTable 그룹을 가리키는 경우를 거부한다. 행 수와 스키마를 유지하고 유효한 EAV 값 하나만 바꾸면 `Hash`에서 실패해야 한다. 헤더 Shape 또는 버전, Manifest 요청, 건수·크기 변조를 기존 공통 단계에서 각각 검출한다. |
| 발행 보호 | 취소와 실패에 임시 출력을 정리하고, 동일 목적지 재빌드가 `Conflict`로 끝나 기존 DB·Manifest의 SHA-256이 같음을 확인한다. 성공·실패 후 journal/WAL/SHM 또는 staging 잔유물이 발행 경로에 남지 않아야 한다. 실제 SQLite 파일을 Native와 sqlite-net으로 각각 읽어 EAV 한 건 또는 엔티티별 건수를 확인한다. |

아래 값은 Phase 3.3에서 확인한 논리 해시·건수로부터 도출한 기대치다. SQLite Sparse 파일 검증에서 실측값을 별도로 기록한다.

| Complexity / 분포 | Master | Runtime | EAV 행 | 물리 행 합계(헤더 포함) | Canonical State Hash |
| --- | ---: | ---: | ---: | ---: | --- |
| C1 / FixedV1 | 5,600 | 201 | 0 | 5,802 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` |
| C1 / WeightedV1 | 5,600 | 201 | 0 | 5,802 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` |
| C2 / FixedV1 | 13,500 | 1,901 | 0 | 15,402 | `43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc` |
| C2 / WeightedV1 | 13,500 | 1,758 | 0 | 15,259 | `254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787` |
| C3 / FixedV1 | 19,800 | 3,851 | 800 | 23,652 | `8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd` |
| C3 / WeightedV1 | 19,800 | 3,708 | 800 | 23,509 | `afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca` |

물리 합계는 `Master + Runtime + 1`이다. EAV 행은 이미 Runtime 건수에 포함되므로 중복 가산하지 않는다.

## 5. 변경 대상과 인계 결과

| 대상 | 작업 |
| --- | --- |
| `Assets/01.Scripts/Builder/FormatBuilder/SqliteSparseV2FormatBuilder.cs` | Sparse 전용 DDL, 트랜잭션 쓰기·파일 재개방·물리 건수. 헤더와 준비된 문장·타입 읽기 helper를 재사용한다. |
| `Assets/01.Scripts/Data/Mapping/` | SQLite 전용 행 변환을 분리할 필요가 있으면 `SqliteSparseMapper.cs` 추가. `SparseMapper`의 검증 계약과 기존 Relational·Document 경로는 유지한다. |
| `Assets/01.Scripts/Builder/V2DatasetBuilder.cs`, `Builder/Editor/V2DBGenerator.cs` | 공통 Builder와 기존 V2 메뉴에 SQLite Sparse만 등록 |
| `Assets/01.Scripts/Editor/ResearchDataPhase34Validation.cs` | `ResearchDataPhase34Validation.RunPhase34` 배치와 위 성공·실패 검증 |
| `Assets/01.Scripts/Editor/ResearchDataPhase{33,32,31,3}Validation.cs` | SQLite Sparse `Unsupported` 및 Editor 전체 4개를 가정한 범위 검사만 현행 조합에 맞춘다. LiteDB Sparse `Unsupported` 검사, 기존 기준값과 스키마 격리 등 회귀 본문은 보존한다. |

Unity `6000.3.14f1`에서 아래 배치와 §16.5의 Phase 3.3·3.2·3.1·3·2·1 회귀를 격리 프로젝트에서 순차 실행한다. 직전 기준 통과 수는 각각 105·147·156·257·177·133개다. 범위 검사 갱신에 따라 건수가 달라지면 증감 이유를 기록한다.

```text
Unity -batchmode -nographics -projectPath "<격리 프로젝트>" -executeMethod ResearchDataPhase34Validation.RunPhase34 -logFile "<Phase 3.4 로그>"
```

변경 파일, 확정 DDL과 재사용 범위, 여섯 아티팩트의 DatasetId·재개방 해시·논리 및 물리 건수·DB 크기, 실패 단계, 배치별 통과·실패·종료 코드와 로그 경로를 보고한다. 기존 A안과 기존 저장 경로는 Git diff로, V1·V2 발행 파일은 전후 경로·SHA-256 목록으로 대조한다. 미실행 항목이 있으면 결과와 구분해 기재한다.
