# Phase 3.3 구현 지시서 — Sparse Mapper

기준은 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md)의 §6~§9, §16.3, §19다. 작업 전 Git 상태와 프로젝트 지침을 확인한다. Phase 3.2의 Unity 6000.3.14f1 검증은 Phase 3.2 147개, Phase 3.1 156개, Phase 3 257개, Phase 2 177개, Phase 1 133개 통과였다. Seed 42 S100 여섯 요청의 Canonical 해시는 네 가지 저장 조합에서 같았다. [AGENTS.md](../AGENTS.md) · [README.md](../README.md) · [CLAUDE.md](../CLAUDE.md) · [배치 기준](RESEARCH_DATA_DESIGN.md#165-unity-배치-검증)

## 1. 구현 범위

- 엔진에 독립적인 `CanonicalDataSet ↔ SparseDataSet` 메모리 매핑과 왕복 검증을 추가한다. `SparseMapper.ToSparse`와 `SparseMapper.FromSparse`가 일반 호출 경로다. 입력과 복원 상태는 기존 `CanonicalStateValidator`로 검증한다.
- 물리 저장은 SQLite Typed EAV의 Phase 3.4와 LiteDB 동적 필드의 Phase 3.5에서 구현한다. 이번 단계에서 `V2DatasetBuilder.IsSupported`와 V2 Editor의 지원 조합은 기존 네 개로 유지한다. 두 Sparse 저장 조합은 `Unsupported`다.
- 기존 A안, V1 Sparse 모델·생성기·메뉴, `Assets/StreamingAssets`의 기존 V1·V2 발행물, Canonical 모델·생성기·해시·Manifest 버전, 기존 Builder와 검증 동작을 보존한다. Phase 3.3 자체 검증은 메모리에서만 실행한다. 기존 단계의 회귀 배치가 DB 파일을 사용하는 경우 격리 프로젝트와 그 배치의 임시 출력 루트를 사용한다.

## 2. 필수 필드와 가변 속성

| 구성 | 메모리 계약 |
| --- | --- |
| Complexity | 유효한 `DataComplexity` 한 값. 복원한 Canonical 데이터셋에서 유지한다. |
| 기본 모델 | `RelationalMapper.DataTables` 중 `v2_entity_attribute`를 제외한 22개 모델의 행을 테이블명과 정해진 컬럼 순서로 보존한다. Master 12종, Entity·Transform·WorldState, C2의 Inventory·Equipment·Status, C3의 Skill·Quest·Relation·PartyMember를 모두 다룬다. 비활성 모델은 명시적인 빈 행 목록으로 표현한다. |
| 가변 속성 | `EntityId → (AttributeId → SparseAttributeValue)` 형태로 C3 `EntityAttribute`를 보존한다. 값 항목은 `AttributeValueType`과 활성 값 하나를 갖는다. Entity ID와 속성 ID는 양수이며 `(EntityId, AttributeId)`가 유일해야 한다. |

- 필수 상태는 `EntityState`의 ID·정의·타입·레벨·HP/MP·공방·`IsAlive`, `TransformState`의 소유 Entity·Zone·좌표, 단일 `WorldState`의 Tick·Turn·PRNG·다음 ID 전체다. Entity마다 Transform 한 행을 요구한다. 필수 행의 필드가 빠지거나 타입이 어긋나면 거부한다. 값 `0`인 HP·MP·좌표와 값 `false`인 `IsAlive`도 상태에 포함된다.
- 가변 속성의 식별자는 이름이나 엔티티 목록 위치 대신 Canonical의 숫자 ID를 사용한다. §9.3의 표시 이름과 생성기의 타입별 키 배열은 예시 및 생성 규칙이다. 생성기가 C3에서 공통 키 1~4를 넣고 엔티티별 8개를 만드는 동작은 유지하되, Mapper는 그 개수나 키 목록을 유효성 조건으로 추가하지 않는다. Canonical 검증이 허용하는 다른 양의 ID도 왕복한다.
- 예약 키 `EntityAttribute.LootTableAttributeId`(5)는 기존 검증기와 같이 양의 Int32 범위인 Integer 값으로 실제 LootTable 그룹을 가리켜야 한다. C1·C2의 가변 속성 항목은 0건이며 C3의 유효한 엔티티에는 가변 키가 없을 수 있다. 존재하지 않는 Entity를 가리키는 속성이나 중복 복합 키는 거부한다. 키의 유일성을 검사하기 전에 인덱서 대입으로 중복을 덮어쓰지 않는다. [Canonical 검증기](../Assets/01.Scripts/Data/Canonical/CanonicalStateValidator.cs) · [타입별 생성 규칙](../Assets/01.Scripts/Builder/CanonicalDataGenerator.cs)
- 기본 모델을 행으로, 가변 속성을 소유자별 키로 표현하는 것은 Phase 3.3의 메모리 계약이다. Phase 3.4·3.5에서 같은 구조를 각 엔진의 물리 구조로 연결한다. SQLite 컬럼명·BSON 필드명, 인덱스 및 물리 건수 계약은 해당 단계에 둔다.

## 3. 타입·존재 여부 계약

변환 전에 원본 `EntityAttribute`의 활성·비활성 슬롯을 검증한다. 비활성 슬롯에 잘못 들어간 값을 투영 과정에서 조용히 제거하면 안 된다. Sparse 항목은 태그에 맞는 타입의 활성 값 하나만 전달한다. 복원할 때 기존 Canonical 규칙대로 비활성 숫자 슬롯은 0, 비활성 문자열 슬롯은 `null`로 채운다.

| 가변 속성 태그 | Sparse 값 | Canonical 복원 |
| --- | --- | --- |
| `Integer` | 정확히 `long`. `0L`, 음수, `long.MinValue`·`long.MaxValue` 포함 | `(IntValue=값, RealValue=0d, TextValue=null)` |
| `Real` | 유한 `double`. `0d`와 `double.Epsilon` 포함 | `(0L, 값, null)` |
| `Text` | null이 아닌 `string`. 빈 문자열·앞뒤 공백·날짜 모양 텍스트·유니코드 보존 | `(0L, 0d, 값)` |
| `Boolean` | 정확히 `bool`. `false`도 존재하는 값 | `(값 ? 1L : 0L, 0d, null)` |

- 속성 키가 없으면 행이 없다. 키가 있으나 항목 또는 활성 값이 `null`이면 현재 Canonical이 표현할 수 없는 상태로 거부한다. 특히 `Text(null)`을 `Text("")`나 키 누락으로 바꾸지 않는다. 정수의 `TextValue=null`은 비활성 슬롯이므로 유효한 정수 행이다. 필수 값 누락이나 명시적 `null`도 기본값으로 채우지 않는다.
- 동일한 키의 `Integer(0L)`, `Real(0d)`, `Boolean(false)`, `Text("")`와 키 누락을 각각 다르게 복원한다. `Boolean(0L)`, `Integer(false)`, `Real("0")`, 유효하지 않은 타입 태그·비유한 실수·고립 UTF-16 surrogate를 거부한다. 속성 존재는 `TryGetValue`처럼 키를 검사해 결정한다. 문자열로 바꿔 숫자를 다시 읽거나 숫자 0을 false로 추측하지 않는다.
- 기본 행 타입은 기존 관계형 Mapper의 컬럼 계약을 따른다. `RelationalMapper.ToRows`의 `int`·`bool`은 `FromRows`가 요구하는 행 형태로 바꿀 때만 `long`과 0/1을 사용한다. Tick은 Int64, PRNG 상태는 정확히 8바이트 little-endian, 좌표는 IEEE Single의 정확한 값으로 복원한다. C# 문자열의 잘못된 UTF-16은 해시 이전에 실패로 처리하고 정상 Unicode 표기는 보존한다. `-0/+0` 해시 정규화는 기존 `CanonicalStateHash`에 맡긴다. [Canonical 상태 해시](../Assets/01.Scripts/Data/Canonical/CanonicalStateHash.cs)

## 4. 매핑 경로와 변경 대상

1. `ToSparse`는 원본을 검증하고 `RelationalMapper.ToRows`에서 기본 22개 모델의 행을 만든다. `EntityAttribute`는 행 테이블에서 제외하고 소유자별 가변 키로 옮긴다. 원본 `CanonicalDataSet`, 가변 레코드 객체 또는 변경 가능한 배열을 그대로 보관하지 않는다.
2. `FromSparse`는 모델 목록과 행·필드의 필수 조건, 가변 키·소유자·태그·실제 값 타입을 검사한다. 유효한 가변 값을 `v2_entity_attribute`의 Canonical 슬롯 형태로 되돌린 뒤 기존 `RelationalMapper.FromRows`로 새 Canonical 상태를 복원한다. 복원 직후 검증기로 키·참조·상태 조건을 다시 대조한다. 오류는 모델/Entity ID와 필드/Attribute ID가 드러나게 보고한다. [공통 관계형 매핑](../Assets/01.Scripts/Data/Mapping/RelationalMapper.cs)
3. 엔진별 타입, 상태 해시·건수·원본 객체를 Sparse 표현에 넣지 않는다. 테스트는 역변환한 데이터에서 `CanonicalStateHash.Compute`와 기존 논리 건수 집계를 직접 호출한다.

| 변경 대상 | 역할 |
| --- | --- |
| `Assets/01.Scripts/Data/Mapping/SparseMapper.cs` | Sparse 표현과 양방향 Mapper. 타입이 커져 독립 파일이 필요하면 같은 폴더에 둔다. |
| `Assets/01.Scripts/Editor/ResearchDataPhase33Validation.cs` | `ResearchDataPhase33Validation.RunPhase33` 메모리 검증 진입점 |
| 신규 스크립트의 `.meta` | Unity가 만든 GUID를 포함한다. 기존 파일의 GUID는 보존한다. |

기존 Model·Validator·생성기·Builder·Query Engine·Menu는 재사용 대상으로 둔다. Mapper 공유를 위해 기존 코드를 바꿔야 하면 변경 이유와 영향 범위를 먼저 확인한다.

## 5. 완료 검증과 Claude Code 보고

| 검증 | 통과 조건 |
| --- | --- |
| Phase 1의 C1~C3 수동 fixture | 원본과 `Canonical → Sparse → Canonical`의 상태 해시 및 모델별 논리 건수가 일치한다. C1·C2에는 가변 항목이 0건이며 비활성 모델도 복잡도에 맞게 비어 있다. |
| Phase 3 경계 fixture | `ResearchDataPhase3Validation.BoundaryFixture`를 재사용해 비연속 Entity·Inventory ID, 복합 키와 소유자, Int64 경계, 50억 Tick, 상위 비트 PRNG, 정밀 좌표, 0 HP·false, 빈 문자열·공백·한글·보조 평면 문자를 확인한다. `double.Epsilon`과 날짜 모양 문자열도 포함한다. |
| 존재 여부 | 예약되지 않은 같은 Attribute ID에서 부재·`Integer(0L)`·`Real(0d)`·`Boolean(false)`·`Text("")`를 각각 만들고 확인한다. 각 복원 값과 Canonical 해시는 자기 원본과 같아야 하며 다섯 상태의 해시는 서로 달라야 한다. `Text(null)`과 null 항목은 역변환 실패를 확인한다. |
| 순서·독립성 | 엔티티·속성 키의 입력 열거 순서를 바꿔도 동일 논리 상태의 해시는 같다. Sparse 변환 후 원본의 변경 가능한 레코드 값을 바꿔도 이미 변환된 Sparse 데이터와 독립적으로 복원한 결과에는 영향이 없어야 한다. 동일 속성 ID를 서로 다른 Entity가 사용하는 경우 둘을 모두 보존한다. |
| 실패 | 필수 행·필드 누락, 예상 밖 모델, 열 수·타입 오류, WorldState 두 건, Entity당 Transform 중복, 고아 Entity, 중복 속성 키, C1/C2 가변 속성, 태그/활성 타입 불일치, 잘못된 비활성 슬롯, 비유한 실수, 잘못된 UTF-16, 키 5의 잘못된 타입 또는 없는 LootTable 그룹을 거부한다. 올바른 가변 값 하나만 바꾸면 복원해 계산한 해시는 달라져야 한다. |
| Seed 42 기준 상태 | S100 C1~C3 × FixedV1/WeightedV1 여섯 요청을 메모리에서 생성해 왕복한다. 논리 Manifest 건수 및 원본·복원 해시를 대조하고, Phase 3.2에서 검증한 아래 해시와 일치해야 한다. 파일 발행이나 DB 재개방은 새 배치의 검증 항목에 포함하지 않는다. |

| Complexity | FixedV1 Canonical State Hash | WeightedV1 Canonical State Hash |
| --- | --- | --- |
| C1 | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` | `f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d` |
| C2 | `43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc` | `254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787` |
| C3 | `8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd` | `afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca` |

Unity 6000.3.14f1에서 `-batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase33Validation.RunPhase33 -logFile <로그>`로 새 배치를 실행한다. 기존 Phase 3.2·3.1·3·2·1 진입점은 설계서 §16.5의 회귀 절차를 따른다. 변경 파일, 매핑 계약, 여섯 왕복 해시와 건수, 실패 검증 결과, 배치별 로그·종료 코드, 미실행 범위를 보고한다. 기존 A안 소스는 Git으로, V1·V2 발행 파일은 작업 전후 경로·SHA-256 목록으로 비교해 보존을 확인한다.
