# Phase 5 구현 지시서 — 연구 B Cold-Path 및 Mixed-Path

## 1. 구현 범위 및 착수 기준

- 기준 문서 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md) §12.4~12.6, §15~16, §19 Phase 5와 [README.md](../README.md), [AGENTS.md](../AGENTS.md).
- 기존 구현 [Phase 4 인계서](RESEARCH_B_PHASE_4_HANDOFF.md) 및 `Assets/01.Scripts/ResearchB/`의 실제 소스. Phase 4에서 검증한 H01~H10, Zone 단일 보조 인덱스, 쿨다운 0 쓰기 생략 계약을 유지한다.
- 참고 실험 [A·B·C 연구 설계 검증 보고서](RESEARCH_ABC_EXPERIMENT_REPORT.md) §3~4. Cold-Path 10개 연산, C3의 100명령 혼합 틱, 롤백 가능성을 검증했다. 해당 실험의 사전 계산 행 변경분, Python 기준 모델 및 LiteDB 검증 포함 타이밍은 프로토타입 증적이다. 정식 Phase 5에서는 각 엔진이 실제 게임 연산의 조회·조건 판단·변경을 수행해야 한다.
- Phase 5의 완료 범위는 B-C01~10, 공통 명령 추적, C1~C3 Mixed-Path 프로파일, 원자적 틱 트랜잭션, 측정·정합성 배치다. Phase 6의 영구 체크포인트·Undo/Redo·이력 저장은 후속 범위다.
- 데이터 입력은 기존 발행 Seed 42 / `RuntimeDefaultV1` / `FixedV1`의 `S100`, `S1K`를 기본으로 사용한다. Phase 3.7의 전수 데이터 발행 상태는 그대로 기록한다. V2 스키마·생성기·Format Builder·기존 V1/A안·발행 파일 및 GUID 보존. 신규 발행 데이터 생성이나 Git 병합은 이번 단계에서 실행하지 않는다.

### 구현 순서

1. 공통 Cold 명령·결과 계약과 기준 Collection 구현, 작은 수동 경계 fixture를 연결한다.
2. 기존 세션에 Cold 연산과 범위가 명확한 트랜잭션 기능을 추가한다. 우선 SQLite Relational Native/ORM과 LiteDB Document로 실제 조회·변경·복원까지 연결한다.
3. 나머지 SQLite/LiteDB Shape와 Optimized Collection을 완성한다. Cold로 생성·삭제한 상태를 동일 세션의 H01~H10에서 읽고 쓸 수 있게 한다.
4. 공통 Mixed Trace 및 PerTick 실행으로 확장하고 빠른 검증 매트릭스를 통과한다.

## 2. 공통 Cold-Path 계약

명령에는 연산별로 필요한 정규화된 입력 키와 값만 포함한다. 결과는 명시적 상태 코드와 정해진 타입·필드·순서를 갖는다. 기존 `HotCode`의 연산별 해석을 보존하고 Cold 결과에는 `Ok`, `NotFound`, `Rejected`, `AlreadyRewarded`, `RolledBack`, `Unsupported` 등을 구분한다. 실패 시 부분 갱신·ID 소모를 남기지 않는다. 부호 있는 수량·ID 증가·합산은 overflow를 검사하고, 합산 결과는 `Int64`를 사용한다.

| ID | 지원 | 입력·연산 및 결과 계약 |
| --- | --- | --- |
| B-C01 인벤토리 필터링 | C2~C3 | OwnerId, 최소 Rarity, 선택 ItemType을 받아 실제 소유 Inventory → ItemDefinition을 탐색한다. InstanceId, ItemId, Quantity, Durability, Rarity, ItemType을 InstanceId 오름차순으로 반환한다. 소유자 없음은 NotFound, 존재하지만 일치 항목 없음은 Ok+빈 결과다. |
| B-C02 아이템 검색·정렬 | C1~C3 | Master ItemDefinition에서 `Rarity >= min`, `RequiredLevel <= max`, 선택 ItemType을 적용한다. ItemId, Name, Rarity, RequiredLevel, Price를 `(Price, ItemId)` 오름차순으로 반환한다. 동가 정렬과 빈 결과를 보장한다. 기본 min=Rare, max=40. |
| B-C03 아이템 획득 | C2~C3 | OwnerId, ItemId, 양수 Quantity를 검증한다. `World.NextInventoryInstanceId`를 소비해 새 InventoryEntry(내구도 100)를 생성하며 기존 스택에 자동 병합하지 않는 규칙으로 고정한다. 새 InstanceId, Quantity, 증가된 NextId를 반환한다. 없는 소유자/아이템 및 수량·ID 오류는 원자적으로 거부한다. |
| B-C04 아이템 소비 | C2~C3 | OwnerId, InstanceId, 양수 소비량을 검증한다. Consumable만 소비하고 장착 중인 항목 및 수량 초과는 거부한다. 잔여량 양수면 갱신, 0이면 행·배열 항목 삭제. 반환은 InstanceId, 잔여량, 제거 여부. 소진 후 재요청은 NotFound. |
| B-C05 장비 교체 | C2~C3 | EntityId, SlotType, 소유 Inventory InstanceId를 검증한다. MainHand=Weapon, Body=Armor. 다른 슬롯·소유자에 장착된 Instance 및 잘못된 타입은 거부한다. 기존 슬롯을 교체하거나 신규 장착하고 이전·새 InstanceId를 반환한다. 동일 슬롯·동일 Instance는 Ok/무변경. 해제는 별도 명령 모드로 슬롯만 제거하며 Inventory는 유지한다. |
| B-C06 상태이상 추가/제거 | C2~C3 | 추가는 EntityId·StatusId·양수 Stacks·RemainingTicks와 StatusDefinition의 MaxStacks 합계를 검사하고 NextStatusInstanceId로 새 행을 만든다. 제거는 EntityId·InstanceId가 일치하는 행만 삭제한다. 존재하지 않거나 다른 소유자 또는 스택 초과는 무변경. 반환은 InstanceId, Stacks/잔여Ticks 또는 제거 여부, 필요한 NextId. |
| B-C07 파티 집계 | C3 | PartyId의 PartyMember → EntityState를 탐색한다. 실제 멤버 수, 생존 수, 전체 HP/MaxHP·MP/Attack/Defense 합을 Int64로 반환한다. 없는 파티는 Count=0, 합계=0으로 고정한다. |
| B-C08 퀘스트 완료·보상 | C3 | EntityId·QuestId·양수 Progress 증가량(이미 Completed이면 보상만 요청하는 명령 모드)을 입력한다. 정의의 RequiredProgress까지 증가 후 완료 시 Completed→Rewarded와 모든 QuestReward 보상을 C03 방식 새 Instance로 한 트랜잭션에 지급한다. 보상은 `(QuestId, ItemId)` 순으로 수행한다. 미완료는 진행도만 갱신하고 반환한다. Rewarded 재요청은 AlreadyRewarded·무변경. 보상 중간 실패는 상태와 지급된 행·NextId를 모두 복구한다. |
| B-C09 엔티티 생성·삭제 | C1~C3 | 생성은 DefinitionId, ZoneId, 유한 Single XYZ를 입력해 CharacterDefinition의 기본 스탯·타입, Level=1, 현재 HP/MP=최대값, Alive 규칙에 맞춰 Entity+Transform을 원자적으로 생성하고 NextEntityId를 증가시킨다. 삭제는 Entity 및 소속 Transform, Inventory, Equipment, Status, Skill, Quest, 양방향 Relation, PartyMember, Attribute의 존재하는 관련 행을 참조 순서에 맞춰 제거한다. 다른 Entity나 Master는 보존하고 ID 카운터는 재사용하지 않는다. 파티는 삭제 대상 멤버십만 제거하고 자동 승계 정책은 도입하지 않는다. 반환은 ID, 제거 행 수(모델별). 생성과 삭제는 각각 명령이며 새 Entity를 실제 H01/H03/H09로 조회한 후 삭제한다. |
| B-C10 월드 집계 | C1~C3 | 전체 Entity 수, 생존 수, HP/MP 합계, Zone별 Entity 수를 ZoneId 오름차순으로 반환한다. 0행은 합계 0. CurrentTick·CurrentTurn은 현재 WorldState에서 읽는다. 엔티티 사망은 Entity 삭제와 구분한다. |

위 규칙은 Phase 5 비교용 최소 게임 규약이다. Master 및 Runtime의 기존 타입, 키, 불변 조건은 `CanonicalStateValidator` 계약을 우선한다. 실제 명세의 모델과 충돌하는 경우 원인을 기록하고 Phase 5 프로토콜만 조정한다.

### 경계 fixture

- 양수 ID의 존재하지 않는 키, 빈 결과, 필터 포함 경계에서 정렬 동점, 없는 Owner, 잘못된 ItemType, 다른 소유자의 Instance를 확인한다. LiteDB 복합 키에 0을 넣는 식으로 저장소 키 계약을 위반하는 가짜 NotFound 테스트를 만들지 않는다.
- C03 성공 이후 H05/C01 등으로 조회하고, C04 수량 2→1→0(삭제) 및 재요청, 초과 소비를 검증한다. 실제 소모성 아이템으로 fixture를 구성한다.
- C05에서 MainHand/Body 장착·교체·해제·동일 Instance, 이미 다른 슬롯에 장착된 항목, 타입/소유자 오류를 검증한다. C06에서 최대 스택 합계 도달/초과, 잘못된 소유자 및 제거, H06의 만료를 확인한다.
- C08에서 진행도 미완료·완료·보상 지급·중복 요청과 보상 일부 지급 후 실패를 확인한다. 다중 보상 fixture는 유효한 별도 Canonical fixture에 두 개 이상의 보상을 구성해 사용한다.
- C09에서 단순 생성 및 실제 참조를 가진 기존 Entity 삭제를 C3에서 검증한다. 특히 장비→인벤토리 FK, 대상 Entity를 가리키는 다른 Document의 inbound Relation 제거, 파티·가변 속성 제거를 확인한다.
- 위 fixture는 메모리 Clone 또는 배치 보고 경로의 임시 DB로 만든다. 원본 발행물을 수정하지 않는다. 모든 fixture는 같은 Canonical을 사용하며 Validator를 통과해야 한다.

## 3. 공통 런타임 세션과 트랜잭션

필수 비교군은 기존 11개 경로다. Collection, Optimized Collection, SQLite Native·ORM 각각 Relational/Document/Sparse, LiteDB Relational/Document/Sparse. Shape별 물리 구조를 실제 사용하되 C# 두 기준군은 Canonical당 한 번 실행한다.

### 기존 Phase 4 재사용

- `HotPathSession`, `HotCommand`, `HotResult`, 기존 SQL/NativeStatement, DTO, LiteDB 컬렉션 및 `CanonicalClone.Runtime`을 재사용한다. Cold/Mixed를 위한 명령 타입과 실행 진입점을 추가하되 기존 공개 H01~H10 경로와 반환 계약은 유지한다.
- 기존 `V2DatasetPath`, `VerifyPublished`, `ExportState`, `CanonicalStateHash.Compute`, `CanonicalStateValidator.Validate`, 세션 초기 적재 및 인덱스 준비를 재사용한다. 저장소의 실제 변경된 내용을 기존 Builder.Read로 역변환해 검증한다. ExportState의 복제 DB에서 Phase 5 전용 인덱스만 제거할 수 있다.
- SQLite는 동일 인메모리 연결에서 Native 준비 statement와 ORM 실제 Query/Execute·DTO를 사용한다. Native/ORM SQL 의미를 맞춘다. LiteDB는 데이터/로그 MemoryStream 및 실제 BSON 컬렉션을 사용한다. DB가 변경 전후 행을 미리 넣어준 trace나 별도의 Canonical 미러에 연산을 위임하면 안 된다.
- SQLite Document는 `v2_entities.payload`의 실제 중첩 구조 및 관계를 JSON 함수로 조회·갱신하고 Boolean/Single/정수/NULL 타입을 보존한다. LiteDB Document는 현재 문서 구조에서 BSON 조회/갱신을 구현한다. Document를 Relational로 변환해 측정하는 경로는 만들지 않는다. Sparse는 기존 Typed EAV 또는 동적 BSON 속성의 누락/타입/NULL 의미를 보존하고 C09 삭제 시 해당 속성도 정리한다.
- `OptimizedCollectionSession`의 기존 고정 배열, ID→slot, zoneSlots, 인벤토리·MainHand·상태·스킬 캐시는 구조 변경을 가정하지 않은 상태다. C03/C04/C05/C06/C09 이후 재조회가 정확하도록 동적 추가/삭제·slot 관리·인덱스 및 ExportState를 함께 검토한다. 삭제된 slot을 H09·H05에서 반환하지 않고, 추가 Entity·Inventory·Status를 Hot-Path에서 즉시 찾을 수 있어야 한다. Phase 4 배열 경로를 별도 초기 데이터 미러로 방치하거나 모든 Cold 연산을 기준 Collection으로 위임하지 않는다. 불필요한 재작성 대신 필요한 자료구조에 한해 확장한다.

### 원자성 및 틱 경계

- standalone Cold 명령은 각각 논리 트랜잭션 하나로 처리한다. C# 두 세션은 영향받은 행/인덱스/카운터의 임시 복구 정보, SQLite는 BEGIN/COMMIT/ROLLBACK, LiteDB는 BeginTrans/Commit/Rollback을 사용한다. 세션 전체 Clone을 반복마다 숨은 초기화 수단으로 사용하는 측정은 별도 방법으로만 표시한다.
- Mixed 기본 모드 `PerTick`은 하나의 세션에서 Tick 시작부터 100개 명령과 WorldState 갱신까지 한 원자적 단위다. 내부 C03/C04 등 복합 명령은 이미 열린 트랜잭션 범위에 참여해야 하므로 중복 BEGIN/Commit을 실행하지 않는다. 기존 H08/H10 standalone 소유권을 유지하고 필요할 경우 공통 내부 실행/트랜잭션 소유권을 분리한다. 내부 명령이 외부 틱을 중간 커밋하거나 롤백을 삼키면 안 된다.
- 일반적인 비즈니스 거부(없는 키, 수량·타입 오류)는 명령의 모든 사전 조건을 검증한 뒤 무변경 결과로 처리하고 틱을 계속한다. 변경 이후 예기치 않은 저장소 실패·강제 실패가 발생하면 전체 틱을 취소하고 그 틱의 반환 결과는 취소 상태로 표시한다. `CurrentTick`은 성공 커밋당 정확히 1 증가한다. 실패 틱은 증가하지 않는다. 명시적 턴/RNG 상태 변경 명령을 넣지 않는 빠른 프로파일에서는 `CurrentTurn`, Runtime `RandomState`는 보존한다. WorkloadSeed는 WorldState RNG와 별도다.
- rollback 후 실제 저장 상태, ID·시간 카운터, 추가/삭제 키, 배열/인덱스 및 참조 무결성까지 복구되어야 한다. 같은 세션에서 재시도·후속 정상 틱이 가능해야 한다. 취소/예외 시 열린 트랜잭션과 세션을 안전하게 해제한다. Phase 6 영구 이력은 구현하지 않는다.

## 4. 공통 Workload Trace 및 Mixed-Path

### Trace 계약

- `WorkloadSeed=100`과 기존 SplitMix64를 사용한다. 정렬된 실제 키 풀에서 선택하고 명령 ID, Tick, 순서, Op, typed payload를 고정한다. 런타임 상태를 기준으로 필요한 신규 키/상태·만료를 추적해 재생 가능한 trace를 한 번 만든다. 명령의 예상 반환값/기대 해시는 비교용 증적으로 별도 관리한다. 엔진 입력에는 계산 완료된 변경 행이나 결과를 넣지 않는다. 각 엔진은 입력 명령에서 자신이 조회한 실제 값으로 처리한다.
- Trace를 직렬화하고 동일 시드·논리 데이터로 재생성 시 같은 내용과 SHA-256이 나오는지 검사한다. 동일한 trace를 11개 비교군이 실행하며, 엔진 독자 난수나 다른 결과 건수, 타임아웃으로 일부를 조용히 생략하는 방식은 허용하지 않는다.
- Warmup trace와 측정 trace는 명확히 구분한다. 워밍업 후 동일 초기 Canonical에서 다시 시작하며, 측정 구간의 틱은 연속 상태를 사용한다. 틱마다 초기 상태를 복제해 Mixed 상태 진행을 없애지 않는다. 틱 결과는 실제 반환값의 필드·타입·정렬·상태까지 대조한다.

### 프로파일

활성 Entity 64개(정렬된 키의 상위 64개로 Hotspot 고정), 100개 명령/틱, 60Hz 기준 16.667ms, `PerTick`, `I1_Standard`를 빠른 기본값으로 사용한다. `Scale`은 데이터 전체 크기, 활성 개체 수는 실제 접근 집합이며 혼동하지 않는다. 각 틱은 아래 정확한 개수를 구성한 뒤 Seed 기반으로 섞는다. C1/C2는 C3의 지원 범위를 바탕으로 비율을 합계 100으로 재정규화했다(동률은 표 순서 우선).

| 연산 종류 | 실제 명령 | C1 (100) | C2 (100) | C3 (100) |
| --- | --- | ---: | ---: | ---: |
| 좌표 갱신 | H03 | 41 | 32 | 30 |
| 상태 조회 | H01/H04, 선언된 고정 비율로 선택 | 34 | 26 | 25 |
| HP/MP 갱신 | H02 + MP 감소(0 하한, 실제 현재값·부호 검증) | 21 | 16 | 15 |
| 전투 관계 조회 | H05 | 0 | 11 | 10 |
| 상태이상 갱신 | H06 | 0 | 10 | 10 |
| 스킬 쿨다운 | H07 | 0 | 0 | 5 |
| 조건 범위 검색 | H09 | 4 | 3 | 3 |
| 인벤토리 트랜잭션 | C03/C04, 예: 획득·소비 교대 | 0 | 2 | 2 |

HP/MP는 입력 EntityId·양수 HP 피해량·양수 MP 소비량으로 두 값을 `max(현재값 - 입력값, 0)`으로 같은 명령에서 갱신하고 HP·MP·Alive를 반환한다. Alive는 갱신 후 HP가 양수인지에 따라 결정한다. 양쪽 값이 이미 0이고 Alive가 false이면 Ok/무변경, 없는 Entity이면 NotFound다. H01/H04는 1:1 교대, C03/C04는 실제 소모성 아이템의 획득/소비 교대로 고정한다. 명령 생성 중 유효한 소유자, 스킬, 상태, 소모 항목을 선택하되 만료·소진·없는 키는 기대 결과 명령으로 명시한다. 워크로드의 실제 구성과 성공/NotFound/Rejected/롤백 건수를 보고한다.

성공 틱의 WorldState.CurrentTick 갱신은 100개 명령 외 공통 자동 동작으로 별도 기록한다. 빠른 성능 측정은 실제 대기 없이 CPU 처리 시간을 재며, 기준 프레임 예산 16.667ms의 초과를 집계한다. 강제 실패 틱은 측정용 정상 trace와 별도 검증 trace 또는 별도 결과 그룹에 둔다. 성능이 프레임 예산을 초과해도 기능 검증 실패로 간주하지 않는다.

## 5. 측정 통제와 결과 보고

- `I1_Standard`는 Phase 4의 Zone 단일 보조 인덱스와 발행 스키마의 PK·필수 유일성 제약을 기준으로 한다. Cold 관계 검색에 추가 인덱스가 필요하면 별도 프로파일로 정의하고 실제 키·표현식·생성 시간·유지 비용 및 기존 자동 인덱스를 기록한다. 엔진마다 유리한 인덱스를 몰래 추가해서 동일 프로파일로 집계하지 않는다. LiteDB의 Document 성능이 낮아도 정식 Shape 변경이나 추가 부분 UPDATE 최적화는 별도 실험으로 관리한다.
- Cold 쓰기 반복은 명령별 독립 초기 상태로 동일 연산을 재현한다. 실제 커밋 측정 후 대칭 변경/정확한 임시 복구를 측정 밖에서 수행하거나 짧은 측정 블록별 세션 재적재를 사용한다. 초기화 비용과 정합성 확인은 연산 시간에서 분리해 기록한다. 실패 롤백 사례는 성공 커밋 측정과 분리한다. 복구 후 기준 상태 해시가 일치해야 한다.
- Mixed는 연속 틱의 실제 연산 및 비즈니스 조건 판단, 결과 생성, 트랜잭션 시작/커밋을 측정 대상에 포함한다. 파일 읽기·VerifyPublished·준비·Trace 생성·비교·해시·로그를 타이밍 밖으로 둔다. 결과용 버퍼는 사전 확보할 수 있지만 결과 생성을 생략하지 않는다.
- 보고서에는 엔진/Shape/Scale/Complexity/Seed/Distribution/WorkloadSeed/TraceHash, 실제 반복 수와 명령 수, 성공·거부·롤백 건수, Average/Median/P95/P99/Max/Min/처리량, Managed Bytes/op 또는 /tick, GC 세대별 횟수, 준비/적재 및 복원/검증 시간, WorkingSet/PrivateBytes, 최종 상태 해시·검증 상태를 기록한다. Mixed는 Tick 평균/P95/P99/Max, 16.667ms 대비 점유율 및 Deadline miss count/rate를 계산한다. Editor 배치의 메인 스레드 실제 프레임·렌더링 점유율은 측정한 값과 구분하고 미측정이면 `Unavailable`로 기록한다.
- 기존 `ProfilerRecorder` 할당 측정의 프로세스 범위·잡음/카운터 리셋을 기록하고 사용 불가 값을 0으로 치환하지 않는다. 소수 표본의 P95/P99가 극단값에 민감하다는 점을 명시한다. 프로토타입 보고서의 Python 수치와 Unity 정식 구현 수치를 직접 합쳐 평균/배율을 산출하지 않는다.
- `Passed`, `Failed`, `Unsupported`, `Skipped`, `Canceled`를 명확히 구분한다. 검증 실패 표본은 정상 성능 결과에서 제외하며 이유를 보존한다. 결과와 실제 최종 Canonical 해시가 기준군과 동일해야 통과한다.

## 6. 파일 범위와 구현 제안

실제 소스 조사 결과에 따라 아래 범위 내에서 파일을 정리한다. 이름은 권장안이며 기존 코드의 확장 구조가 더 단순하면 따를 수 있다.

| 파일 | 역할 |
| --- | --- |
| `Assets/01.Scripts/ResearchB/ColdPathWorkload.cs` (신규 권장) | Cold typed command/result/지원 표/결정론적 trace와 경계 케이스 |
| `Assets/01.Scripts/ResearchB/MixedPathWorkload.cs` (신규 권장) | 프로파일·공통 시간/명령 목록/재생/TraceHash |
| `Assets/01.Scripts/ResearchB/HotPathSession.cs` (수정) | 기존 세션 확장, C# 두 비교군의 실제 상태·동적 인덱스·복구 기능. 필요시 관련 Cold 구현 파일 분리 |
| `Assets/01.Scripts/ResearchB/SqliteHotPathSessions.cs` (수정) | 기존 안전한 인메모리 연결/prepare/ExportState 재사용, Cold SQL/공통 트랜잭션 경계 |
| `Assets/01.Scripts/ResearchB/LiteDbHotPathSessions.cs` (수정) | BSON 실제 연산 및 transaction scope, 기존 MemoryStream/ExportState 재사용 |
| `Assets/01.Scripts/ResearchB/HotPathWorkload.cs` (필요시 수정) | 기존 Seed·복제·Hot 계약 재사용. 독립 hot trace 동작 보존 |
| `Assets/01.Scripts/Editor/ResearchBPhase5Validation.cs` (신규) | 명세 검증·집중 측정·실패/취소 보호, 구조화 보고서 |
| `Docs/RESEARCH_DATA_DESIGN.md` (검증 완료 후 갱신) | 실제 완료 항목·간결한 배치 결과·미검증 범위·진입점 |

신규 `.meta`는 Unity에서 생성해 GUID를 보존한다. 기존 Phase 4 배치 명령이 계속 동작하도록 구현한다. 공통 도우미 추출은 실제 중복과 인터페이스 경계가 확인된 경우에만 한다. 데이터 생성 및 V2 Builder의 스키마 변경을 통해 런타임의 누락 기능을 해결하지 않는다.

## 7. 빠른 Unity 검증 계획

기존 Unity 6000.3.14f1 및 격리 프로젝트에서 실행한다. 권장 진입점 `ResearchBPhase5Validation.RunPhase5`. `InputRoot`는 원본 `Assets/StreamingAssets`의 읽기 전용 경로, `ReportRoot`는 발행 디렉터리와 분리한 출력 경로다. 실행별 새 보고 디렉터리와 로그를 기록한다. 기존 V2 발행물 6개 Shape/Format을 `VerifyPublished`로 확인하되 해당 DatasetId별 검증 결과를 한 배치 내에서 재사용한다.

| 순서 | 입력 | 범위 및 반복 | 비교/완료 기준 |
| --- | --- | --- | --- |
| 1 스모크 | S100/C3 | C01~C10 및 하나의 Mixed 틱 | Collection·SQLite Native/ORM Relational·LiteDB Document부터 끝까지 연결 |
| 2 정합성 | S100/C1·C2·C3, FixedV1 | 지원 Cold 전체 각 연산·경계 명령 1회 이상, 각 Mixed 프로파일 정상 1틱+실패 1틱+재시도 1틱 | 11개 경로 및 미지원 조합 검증. 실패 주입/롤백 블록·최종 상태 해시 일치 |
| 3 짧은 측정 | S100/C3 및 S1K/C3 | Cold 워밍업 2회/측정 8회, Mixed 워밍업 4틱/측정 12틱, 100명령/틱(인자 조절 가능) | 11개 경로, 모든 지원 Cold 연산과 Mixed P95/P99 등을 기록 |
| 4 영향받은 Hot 회귀 | S100/C3 | H01/H03/H05/H06/H07/H09 및 H08/H10의 트랜잭션·실패 경로, 워밍업 4회/측정 8회 수준 또는 정합성 fixture | Phase 4 호출 호환, 동적 추가·삭제 후 Hot 조회, 인덱스/쿨다운 회귀. 기존 집중 배치를 재사용 |

빠른 검증이 중복 파일 읽기와 내보내기로 길어지지 않게 초기/최종 상태 검증은 Dataset×Engine×프로파일 경계에서 수행하고, 동일 세션을 재사용한다. 복합 연산 직후 실제 상태 및 영향 키는 검증 구간에서 대조한다. 실패 복구는 블록 전후 전체 해시를 검증한다. 대규모 스케일과 장시간 반복은 이번 완료 조건에서 제외한다. 전체 S100/C3와 S1K/C3 측정까지 수 분 수준을 목표로 진행하되, 오래 걸리는 비교군/연산은 진행 상황을 알리고 `Skipped` 및 사유를 기록해 정합성 검증과 가능한 단기 대표 측정부터 완료한다. 결과 없는 조합을 성공으로 기록하지 않는다. 특히 S10K/S100K와 기본 명세의 300/3,600틱 프로파일을 기본 배치에 연결하지 않는다.

권장 인자 계약 (구체적 이름은 구현에 맞춰 기록)

```text
-executeMethod ResearchBPhase5Validation.RunPhase5
-sme5InputRoot <StreamingAssets 경로>
-sme5ReportRoot <격리 보고 경로>
-sme5Scales S100,S1K
-sme5Profile Quick
-sme5ColdWarmup 2 -sme5ColdMeasure 8
-sme5MixedWarmup 4 -sme5MixedMeasure 12
-sme5CommandsPerTick 100 -sme5ActiveEntities 64
```

`Quick`의 기본 매트릭스는 단계 2와 3의 Scale·Complexity 조합만 선택한다. 필요시 `Scales`, `Complexities`, `Engines`, `Shapes`, `Ops`, `Mode=VerifyOnly/Measure`, `Source`를 인자로 받아 개별 실패/느린 경로만 재검증할 수 있게 한다. 기록 형식은 기존 Phase4 JSON·Markdown·log를 참고한다. 배치 성공 시 exit 0, 검증 실패/실행 오류 시 nonzero. 중단 시 실행된 내용과 미시작/취소 대상을 남긴다.

## 8. 완료 기준과 인계 항목

- 10개 Cold 연산 및 C1~C3의 Mixed 지원 범위가 명확하며 11개 경로에서 실제 실행된다. 실패·거부·미지원 문맥이 동일하다.
- 생성/삭제/소비/보상 이후 동일 세션의 Hot-Path에서 실제 상태가 정확히 반영된다. Optimized Collection 및 모든 DB의 ExportState에서 전체 Canonical 해시·검증기 결과가 일치한다.
- 정상 틱·실패 틱·재시도 결과, WorldState 및 ID 카운터, inbound/outbound 관계, Sparse 속성, C08 중복 보상 방지, C04 소진 삭제, H07 0 무갱신을 확인한다.
- 시작 전과 완료 후 기존 A 관련 tracked 소스 및 `Assets/StreamingAssets`의 V1/V2 파일 트리·SHA-256을 대조한다. Phase 4 이후 검사 기준은 V1 1,128개/V2 698개 파일이었으며 실제 착수 시점의 파일 목록을 다시 기록한다. 발행 파일을 잠금·갱신하는 경로를 만들지 않는다.
- 실제 Unity 컴파일/배치 결과, 검증 항목별 통과·실패·미수행, JSON/Markdown/log 경로, 변경 파일 목록, 재현 명령을 인계한다. 수정한 부분만 추가 회귀하고 S10K/S100K는 실행하지 않는다. 측정 한계와 Phase 5 완료 여부를 실제 증거에 맞춰 `RESEARCH_DATA_DESIGN.md`에 기록한다.
- Phase 6, V2 RocksDB 및 A안 확장은 진행하지 않는다. 브랜치 병합은 사용자 요청 이후 수행한다.

Claude Code 전달용 프롬프트는 [RESEARCH_B_PHASE_5_PROMPT.md](RESEARCH_B_PHASE_5_PROMPT.md)를 사용한다.
