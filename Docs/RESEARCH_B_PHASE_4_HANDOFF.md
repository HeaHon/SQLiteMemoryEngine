# Phase 4 구현 지시서 및 Claude Code 프롬프트

`feature/research-b`에서 연구 B Hot-Path를 구현한다. Phase 3.7의 상태는 133/144 발행·재개방, S100K 쓰기 0/36 및 재개방 25/36이다. 사용자 요청으로 기존에 검증한 Seed 42, `RuntimeDefaultV1`, `FixedV1` 파일에서 먼저 착수한다. [연구 B 명세](RESEARCH_DATA_DESIGN.md#12-연구-b안-구현-명세) · [구현 계획](RESEARCH_DATA_DESIGN.md#phase-4--연구-b안-hot-path)

착수 확인에서 실제 S100/C2/FixedV1의 여섯 파일을 사용했다. 별도 .NET 프로세스에서 SQLite 세 Shape를 `:memory:`로 backup해 sqlite-net으로 HP를 변경한 뒤 Native statement로 읽었다. LiteDB 세 Shape는 `MemoryStream`에서 HP를 변경하고 다시 조회했다. 여섯 원본 DB의 SHA-256은 전후 일치했다. 이 확인은 적재·변경 경로에 대한 스모크 테스트이며 Unity Hot-Path 벤치마크 결과는 아직 수집하지 않았다.

## 구현 순서

1. S100/C2/FixedV1에서 HP 조회·변경, 좌표 변경과 배치 진입점을 먼저 끝까지 연결한다. C# 기준 결과, SQLite Native Relational, sqlite-net Relational, LiteDB Document를 대조한다. 인메모리 적재, 실행, 상태 검증, 보고서 출력까지 이 경로에서 확인한다.
2. Optimized Collection과 나머지 Shape를 연결하고 아래 연산을 모두 구현한다. SQLite Native·ORM은 SQLite 세 Shape를, LiteDB는 LiteDB 세 Shape를 직접 실행한다. 여섯 물리 조합과 아홉 DB 실행 경로를 구분한다. 두 컬렉션 기준군은 동일 Canonical을 사용하고 Shape별로 중복 집계하지 않는다.
3. 이미 발행된 S100 C1·C2·C3/FixedV1의 여섯 저장 조합으로 전체 정합성을 확인한 뒤 S10K/C2/FixedV1에서 짧은 대표 측정을 한다. 데이터 생성이나 S100K 전수 검증을 이 배치에 연결하지 않는다.

## 공통 연산 계약

| ID | 입력과 결과 | 복잡도 |
| --- | --- | --- |
| B-H01 | Entity ID로 존재 여부와 현재 HP를 반환 | C1~C3 |
| B-H02 | 양의 피해량만큼 HP를 0까지 감소시키고 `IsAlive`를 함께 갱신. 갱신 후 HP를 반환 | C1~C3 |
| B-H03 | Transform의 유한한 Single X·Y를 갱신. Zone과 Z 보존 | C1~C3 |
| B-H04 | Level·현재/최대 HP·MP·Attack·Defense·IsAlive를 고정 필드로 조회 | C1~C3 |
| B-H05 | MainHand → 소유자의 Inventory Instance → ItemDefinition → ItemEffectLink → EffectDefinition을 조회. InstanceId, ItemId, 내구도와 EffectId 순의 실제 효과 결과를 반환 | C2~C3 |
| B-H06 | EntityId·StatusInstanceId로 지속시간을 1 감소시키고, 만료 시 제거해 양수 지속시간 불변 조건을 유지 | C2~C3 |
| B-H07 | EntityId·SkillId로 쿨다운을 1 감소. 0에서 0을 유지 | C3 |
| B-H08 | 서로 다른 Entity 16개의 X·Y를 한 원자적 배치에서 갱신. 한 건이라도 실패하면 앞선 변경을 복구 | C1~C3 |
| B-H09 | 같은 Zone에서 X·Y 양 끝을 포함하는 사각 범위의 실제 결과를 EntityId 순으로 반환 | C1~C3 |
| B-H10 | HP 피해 처리와 같은 Entity의 기존 상태 지속시간 감소를 한 트랜잭션에서 실행. 두 번째 키가 없으면 첫 갱신을 롤백 | C2~C3 |

같은 정렬 기준의 실제 Canonical 키와 `SplitMix64`를 사용해 WorkloadSeed 100의 명령 배열을 한 번 만들고 모든 엔진에서 재생한다. 미지원 복잡도는 `Unsupported`로 기록한다. 없는 키, 비장착과 효과 없는 장비, HP 0, 상태 만료, 쿨다운 0, 범위 경계 및 빈 결과를 대조한다. H08·H10은 실제 변경 후 실패를 주입해 원자적 복구도 확인한다.

## 세션 구현과 측정

- 기존 `V2DatasetPath`와 `VerifyPublished`로 파일을 찾고 시작 전 검증한다. 세션의 초기 적재·준비·실행·최종 상태 검증·해제 경계를 고정한다. 원본 파일은 읽기 전용으로 유지한다.
- SQLite는 읽기 전용 파일에서 `sqlite3_backup_init/step/finish`로 목적지 `:memory:`에 적재한다. 설치된 `SQLitePCL.raw`의 backup API는 두 DB 핸들을 받을 수 있고 sqlite-net 연결은 `Handle`을 노출한다. Native는 준비된 statement를 재사용해 실제 열을 읽고, ORM은 sqlite-net의 Query/Execute 및 DTO 경로를 사용한다. 두 구현에서 SQL 의미, 인덱스와 트랜잭션 범위를 맞춘다.
- SQLite Document는 `v2_entities.payload`의 `stats`, `transform`, 하위 배열을 JSON 함수로 처리한다. JSON Boolean을 정수 타입으로 바꾸지 않는다. Relational·Sparse는 같은 기본 Runtime 테이블을 사용하며 Sparse EAV를 보존한다.
- LiteDB는 실제 발행 파일의 바이트를 확장 가능한 `MemoryStream`에 복사하고 데이터와 로그를 메모리에서 유지한다. Document의 중첩 BSON과 Relational·Sparse의 모델별 컬렉션을 실제로 사용하는 경로를 구현한다. DB 세션이 측정 중 별도의 Canonical 객체나 컬렉션에 연산을 위임하지 않는다.
- Collection 기준군은 Dictionary와 LINQ, Optimized Collection은 직접 반복문·보조 인덱스·재사용 버퍼를 사용한다. 기준군과 엔진 세션의 Runtime을 독립적으로 초기화한다. 영향받은 행을 복구할 수 있게 준비하고 엔진과 같은 논리 트랜잭션 범위를 지킨다.
- 조회 결과는 반환 필드와 순서까지 기준군과 대조한다. 쓰기 후에는 실제 세션의 행·문서를 Canonical로 복원해 최종 해시를 비교한다. 필요한 경우 측정 구간 밖에서 엔진 상태를 임시 파일로 내보내 기존 Builder의 `Read`를 재사용한다. 초기 발행 Manifest는 원본 무결성 검사용이며, 쓰기 후의 기대 상태는 기준군의 실행 결과다.

## 빠른 배치 완료 기준

- 권장 진입점은 `ResearchBPhase4Validation.RunPhase4`다. 빠른 프로파일은 연산당 워밍업 16회·측정 128회, 배치 16 Entity로 한다. 워밍업 후 모든 비교군의 상태를 동일하게 복원한다. 입력 Scale·복잡도·시드·배치 크기·실행 횟수를 로그와 보고서에 남긴다.
- 파일 검증, 적재, 인덱스·Statement 준비, 명령 목록 생성, 최종 검증과 로그는 측정 밖에 둔다. 트랜잭션과 실제 결과 생성은 측정 안에 포함한다. 평균·중앙값·P95·P99·최대·처리량·관리 바이트/op·GC 세대별 횟수·적재/준비 시간·정합성 상태를 기록한다. 순수 연산과 배치의 처리 건수를 구분한다. 프레임 예산과 할당 목표는 실측값과 구분한다.
- Unity 6000.3.14f1 격리 배치에서 모든 지원 조합의 정합성과 영향받은 V2 회귀를 확인한다. 검증 원본의 SHA-256을 전후 대조한다. 기존 A안·V1·V2와 GUID를 보존하고 반영 범위를 연구 B 세션·워크로드·배치에 한정한다.

## Claude Code에 붙여 넣을 프롬프트

```text
SQLiteMemoryEngine의 feature/research-b에서 Phase 4 연구 B Hot-Path를 구현하고 Unity 배치로 검증해 줘. AGENTS.md, README.md, Docs/RESEARCH_DATA_DESIGN.md §12·§15·§16·§19와 Docs/RESEARCH_B_PHASE_4_HANDOFF.md를 따라 줘.

Phase 3.7은 미완료로 유지하고, 기존 Seed 42 S100/C2/FixedV1에 HP 조회·변경과 좌표 변경을 먼저 배치까지 연결해. 그다음 C1·C2·C3와 B-H01~B-H10, 두 Collection 기준군, SQLite Native·ORM과 LiteDB의 여섯 물리 저장 조합을 완성해. S100 정합성과 S10K/C2 짧은 대표 측정을 우선해.

WorkloadSeed 100으로 동일 명령을 재생해. 실제 반환값과 최종 Canonical 해시를 기준 C#과 대조하고 H08·H10 실패 복구를 검증해. 적재·준비·검증은 타이밍 밖에서 기록하고, 실제 반복 수·시간 백분위·관리 할당량·GC·검증 상태를 보고해. 빠른 프로파일은 연산별 워밍업 16회, 측정 128회, 배치 16 Entity야.

Unity 6000.3.14f1에서 새 검증 진입점과 영향받은 V2 회귀를 실행해. 기존 A안·V1·V2 파일을 보존하고 S100K 재생성, RocksDB V2, Phase 5 및 병합은 진행하지 마.
```
