# Phase 6 구현 지시서 — 연구 C 게임 상태 저장 및 롤백

## 1. 착수 기준 및 범위

- 기준 문서 [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md) §7.12~7.13, §12, §13, §15~17, §19 Phase 6 및 [README.md](../README.md), [AGENTS.md](../AGENTS.md), [CLAUDE.md](../CLAUDE.md).
- Phase 5 집중 회귀는 Unity 6000.3.14f1에서 S100·S1K 각각 49개, 총 98개 통과·실패 0개였다. C03의 독립 반복, C08 다중 보상 실패 복구, Native 준비 경계와 Mixed 100명령/1틱 결과·해시가 확인됐다. 수정 후 전체 Cold/Mixed 성능 행렬은 아직 재측정하지 않았다. 상세 증적은 명세 §19 Phase 5를 따른다.
- [A·B·C 연구 설계 검증 보고서](RESEARCH_ABC_EXPERIMENT_REPORT.md) §4의 실제 DB Savepoint, LiteDB 트랜잭션, 이력 및 Snapshot 실험은 구현 가능성을 확인한 참고 자료다. Python·사전 계산 변경분·단회 측정 결과는 정식 Phase 6의 성능 증적으로 사용하지 않는다.
- Phase 6은 C-Transaction, C-History, C-UndoRedo, C-Branch, C-SaveLoad를 구현하고 검증한다. 기존 B의 실제 세션·게임 명령·Canonical 모델을 사용한다. 범위에는 C-R01~10과 저장 파일 재개방, 복구 이후 실제 게임 명령 재실행이 포함된다.
- 입력은 발행된 Seed 42, `RuntimeDefaultV1`, `FixedV1`의 S100·S1K를 우선한다. Phase 3.7의 133/144 확인 상태와 미완료 증적을 유지한다. 누락 데이터는 Missing으로 기록한다.
- 기존 A안 소스, V1·V2 발행 DB/Manifest 및 .meta, V2 생성기·Mapper·Format Builder·스키마를 유지한다. Phase 7, Phase 8 정식 샌드박스·통합 Runner, RocksDB V2, 전수 데이터 생성·검증, 브랜치 병합은 후속 범위다. 현재 임시 ResearchSandbox는 그대로 사용한다.

## 2. 기존 구현 재사용 및 필요한 경계

| 소스 | 활용 및 주의점 |
| --- | --- |
| `ResearchB/HotPathSession.cs` | `BeginTick`, `CommitTick`, `RollbackTick`, `Execute`, `ExecuteCold`, `ExportState`와 기존 11개 비교 경로를 재사용한다. CommitTick은 CurrentTick을 정확히 한 번 증가시킨다. |
| `ResearchB/ColdPathWorkload.cs` | 실제 Cold 명령 및 `IColdStore`의 원자적 쓰기 계약, C08의 강제 실패, C09의 참조 정리·ID 증가를 재사용한다. |
| `ResearchB/MixedPathWorkload.cs` | `TraceCommand`, `TraceRunner`, `ColdFixtureKeys`, `ColdScripts`, `MixedTraceGenerator`를 공통 명령과 검증 입력에 활용한다. 기존 TraceRunner는 H08의 배치 payload를 전달하지 않는다. |
| `ResearchB/ColdPath.Collection.cs`, `ColdPath.Optimized.cs` | 미커밋 역실행용 `List<Action>` 저널, 실제 Dictionary/배열·보조 인덱스, `ExportCold`를 활용한다. 현재 CommitUnit에서 저널 소멸, 참조·슬롯 의존성이 있으므로 영구 이력에는 불변 typed payload가 필요하다. |
| `ResearchB/SqliteHotPathSessions.cs`, `ColdPath.Sqlite.cs` | Native·ORM의 `:memory:`, `sqlite3_backup`, Sql.Index 및 기존 실제 SQL 경로를 재사용한다. DB 연결·statement 수명, FK 및 인덱스 프로파일을 보존한다. |
| `ResearchB/LiteDbHotPathSessions.cs`, `ColdPath.LiteDb.cs` | 실제 BSON·MemoryStream 데이터/로그·`BeginTrans/Commit/Rollback`·`Checkpoint`를 재사용한다. LiteDB에 중첩 savepoint 의미를 부여하지 않는다. |
| `ResearchB/HotPathWorkload.cs` | `CanonicalClone.Runtime`를 C# 깊은 복제 및 검증에 재사용한다. |
| `Data/Canonical/CanonicalStateValidator.cs`, `CanonicalStateHash.cs` | 현재 스키마의 전체 상태 유효성·SHA-256 계약을 유지한다. Master도 해시에 포함되므로 Master 변경이 검출된다. |
| `Editor/ResearchBPhase5Validation.cs` | 읽기 전용 발행물 확인, 세션 생성, fixture, 결과 비교·집중 실행·보고 형식을 참고하고 실제 공용 로직을 재사용한다. |

현재 `IColdStore.GetWorld/SetCounters/AdvanceTick`은 Turn 및 RandomState의 쓰기·전체 복구를 직접 제공하지 않는다. Phase 6용 좁은 WorldState 읽기/쓰기 경계와 이력 기록·적용·복구 경계만 추가한다. Phase 5의 기존 호출, Hot/Cold 결과, 트랜잭션·statement 준비·인덱스 계약은 유지한다. 기존 `ExportState`는 검증용 복사·역변환 경로다. 열린 SQLite 쓰기 트랜잭션에서 같은 핸들을 backup하거나 LiteDB Checkpoint를 호출하는 위험을 피하고, 완전한 상태 내보내기는 커밋 또는 롤백 후에 수행한다.

## 3. 공통 체크포인트·명령·상태 계약

### 3.1 체크포인트와 이력

아래 필드는 공통 의미이며 실제 클래스명은 기존 코드 구조에 맞게 조정할 수 있다.

| 필드 | 타입 / 계약 |
| --- | --- |
| SessionId / HistoryId | 고유 식별자. 다른 세션·저장 파일의 핸들을 직접 사용할 수 없다. |
| CheckpointId / ParentCheckpointId | 단조 증가하는 양수 Int64, 최초 체크포인트에는 부모 없음. Undo 후 분기로 새 ID를 만들며 ID를 재사용하지 않는다. |
| Turn / Tick | 실제 WorldState의 Int32 / Int64. 이력 배열 위치나 ID와 구분한다. |
| CommandCount / TraceHash | 해당 전이의 실제 명령 수 / 명령 입력과 경계를 포함한 SHA-256. 최초 상태는 명령 수 0. |
| StateHash | 실제 검증용 전체 CanonicalStateHash(소문자 64자리 hex). 명세 §13.3의 예시 UInt64 체크섬보다 기존 SHA-256 계약을 우선한다. 검증 배치에서 각 검증 대상 Checkpoint의 실제 해시를 기록한다. 순수 측정의 미검증 중간점은 검증 상태를 별도로 남긴다. |
| HistoryDepth / Cursor | 유지하는 전이 수 `>=1`, 현재 체크포인트 위치. 깊이 D이면 최대 D개 전이·D+1개 상태를 복구할 수 있다. |
| HistoryBytes / Strategy | 방식별 실제 보존 데이터 비용·실험 방식 명칭. 스냅샷과 delta 등의 의미를 기록한다. |

Checkpoint 0에 해당하는 초기 상태(실제 ID는 양수)를 먼저 등록한다. 정상 턴 하나가 원자적으로 커밋되면 체크포인트를 한 개 추가한다. 실패, 취소, 거부된 턴은 상태·커서·Redo·이력 ID를 소비하지 않는다. 커서의 변경과 이력 발행은 성공한 상태 전이와 함께 완료되어야 한다. 이력 저장 단계에서 실패하면 이전에 복구 가능한 상태를 보존하거나 해당 세션을 안전하게 무효화하고 실패를 기록한다. 부분 커밋된 상태로 계속 실행하지 않는다.

이전/다음 이력 이동은 기존 Checkpoint의 WorldState를 정확하게 복원한다. 이동 자체로 Turn/Tick을 증가시키지 않는다. 깊이를 초과하면 가장 오래된 전이를 제거하고 남은 최초 상태부터 복구가 가능하도록 유지한다. 더 이상 남지 않은 과거, 유효하지 않은 ID, 초기 상태 Undo, 최신 상태 Redo는 명시적인 `NotAvailable`/무변경 결과를 반환한다. 열린 트랜잭션 중에는 History 이동, 새 저장, 세션 교체를 거부한다.

Undo 상태에서 정상 새 턴을 커밋하면 기존 Redo 구간을 폐기하고 새 체크포인트를 추가한다. 실패한 분기 시도에는 기존 Redo 구간이 유지돼야 한다. 폐기된 분기의 CheckpointId로 복구할 수 없음을 검증한다. 복수 분기 전체 트리 UI는 Phase 8 또는 별도 후속 범위이며 이번에는 현재 이력과 분기 절단 의미까지 구현한다.

### 3.2 공통 턴·명령

- Phase 5의 `TraceCommand`를 기본으로 재사용한다. Phase 6에서 Turn/CommandId 및 필요한 WorldState 명령을 포함한 작은 typed envelope을 추가한다. 복합 명령의 식별자·키·수량·좌표·Mode·FailAfter와 순서·턴 경계가 해시에 들어가야 한다. 예약된 반환값이나 미리 계산한 변경 행은 게임 명령 입력에 넣지 않는다.
- `BeginTick → 명령 실행 → C 전용 World 진행 → CommitTick`을 기본 성공 턴으로 정한다. C 전용 World 진행은 동일 트랜잭션 안에서 실제 CurrentTurn을 checked +1 하고 `SplitMix64(world.RandomState).Next()`를 한 번 소비한 후 64비트 State와 출력값을 보존한다. CurrentTick은 기존 CommitTick에서만 +1 한다. 일반 Phase 5 실행에는 이 동작을 추가하지 않는다.
- 모든 비교군은 같은 입력 순서, World 진행 규칙과 명령 결과를 사용한다. Redo가 명령 재실행 방식이면 복원한 난수 상태를 시작 값으로 사용한다. 복구 및 재실행 뒤 실제 난수 출력과 ID가 최초 실행과 같은지 확인한다.
- 열린 틱에서 H08·H10은 기존 자체 트랜잭션 소유 규칙상 거부된다. C-R06 광역 공격은 16개 H02 등 단일 명령을 공통 틱 안에서 실행한다. H08·H10 자체 트랜잭션은 필요한 경우 별도의 경계 검증에서 재사용한다. 배치 명령의 실제 입력을 해시에 포함하기 위한 별도 payload가 없으면 기존 TraceRunner로 H08을 실행하지 않는다.
- 업무상 무변경(NotFound, Rejected, AlreadyRewarded 등)과 예외·강제 실패를 구분한다. fixture에서 기대한 무변경 명령은 명시적으로 검증할 수 있다. 예상하지 않은 실패 또는 C08 강제 실패는 해당 턴의 전체 상태·World·이력 기록을 취소하며 이후 같은 세션에서 재시도할 수 있어야 한다.

### 3.3 복원해야 할 Runtime 데이터

| 모델 | 키 |
| --- | --- |
| EntityState, TransformState | 각각 EntityId |
| WorldState | 하나의 singleton(Id=1) |
| InventoryEntry, StatusInstance | 각각 InstanceId |
| EquipmentState | (EntityId, SlotType) |
| SkillState | (EntityId, SkillId) |
| QuestState | (EntityId, QuestId) |
| EntityRelation | (SourceId, TargetId, RelationType) |
| PartyMember | (PartyId, EntityId) |
| EntityAttribute | (EntityId, AttributeId) |

Runtime 전체 11개 모델의 생성·수정·삭제와 모든 필드를 복구 대상으로 한다. WorldState의 CurrentTick(Int64), CurrentTurn(Int32), RandomState(UInt64), NextEntityId·NextInventoryInstanceId·NextStatusInstanceId를 함께 복원한다. 기존 키·FK·참조·스택·장비·HP/Alive·속성 불변 조건을 유지한다. 엔티티 삭제에 수반된 양방향 관계, 파티·장비·상태·쿨다운·퀘스트·속성 등의 복구는 필수다. 보조 인덱스 및 최적화 컬렉션 내부 슬롯·조회 구조도 실제 상태에 맞춰 갱신한다.

DB의 `random_state`는 현재 SQLite BLOB 8바이트 및 LiteDB BSON Binary 8바이트 little-endian이다. UInt64를 Int64, Double, 손실 있는 JSON 숫자로 변환하지 않는다. Tick의 Int32 범위 초과, 음수 없는 ID·counter 경계, 유한한 Single/Double, 문자열·Boolean·Typed Attribute의 값과 누락을 유지한다. 읽기 전용 Master는 이력의 갱신 대상에서 제외하며 초기 Master와 일치함을 검증한다.

## 4. 비교 방식별 구현 계약

| 방식 | 대상 | 복구 범위 / 실제 구현 |
| --- | --- | --- |
| SQLite Savepoint | Native·ORM × Relational/Document/Sparse | 열린 트랜잭션에 실제 SAVEPOINT, ROLLBACK TO, RELEASE. 미커밋 복원 및 중첩 savepoint. |
| LiteDB Transaction | Relational/Document/Sparse | 실제 BeginTrans, Rollback, Commit. 현재 미커밋 턴 전체 복원. |
| C# Transaction Journal | Collection·Optimized Collection | Phase 5의 기존 저널을 미커밋 기준군으로 재사용. |
| SQLite Change Log | Native·ORM × 3 Shape | 실제 변경 행의 before/after·insert/delete 기록과 역/정방향 적용. 커밋된 과거 복구, Undo/Redo, 분기. |
| SQLite Snapshot | SQLite × 3 Shape | 실제 SQLite backup API로 독립 in-memory DB 스냅샷을 캡처·복원. Native·ORM이 물리 경로를 공유하면 기록하고 양쪽 세션 복구를 검증한다. |
| LiteDB History | LiteDB × 3 Shape | 실제 변경 BSON 문서/레코드의 before/after 및 복구. |
| C# Deep Copy | Collection·Optimized Collection | Runtime 전체 불변 복제 보관, 깊은 복제·재구성으로 복원. |
| C# Command Pattern | Collection·Optimized Collection | 명령 단위의 실제 before memento·역연산 및 동일 typed 명령 Redo. |
| C# Delta Snapshot | Collection·Optimized Collection | 실제 변경된 모델 키별 before/after·존재 여부만 보관하고 양방향 적용. |

단일 미커밋 롤백, 커밋 이력, Snapshot 복원은 목적과 메모리 비용 단위가 다르므로 각각 측정한다. C-History 계열은 C-R08~10과 SaveLoad(이력 포함)를 지원해야 한다. Transaction 계열은 명시적으로 미커밋 범위만 지원한다. RocksDB는 명세 §9.4 및 §13.8의 후속 선택 비교군이다.

### 4.1 SQLite Savepoint / LiteDB Transaction / C# Journal

SQLite에서는 B안의 `BeginTick`으로 열린 실제 연결에 C 전용 내부 savepoint scope를 둔다. `SAVEPOINT` → 게임 명령 → `ROLLBACK TO` → 해당 `RELEASE` → outer `RollbackTick` 순서에서 CurrentTick/CurrentTurn 미증가·이력 무추가를 검증한다. 외부 트랜잭션 및 savepoint 수명을 명확히 하고 단계별 비용을 측정한다. 이름은 내부에서 생성·검증하며 SQL 문자열 입력을 직접 허용하지 않는다.

중첩 사례는 P1 이전 상태, P2 이전 상태, P2 수정 상태를 실제로 구분해 조회한다. P2로 복구하고 RELEASE 후 P1 범위가 계속 유효한지 확인한다. 두 번째 fixture에서는 복구 후 살아남은 prefix를 정상 커밋하여 기준군 prefix와 전체 해시를 비교한다. 커밋 완료한 상태는 새 Savepoint/Rollback으로 자동으로 되돌릴 수 없다는 경계 사례도 확인한다.

LiteDB는 B안의 실제 DB 트랜잭션을 재사용하고 C#은 기존 journal 경계를 사용한다. 동일 명령·초기 상태·원자성 범위에서 before/after World와 해시를 대조한다. LiteDB 중첩 savepoint 요청 및 해당 기능의 C# 비교는 지원 범위를 별도 명시한다. 롤백 처리 후 실제 조회, 새 턴 커밋 및 재시도가 가능해야 한다.

### 4.2 커밋 변경 이력 (SQLite·LiteDB)

- 실제 DB 변경 전후의 모델 키 또는 물리 레코드 키, 존재 여부, typed 값, 동일 턴 내 변경 순서를 기록한다. Relational은 행, Document는 실제 JSON/BSON 문서 및 중첩 필드, Sparse는 EAV/동적 필드의 존재·타입·키를 보존한다. 전체 문서 단위 기록은 허용하되 그 비용을 포함한다.
- SQLite의 기존 실제 UPDATE/INSERT/DELETE 경로를 활용한다. 세션 전용 TEMP 트리거/저널 또는 동일 트랜잭션의 typed 변경 수집 경계를 우선한다. B안과 V2 저장 구조를 보존하며 물리 스키마에 추가한 런타임 전용 객체는 검증용 복제 DB에서 배제한다. 기록과 원상 복원은 원자성을 지키고, 이력 재생 중에는 새 이력을 중복 기록하지 않는다.
- LiteDB는 실제 BSON 변경 경로에 before/after 사본·키를 수집하는 좁은 경계를 추가한다. 변경된 실제 컬렉션·문서가 기록 대상이며 참조가 공유되는 활성 BSON 객체를 보관하지 않는다. 기존 MemoryStream/Transaction을 통해 적용한다.
- 연산마다 전체 Canonical Export/diff를 사용하지 않는다. 터치한 실제 레코드의 캡처·포맷 비용을 측정한다. 단일 턴 안에서 동일 키를 여러 번 갱신하는 경우 순서대로 보존하거나 최초 before/최종 after로 올바르게 합성한다. insert→delete, delete→insert, 복합 키, Document 전체 문서 변경을 테스트한다.
- Undo는 역순 또는 FK 의존 순서로 before를 적용하고 Redo는 정방향으로 after를 적용한다. 복구 중에도 FK·타입·참조 계약을 충족해야 하며 필요 시 동일 트랜잭션 내 안전한 의존 순서를 사용한다. 실패 주입 시 부분 적용 및 이력 커서 변화가 남지 않아야 한다.
- C08 보상·C09 Entity 삭제와 WorldState 같은 복합 변경을 모두 기록한다. 기록 중 또는 복구 중 오류가 발생하면 데이터와 이력의 일관성을 함께 유지한다. 이력 전이 저장량과 실제 기록·커밋 비용을 결과에 포함한다.

### 4.3 Snapshot과 C# 복구

- SQLite Snapshot은 현재 `:memory:`의 커밋된 상태를 독립 SQLite 메모리 대상으로 실제 backup한다. 복원은 복구 대상의 연결·prepared statement와 수명을 올바르게 재구성하거나 새 세션을 검증 후 교체한다. 기존 FK·I1_Standard·statement 준비 및 Cold/Hot 조회가 정상이어야 한다. in-memory snapshot이 환경상 불가능한 경우 디스크 기반 Snapshot을 별도 방식·이유·I/O 비용으로 기록한다.
- SQLite Snapshot 물리 이미지에는 Master·인덱스가 포함될 수 있다. 실제 bytes와 메모리에 포함된 범위를 기록하고 런타임만 복제한 C# Snapshot의 메모리와 측정 단위를 설명한다. Snapshot 복원에 필요한 세션 전환·인덱스 재구성·준비를 복원 비용에 포함한다.
- C# Deep Copy는 실제 런타임 상태에서 새 RuntimeData를 얻고 참조를 공유하지 않는 전체 복제본을 보관한다. 기존 `CanonicalClone.Runtime` 및 ExportCold가 제공하는 복제 경계를 활용하며 중복 전체 복제가 불필요한 경우 줄인다.
- C# Command Pattern은 게임 명령별 실제 이전 값·삭제된 행·ID·WorldState 등을 불변 memento로 보관하고 역연산을 수행한다. Redo는 해당 typed 명령을 동일 상태에서 실행하고 반환 결과를 대조한다. 현재 폐기되는 Action closure를 장기 보관하는 방식은 활성 객체·배열 슬롯 및 복구 후 재실행에 취약하다. 명령에 필요한 데이터만 보관하며 전체 Runtime 복제 비용으로 위장하지 않는다.
- C# Delta Snapshot은 실제로 변경된 키별 before/after의 독립 복사 및 존재 여부를 보관한다. 역/정방향 재생에서 게임 명령 자체를 재실행할 필요가 없으며 Command Pattern과 비용 및 방식이 구별돼야 한다. 배열·슬롯·Zone 인덱스 등 복원 이후 동작을 검증한다.
- 전체 Canonical 상태는 correctness oracle, Deep Copy 및 명시적 portable 저장에 활용한다. DB 실험 중 Canonical 미러에서 게임 명령을 실행하거나 사전에 기준군이 산출한 변경분을 DB로 넣는 방식은 사용하지 않는다.

## 5. 저장·실제 재개방 계약 (C-SaveLoad)

V2 발행 데이터는 초기 데이터셋이다. `CanonicalDataGenerator.CreateResult`는 생성 요청과 동일한 Entity 수와 초기 난수 상태를 요구하므로 변경된 런타임에 사용하면 안 된다. `V2DatasetBuilder.VerifyPublished`도 원래 Dataset/Manifest 계약을 적용하므로 게임 세이브의 검증 진입점으로 사용하지 않는다. 기존 발행 스키마·Mapper·Reader의 재사용은 C 전용 저장 경로에 한정한다.

### 5.1 저장 범위 및 형식

- 모든 비교군에 공통인 `StateOnly` 저장 방식은 현재 Runtime 모델 전체와 WorldState를 저장한다. 초기 V2의 읽기 전용 Master와 결합할 수 있도록 원본 식별자·초기 해시를 기록한다. StateOnly를 로드하면 해당 상태를 새 이력의 최초 체크포인트로 삼는다. 모든 저장 방식에서 다른 Master/Complexity/Dataset으로의 잘못된 로드를 거부한다.
- 커밋 이력을 지원하는 방식은 별도 `WithHistory` 옵션으로 유지하는 과거 및 Redo 전이, Checkpoint와 부모 ID, Cursor, HistoryDepth, 다음 CheckpointId, 방식별 payload·Trace를 저장한다. 중간 Cursor에서 저장했다가 새 세션에서 Undo/Redo하고 분기까지 검증한다. 미커밋 상태·열린 savepoint는 저장 요청을 거부한다.
- Portable Runtime 저장은 versioned binary 또는 명시적 typed JSON을 선택한다. 각 모델 태그·키·정확한 수치 타입·Enum·문자열 및 null·Binary를 검증하며, UInt64/Int64·Single/Double 정밀도·Bool·누락을 보존한다. 구조·키·값·범위를 읽은 뒤 CanonicalStateValidator로 검증한다.
- SQLite Snapshot의 native 파일 저장은 실제 SQLite backup 파일을 사용하고, 선택한 경우 LiteDB native snapshot은 checkpoint가 완료된 private MemoryStream 바이트를 사용한다. 물리 파일에 포함된 Master·인덱스·이력의 범위 및 비용을 기록한다. 검증용 복사본에서 기존 Reader를 재사용할 때 런타임 전용 인덱스를 제거할 수 있다. 원본 V2 헤더의 초기 해시를 현재 게임 상태 해시로 해석하지 않는다.
- Native snapshot과 Portable Runtime 저장은 측정 방식명을 구분한다. C-SaveLoad는 공통 Portable 경로와 SQLite native snapshot 경로에서 실제 디스크 저장·재개방을 최소 한 번 이상 검증한다.

### 5.2 Save Manifest (C 전용)

| 필드 | 계약 |
| --- | --- |
| SaveFormatVersion / CanonicalSchemaVersion / CanonicalHashFormatVersion / HistoryFormatVersion | 별개 버전 및 호환성 검사. 알 수 없는 버전 거부. |
| SaveId / SourceDatasetId / InitialCanonicalHash | 저장 식별자와 검증된 초기 데이터셋의 식별자·전체 초기 해시. |
| Engine / Shape / HistoryStrategy / SaveMode | 실제 저장 형식 및 비교 방식, Complexity 및 Seed/Distribution과 함께 기록. |
| CurrentCheckpointId / Cursor / HistoryDepth / NextCheckpointId | 이력 모드에서 실제 커서·유지 범위·재실행 조건을 기록. |
| Tick / Turn / RuntimeCounts / CanonicalStateHash | 저장 시 현재 전체 상태·모델별 실제 건수. 초기 Scale의 고정 Entity 수를 강제하지 않는다. |
| PayloadFiles / SizeBytes / SHA256 | 상대 파일명·실제 파일 크기·SHA-256, 필수 파일 목록. 등록 외 경로 및 스키마·타입·누락 검사. |

SaveId별 별도 디렉터리의 staging에 쓰고 재개방 검증한 뒤 완료 묶음을 발행한다. 입력 발행 경로 또는 기존 저장 묶음을 덮어쓰지 않는다. 중단·충돌·실패에 불완전한 완료 파일을 남기지 않는다. 로드는 실제 파일을 모두 닫고 새 파일 연결/새 세션을 만들어 상태·건수·파일 해시·Canonical 해시를 교차 확인한 후 활성 세션을 교체한다. 로드 실패 시 이전 세션을 보존한다.

파일 삭제·손상·절단, Manifest 불일치(Version, SourceDatasetId, Shape, Counts, StateHash), 잘못된 참조 및 이력의 Cursor·부모 연결·Checkpoint 해시 불일치 등을 거부하는 회귀 검증을 추가한다. WithHistory는 보존하는 이력의 구조·payload를 검사하고 격리 검증 세션에서 이전/이후 방향의 목표 해시를 비교한 뒤 로드를 완료한다. 정상 저장 뒤 실제 새 세션에서 H04/C01/C10(Complexity에 맞는 연산) 및 새 턴을 실행하여 정상 조회·ID·난수 진행을 확인한다.

## 6. C-R01~10 및 필수 검증 시나리오

모든 시나리오에서 실제 초기 해시 H0, 변경 후 실제 상태, 복구 후 전체 SHA-256, Validator 결과와 대표 Hot/Cold 조회를 기록한다. `H0 != Hchanged`가 예상되는 경우 변경이 실제로 일어났는지 확인한다. 열린 DB 트랜잭션의 중간 상태는 실제 세션 조회로 대조하고, 전체 해시는 트랜잭션 종료 후 계산한다.

| ID / 지원 복잡도 | 실제 실행 및 기대 결과 |
| --- | --- |
| C-R01 / C1~C3 | 살아 있는 Entity에 비치명적 H02 및 M01(HP·MP), 중간 HP·MP 실제 변화 확인. 롤백 후 H04와 전체 해시 일치. |
| C-R02 / C1~C3 | H03 좌표 변경 후 실제 PeekPosition/H09. 복구 후 기존 좌표·Zone 범위 결과와 일치. |
| C-R03 / C2~C3 | 실제 Consumable fixture를 준비하고 C04 수량 감소·소진 삭제. 롤백 뒤 InstanceId·수량·소유자·장비 관계 및 C01 복원. C03 신규 Instance 생성과 ID counter 재사용도 확인. |
| C-R04 / C2~C3 | C06 추가/제거·H06 만료 삭제, 신규 StatusInstanceId 및 stack/remaining 복원. C3에서는 H07 양수/0 쿨다운도 검증. |
| C-R05 / C1~C3 | H02 치명 피해로 HP=0·IsAlive=false 중간 확인, 복구 뒤 생존·HP 일치. 사망과 Entity 삭제를 구별. |
| C-R06 / C1~C3 | 실제 같은 16개 Entity에 다중 피해 및 이동을 단일 틱 범위에서 실행. 마지막 또는 중간 실패 주입 후 전부 복구, 성공 경로도 비교. |
| C-R07 / C3 | C08 다중 보상 fixture에서 실제 퀘스트 진행·보상 지급, 첫 보상 이후 FailAfter=1 주입. 진행도·지급된 Inventory·NextId 복원, 같은 세션 성공 재시도와 중복 지급 차단. |
| C-R08 / C1~C3 | D=1 및 D=10의 커밋 이력에서 H0~H10을 만들고 1턴·N턴 전 복구. 각 목표 해시, Tick/Turn/RandomState 및 ID 일치. 깊이 한계, 최초 Undo 및 폐기된 Checkpoint 접근 검증. |
| C-R09 / C1~C3 | 여러 턴 Undo/Redo 후 목표 상태 해시와 실제 결과, 경계에서 무변경. 데이터·이력 캡처의 참조 공유 문제가 없는지 반복 확인. |
| C-R10 / C1~C3 | 과거로 복구 → 실패 분기(기존 Redo 유지) → 정상 다른 명령 분기(기존 Redo 제거). 신규 CheckpointId 및 최종 해시가 독립 기준 분기와 일치. |

추가 회귀 fixture는 다음을 포함한다.

- C3에서 C09로 실제 많은 참조를 가진 Entity를 삭제한 뒤 관계 양방향, PartyMember, Attribute, Inventory·Equipment, Status, Skill, Quest 및 Transform 전체 복구를 확인한다. 새 Entity 생성·동일 턴 복구·다음 할당 ID의 일치까지 실행한다. C-R08~10의 커밋 복구에도 이 사례를 포함한다.
- 높은 Tick(> Int32.MaxValue), Turn>0, UInt64 상위 비트가 설정된 RandomState(예: `0xFEDCBA9876543210`), 실제 변경되는 세 ID counter를 사용한다. 복구 후 동일 PRNG 출력 및 새 ID가 나오고 세 counter 모두 보존됐는지 검증한다. 이러한 초기 상태는 격리 fixture의 세션에만 설정한다.
- Relation·Party·Attribute의 생성/삭제에 따른 복원, Typed Attribute의 0/false·텍스트·실수·누락, 반복 갱신/삭제/재삽입, 불변 초기 Master 대조, 이력·스냅샷 참조 공유 및 수명 문제를 검증한다.
- Commit 이후 Undo를 요청할 수 없는 Transaction 전략, 열린 트랜잭션의 SaveLoad/History 요청, 잘못된 Checkpoint·중복 scope, 기록/적용 중 실패, 취소·예외 뒤 동일 세션으로 재시도 가능한 상태를 검증한다. 이력 없는 방식의 미지원 조합은 Unsupported로 기록한다.
- C-SaveLoad의 정상·오류·재개방, 이력 Cursor 중간 저장 후 새 세션 Undo/Redo·분기를 포함한다.

정합성 기준군은 실제 명령을 순서대로 수행하는 Collection 세션이다. 검증용 독립 깊은 복제본을 checkpoint별로 보존해 기대 상태를 만들고, 각 전략의 첫 검증에서 사용한다. 동일 코드 경로의 자체 복구 결과만으로 정답을 만들지 않는다. 기준군 C# DeepCopy/Command/Delta도 고정 수동 fixture의 기대 값과 독립 replay로 확인한다.

## 7. 성능 측정 방법

명세 §15·§13.7~13.9를 유지한다. 데이터 시드 42, WorkloadSeed 100, 동일 명령·초기 상태·원자성 범위, I1_Standard를 사용한다.

| 측정 구간 | 포함 비용 |
| --- | --- |
| Hydration / Preparation | 초기 파일→실제 상태 적재, 인덱스·Statement 및 이력 기록 준비. 별도 기록. |
| Checkpoint / HistoryRecord | SAVEPOINT 생성, 깊은 복제·backup·실제 변경 캡처 및 직렬화, 이력 기록·커밋 비용. Turn 실행 및 이력 비용을 구분할 수 있는 경우 별도 집계하고 전체 합산 시간도 기록. |
| TransactionRollback | 실제 미커밋 복원, release/rollback 및 필요 정리 비용. Savepoint 생성과 outer 종료 비용을 명시. |
| Undo / Redo / Restore | 과거 상태 전이 적용, 트랜잭션, Snapshot 복구 연결·인덱스·statement 재구성 및 커서 갱신. |
| Save / Load | 실제 직렬화·디스크 파일 작성·close, 실제 재개방·역직렬화·세션 복구·준비. 파일 flush·검증 비용의 포함 위치와 storage bytes를 기록. |

- 공통 통계 Average/Median/P95/P99/Max, 실제 표본 수·처리량(단위 명시), 관리 Alloc bytes/op·GC 세대별 횟수, 관리 힙·Native(지원 시)·Process/Peak 메모리, HistoryBytes·StorageBytes, 변경 레코드·필드·고유 Entity 수를 기록한다. Memory 값은 실제 측정 근거를 명시하며 피크·유지 메모리·직렬화 payload 크기·관리 힙 할당량은 구별한다.
- `HistoryMemory`는 보관 객체·Snapshot/저널의 실제 메모리 측정 또는 신뢰할 수 있는 측정 근거를 기록하고, 직렬화 payload 크기와 구별한다. Unity Mono에서 할당 카운터가 0인 조건은 Phase 4/5 측정 방식을 참조한다. 지원 불가 값은 Unavailable 및 이유를 기록한다. GC/Profiler 및 잡음·스레드 조건을 함께 기록한다.
- 추적 생성, 검증용 전체 Canonical Export/해시 및 원본 파일 재개방을 측정에서 분리한다. 실제 전략 자체가 수행하는 복제·backup·이력 직렬화·파일 저장·복원은 측정 안에 둔다. 워밍업 후 같은 시작 상태·이력 깊이·Cursor를 준비하고 반복 간 상태가 누적되어 조건이 달라지지 않게 한다.
- HistoryDepth=1/10, CommandsPerTurn=10, MutationRate=1%, UndoRedoCycles=10을 빠른 대표 프로파일 설정으로 사용한다. 고유 변경 Entity 목표는 최소 1개 및 ceil(EntityCount×rate)로 정하고, 실제 변경 결과를 기록한다. 초기 Entity 선택 키 및 변경 모델은 동일 Trace에서 결정하며 no-op은 변경으로 계산하지 않는다. WorldState는 별도 모델 건수로 기록한다. 대상 수보다 명령 수가 적어 달성하지 못할 설정은 오류 또는 명시된 다른 프로파일로 처리한다.
- 정합성 검증에서는 C-R08~10과 C-R07·C09 복합 사례의 실제 변경 전후 및 복원 목표 해시를 확인한다. 측정에서는 블록 단위 초기·최종 해시와 대표 목표의 정합성을 대조한다. 동일한 조건 사이의 비교만 보고한다. 본 프로파일의 소수 반복은 빠른 연결·성능 관측이며 최종 논문용 표본은 Phase 8에서 확장한다.

## 8. 빠른 Unity 실행 계획

Unity 6000.3.14f1의 격리 Editor 배치에서 단계별로 검증한다. 입력은 이미 발행된 S100·S1K, Seed 42, FixedV1을 읽기 전용으로 사용한다. DatasetId별 각 필요 Format/Shape의 `VerifyPublished` 결과를 실행 중 재사용하여 반복 reopen을 줄인다. C-R07 다중 보상·큰 WorldState 등 수동 fixture는 유효한 원래 상태를 복제하여 별도 실험 출력 루트 또는 메모리에서 준비한다. Phase 5의 다중 보상 fixture 작성 절차를 활용하며 공유 Master 목록을 직접 바꾸지 않는다. 각 fixture는 초기 Master와 기준 해시를 별도로 확정한다.

| 단계 | 기본 실행 범위 | 확인 항목 |
| --- | --- | --- |
| 1. 스모크 | S100/C3, Collection·SQLite Native Relational·LiteDB Document | 실제 rollback, C-R08~10(먼저 D=1), SaveLoad. 실패하면 해당 구현 먼저 교정한다. |
| 2. S100 핵심 정합성 | S100/C3, 기존 11개 경로 및 §4의 각 방식 | C-R01~07(미커밋), C-R08~10·SaveLoad(지원 이력 방식), C3 삭제·World·타입 fixture. D=10의 대표 목표, D=1 경계, 각 방식 짧은 반복 Undo/Redo 및 분기. SQLite Native/ORM의 공유 snapshot 복귀 경로도 확인. |
| 3. 복잡도 경계 | S100/C1·C2, Collection·SQLite Native Relational·LiteDB Document | C1 HP/이동/사망/Entity와 C2 Inventory/Status, 지원하지 않는 연산 무변경을 검증. 다른 Shape에 필요한 경계는 결함 발견 시 집중 실행. |
| 4. S1K 대표 정합성·측정 | S1K/C3, Collection·Optimized Collection, SQLite Native Relational, SQLite ORM Relational, LiteDB Document | 해당 엔진군의 미커밋 롤백·이력·Snapshot/DeepCopy·Command/Delta·실제 SaveLoad 대표 사례. 필요시 S100에서 발견된 Shape별 차이만 추가. |
| 5. 짧은 측정 | S100/C3 및 S1K/C3 대표 경로 | 워밍업 1회·측정 3회, D=1/10, 10명령/턴, Undo/Redo 10 cycles(대표 경로), MutationRate=1%. 세부 설정·실제 반복 수 및 생략 항목 기록. |
| 6. B안 회귀 | 영향받은 S100·S1K 중심 | 기존 H02/H03/H07, C03/C04/C08/C09, Mixed 100명령/1틱·rollback 등 변경 경계만 검증. 트랜잭션/공통 실행 경계의 경우 기존 Phase 5 Regression을 우선 실행. |

실행 시간이 길어지면 S100 정합성 및 S1K 대표 검증을 우선하고 성능 반복부터 축소한다. 한 배치의 권장 시간은 5~10분 이하로 설정하고 예산 초과 시 조합/안전한 턴 경계에서 중단하여 결과를 남긴다. 전체 S10K/S100K, HistoryDepth=30/100, MutationRate=50/100%, CommandsPerTurn=100/1000 및 UndoRedoCycles=100/1000 조합, Phase 3.7 전수 검증, Phase 4/5 장시간 전수 재측정은 이번 기본 실행에서 제외한다. 일반화된 구현이 해당 인자를 지원하더라도 미실행을 명확히 남긴다.

### 권장 배치 진입점 및 인자

`ResearchCPhase6Validation.RunPhase6` (신규). 기존 Phase 4/5 스타일을 기준으로 다음 입력을 지원하고 실제 구문을 보고한다.

```text
Unity -batchmode -nographics -projectPath "<격리 프로젝트>" -executeMethod ResearchCPhase6Validation.RunPhase6 -sme6InputRoot "<원본 StreamingAssets>" -sme6ReportRoot "<별도 보고 디렉터리>" -sme6Mode Verify -sme6Scales S100 -sme6Complexities C3_High -sme6BudgetSeconds 600 -logFile "<격리 로그>"
```

- S1K 대표 실행은 위 명령에서 `-sme6Mode Both -sme6Scales S1K -sme6Complexities C3_High -sme6Engines Collection,OptimizedCollection,SQLiteNative/Relational,SQLiteORM/Relational,LiteDB/Document -sme6Warmup 1 -sme6Measure 3 -sme6Depths 1,10 -sme6CommandsPerTurn 10 -sme6MutationRate 1 -sme6UndoRedoCycles 10`을 사용한다(엔진 선택 구문은 기존 Phase 5 규칙을 우선한다).
- 공통 B 경계를 수정했을 때는 기존 `ResearchBPhase5Validation.RunPhase5`의 실제 실행 인자 `-sme5Mode Regression -sme5Scales S100,S1K -sme5Complexities C1_Low,C3_High`와 `-sme5InputRoot`·`-sme5ReportRoot`를 전달한다. 필요한 Hot 회귀는 `ResearchBPhase4Validation.RunPhase4`에서 S100/C3, `-sme4Ops H02,H03,H07 -sme4Warmup 2 -sme4Measure 4`로 제한한다.
- Modes: `Verify`, `Measure`, `Both`, `Regression`. 측정 모드에서도 초기 입력 검증과 측정 결과 정합성 확인이 필요하다.
- 선택 인자: `-sme6Scales`, `-sme6Complexities`, `-sme6Engines`, `-sme6Strategies`, `-sme6Cases`, `-sme6Depths`, `-sme6CommandsPerTurn`, `-sme6MutationRate`(퍼센트 정수), `-sme6UndoRedoCycles`, `-sme6Warmup`, `-sme6Measure`, `-sme6BudgetSeconds`. 기본 S100·빠른 프로파일, 필요시 S1K 별도. §13.7의 전체 프로파일 변수는 설정할 수 있게 구현하되 이번에는 빠른 범위만 실행한다. 범위를 검증하고 선택 필터에서 누락한 항목은 계획 범위와 구분한다.
- 종료 코드 0은 선택한 필수 검증이 모두 성공한 경우, 그 외 기대 불충족·실패·예산/취소로 필수 검증 미완료 시 비영(Non-zero) 코드다. Unsupported/Skipped/Missing/Timeout/Cancelled/NotStarted를 구별한다. 구현 오류를 Unsupported로 숨기지 않는다.
- 실행별 RunId와 `phase6-report.json`, `phase6-report.md`, 로그를 남긴다. 입력 루트·실행 환경·코드 버전이 다른 증적을 혼합하지 않는다. Output/Report 루트는 StreamingAssets 발행 경로와 분리한다. Phase 8에서 재사용할 수 있도록 결과 DTO/Runner를 가능한 범위에서 UnityEditor 의존성 없이 구성한다.

## 9. 구현 순서 및 수정 대상

기존 파일을 확인한 후 아래 파일명은 필요 최소 범위에서 조정한다.

| 경로 | 작업 |
| --- | --- |
| `Assets/01.Scripts/ResearchC/CheckpointHistory.cs` | Checkpoint·Cursor·HistoryDepth·상태 전이·복구/분기 계약. |
| `Assets/01.Scripts/ResearchC/ResearchCWorkload.cs` | C-R01~10 공통 Trace 및 World 진행, fixture/기대 상태. |
| `Assets/01.Scripts/ResearchC/ResearchCStrategies*.cs` | Snapshot, 실제 DB 변경 이력, C# Command/Delta, 세션 복구 어댑터. 방식별 필요 파일로 구성. |
| `Assets/01.Scripts/ResearchC/ResearchCSave*.cs` | C 전용 버전·Manifest·상태/이력 저장 및 실제 재개방. |
| `Assets/01.Scripts/ResearchB/HotPathSession.cs` 및 관련 partial 파일 | C용 World 읽기·쓰기, 활성 트랜잭션/실제 변경 캡처, snapshot/restore에 필요한 최소 경계. 기존 호출 및 B 기본 프로파일 보존. |
| `Assets/01.Scripts/Editor/ResearchCPhase6Validation.cs` | 집중 검증·짧은 측정 실행기, 구조화 보고서 및 기존 B 회귀 진입점 재사용. |
| `Docs/RESEARCH_DATA_DESIGN.md` | 구현·검증 완료 후 실제 Phase 6 상태·증적·미완료 항목·실행 인자를 기록. Phase 8 계획 유지. |

1. 공통 WorldState·체크포인트·Trace 계약과 C-R01~07 fixture를 정의하여 현재 11개 세션의 미커밋 복구에 연결한다.
2. 실제 SQLite Savepoint, LiteDB Transaction, C# Journal과 세션 내 World 진행·복구를 검증한다.
3. 이력 Cursor·깊이·분기 제어, C# Deep Copy 및 SQLite Snapshot을 구현하고 C-R08~10을 연결한다.
4. 실제 SQLite/LiteDB 변경 이력 및 C# Command/Delta를 연결하고 복구 실패·삭제 cascade·난수·ID 경계를 검증한다.
5. C-SaveLoad를 구현하고 실제 파일 재개방 후 신규 세션·이력 복원으로 이어지는 경로를 검증한다.
6. 빠른 배치 및 영향받은 B안 회귀를 실행하고 결과를 기록한다.

기존 클래스 또는 인터페이스의 어댑터, 필요한 partial 및 기존 데이터 API를 우선한다. Phase 6의 기록 기능은 C 전략에서 활성화하고 기존 B 일반 실행의 측정·할당 비용을 불필요하게 늘리지 않는다. 신규 .meta는 Unity가 생성한 GUID를 보존한다.

## 10. 최종 완료 및 인계 기준

- [ ] §4의 필수 비교 방식이 실제 세션 및 상태에서 작동하며 적용 가능한 Shape·Complexity별 비교 결과와 미지원 범위가 기록됐다.
- [ ] C-R01~10, 깊이 제한, 분기, 실제 상태 저장·재개방, 열린 트랜잭션 거부, 복구 실패 후 안전 상태가 검증됐다.
- [ ] 변경 후 차이 및 복구 목표의 실제 Canonical 해시, Validator, 모델별 키·건수·주요 결과·World/ID/PRNG의 일치가 확인됐다. 기존 B Warmup/Prepare/인덱스·정합성 계약이 유지된다.
- [ ] S100·S1K 빠른 검증/측정의 실제 범위와 통과/실패/미실행 항목, 반복 수, 측정 조건 및 증적이 기록됐다. 전체 성능 실험 완료와 빠른 검증 완료는 구별한다.
- [ ] 타깃 소스 외 기존 A안·V2 생성/저장 코드와 발행 경로의 보존을 확인했다. 착수 전후 Git 차이 및 전체 V1/V2 파일 목록·크기·시각을 대조하고, 실제 읽은 S100/S1K DB·Manifest와 테스트 영향 경로는 SHA-256을 대조한다. 대용량 전체 SHA-256 전수 재계산은 기존 신뢰 가능한 증적을 활용하거나 별도 수행하며 실제 해시 비교 범위를 명시한다. 보존 작업 중 발행 루트로 내보내거나 수정하지 않는다.
- [ ] Unity 배치 종료 코드와 실제 명령, 원본 보호 상태, 보고서 경로, 변경 파일, 재사용한 코드, 남은 결함·한계 및 미검증 범위를 인계한다.

보고서에는 TestId/Strategy/Engine/Shape/Scale/Complexity, SourceDatasetId 및 입력 해시, TraceHash·각 checkpoint의 기대/실제 해시, 비교한 결과 및 실패 사유를 포함한다. 각 측정의 통계·메모리·이력 크기·실제 수행 건수·빌드 환경도 포함한다. Phase 3.7 전수 검증이 미완료인 상태를 유지한다. Phase 6 외 기능 개발 및 병합은 수행하지 않는다.
