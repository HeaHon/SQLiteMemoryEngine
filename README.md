# SQLiteMemoryEngine

**로컬 인메모리 DB 기반 게임 데이터 관리 아키텍처의 실용성 및 성능 검증 연구**

Unity/C# 게임의 데이터 조회·런타임 상태 변경·저장 복구를 SQLite `:memory:` 등의 DB에서 직접 수행하고, 기존 C# 컬렉션과 동일한 데이터 및 연산을 비교한다.

[연구 설계](#연구-설계) · [비교군](#실험-대상-및-비교군) · [데이터 체계](#데이터-체계) · [최신 결과](#최신-실험-환경-및-결과) · [실행 방법](#실행-및-결과-확인) · [연구 한계](#현재-프로젝트의-문제점과-연구-한계)

## 연구 결과 요약

![최신 Standalone 검증 결과: 299개 중 210개 통과, Fail 0, 미완료 89. A 57/57, B 116/168, C 37/74. S100 Mixed P95: Collection 0.0258ms, OptimizedCollection 0.0186ms, SQLite Native 0.4370ms, LiteDB 16.4447ms.](Docs/figures/benchmark-summary.svg)

> SQLite Native의 대표 런타임 혼합 틱은 P95 0.4370ms를 기록해 소규모 데이터 중심 게임에서 DB 원본 상태 관리의 가능성을 보여준다. 최신 실행에서는 전체 299개 조합 중 210개가 통과했으며 89개는 300초 시간 예산으로 미완료됐다.

측정 기준은 2026-12-22(UTC) 최신 Standalone Run `20261222T153040Z-da4fb8`이다. [상세 검증 결과](#최신-실험-환경-및-결과)에서 각 연구의 수행 범위와 조건을 확인할 수 있다.

## 연구 설계

아이템, 캐릭터, 인벤토리, 퀘스트처럼 관계가 있는 상태를 C# 컬렉션에서 직접 관리할 경우 검색·관계 탐색·복합 갱신·복구 로직도 게임 코드에서 처리해야 한다. 이 연구는 게임 상태의 단일 원본을 로컬 인메모리 DB가 관리하도록 구성하고 성능과 정합성을 검증한다.

```mermaid
flowchart LR
    Game[Unity 게임 로직] <--> DB[(Local In-Memory DB)]
    DB --> A[Master 조회]
    DB --> B[Runtime 상태 관리]
    DB --> C[트랜잭션 · 이력 복구]
    C <--> Disk[파일 저장 및 로드]
```

**연구 우선순위는 B → C → A**이다.

| 연구 | 목적 | 실험 연산 |
| --- | --- | --- |
| **A — Master Data** | 적재·조회 | 검색·관계 탐색·집계 |
| **B — Runtime State** | 실시간 상태 관리 | Hot·Cold·Mixed-Path |
| **C — Save & Recovery** | 저장·복구 | 롤백·이력·Save/Load |

**A**는 기존 V1 `QuerySpec`/Bulk Load 및 V2 Canonical Master 조회를 사용한다. 전체 적재, PK·범위·조건 검색, 관계 탐색, 정렬, Projection, 집계의 반환 결과와 MasterHash를 검증한다. V2는 A-01~09 및 타입·누락 검증용 A-10 fixture를 제공한다.

**B**는 핵심 연구이며 Hot-Path 10종, Cold-Path 10종 및 Mixed-Path 틱·트랜잭션을 검증한다. HP/MP·이동·배치 변경·인벤토리·장비·퀘스트 등을 실제로 실행한다. SQLite는 `:memory:`, LiteDB는 `MemoryStream`을 사용하고 동일 명령 Trace를 각 엔진에서 수행한다. 초기 적재 비용과 상태 해시는 순수 연산 측정에서 분리한다.

**C**는 미커밋 롤백, 커밋 이력 기록, Undo/Redo, Restore, 분기를 검증한다. C# Journal/DeepCopy/Command/Delta, SQLite SAVEPOINT/Snapshot/ChangeLog, LiteDB Transaction/History의 실제 복구 상태를 해시로 확인한다. StateOnly·WithHistory·SQLite NativeBackup 저장 및 재개방 비용도 측정한다.

## 실험 대상 및 비교군

| 구분 | 엔진 | 연구 | 특징 |
| --- | --- | --- | --- |
| C# 기준 | Collection | B·C | Dictionary·컬렉션 |
| C# 최적화 | OptimizedCollection | B·C | 배열·슬롯·키 접근 |
| 관계형 DB | SQLite Native | A·B·C | C API · Prepared Statement |
| 관계형 DB | SQLite ORM | A·B·C | SQLite-net ORM |
| 문서형 DB | LiteDB | A·B·C | BSON · `MemoryStream` |
| 키-값 DB | RocksDB | A(V1) | KV·프리픽스 키 |

SQLite Native/ORM 및 LiteDB는 A의 V1/V2와 V2의 세 Shape를 지원한다. SQLite의 런타임은 `:memory:`를 사용한다. A V2는 9개 엔진/Shape 경로, B·C는 C# 기준군을 포함한 11개 경로를 지원한다. C는 엔진별 지원 전략을 선택한다. V1 RocksDB는 프리픽스 키와 보조 관계 탐색을 사용한다. FlatBuffers·MessagePack·RawBinary·JSON의 추가 조회 연구는 후속 범위다.

## 데이터 체계

V1은 `RelDataModels`·`DocDataModels`·`SparseDataModels`를 사용하는 기존 Shape별 조회·적재용 데이터셋이다. V2는 공통 **Canonical Data Model**을 통해 동일한 논리 상태를 엔진별 저장 형태로 매핑한다. DB와 Manifest를 발행한 뒤 실제 파일을 읽기 전용으로 재개방하여 키·타입·참조·건수·SHA-256 해시를 확인한다.

```mermaid
flowchart LR
    Req[Scale · Complexity · Seed · Distribution] --> Canonical[Canonical Master / Runtime]
    Canonical --> Mapper[Relational / Document / Sparse Mapper]
    Mapper --> File[(SQLite / LiteDB)]
    File --> Check[재개방 · 건수 · 해시 검증]
```

| Scale | V2 Entity 수 |
| --- | ---: |
| `S100` | 100 |
| `S1K` | 1,000 |
| `S10K` | 10,000 |
| `S100K` | 100,000 |

| Complexity | 논리 구성 (누적) | Master 건수 |
| --- | --- | ---: |
| `C1_Low` | 정의·Entity·좌표·WorldState | 5,600 |
| `C2_Mid` | + 인벤토리·장비·상태이상·효과 | 13,500 |
| `C3_High` | + 스킬·퀘스트·파티·가변 속성 | 19,800 |

| Shape | SQLite | LiteDB |
| --- | --- | --- |
| `Relational` | 정규화 · PK/FK · STRICT | 모델별 컬렉션 · 단일/복합 키 |
| `Document` | PK + JSON TEXT payload | 중첩 BSON 문서 |
| `Sparse` | 기본 테이블 + Typed EAV | 기본 컬렉션 + 동적 BSON |

Scale은 V1에서 Shape별 기준 규모, V2에서 정확한 Runtime Entity 수다. C2에는 효과 관계, C3에는 퀘스트 보상과 파티 관계가 포함된다. V2 Master는 별도 `RuntimeDefaultV1` 프로파일이므로 RuntimeScale에 따라 증가하지 않는다. 기본 DataSeed는 42, WorkloadSeed는 100이며 `FixedV1`(고정 수량)·`WeightedV1`(가중 분포)을 지원한다.

### 파일명과 저장 경로

**V1**

```text
GameData_[Scale]_[Complexity]_[Shape].[ext]
Assets/StreamingAssets/[Format]/[Shape]/[Scale]/GameData_[Scale]_[Complexity]_[Shape].[ext]
```

예: `GameData_S1K_C3_High_Relational.db`. RocksDB는 동일 기본 이름의 디렉터리로 저장한다.

**V2**

```text
Assets/StreamingAssets/V2/[Format]/[Shape]/[Scale]/[DatasetId]/
├── GameData_V2_[Scale]_[Complexity]_[Shape].db
└── GameData_V2_[Scale]_[Complexity]_[Shape].manifest.json
```

`DatasetId`는 논리 생성 요청에서 결정되는 `v2-<64자리 SHA-256>` ID다. V2 기본 발행 계획은 Seed 42 기준 2개 Format × 3개 Shape × 4개 Scale × 3개 Complexity × 2개 Distribution = **144개** DB·Manifest 묶음이며, 명세서 기준 133/144개 발행·재개방 검증을 통과했다. 남은 11개는 S100K/C3 조합이다.

## 벤치마크 체계

| 프로필 | 기본 실험 범위 |
| --- | --- |
| `Smoke` | S100/C3 대표 기능 검증 |
| `Quick` | S100·S1K/C3 대표 A·B·C 연산 |
| `Coverage` | S100/C1~C3 엔진·Shape 경계 |
| `Research` | 사용자 지정 실험 조건 |

**실행 절차**: 계획 확정 → 기존 입력/Manifest/해시 확인 → 세션 준비 및 기준 결과 검증 → 워밍업 → 실제 반환값·상태를 생성하는 반복 측정 → 최종 정합성 검증 → 결과 내보내기·독립 검산.

<details>
<summary>기본 Quick 반복 조건 및 측정 규칙</summary>

| 연구/연산 | 워밍업 | 측정 |
| --- | ---: | ---: |
| A-01 전체 적재 | 1 | 3 |
| A-02~09 조회 | 2 | 요청별 8 |
| B Hot-Path | 16 | 32 |
| B Cold-Path | 1 | 3 |
| B Mixed | 2틱 | 8틱, 틱당 20명령 |
| C 이력·복구·저장 | 사례별 준비 | 3회 |

A-10은 성능 표본 없이 fixture의 정합성을 검증한다. C의 기본 이력 깊이는 2, 3턴, 턴당 4명령이다. 개별 경계 요청 및 Section은 구분한다. Cold-Path 반복은 동일 초기 상태로 복원하며 Mixed는 연속 틱 상태를 유지한다. Stopwatch ticks/frequency로 시간을 수집하고 실제 반환 객체·행·명령을 생성하며, 입력 적재·검증·워밍업·순수 연산 및 복구 구간을 구분한다.

시간(Min/Max/Avg/P50/P95/P99/표준편차), 처리량, GC/할당 지원 여부, 논리 해시, 파일·이력 payload 크기를 기록한다. 분위수는 nearest-rank, 처리량은 유효 연산 수 ÷ 유효 시간 합계(초)다. n=0 시간 통계와 n=1 표준편차는 null이다. `RunId`, `CombinationId`, `AttemptId`, `SampleId`, `PlanHash`, `EnvId`로 증적을 연결한다. 실패·미완료·워밍업은 유효 측정 집계에서 제외하며 동일 계획·실행 환경·입력 경로 및 입력/시도/표본 해시 확인 후 완료 증적을 재사용한다.

</details>

## 최신 실험 환경 및 결과

모든 수치는 최신 Standalone 실측 **`20261222T153040Z-da4fb8`**(2026-12-22 UTC)에서 가져왔다. 원본 ZIP의 Manifest에 등재된 1,316개 파일의 크기·SHA-256을 확인했고, `summary.csv` 993행의 유효 표본 수·P50/P95/P99를 `samples.csv`에서 독립 재계산하여 일치를 확인했다.

| 항목 | 실제 측정 조건 |
| --- | --- |
| Unity | 6000.3.14f1 |
| Player | Windows x64 · Development=False |
| 런타임 | Mono 4.0.30319.42000 |
| OS | Windows 11 (10.0.26300) |
| CPU | Intel Core i9-13900H (20 논리 코어) |
| RAM | 16,003 MB |
| 실행 | Quick · VerifyAndMeasure |
| 시간 | 예산 300초 · 경과 302.93초 |
| 데이터 | V2 · A-10 fixture · S100·S1K |
| 프로파일 | C3_High · FixedV1 |
| 시드 | Data 42 · Workload 100 |
| 유효 표본 | 측정 5,440개 · 워밍업 366개 |
| 관리 할당량 | 미지원 (null 및 사유 기록) |

최신 측정의 비교군은 다음과 같다. SQLite는 Relational, LiteDB는 Document Shape를 사용했다.

- **A** — SQLite Native, SQLite ORM, LiteDB
- **B** — Collection, OptimizedCollection, SQLite Native, LiteDB
- **C** — Collection, SQLite Native, LiteDB

<details>
<summary>실험 식별 정보</summary>

- AppVersion `0.1.0`
- RunId `20261222T153040Z-da4fb8`
- PlanHash `bc40f50238bb6dfd88cb4a41cc6b9c90fa552056c3017a4a954a45a14a3193f8`
- EnvId `e0166f81fc28d04e`
- 원본 `20261222T153040Z-da4fb8.zip` (저장소 외부 보관)

</details>

### 검증 범위 (Pass / 계획)

| 연구 | S100 | S1K | 미완료 |
| --- | ---: | ---: | --- |
| A | 30/30 | 27/27 | 0 |
| B | 84/84 | 32/84 | 52 |
| C | 37/37 | 0/37 | 37 |
| **전체** | **151/151** | **59/148** | **89개** |

210개 통과 중 A의 S100 정합성 fixture 3개를 제외한 207개 조합에서 유효 성능 표본을 얻었으며, 기대/최종 해시를 모두 기록한 159개 항목(A 벌크 6, B 116, C 37)의 해시가 일치했다. B의 미완료는 Timeout 1개·NotStarted 51개, C는 NotStarted 37개다. 최신 실행의 측정 범위는 V2 및 fixture이며 V1·RocksDB는 구현 범위로 구분한다. S1K의 B는 Collection 21개·OptimizedCollection 11개를 통과했고 SQLite·LiteDB는 미시작 상태다.

### A — Master Data 조회

![A-04 복합 조건과 A-07 관계 조회의 P95: SQLite Native 0.9066·0.5333ms, SQLite ORM 1.3571·0.7492ms, LiteDB 88.4740·48.9602ms.](Docs/figures/master-query-p95.svg)

SQLite Native의 P95는 LiteDB의 약 1/98(복합 조건), 약 1/92(관계 조회) 수준이었다. S100과 S1K의 `RuntimeDefaultV1` Master는 19,800개로 건수와 해시가 동일하므로 Master 규모별 확장성은 아직 측정하지 않았다. 이 비교에는 SQLite(Relational)와 LiteDB(Document)의 저장 Shape 차이도 반영되었다.

<details>
<summary>대표 연산별 P95(ms) 상세 표 — S1K/C3, 적재 3회·조회 8회</summary>

Native·ORM은 SQLite Relational, LiteDB는 Document다.

| 연산 | Native | ORM | LiteDB |
| --- | ---: | ---: | ---: |
| A-01 전체 적재 | **46.2294** | 70.9028 | 295.9639 |
| A-02 아이템 PK | **0.3145** | 0.4620 | 0.3528 |
| A-04 복합 조건 | **0.9066** | 1.3571 | 88.4740 |
| A-07 관계 조회 | **0.5333** | 0.7492 | 48.9602 |
| A-08 가격 추출 | **0.3984** | 0.4040 | 0.4424 |
| A-09 집계 | **0.7126** | 0.7793 | 88.0714 |

A-02는 중간 키 단건, A-04는 `Weapon/Rare+/Lv<=40` 조건, A-07은 퀘스트 관계(LEFT JOIN 대상), A-08은 가격 Projection이다.

</details>

### B — Runtime State (핵심 연구)

![S100 C3의 Hot-Path 대표 6종 P95 비교(로그 눈금). Collection, OptimizedCollection, SQLite Native, LiteDB의 실제 연산별 시간과 정확한 수치.](Docs/figures/runtime-hot-path-p95.svg)

Mixed-Path는 위 요약 그래프와 같이 S100/C3, 틱당 20명령의 실제 트랜잭션 처리 시간을 비교한다. SQLite Native의 P95는 **0.4370ms**로 60Hz의 기준 프레임 예산 16.67ms 중 약 2.62%를 사용했으며 측정 8틱 모두 그 범위 이내였다. C# 컬렉션 계열은 대표 Hot-Path에서 가장 낮은 P95를 기록했고 LiteDB Mixed는 P95 16.4447ms로 기준 예산에 근접했다.

SQLite Native의 Hot-Path 10종 최대 P95는 0.1431ms였다. 넓은 상점 조건 검색 및 정렬(C02, `1:C02`, 측정 3회)은 SQLite Native 17.2717ms, LiteDB 97.9506ms로 확인돼 호출 주기 및 반환 범위에 따른 비용 관리가 필요하다.

<details>
<summary>Hot-Path 및 Mixed P95(ms) 상세 표 — S100/C3, Hot 32회·Mixed 8틱</summary>

Optimized는 OptimizedCollection, Native는 SQLite Native(Relational), LiteDB는 Document다.

| 연산 | Collection | Optimized | Native | LiteDB |
| --- | ---: | ---: | ---: | ---: |
| H01 HP 조회 | 0.0003 | **0.0002** | 0.0018 | 3.0935 |
| H02 피해 처리 | **0.0005** | 0.0009 | 0.0113 | 2.7027 |
| H03 이동 | **0.0003** | 0.0011 | 0.0043 | 4.0092 |
| H08 배치 갱신 | 0.0032 | **0.0008** | 0.0228 | 14.8193 |
| H09 범위 검색 | 0.0030 | **0.0019** | 0.0198 | 7.2186 |
| H10 복합 TX | **0.0008** | 0.0037 | 0.0195 | 3.1546 |
| Mixed (20/틱) | 0.0258 | **0.0186** | 0.4370 | 16.4447 |

H08은 Entity 16개 배치 갱신, H10은 피해·상태 복합 트랜잭션(TX)이다. Mixed는 틱당 20명령을 수행한다.

</details>

### C — Save & Recovery

![이력 복구 P95 로그 눈금: SQLite Snapshot Undo 0.9018ms / Redo 0.6209ms, SQLite ChangeLog 2.7158 / 2.6735ms, LiteDB History 3.7342 / 3.7266ms, DeepCopy 5.8150 / 5.4760ms, Command 166.2609 / 47.9952ms, Delta 176.6178 / 164.1752ms.](Docs/figures/recovery-p95.svg)

SQLite Snapshot의 Undo P95는 C# DeepCopy의 약 1/6.45 수준이었다. 기록된 이력 payload 크기는 2,273,280B였으며, 실제 프로세스 메모리와는 구분해 해석한다. S100의 롤백·이력 복구·파일 저장/재개방 37개 조합은 모두 기대 및 최종 상태 해시가 일치했다. SQLite Native 퀘스트 보상 롤백(C-R07) P95는 0.0268ms(3회)였다.

<details>
<summary>전략별 이력 기록 및 Undo/Redo P95(ms), payload 크기(B)</summary>

S100/C3, 이력 깊이 2, 3턴·기본 4명령/턴, Record 9개·Undo/Redo 각 6개 유효 표본.

| 이력 전략 | Record | Undo | Redo | Payload (B) |
| --- | ---: | ---: | ---: | ---: |
| C# DeepCopy | 4.0040 | 5.8150 | 5.4760 | 측정 불가 |
| C# Command | 6.3733 | 166.2609 | 47.9952 | 7,394 |
| C# Delta | 7.4729 | 176.6178 | 164.1752 | 6,077 |
| **SQLite Snapshot** | **1.5305** | **0.9018** | **0.6209** | 2,273,280 |
| SQLite ChangeLog | 4.1709 | 2.7158 | 2.6735 | 측정 불가 |
| LiteDB History | 98.0753 | 3.7342 | 3.7266 | 42,677 |

</details>

<details>
<summary>디스크 Save/Load End-to-End P95(ms) — S100, 측정 3회</summary>

| 저장 방식 | Collection | SQLite Native | LiteDB |
| --- | ---: | ---: | ---: |
| StateOnly | 389.4229 | 655.3412 | 2,269.5461 |
| WithHistory | 1,500.1331 | 2,360.0465 | 6,006.3227 |

StateOnly는 현재 상태를 저장한다. WithHistory는 각 비교군에서 DeepCopy, Snapshot, LiteDB History를 사용한다. 디스크 저장 및 전체 재개방 시간은 Undo/Redo 단위의 복구 지연과 별도 측정했다.

</details>

## 연구 결론

- **A — Master Data** — SQLite Native의 복합 조회·관계 탐색·전체 Master 적재 처리 성능이 비교군에서 우수했다.
- **B — Runtime State** — C# 컬렉션 계열의 대표 Hot-Path 성능이 가장 높았다. SQLite Native의 S100 Hot/Mixed 처리 시간은 16.67ms 기준 예산 내에 있었다.
- **C — Save & Recovery** — 원자적인 복구·이력 이동·파일 재개방의 정합성을 확인했다. SQLite Snapshot은 빠른 Undo/Redo를 보였고 이력 크기·파일 저장 시간은 주요 설계 변수다.

최신 결과는 데이터 관계·정합성·저장 복구가 중요한 게임에서 SQLite Native를 단일 원본 저장소로 사용하는 구조의 소규모 실현 가능성을 지지한다. 실제 게임 전체 프레임의 성능과 대규모 확장성은 후속 연구에서 검증한다.

## 실행 및 결과 확인

**1. 데이터 준비** — Unity 6000.3.14f1에서 프로젝트를 연다. V1은 `Tools > Benchmark Data Generator...`, V2는 `Tools > Benchmark Data Generator V2...`를 사용한다. V2에 Generate Selected/All과 Verify Existing이 있다.

**2. 실험 씬 실행** — `Assets/00.Scenes/ResearchExperiment.unity`를 Play하거나 Windows x64 Standalone으로 빌드한다. `Master / DB / Paths`에서 Data root(기존 StreamingAssets), Report root, Save directory와 Benchmark data version(V1/V2/Both)을 설정한다. 실제 게임 조작·DB 페이지·트랜잭션·이력·`SME.PlayTrace.v2` 재생을 확인할 수 있다.

**3. 벤치마크** — UI에서 Studies=`A+B+C`, Mode=`VerifyAndMeasure`, Profile=`Quick`으로 Run을 실행한다. 기본 300초 예산이다. 재개 및 사용자 지정 예산은 CLI로 지원한다.

<details>
<summary>Standalone 빌드 및 CLI 재현 명령</summary>

```powershell
Unity -batchmode -nographics -projectPath "<project>" -executeMethod ResearchPhase8Build.BuildWindows -sme8BuildRoot "<empty-build-folder>"
ResearchExperiment.exe -batchmode -nographics -sme8Mode VerifyAndMeasure -sme8Profile Quick -sme8DataVersion V2 -sme8Studies A,B,C -sme8Scales S100,S1K -sme8Complexities C3_High -sme8Seed 42 -sme8Distribution FixedV1 -sme8BudgetSeconds 300 -sme8DataRoot "<StreamingAssets>" -sme8ReportRoot "<reports>"
```

동일 빌드·계획·입력으로 `-sme8ResumeRun "<reports/previous-RunId>"`를 추가하고 예산을 조정하면 완료 항목을 재사용하며 미완료 행을 실행한다. `-sme8Engines`, `-sme8Shapes`, `-sme8Cases`, `-sme8Strategies`, `-sme8Iterations`, `-sme8Warmup`, `-sme8Depth`, `-sme8Turns`, `-sme8CommandsPerTurn` 필터도 지원한다. Editor 배치 검증 진입점은 `ResearchPhase8Validation.RunPhase8`, UI 자동 기능 검증은 `-sme8Mode UiSmoke`다.

</details>

**4. 결과 확인** — Run 종료 시 `Report root/<RunId>/`에 기록된다. 기본 출력은 `%USERPROFILE%/AppData/LocalLow/DefaultCompany/SQLiteMemoryEngine/ResearchExperiments`다. Export Results는 기존 결과 검산 및 지정 경로 내보내기를 제공한다.

| 파일 | 내용 |
| --- | --- |
| `report.md` | 읽기용 통합 연구 보고서 |
| `summary.csv/json` | Section별 성능 통계 |
| `research-a/b/c.csv` | 연구별 검증·성능 상세 |
| `verification.csv/json` | 해시·판정·실패/미실행 근거 |
| `samples.csv` | 원시 측정 표본 |
| `measurements.jsonl` | 시도 증적 |
| `run-plan.json` | 실험 계획·입력 식별 |
| `run-manifest.json` | 실행 환경·출력 식별 |
| `figures/`, `logs/`, `attempts/` | 그래프·로그·완료 증적 |

## 프로젝트 구조

```text
Assets/00.Scenes/ResearchExperiment.unity   # 최종 실험 씬
Assets/01.Scripts/
├── Builder/               # V1/V2 데이터셋·발행 도구
├── Data/                  # Canonical 모델과 Shape Mapper
├── Query/                 # V1 조회 엔진
├── Bulk Loading/          # V1 벌크 적재와 측정
├── ResearchA/             # V2 Master 적재·조회
├── ResearchB/             # Runtime 세션·Hot/Cold/Mixed
├── ResearchC/             # 상태 이력·저장 복구
├── ResearchIntegration/   # 통합 Runner·UI·Writer·독립 검산
└── Editor/                # Unity 검증 배치·Standalone 빌드
Assets/StreamingAssets/    # 기존 V1/V2 발행 파일
Docs/RESEARCH_DATA_DESIGN.md
```

자세한 Canonical 모델, 연구별 호출/정합성 규칙, 구현 및 검증 기록은 [연구 데이터 설계 명세서](Docs/RESEARCH_DATA_DESIGN.md)를 참조한다.

## AI 도구 활용

**생성형 AI를 개발과 연구 보조에 활용했다.** 연구자가 연구 방향·실험 조건을 결정하고 실제 실행 및 결과 타당성을 검토했다.

- **OpenAI Codex** — 요구사항·연구 설계·구현 지시, 코드 검수·결함 보완, 회귀 실행·실측 분석 및 문서화.
- **Anthropic Claude Code** — Unity/C# 기능, 데이터 생성기, 벤치마크·UI 구현 및 자동 검증.

README의 수치는 최신 Standalone 결과 파일의 실측 및 원시 표본으로 확인했다. AI 개발 지침은 [AGENTS.md](AGENTS.md), [CLAUDE.md](CLAUDE.md)를 따른다.

## 현재 프로젝트의 문제점과 연구 한계

- **실행 예산·재개 UI** — 300초 예산으로 89개 조합이 미완료됐다. 시간 예산 및 이전 Run 재개 UI 개선과 S1K B/C 완료가 필요하다.
- **규모·Shape·분포** — S10K/S100K·C1/C2·WeightedV1 및 전체 엔진/Shape 조합의 성능 추세, 잔여 11개 발행 및 S100K 메모리 증적은 미완료다. 최신 SQLite(Relational)와 LiteDB(Document) 비교에는 엔진·Shape 효과가 함께 반영된다. RocksDB V2 및 독립 MasterScale은 미구현 상태다.
- **실제 게임 프레임** — 대표 데이터 처리 구간의 시간만 측정했다. 렌더링·물리·AI·UI를 포함한 장시간 플레이, 해상도별 실제 화면 검토 및 높은 부하에서의 프레임 시간 측정이 필요하다. 넓은 상점 조건 조회 및 LiteDB 틱 비용은 최적화 과제다.
- **할당량·메모리** — 최신 Mono 할당량 카운터 미지원으로 Zero-Alloc·GC 안정성은 미확정이다. 기록 payload 및 파일 크기와 함께 실제 메모리 점유율·힙 파편화 검증이 필요하다.
- **저장·복구 비용** — 파일 저장·이력 복원에는 수백 ms~수 초가 들 수 있다. 이력 깊이에 따른 비용, 저장 실행 방식과 지연 통제를 추가 검증해야 한다.
- **통계적 대표성** — 단일 하드웨어·Mono 환경·단일 Run이며 일부 구간의 유효 표본은 3~9개다. P95/P99 추정의 안정성과 일반화를 위해 장시간 반복 및 다른 환경에서 재측정해야 한다.
