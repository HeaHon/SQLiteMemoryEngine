# Phase 3.5 구현 지시서 — LiteDB Sparse

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §9.3~9.4, §16.3~16.5, §17, §19다. 작업 전 [AGENTS.md](../AGENTS.md), [README.md](../README.md), [CLAUDE.md](../CLAUDE.md), Git 작업 트리와 인덱스를 확인한다. Unity `6000.3.14f1`에서 Phase 3.4의 168개 검증이 통과했다. SQLite Sparse로 발행한 Seed 42 S100 여섯 파일의 재개방 해시와 건수는 기존 조합과 일치했다. 이번 단계는 같은 논리 데이터를 LiteDB의 동적 속성 문서로 저장한다. [배치 기준](RESEARCH_DATA_DESIGN.md#165-unity-배치-검증)

## 1. 범위와 발행 계약

- `LiteDbSparseV2FormatBuilder : IV2FormatBuilder`를 추가하고 `V2DatasetBuilder.CreateBuilder`와 기존 V2 Editor 선택 목록에 `(LiteDB, Sparse)`를 등록한다. `LiteDB + Sparse` 및 `SQLite + Sparse`는 각각 한 조합, `LiteDB + All Shapes`는 세 조합, 전체 선택은 여섯 조합이다. 기존 `Shapes.Sparse` 플래그와 생성 흐름을 재사용한다.
- 새 조합의 첫 `StorageSchemaVersion`은 `1`이다. 경로는 `<outputRoot>/V2/LiteDB/Sparse/<RuntimeScale>/<DatasetId>/GameData_V2_<RuntimeScale>_<Complexity>_Sparse.{db,manifest.json}`이다. `Build`·`VerifyPublished`, 논리 SchemaVersion, GeneratorVersion, CanonicalHashFormatVersion, DatasetId와 해시 형식을 재사용한다.
- 기존 A안, V1 메뉴·생성기·쿼리·데이터, 기존 V2 다섯 조합의 스키마·경로·버전 및 `Assets/StreamingAssets`의 발행 파일과 `.meta`를 보존한다. 사용자의 기존 스테이징과 GUID를 유지한다. 시험용 발행·재개방·복제·변조는 격리 프로젝트와 짧은 임시 출력 루트에서만 수행한다. 새 Unity 스크립트의 `.meta`는 Unity로 만든다.
- 분포 다중 선택과 도구 확장은 Phase 3.6, 144개 전수 발행·검증은 Phase 3.7 범위다. 이번 단계는 연구 런타임·벤치마크와 병합을 포함하지 않는다.

## 2. 컬렉션과 동적 필드 구조

| 구성 | BSON 저장 계약 |
| --- | --- |
| 헤더 | `v2_artifact_meta`의 문서 한 건, Int32 `_id=1`. 기존 `DocumentMapper.HeaderDocument`의 필드 및 타입 계약을 사용한다. 내부 헤더의 `Format=LiteDB`, `Shape=Sparse`를 Manifest와 대조한다. |
| 기본 모델 22종 | `SparseMapper.BaseTableNames`의 이름을 사용하며 각 행은 LiteDB Relational과 동일한 평면 문서 구조로 저장한다. Master 12종 및 Entity·Transform·WorldState와 C2/C3 관계 모델의 문서 수·키를 유지한다. 엔진이 물리적으로 만들지 않은 빈 컬렉션은 읽기와 Manifest에서 0건으로 기록한다. |
| `v2_entity_state` | 기존 평면 Entity 필드에 필수 `attributes` BSON Document 하나를 추가한다. 가변 속성의 소유자는 상위 문서의 `entity_id`와 일치하는 `_id`로 결정한다. Transform·Inventory·Equipment 등은 기존 모델별 컬렉션에 유지한다. |
| `attributes` | `AttributeId → BSON 스칼라` 형태의 동적 필드. C1·C2는 빈 Document가 필수이며 C3도 속성이 없으면 빈 Document를 쓴다. 별도 `v2_entity_attribute` 컬렉션은 생성하지 않으며, 읽기에서 발견하면 거부한다. |

필드명은 `a_`와 양의 Int32 Attribute ID의 ASCII 10자리 십진수(`D10`, `InvariantCulture`)를 연결한다. 키 5는 `a_0000000005`, `int.MaxValue`는 `a_2147483647`이다. 읽을 때 접두어·길이·ASCII 숫자·양수 Int32 범위를 검사하고, 다시 직렬화한 이름과 `Ordinal`로 대조한다. 대소문자 별칭, 폭이 다른 숫자, 부호·공백·유니코드 숫자, 0과 범위 초과를 거부한다. 값은 BSON 타입으로 구분하며 별도 `value_type`이나 비활성 슬롯을 쓰지 않는다. 예를 들어 경계 fixture의 다음 C# 표현은 `attributes` 하위 문서의 네 BSON 타입을 보여 준다.

```csharp
new BsonDocument
{
    ["a_0000000077"] = new BsonValue(0L),
    ["a_0000000078"] = new BsonValue(0d),
    ["a_0000000079"] = new BsonValue(false),
    ["a_0000000080"] = new BsonValue("")
}
```

| 논리 타입 | 허용하는 BSON 타입 | 읽기 계약 |
| --- | --- | --- |
| Integer | `Int64` | `long`의 전 범위를 보존한다. `Int32`로 저장된 같은 숫자는 거부한다. |
| Real | `Double` | 유한 `double`만 허용한다. IEEE 경계값을 보존하고 ±0 해시 정규화는 기존 Canonical 규칙을 따른다. |
| Text | `String` | 빈 문자열, 앞뒤 공백, Unicode 및 내장 U+0000을 보존한다. UTF-16 고립 surrogate는 해시·쓰기에 앞서 거부한다. |
| Boolean | `Boolean` | `false`도 존재하는 값이다. 숫자 0/1로 변환하지 않는다. |

- 속성 부재는 키 없음이다. 명시적 BSON `Null`, `Decimal`, `Int32`, `Binary`, `DateTime`, `ObjectId`, 배열 및 Document는 가변 값으로 거부한다. `attributes` 자체의 누락·null·배열도 거부한다. 기본 객체·헤더의 필드 집합은 `Ordinal`로 대조하고, `v2_entity_state`에만 정확한 이름의 `attributes`를 허용한다. BSON 값의 실제 `Type`을 확인한 뒤 `As*`를 사용한다.
- 속성 소유권은 Entity 문서에서만 복원한다. `(EntityId, AttributeId)`가 유일해야 하며 다른 Entity의 같은 Attribute ID는 유효하다. 읽기에서 확인한 키를 `Add` 또는 중복을 확인하는 방식으로 등록한다. 후입 값으로 덮어쓰거나 키를 정규화하여 받아들이지 않는다. 생성기 전용 키 목록과 Entity당 8개 규칙은 일반 읽기 제약으로 사용하지 않는다.
- 예약 키 5는 BSON `Int64`이며 값이 양의 Int32 범위이고 해당 LootTable 그룹이 존재해야 한다. `SparseMapper.FromSparse`와 `CanonicalStateValidator`의 기존 규칙으로 검증한다. 그 외의 정상 속성은 값의 BSON 타입이 바뀌면 논리 타입도 바뀐다. 바뀐 BSON 타입 자체가 허용 범위라면 재개방은 역변환할 수 있으며, 발행 검증이 Canonical 해시 불일치로 검출해야 한다.

## 3. 기본 키·참조와 재사용 경계

- 기본 모델 컬렉션의 `_id` 정책은 LiteDB Relational과 같다. 단일 키는 양의 BSON `Int32`로 원래 키 필드와 일치한다. WorldState의 `id`와 `_id`는 `1`이다. 복합 키는 기존 `DocumentMapper.CompositeId`로 생성한 BSON `String`이며 구성 필드를 별도 BSON `Int32`로 보존한다. 구성 요소 순서는 `LiteDbRelationalMapper.KeyColumns`를 따르며 읽기에서 재계산한 `_id`를 타입과 `Ordinal` 값까지 비교한다. 예를 들어 `(1,23)`과 `(12,3)`은 각각 `00000000010000000023`, `00000000120000000003`이다.
- 존재하는 컬렉션은 유니크 `_id` 인덱스를 검증한다. `v2_equipment_state`에 문서가 있으면 `uq_instance_id` (`$.instance_id`, unique)도 필수다. LiteDB Relational의 `$indexes` 검사 규칙을 따른다. 동적 속성에 보조 인덱스를 추가하지 않는다. 다른 Shape의 컬렉션과 계약 밖 컬렉션·인덱스는 읽기에서 거부한다.
- LiteDB의 실제 문서를 모두 읽은 후 `SparseMapper.FromSparse`로 새 Canonical 상태를 만들고 기존 검증기로 참조를 확인한다. 대표 사례는 Entity의 정의, Entity당 Transform 한 건과 Zone 참조, 소유자 없는 Inventory·Status·Skill·Quest·PartyMember, 관계의 Source·Target, 장착자의 Inventory 소유권 및 동일 Inventory Instance 중복 장착, Master 연결, 예약 LootTable 키다. 엔진의 `_id` 인덱스와 별도로 논리 키 검증을 유지한다. Entity ID의 연속성이나 문서 열거 순서에 의존하지 않는다.
- 기본 행의 키·컬럼·평면 BSON 변환은 `LiteDbRelationalMapper`의 기존 변환을 재사용한다. 필요하면 행 입력용 내부 경계만 추출한다. 기존 `ToRows`는 Int32·Boolean을 `long`·0/1로 내보내므로 Sparse 경로에서는 원래 BSON 타입을 검증한 뒤 `SparseDataSet.Rows`가 요구하는 `int`·`bool`로 복원한다. Tick `Int64`, 좌표 `Double`에서 정확한 Single로의 검증, little-endian `Binary` 8바이트 PRNG, 문자열은 기존 계약을 유지한다. Entity는 `attributes`의 존재와 타입을 검증한 뒤 해당 필드만 제외한 평면부를 기본 변환에 전달한다.
- 헤더는 `DocumentMapper.HeaderDocument`·`HeaderFromDocuments`를 재사용하고 LiteDB Relational처럼 정확한 필드 집합도 확인한다. 허용되지 않은 스칼라·중첩 필드, 필수 필드 누락과 타입 불일치를 거부한다. 공유 helper가 필요하면 기존 발행물의 동작을 유지하는 최소 내부 변경으로 한정한다. Phase 3.3·3.4와 같이 기본 정의와 열 배열을 수정하지 않고, Sparse의 새 공개 API로 변경 가능한 테이블이나 컬럼 정의를 노출하지 않는다.

## 4. 쓰기·재개방·Manifest

1. `Write`는 `SparseMapper.ToSparse`로 원본과 가변 값을 파일 생성 전에 검증하고 기본 행·`attributes` 문서로 변환한다. LiteDB Direct 쓰기 연결과 단일 트랜잭션에서 명시적 `_id`로 `Insert`한다. 삽입 건수, 배치 취소·진행 콜백을 확인한다. 인덱스·문서 크기 등 저장 오류나 취소 시 롤백하고, 성공 시 커밋·체크포인트 후 연결을 해제한다. 공통 staging·기존 목적지 충돌 보호를 재사용한다.
2. 별도 `ReadOnly=true`, `ConnectionType.Direct` 연결로 파일을 연다. 실제 컬렉션·인덱스·헤더 및 BSON 문서를 읽고 입력 스키마를 검증한다. Entity별 `attributes`를 해석한 뒤 기본 22개 모델과 함께 새 `SparseDataSet`을 구성해 `SparseMapper.FromSparse`로 복원한다. 저장된 해시나 원본 객체를 복원 결과로 반환하지 않는다.
3. `V2ReadBack.PhysicalCounts`는 실제 읽은 문서를 헤더 포함 23개 컬렉션 키로 집계한다. 각 기본 모델 문서 수는 모델별 논리 건수와 일치하고, 헤더는 1건이다. `EntityAttribute`는 모델별 논리 건수에 포함된다. `PhysicalRecordCounts`에는 `v2_entity_attribute` 키를 기록하지 않는다. 기대 물리 합계는 `MasterTotal + RuntimeTotal - EntityAttribute + 1`이다. 휴면 컬렉션을 포함한 기대 건수 매핑은 기존 평면 형식의 사본을 사용해 해당 키만 제거할 수 있다.
4. 공통 `Build`는 staging에서 쓰기 연결이 닫힌 뒤 실제 DB를 열어 검증한다. 발행이 끝난 다음 `VerifyPublished`를 별도로 호출해 새 연결로 실제 파일과 Manifest를 대조한다. 두 검증 모두 복원 상태의 `CanonicalStateHash.Compute`를 사용한다. DatasetId, 요청 필드·버전·분포·초기 PRNG, 헤더, 모델별 논리·물리 건수와 실제 DB 크기를 공통 검증으로 확인한다.

## 5. 검증 계획

| 검증 | 통과 조건 |
| --- | --- |
| Seed 42 S100 여섯 요청 | C1~C3 × FixedV1/WeightedV1을 격리 루트에 `Build`한 뒤 별도로 `VerifyPublished`한다. 동일 요청의 기존 다섯 조합과 DatasetId·Canonical 상태 해시·모델별 논리 건수가 일치한다. 아래 물리 건수, 실제 `DataSourceSize`, 경로 및 버전을 확인한다. C1 두 분포는 해시가 같고 DatasetId와 경로가 다르다. |
| 수동·경계 fixture | Phase 1 C1~C3 fixture와 `ResearchDataPhase3Validation.BoundaryFixture`를 재사용하고, Phase 3.4의 `double.Epsilon`·유한 최대값·Int64 경계·내장 U+0000 사례를 포함한다. 비연속 ID, 50억 Tick, 상위 비트 PRNG, 정확한 좌표, HP 0/false, 빈 문자열·공백·한글·보조 평면 문자, `int.MaxValue` Attribute ID를 보존한다. 생성 Manifest 조건과 다른 fixture는 저수준 `Write`로 저장하고 연결을 닫은 뒤 `Read`한다. |
| 실제 문서 구조 | `v2_entity_state`의 `_id`·키 필드, 필수 `attributes`의 존재와 실제 `BsonType`, 대표 동적 필드 경로 `$.attributes.a_0000000077`의 값을 재개방한 문서에서 확인한다. 같은 미예약 키의 부재·`Int64(0)`·`Double(0)`·`Boolean(false)`·`String("")` 다섯 상태는 각 원본 해시와 일치하고 서로 다른 해시를 가져야 한다. 다른 Entity의 동일 속성 키와 순서가 바뀐 문서·필드도 검증한다. |
| 키·참조 실패 | 중복 `_id` 삽입, 잘못된 단일·복합 `_id` 타입·값, 양수 범위·이름 표기 위반, 필수 `attributes` 누락 또는 잘못된 타입, 계약 밖 필드·컬렉션, 잘못된 인덱스를 거부한다. C1/C2에 동적 속성을 넣거나, 소유자 없는 기본 모델·장착 소유권 위반·없는 LootTable 및 예약 키의 다른 BSON 타입을 넣으면 재개방 실패를 확인한다. |
| BSON·변조 실패 | `attributes`의 명시적 `Null`, 정수 `Int32`, Decimal, Binary, DateTime, 중첩 Document/Array, 비유한 Double 등 계약 밖 BSON 값을 실제 파일에서 거부한다. 값의 키·건수·타입을 유지한 유효 값 변경과 미예약 속성의 허용 BSON 타입 변경은 `Hash`에서 검출한다. 헤더에 추가 스칼라·중첩 BSON, 필수 헤더 필드 누락 및 타입 오류는 `ReadBack`에서, 유효 타입의 Shape·버전 불일치는 `Header`에서 실패시킨다. Manifest 요청·건수·크기 오류도 공통 검증 단계별로 확인한다. |
| 발행 보호 | 중간 쓰기 실패, 쓰기 중 취소, 발행 직전 취소, 동일 목적지 `Conflict`를 검증한다. 기존 DB와 Manifest의 SHA-256, 재개방 성공 여부를 전후 대조한다. staging 및 체크포인트 로그 잔유물이 발행 경로에 없어야 한다. 모든 변조는 정상 발행물을 임시 루트에 복사해 수행한다. |

아래 해시·논리 건수는 Phase 3.4의 실제 재개방 결과다. LiteDB Sparse 문서 수는 위 저장 구조에서 산출한 기대값이며 DB 크기는 Phase 3.5에서 측정한다.

| S100 / Seed 42 | Master | Runtime | 동적 속성(논리) | LiteDB Sparse 물리 문서 합계 | Canonical State Hash |
| --- | ---: | ---: | ---: | ---: | --- |
| C1 / FixedV1 | 5,600 | 201 | 0 | 5,802 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` |
| C1 / WeightedV1 | 5,600 | 201 | 0 | 5,802 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` |
| C2 / FixedV1 | 13,500 | 1,901 | 0 | 15,402 | `43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc` |
| C2 / WeightedV1 | 13,500 | 1,758 | 0 | 15,259 | `254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787` |
| C3 / FixedV1 | 19,800 | 3,851 | 800 | 22,852 | `8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd` |
| C3 / WeightedV1 | 19,800 | 3,708 | 800 | 22,709 | `afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca` |

## 6. 변경 대상과 인계 결과

| 대상 | 작업 |
| --- | --- |
| `Assets/01.Scripts/Builder/FormatBuilder/LiteDbSparseV2FormatBuilder.cs` | 트랜잭션·인덱스·체크포인트·실제 재개방·물리 건수 |
| `Assets/01.Scripts/Data/Mapping/LiteDbSparseMapper.cs` | 기본 모델 및 Entity 동적 BSON 필드 ↔ Sparse 행·값 매핑. `SparseMapper`와 공통 Canonical 검증을 사용한다. |
| `Assets/01.Scripts/Builder/V2DatasetBuilder.cs`, `Assets/01.Scripts/Builder/Editor/V2DBGenerator.cs` | 기존 Builder와 V2 Editor에 LiteDB Sparse 등록 |
| `Assets/01.Scripts/Editor/ResearchDataPhase35Validation.cs` | `ResearchDataPhase35Validation.RunPhase35` 새 배치 및 실제 파일 검증 |
| `Assets/01.Scripts/Editor/ResearchDataPhase{34,33,32,31,3}Validation.cs` | `LiteDB × Sparse` 미지원 및 5개 조합을 전제로 한 범위 검사만 갱신한다. SQLite Sparse 스키마 격리, LiteDB Relational 헤더, SQLite Document 언더플로를 포함한 기존 회귀 본문은 보존한다. |

Unity `6000.3.14f1`에서 아래 새 배치와 설계서 §16.5의 Phase 3.4·3.3·3.2·3.1·3·2·1 배치를 격리 프로젝트에서 순차 실행한다. 직전 통과 수는 각각 168·105·145·154·255·177·133개다. 지원 범위 검사를 갱신해 건수가 달라지면 이유를 기록한다.

```text
Unity -batchmode -nographics -projectPath "<격리 프로젝트>" -executeMethod ResearchDataPhase35Validation.RunPhase35 -logFile "<Phase 3.5 로그>"
```

변경 파일, 확정한 BSON 키·타입·컬렉션 계약과 재사용 범위, 여섯 DatasetId·재개방 해시·논리 및 물리 건수·DB 크기, 실패 단계와 배치별 통과·실패·종료 코드·로그를 보고한다. 기존 A안은 Git으로, V1·V2 발행 파일은 전후 경로·SHA-256 목록으로 대조하고 미실행 항목을 결과에 명시한다.
