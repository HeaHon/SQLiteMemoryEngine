# SQLiteMemoryEngine

**로컬 인메모리 DB 기반 게임 데이터 관리 아키텍처의 실용성 및 성능 검증 연구**

Unity/C# 게임에서 애플리케이션 컬렉션이 담당하던 데이터 조회, 상태 변경, 저장 및 복구를 SQLite `:memory:` 등의 로컬 DB로 옮겼을 때 요구 성능과 데이터 정합성을 확보할 수 있는지 연구한다.

- **핵심 연구** — 게임 런타임의 읽기·쓰기를 DB에서 직접 처리하는 방식의 실현 가능성
- **연구 환경** — Unity Editor와 Windows x64 Standalone에서 동일한 데이터와 명령으로 정합성 및 성능 비교
- **현재 결과** — 최신 S100·S1K 통합 실행에서 계획 299개 중 210개 검증 통과, Fail 0개, 시간 예산으로 89개 미완료

> 현재 실측은 SQLite Native의 소규모 런타임 적용 가능성을 지지한다. 전체 게임의 프레임 성능과 대규모 데이터에서의 확장성은 추가 측정이 필요하다.

**상세 자료** — [연구 데이터 설계 명세서](Docs/RESEARCH_DATA_DESIGN.md) · [개발 지침](AGENTS.md)

## 목차

1. [연구 목적과 설계](#1-연구-목적과-설계)
2. [연구 A·B·C](#2-연구-ab-c)
3. [실험 대상 및 비교군](#3-실험-대상-및-비교군)
4. [공통 데이터 구조와 데이터셋 규칙](#4-공통-데이터-구조와-데이터셋-규칙)
5. [벤치마크 체계](#5-벤치마크-체계)
6. [최신 실험 환경 및 결과](#6-최신-실험-환경-및-결과)
7. [연구 결론](#7-연구-결론)
8. [실행 및 결과 확인](#8-실행-및-결과-확인)
9. [프로젝트 구조](#9-프로젝트-구조)
10. [AI 도구 활용](#10-ai-도구-활용)
11. [현재 프로젝트의 문제점과 연구 한계](#11-현재-프로젝트의-문제점과-연구-한계)

## 1. 연구 목적과 설계

일반적인 Unity 게임은 아이템, 캐릭터, 인벤토리, 퀘스트 같은 상태를 `List`, `Dictionary` 등의 C# 컬렉션에서 관리한다. 관계가 복잡해질수록 검색, 관계 탐색, 여러 데이터의 일관된 변경 및 상태 복구 로직도 게임 코드로 구현해야 한다.

이 프로젝트는 게임 로직이 로컬 인메모리 DB를 상태의 단일 원본으로 사용하도록 설계하고, 기존 컬렉션 기반 구현과 동일한 데이터 및 연산을 실행해 비교한다. 인메모리 DB도 프로세스 종료 이후 상태를 유지하려면 명시적인 파일 저장이 필요하며, 그 비용은 연구 C에서 별도로 측정한다.

```mermaid
flowchart TD
    Game[Unity 게임 로직]
    Store[인메모리 DB / 단일 원본 상태]
    Master[Master Data 조회]
    Runtime[Runtime State 조회 및 갱신]
    Recovery[트랜잭션 및 이력 복구]
    Disk[로컬 파일 저장 및 재개방]
    Game --> Store
    Store --> Master
    Store --> Runtime
    Store --> Recovery
    Recovery --> Disk
```

연구 우선순위는 **B → C → A**이며, 연구 질문은 다음과 같다.

- DB의 관계 조회와 조건 검색을 게임의 데이터 관리에 직접 활용할 수 있는가?
- 게임의 반복적인 읽기·쓰기 및 비정기 복합 연산에서 요구 성능과 원자성을 만족하는가?
- 트랜잭션과 변경 이력으로 게임 상태 복구 및 저장을 통합할 수 있는가?

## 2. 연구 A·B·C

### A — Master Data 로드 및 조회

아이템, 캐릭터 정의, 스킬, 퀘스트 등의 읽기 전용 Master Data를 전체 적재하거나 필요한 필드와 관계만 조회하는 비용을 비교한다.

| 구분 | 실험 연산 |
| --- | --- |
| V1 | 전체 Bulk Load, Case A PK 단건, Case B 복합 조건, Case C 관계 탐색, Case D 부분 필드 추출 |
| V2 | A-01 전체 적재, A-02 PK 조회, A-03 범위, A-04 조건, A-05 정렬, A-06 아이템 효과, A-07 퀘스트 관계, A-08 Projection, A-09 집계 |
| 정합성 fixture | A-10 가변 속성의 키, 타입, 누락, null, 0, false 구분 |

V1은 기존 `QuerySpec`·`IQueryBenchmarkSession` 및 Bulk Load 등록부를 사용한다. RocksDB의 조건 조회와 관계 탐색에는 프리픽스 탐색·보조 키·C# 결과 조립을 사용한다. V2는 공통 Canonical Master를 기준으로 `MasterLoader`, `MasterEngines` 등의 실제 DB 조회 결과(행, 열, 타입, 값, 정렬)를 대조한다. 반복 적재는 Master 해시도 확인한다.

### B — In-Memory DB 기반 런타임 상태 관리 (핵심)

게임 중 HP, MP, 좌표, 인벤토리, 장비, 스킬, 퀘스트 등 실제 상태를 DB에서 조회하고 변경한다.

| 경로 | 실행 시점 | 실험 연산 |
| --- | --- | --- |
| Hot-Path (`H01`~`H10`) | 매 프레임·틱 | 상태·HP 조회, 피해·이동·쿨다운·범위 검색, 16개 Entity 배치 갱신, 복합 트랜잭션 |
| Cold-Path (`C01`~`C10`) | 상점/UI·비정기 이벤트 | 인벤토리 필터·상점 검색, 아이템 획득/소비, 장비 변경, 상태·스킬·퀘스트 보상, Entity 생성·삭제 및 집계 |
| Mixed-Path (`Mixed`) | 실제 틱의 혼합 부하 | 동일한 명령 Trace를 조회·쓰기·트랜잭션과 함께 반복 수행 |

SQLite는 디스크 DB를 `:memory:`로 적재하며 LiteDB는 `MemoryStream`을 사용한다. 각 구현은 같은 초기 Canonical 상태와 명령을 실행하고, 조회 반환값 및 변경 후 `CanonicalStateHash`를 기준 구현과 대조한다. 초기 적재와 검증 해시 계산은 순수 연산 시간과 분리한다. 복합 변경은 트랜잭션 경계를 적용하고 실패 시 이전 상태와 ID 생성 상태의 복구 여부를 확인한다.

### C — 게임 상태 저장 및 롤백

복수 엔티티를 변경하는 게임 동작을 안전하게 취소하고, 확정된 이전 상태를 복원하거나 파일로 저장·재개방하는 비용을 비교한다.

| 구분 | 실험 연산 및 방식 |
| --- | --- |
| 미커밋 롤백 (`C-R01`~`C-R07`) | C# Journal, SQLite SAVEPOINT/ROLLBACK, LiteDB Transaction. 다중 보상 중간 실패, ID 복원, 재시도·중복 지급 방지 포함 |
| 커밋된 상태 이력 (`C-History`) | C# Deep Copy/Command/Delta, SQLite Snapshot/ChangeLog, LiteDB History. 이력 기록, Undo, Redo, Restore, 분기 |
| 파일 저장·복원 (`C-SaveLoad`) | 현재 상태만 저장(StateOnly), 이력을 포함한 저장(WithHistory), SQLite NativeBackup |

미커밋 상태 취소와 커밋 후 과거 상태 복원은 서로 다른 이력 경계를 가진다. 각 전략의 실제 상태 복원 후 기대 해시, WorldState와 ID 카운터, 저장·재개방 해시를 검증한다. 복구 시간, 이력 payload 크기 및 파일 저장·복원 시간을 독립 지표로 측정한다.

## 3. 실험 대상 및 비교군

| 구분 | 엔진 / 구현 | 저장·처리 방식 | 적용 범위 |
| --- | --- | --- | --- |
| 기준군 | C# Collection | Dictionary·컬렉션 기반 상태 관리 | B, C |
| 최적화 기준군 | OptimizedCollection | 배열·슬롯·키 기반 접근 등 최적화된 C# 컬렉션 | B, C |
| 관계형 DB | SQLite Native | SQLite C API 직접 호출 및 Prepared Statement · `:memory:` | A(V1/V2), B, C |
| 관계형 DB | SQLite ORM | SQLite-net ORM · `:memory:` | A(V1/V2), B, C |
| 문서형 DB | LiteDB | BSON 파일 · 인메모리 `MemoryStream` | A(V1/V2), B, C |
| 키-값 DB | RocksDB | 로컬 KV 저장 및 보조 프리픽스 키 | A(V1) |

V2의 SQLite Native·SQLite ORM·LiteDB는 각각 Relational·Document·Sparse를 지원한다. 따라서 A V2는 9개 엔진/Shape 경로, B·C는 Canonical C# 비교군 2개를 포함해 11개 경로를 구성할 수 있다. C의 복구·저장 전략은 엔진별 지원 범위에 따라 선택한다. RocksDB는 V1 조회/적재 연구에 포함된다. FlatBuffers, MessagePack, RawBinary, JSON 직렬화 포맷의 추가 조회 성능 연구는 후속 범위다.

## 4. 공통 데이터 구조와 데이터셋 규칙

### V1 / V2 데이터의 역할

- **V1** — 기존 조회 및 Bulk Load 연구용 데이터셋. Shape별 `RelDataModels`, `DocDataModels`, `SparseDataModels`와 기존 로더·쿼리 엔진을 사용한다.
- **V2** — A·B·C를 함께 비교하기 위한 Canonical Data Model 기반 데이터셋. 하나의 논리 상태를 생성하고 엔진·Shape별 Mapper/Format Builder로 저장한다. 파일을 다시 열어 논리 데이터로 복원한 뒤 SHA-256 상태 해시, 키·타입·참조·모델별 건수를 확인한다.

V2는 Master와 Runtime을 분리한다. Master에는 캐릭터·아이템·지역·효과·스킬·퀘스트 정의 및 보상이 있고, Runtime에는 Entity, 좌표, HP/MP, 인벤토리, 장비, 상태이상, 스킬, 관계, 가변 속성과 월드 진행/난수/ID 상태가 있다.

```mermaid
flowchart TD
    Request[Scale / Complexity / Seed / Distribution]
    Generator[Canonical Data Generator]
    Master[Master Data]
    Runtime[Runtime State]
    Mapper[Relational / Document / Sparse Mapper]
    DB[(SQLite / LiteDB)]
    ReadBack[읽기 전용 재개방 / 역변환]
    Verify[건수 / 참조 / 타입 / SHA-256 검증]
    Request --> Generator
    Generator --> Master
    Generator --> Runtime
    Master --> Mapper
    Runtime --> Mapper
    Mapper --> DB
    DB --> ReadBack
    ReadBack --> Verify
```

### 데이터 규모 (Scale)

| 식별자 | 기준 규모 (V2 Runtime Entity 수) |
| --- | ---: |
| `S100` | 100 |
| `S1K` | 1,000 |
| `S10K` | 10,000 |
| `S100K` | 100,000 |

V1에서는 각 Shape의 데이터 생성 규칙에 따른 기준 규모이며, V2에서는 정확한 Runtime Entity 수다. 관련 인벤토리·장비 등의 총 레코드 수는 Complexity와 Distribution에 따라 달라진다. V2 Master는 별도 `RuntimeDefaultV1` 프로파일이며 RuntimeScale에 따라 늘어나지 않는다.

### 데이터 복잡도 (Complexity)

| 식별자 | V2 논리 데이터 구성 | Master 레코드 수 |
| --- | --- | ---: |
| `C1_Low` | 기본 정의, Entity·좌표·WorldState | 5,600 |
| `C2_Mid` | C1 + 인벤토리·장비·상태이상·태그·효과 관계 | 13,500 |
| `C3_High` | C2 + 스킬·퀘스트·보상·파티·엔티티 관계·가변 속성 | 19,800 |

### 데이터 형태 (Shape)

동일한 V2 논리 데이터를 다음 세 형태로 저장해 구조의 영향을 비교한다.

| Shape | 논리 구조 | SQLite | LiteDB |
| --- | --- | --- | --- |
| `Relational` | 정규화된 레코드와 관계 | 테이블, PK/FK, STRICT | 모델별 컬렉션, 단일·복합 키 |
| `Document` | 소유 Entity의 하위 상태를 임베딩 | PK + JSON TEXT payload | 중첩 BSON 문서 |
| `Sparse` | 기본 필드 및 타입이 있는 동적 속성 | 기본 테이블 + Typed EAV | 기본 컬렉션 + 동적 BSON 필드 |

### 파일명과 저장 경로 (Standard Naming Convention)

V1 파일명은 아래 표준을 유지한다.

```text
GameData_[Scale]_[Complexity]_[Shape].[ext]
Assets/StreamingAssets/[Format]/[Shape]/[Scale]/GameData_[Scale]_[Complexity]_[Shape].[ext]
```

예를 들어 `GameData_S100_C1_Low_Relational.db`는 S100 단순 관계형 DB이고 `GameData_S1K_C3_High_Document.db`는 S1K 고복잡도 문서형 DB다. V1 RocksDB는 동일한 기본 이름의 디렉터리를 사용한다.

V2는 동일한 식별 축에 논리 데이터 버전과 `DatasetId`를 추가한다.

```text
Assets/StreamingAssets/V2/[Format]/[Shape]/[Scale]/[DatasetId]/
├── GameData_V2_[Scale]_[Complexity]_[Shape].db
└── GameData_V2_[Scale]_[Complexity]_[Shape].manifest.json
```

- `DatasetId`는 논리 생성 조건에서 결정되는 `v2-<64자리 SHA-256>` ID로 동일한 Canonical 요청의 저장 형태들을 연결한다.
- 기본 `DataSeed = 42`, `MasterProfile = RuntimeDefaultV1`이고 `FixedV1`(고정 수량) 및 `WeightedV1`(가중 분포)을 지원한다. Manifest에는 생성 조건·스키마 버전·논리/물리 건수·해시 등 재개방 검증에 필요한 정보가 포함된다.
- V2의 기본 전수 발행 계획은 Seed 42 기준 2개 Format × 3개 Shape × 4개 Scale × 3개 Complexity × 2개 Distribution = 144개 DB·Manifest 묶음이다. 현재 연구 명세서의 발행·재개방 기록은 133/144개이며 남은 11개는 S100K/C3 조합이다.

## 5. 벤치마크 체계

### 공통 실행 흐름

1. Scale·Complexity·Shape, 엔진, 데이터 시드, WorkloadSeed(기본 100), 연산·반복 수와 복구 깊이를 결정하여 `ExperimentPlan`을 구성한다.
2. 기존 발행 파일·Manifest·초기 상태 해시와 지원 범위를 확인하고 세션을 준비한다.
3. 동일한 명령과 기대 결과를 기준으로 정합성을 검사한다. DB마다 동일한 조건 검색·정렬·관계 탐색·Projection 및 실제 결과 생성을 수행한다.
4. 워밍업과 실제 측정을 구분한 후, 반환값·상태 변경·복구를 다시 검증한다. Cold-Path 반복은 동일 초기 상태를 복원해 비교하고 Mixed는 연속 틱 상태를 유지한다.
5. 유효 표본만 통계에 포함하고, 종료 시 연구별 검증 상태와 요약·원시 표본·파일 해시를 출력한다. 예산 초과·취소·미지원·누락도 별도 상태로 기록한다.

### 실행 프로필

| 프로필 | 기본 실험 범위 |
| --- | --- |
| `Smoke` | S100/C3의 선택된 대표 연산 및 비교군, 빠른 기능 확인 |
| `Quick` | S100·S1K/C3의 대표 비교군에서 A·B·C 연산 전체 범위 |
| `Coverage` | S100의 C1~C3 및 지원 엔진/Shape 경계 |
| `Research` | 사용자 지정 Scale·Complexity·엔진·연산·전략·반복 및 이력 조건 |

기본 Quick 계획에서 A-01은 워밍업 1회·측정 3회, A-02~09는 2회·8회, B Hot-Path는 16회·32회, Cold-Path는 1회·3회, Mixed는 워밍업 2틱·측정 8틱·20명령/틱이다. C는 대표 반복 3회, 이력 기준 깊이 2·3턴·기본 4명령/턴을 사용한다. 개별 연산의 경계 사례와 Section은 별도로 기록한다.

### 지표와 출력 계약

| 항목 | 기록 내용 |
| --- | --- |
| 시간 | Stopwatch ticks/frequency, ms, Min/Max, Avg, P50/P95/P99, 표본 표준편차 |
| 처리량 | 유효 연산 건수 ÷ 유효 측정 시간 합계(초), 실제 반환 행/명령 수 |
| 메모리·GC | 관리 할당량(Bytes/op) 지원 여부, Gen0/1/2 GC, 지원 가능한 관리 힙·이력 payload·프로세스 메모리 |
| 정합성 | 조회 결과, 입력/기대/최종 상태 해시, 성공·실패·복구 상태 |
| 복구 | 기록·Rollback·Undo/Redo·Restore·Branch, SaveWrite·Load·Hydrate·전체 SaveLoad 구간 |

- 분위수는 nearest-rank 방식이다. 유효 표본이 0개이면 시간 통계는 null이고, 1개이면 표본 표준편차는 null이다.
- `RunId`, `CombinationId`, `AttemptId`, `SampleId`, `PlanHash`, `EnvId`로 계획과 표본을 추적한다. 성능 통계는 동일 조건·Section의 측정 표본을 사용한다.
- 실패·취소·시간 초과·미실행 항목은 유효 집계에서 제외한다. 워밍업 표본은 원시 기록에 남긴다. `ResultAuditor`가 출력 파일과 요약 통계를 원시 표본에서 독립적으로 검산한다.
- 실행 상태는 Pass, Fail, Unsupported, Missing, Skipped, Timeout, Cancelled, NotStarted로 구분한다. 재개 시 동일 계획·실행 환경·입력 경로 및 입력/시도/표본 해시를 확인해 유효한 완료 증적을 재사용한다.

## 6. 최신 실험 환경 및 결과

아래 수치는 **2026-12-22 최신 Standalone 실측 Run `20261222T153040Z-da4fb8` 하나에서만** 가져왔다. 결과 원본은 해당 Run의 출력 ZIP `20261222T153040Z-da4fb8.zip`이며 저장소 외부에 보관한다. 파일 내 Manifest에 기록된 1,316개 파일의 크기·SHA-256과 `summary.csv` 993행의 유효 표본 수·P50/P95/P99를 원본 `samples.csv`에서 재확인하여 모두 일치했다.

### 측정 환경

| 항목 | 실제 조건 |
| --- | --- |
| 실행 환경 | Unity 6000.3.14f1, WindowsPlayer (Windows x64 Standalone) |
| OS | Windows 11, 빌드 10.0.26300 |
| CPU | Intel Core i9-13900H (20 logical processors) |
| RAM | 16,003 MB (Unity 보고값) |
| Scripting Backend / Runtime | Mono / 4.0.30319.42000 |
| Build | 비개발(Development=False), AppVersion 0.1.0 |
| 프로필 및 모드 | Quick / VerifyAndMeasure |
| 데이터 | V2 및 A-10 fixture, S100·S1K, C3_High, FixedV1 |
| 시드 | DataSeed 42 / WorkloadSeed 100 |
| 시간 예산 | 300초(기록된 실행 경과 약 302.93초) |
| 대표 비교군 | A: SQLite Native·ORM(Relational), LiteDB(Document). B: Collection, OptimizedCollection, SQLite Native(Relational), LiteDB(Document). C: Collection, SQLite Native(Relational), LiteDB(Document) |
| 관리 할당량 카운터 | 미지원(AllocationBytes 빈 값/JSON null 및 사유 기록) |
| PlanHash | `bc40f50238bb6dfd88cb4a41cc6b9c90fa552056c3017a4a954a45a14a3193f8` |
| EnvId | `e0166f81fc28d04e` |

### 전체 검증 현황

| 연구 | 계획 조합 | Pass | Fail | Timeout | NotStarted |
| --- | ---: | ---: | ---: | ---: | ---: |
| A | 57 | 57 | 0 | 0 | 0 |
| B | 168 | 116 | 0 | 1 | 51 |
| C | 74 | 37 | 0 | 0 | 37 |
| **합계** | **299** | **210** | **0** | **1** | **88** |

210개 Pass 중 성능 측정이 유효한 항목은 207개다. 유효 측정 표본은 5,440개이며 워밍업 표본 366개를 포함한 전체 기록은 5,806개다. A는 S100·S1K V2 54개 및 정합성 전용 A-10 fixture 3개를 검증했다. B는 S100의 84개 조합 전부, S1K에서 Collection 21개·OptimizedCollection 11개를 통과했다. S1K SQLite·LiteDB는 미시작 상태이며 S1K OptimizedCollection의 C02는 시간 예산으로 중단됐다. C는 S100 37개 조합 전부 통과했으며 S1K 37개는 미시작 상태다. 기대/최종 해시가 모두 기록된 159개 항목(A 벌크 6개, B 116개, C 37개)에서 해시 일치를 확인했다. 300초 예산으로 전체 계획의 검증 통과 비율은 210/299(70.2%)다. 이번 Run의 측정 대상은 V2 및 A-10 fixture이며 V1과 RocksDB의 성능 결과는 포함되어 있지 않다.

### A — Master Data 조회 성능

**S1K RuntimeScale / C3_High, `RuntimeDefaultV1` Master 19,800개 레코드. P95(ms), 낮을수록 빠름.** 각 행은 동일한 대표 요청을 비교한다. 전체 적재의 유효 반복은 3회, 조회는 요청별 8회다.

| 연산 | SQLite Native (Relational) | SQLite ORM (Relational) | LiteDB (Document) |
| --- | ---: | ---: | ---: |
| A-01 전체 적재 | **46.2294** | 70.9028 | 295.9639 |
| A-02 아이템 PK 단건(중간 키) | **0.3145** | 0.4620 | 0.3528 |
| A-04 복합 조건(Weapon/Rare+/Lv<=40) | **0.9066** | 1.3571 | 88.4740 |
| A-07 퀘스트 관계(LEFT JOIN 대상) | **0.5333** | 0.7492 | 48.9602 |
| A-08 가격 Projection | **0.3984** | 0.4040 | 0.4424 |
| A-09 집계 | **0.7126** | 0.7793 | 88.0714 |

SQLite Native의 대표 복합 조건 질의는 LiteDB 대비 약 98배 짧은 P95 시간을 보였으며, 대표 관계 조회는 약 92배 짧았다. 해당 비교에는 엔진과 저장 Shape의 차이가 함께 반영되어 있다. S100/S1K의 Master 수량 및 해시가 동일하므로 두 RuntimeScale 값을 Master 자체의 규모별 성능 증가율로 해석하지 않는다.

### B — 런타임 상태 관리 성능 (핵심)

S100 / C3_High, Hot-Path는 연산별 유효 표본 32개, Mixed는 20명령/틱·유효 측정 8틱이다. P95 시간 단위는 ms다.

| 연산 | Collection | OptimizedCollection | SQLite Native (Relational) | LiteDB (Document) |
| --- | ---: | ---: | ---: | ---: |
| H01 HP 조회 | 0.0003 | **0.0002** | 0.0018 | 3.0935 |
| H02 피해 처리 | **0.0005** | 0.0009 | 0.0113 | 2.7027 |
| H03 이동 | **0.0003** | 0.0011 | 0.0043 | 4.0092 |
| H08 16개 Entity 배치 갱신 | 0.0032 | **0.0008** | 0.0228 | 14.8193 |
| H09 범위 검색 | 0.0030 | **0.0019** | 0.0198 | 7.2186 |
| H10 피해+상태 복합 트랜잭션 | **0.0008** | 0.0037 | 0.0195 | 3.1546 |
| Mixed (20명령/틱) | 0.0258 | **0.0186** | 0.4370 | 16.4447 |

60Hz의 기준 프레임 예산 16.67ms 대비 Mixed의 P95 데이터 처리 비용은 SQLite Native 약 2.62%, LiteDB 약 98.65%다. 이 측정의 SQLite Native 혼합 틱은 8/8에서 16.67ms 이내였고, 대표 Hot-Path 10종의 최대 P95는 0.1431ms였다. Collection의 절대 연산 시간이 가장 짧으며, SQLite Native는 소규모 데이터 중심 런타임 적용에 필요한 시간 여유를 보여준다.

Cold-Path의 넓은 범위 상점 검색 및 정렬(C02, `1:C02`, 측정 3회)은 SQLite Native 17.2717ms, LiteDB 97.9506ms의 P95를 기록했다. 복합 검색은 결과 범위와 호출 주기에 따른 비용 관리가 필요하다.

### C — 상태 복구 및 저장 성능

S100 / C3_High, 이력 깊이 2, 3턴, 기본 4명령/턴의 이력 실측이다. Record는 9개, Undo/Redo는 각 6개 유효 표본으로 계산한 P95(ms)다.

| 이력 전략 | Record | Undo | Redo | 기록된 payload 크기 (B) |
| --- | ---: | ---: | ---: | ---: |
| C# DeepCopy | 4.0040 | 5.8150 | 5.4760 | 측정 불가 |
| C# Command | 6.3733 | 166.2609 | 47.9952 | 7,394 |
| C# Delta | 7.4729 | 176.6178 | 164.1752 | 6,077 |
| **SQLite Snapshot** | **1.5305** | **0.9018** | **0.6209** | 2,273,280 |
| SQLite ChangeLog | 4.1709 | 2.7158 | 2.6735 | 측정 불가 |
| LiteDB History | 98.0753 | 3.7342 | 3.7266 | 42,677 |

SQLite Snapshot의 Undo P95는 C# DeepCopy 대비 약 6.4배 짧았다. 대신 Snapshot의 기록된 payload는 약 2.27MB였다. payload 크기는 유지한 체크포인트 데이터의 기록 크기이며, 프로세스의 실제 메모리 점유량과 구분한다.

세 가지 비교군의 미커밋 롤백과 이력 복구·저장/재개방 총 37개 S100 조합이 통과했고, 기대 상태 해시와 최종 상태 해시도 일치했다. SQLite Native의 퀘스트 보상 롤백(C-R07)은 P95 0.0268ms(3회)였다.

파일 저장·복원 `SaveLoadEndToEnd`(S100, 측정 3회, P95 ms)은 다음과 같다.

| 저장 방식 | Collection | SQLite Native | LiteDB |
| --- | ---: | ---: | ---: |
| StateOnly (현재 상태) | 389.4229 | 655.3412 | 2,269.5461 |
| WithHistory (DeepCopy / Snapshot / LiteDB History) | 1,500.1331 | 2,360.0465 | 6,006.3227 |

저장·로드 전체 구간은 복구 명령 단위의 Undo/Redo와 다른 시간 비용을 가진다.

## 7. 연구 결론

| 연구 | 최신 결과에 근거한 판단 |
| --- | --- |
| A | SQLite Native는 실제 Master 적재, 복합 조건 조회, 관계 탐색과 집계에서 비교 우위를 보였다. Master 조회를 직접 DB에 위임하는 구조에 활용 가치가 있다. |
| B (핵심) | C# Collection의 순수 연산 성능이 가장 좋았다. SQLite Native는 S100 혼합 틱 P95 0.437ms를 기록해 데이터 중심 게임의 소규모 런타임 상태 관리에 적용할 가능성을 보였다. |
| C | 실제 트랜잭션 취소, 커밋 후 이력 복구, 파일 재개방의 정합성을 확인했다. SQLite Snapshot에서 빠른 Undo/Redo를 관측했으며, 이력 크기와 저장·복원 비용을 함께 고려해야 한다. |

**SQLite Native를 단일 원본으로 운용하는 게임 데이터 아키텍처는 복합 조회·원자적 상태 변경·저장 복구가 중요한 게임에서 실용적인 대안이 될 수 있다.** 성능이 중요한 루프에서는 배치 갱신, Prepared Statement 재사용 및 조회 결과의 선택적 캐시를 검토하며, 권위 있는 상태 변경은 DB에서 관리한다. 이번 연구에서 확인한 적용 가능성의 범위는 소규모 런타임과 측정된 대표 부하 조건이다.

## 8. 실행 및 결과 확인

### 요구 환경과 데이터 생성

1. Unity Hub에서 `ProjectSettings/ProjectVersion.txt`에 명시된 Unity 6000.3.14f1로 프로젝트를 연다.
2. 기존 발행 파일이 필요한 경우 `Tools > Benchmark Data Generator...`로 V1을, `Tools > Benchmark Data Generator V2...`로 V2를 생성한다. V2 도구의 Generate Selected/All 및 Verify Existing을 이용하여 Shape·Scale·복잡도·분포별 생성과 기존 파일 검증을 수행한다.
3. `Assets/00.Scenes/ResearchExperiment.unity`를 열고 Play 또는 Standalone 빌드로 실행한다. 원래 V1 `MainScene` 및 임시 `ResearchSandbox.unity`도 보존돼 있다.

### 통합 UI 사용 방법

- `Master / DB / Paths`에서 **Data root (StreamingAssets)**, **Report root**, **Save directory**, **Benchmark data version(V1/V2/Both)**을 지정한다. 외부 StreamingAssets 경로도 사용할 수 있다.
- 데이터와 엔진·Shape·Scale·Complexity·복구 전략을 선택하여 직접 플레이하고, 실제 DB/Collection의 기록, 명령, 트랜잭션 및 이력 상태를 확인한다. `SME.PlayTrace.v2`로 실제 입력과 이력 이동 및 복구 동작을 재생할 수 있다.
- Benchmark 패널에서 Studies=`A+B+C`, Mode=`VerifyAndMeasure`, Profile=`Quick`을 선택하고 Run을 누른다. UI 실행 예산은 300초다. 이전 Run을 재개하거나 사용자 지정 예산으로 실행하려면 CLI를 이용한다.
- 결과는 실행이 끝나면 `Report root/<RunId>/`에 자동 저장된다. Export Results 버튼은 결과 검산과 지정된 출력 경로로 내보내기를 지원한다. 기본 결과 경로는 Windows의 `%USERPROFILE%/AppData/LocalLow/DefaultCompany/SQLiteMemoryEngine/ResearchExperiments`다.

### Standalone 및 자동 실행 예시

Windows x64 Mono Standalone 빌드(별도 빈 출력 폴더).

```powershell
Unity -batchmode -nographics -projectPath "<project>" -executeMethod ResearchPhase8Build.BuildWindows -sme8BuildRoot "<empty-build-folder>"
```

최신 결과의 조건을 재현하는 예시. 실제 측정 및 파일 보존 결과는 데이터 발행 상태와 빌드·환경에 따라 달라진다.

```powershell
ResearchExperiment.exe -batchmode -nographics -sme8Mode VerifyAndMeasure -sme8Profile Quick -sme8DataVersion V2 -sme8Studies A,B,C -sme8Scales S100,S1K -sme8Complexities C3_High -sme8Seed 42 -sme8Distribution FixedV1 -sme8BudgetSeconds 300 -sme8DataRoot "<StreamingAssets>" -sme8ReportRoot "<reports>"
```

동일 계획과 빌드·입력으로 이어서 실행할 때 위 명령에 `-sme8ResumeRun "<reports/previous-RunId>"`를 추가하며, `-sme8BudgetSeconds`를 조정할 수 있다. 선택 필터(Engines, Shapes, Cases, Strategies), 반복(Iterations, Warmup), 이력 조건(Depth, Turns, CommandsPerTurn)도 `-sme8` 접두사 옵션으로 지원한다. Editor 자체 점검 및 검증은 `ResearchPhase8Validation.RunPhase8`, UI 기능 스모크는 `-sme8Mode UiSmoke`를 사용한다. 세부 실행 계약은 [연구 데이터 설계 명세서](Docs/RESEARCH_DATA_DESIGN.md)의 Phase 8 기록에 있다.

### 결과 문서와 원시 증적

| 파일 | 용도 |
| --- | --- |
| `run-manifest.json` / `run-plan.json` | 연구 조건·실행 환경·계획 및 입력/출력 증적 식별 |
| `verification.csv` / `verification.json` | 조합별 정합성 검증, 기대/최종 상태 해시, 실패·미실행 사유 |
| `research-a.csv` / `research-b.csv` / `research-c.csv` | 연구별 상세 결과, GC·지원 여부, 연구 특화 지표 |
| `samples.csv` / `measurements.jsonl` | 원시 시간 표본 및 시도별 측정 데이터 |
| `summary.csv` / `summary.json` | Section별 집계 통계 |
| `report.md` | 연구별 검증·성능 결과, 조건 및 한계를 포함한 읽기용 보고서 |
| `figures/`, `logs/`, `attempts/` | 논문·발표용 그래프, 실행 로그, 조합별 시도 증적 |

## 9. 프로젝트 구조

```text
Assets/
├── 00.Scenes/                   # 기존 씬 및 최종 ResearchExperiment 게임/실험 씬
├── 01.Scripts/
│   ├── Builder/                 # V1/V2 데이터셋 생성·Format Builder·Editor 생성 도구
│   ├── Data/                    # 데이터 모델, Canonical, Shape Mapper
│   ├── Query/                   # 기존 V1 QuerySpec 및 Query Engine
│   ├── Bulk Loading/            # 기존 Bulk Load 및 BenchmarkRunner
│   ├── ResearchA/               # V2 Master 적재·조회
│   ├── ResearchB/               # 런타임 비교 세션 및 Hot/Cold/Mixed-Path
│   ├── ResearchC/               # 상태 이력·트랜잭션·파일 저장/복원
│   ├── ResearchIntegration/     # 공통 계획·Runner·UI·결과 Writer 및 독립 검산
│   └── Editor/                  # 연구별 Unity 배치 검증 및 Standalone 빌드
├── Prefabs/ResearchExperiment/  # 실험 씬 Prefab
└── StreamingAssets/             # 기존 V1과 V2 발행물 (엔진별 파일/Manifest)
Docs/
└── RESEARCH_DATA_DESIGN.md      # 전체 데이터·연산·검증 계약 및 구현 기록
```

## 10. AI 도구 활용

이 연구의 개발 및 문서화에 **생성형 AI를 활용했다.** 연구자가 연구 주제와 우선순위, 실험 조건을 결정하고 실제 Unity 실행 및 결과 검토를 수행했다.

| AI 도구 | 활용 범위 |
| --- | --- |
| OpenAI Codex | 요구사항·연구 명세 및 실험 설계 정리, 구현 지시·코드 검수, 결함 보완 및 회귀 실행, 결과 분석·문서 작성 |
| Anthropic Claude Code | 연구 명세 기반 Unity/C# 구현, 데이터 생성기·벤치마크·UI 연결 및 자동 검증 |

README의 수치는 최신 Standalone에서 생성한 검증·측정 파일과 원시 표본에 근거한다. AI는 개발 및 분석을 보조했으며, 연구자는 실제 실행 환경과 데이터·결론의 타당성을 확인한다. 공용 AI 개발 지침은 [AGENTS.md](AGENTS.md), Claude Code의 사용 방식은 [CLAUDE.md](CLAUDE.md)에 기록되어 있다.

## 11. 현재 프로젝트의 문제점과 연구 한계

| 문제 및 한계 | 연구 결과에 미치는 영향 |
| --- | --- |
| **최신 Run의 전체 계획 미완료** | UI 기본 300초 예산에서 B S1K 52항목, C S1K 37항목이 미완료됐다. 실행 순서의 영향을 받으므로 S1K에서 DB와 C#의 동일 조건 성능 비교는 추가 Run이 필요하다. |
| **재개 UI 부족** | 시간 예산 설정과 이전 실행 재개는 CLI로 제공한다. 긴 전체 시험을 GUI에서 이어 실행하려면 관련 조작을 연결하는 과제가 남아 있다. |
| **규모와 복잡도의 제한** | 최신 실측은 S100·S1K, C3_High, FixedV1 및 대표 비교군만 사용했다. S10K/S100K, 다른 Complexity·분포·모든 Shape의 성능 경향과 장시간 실행은 미검증이다. V2 전수 발행의 남은 11개와 S100K 메모리 증적도 미완료다. |
| **Master 규모의 독립적 확장 미구현** | `RuntimeDefaultV1` Master 수량이 고정돼 있으므로 A의 S100/S1K 결과로 Master 행 수에 따른 성능 확장성을 판단할 수 없다. |
| **엔진 및 Shape 교차 효과** | 최신 Run의 SQLite는 Relational, LiteDB는 Document를 사용했다. 엔진 자체와 논리적 저장 형태의 개별 영향을 분리하려면 동일 Shape를 포함한 교차 비교가 필요하다. RocksDB의 V2 저장 형식도 아직 제공되지 않는다. |
| **일반적인 실시간 게임 프레임 성능 미확정** | 20명령/틱의 데이터 처리 시간은 실제 렌더링·물리·AI·UI가 동작하는 전체 게임 프레임 시간을 포함하지 않는다. 넓은 범위 상점 검색과 LiteDB의 반복 갱신은 이번 조건에서도 큰 시간 비용을 보였다. |
| **할당량과 메모리 지표의 제한** | 최신 Mono 실행에서 스레드 관리 할당량 카운터가 모두 미지원이었다. Zero-Alloc 및 장시간 GC 안정성은 이 Run으로 입증하지 못했다. 이력 payload 및 저장 파일 크기와 실제 메모리 점유량·힙 파편화도 별도 지표다. |
| **저장 복구 비용** | 파일 저장·이력 포함 재개방에는 수백 ms~수 초가 들었다. 프레임/틱 즉시 복구와 디스크 저장의 실행 방식을 구분하고, 저장 지연과 이력 규모를 제어할 필요가 있다. |
| **통계적 대표성** | 단일 하드웨어·Standalone Mono 환경의 단일 Run이며, 일부 구간은 유효 표본이 3~9개다. 이 조건에서 P95/P99는 최대값에 가까울 수 있어 반복 실험 및 다른 환경의 재측정이 필요하다. |
| **직접 플레이 및 시각 검증** | 자동 UI 기능·정합성 회귀는 수행됐으나 해상도별 시각 검토와 실제 사용자 장시간 플레이의 결과는 후속 검증 범위다. |

현재 구현과 대표 실측으로 확인한 것은 DB 중심 아키텍처의 정합성과 소규모에서의 실현 가능성이다. 대규모 게임의 일반적인 성능이나 모든 비교군의 우열에 관한 결론은 후속 측정으로 확정한다.
