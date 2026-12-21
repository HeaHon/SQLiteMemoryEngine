# SQLiteMemoryEngine A·B·C 연구 설계 검증 보고서

작성일 2026-12-18  
기준 설계: [RESEARCH_DATA_DESIGN.md](RESEARCH_DATA_DESIGN.md) §12~14  
기준 구현: `0e8be29` Phase 4 Hot-Path

## 1. 결론과 범위

연구 설계의 기능적 실현 가능성을 S100·S1K에서 검증했다. 이미 구현한 V1 조회 및 Phase 4 Hot-Path는 Unity 실제 측정 자료를 사용했고, 미구현 Cold-Path·Mixed-Path·복구 이력·V2 마스터 조회는 격리 프로토타입으로 검증했다. 정식 Phase 5~7 코드를 구현하거나 발행 데이터를 변경하는 작업은 수행하지 않았다.

- A는 읽기 전용 조회에서 SQLite의 관계 및 복합 조건 처리에 유리한 결과를 보였다. RocksDB는 기존 V1에서 PK 조회에 강점을 보였으나 V2 RocksDB 저장 형식은 미구현이다.
- B는 감지 가능한 상태 오류 없이 원자적 조회·변경과 100개 명령 혼합 틱을 실행했다. 최적화 Collection의 저비용 처리와 DB 원본 상태의 트랜잭션 이점은 별도로 평가할 필요가 있다.
- C는 미커밋 롤백과 커밋 이력 복원, 반복 Undo/Redo, 분기 및 저장 파일 재개방을 분리해 검증했다. 변경 이력의 크기는 전체 스냅샷보다 작았으며, 사전 이력 기록 비용을 포함해 비교했다.


| 항목 | 검증 환경 | 통과 | 실패/미수행 |
| --- | --- | --- | --- |
| A 기존 V1 조회 | Unity, S100/S1K C2, 4엔진 × 3 Shape × 4 조회 | 96 | 0 (벌크 적재 14개 지원, 10개 미지원) |
| B 기존 Hot-Path | Unity, S100/S1K C3, H01·02·08·10 | 236 | 0 |
| B 측정 조건 회귀 | Unity, S100/S1K C3, H07·09 | 192 | 0 |
| A V2 프로토타입 | Python SQLite Relational/Document/Sparse + 논리 fixture | 61 | 0 |
| B Cold/Mixed 프로토타입 | Python SQLite Relational + 독립 읽기 기준/변경 추적 | 24 | 0 |
| Cold-Path 경계 사례 | SQLite 소모성 아이템 및 중복 보상 방지 | 8 | 0 |
| C 복구 프로토타입 | Python SQLite + 논리 이력/스냅샷 | 20 | 0 |
| LiteDB/C# 보강 | Unity V2, 실제 MemoryStream 및 Canonical 복제 | 102 | 0 |
| 동일 이력·분기 교차 검증 | SQLite/LiteDB Unity Canonical 해시 | 2 | 0 |

이번에 추가 실행한 프로토타입·보강 검사는 총 217개이며 최종 통과했다. 기존 측정 기록은 위 표에 별도로 표시했다. Phase 4 착수 전 SHA-256 목록과 대조한 결과 V1 1,128개, V2 698개 발행 파일에서 변경·누락 0건이었다. 정식 소스에는 변경 사항이 없으며 이 보고서만 추가했다.

### 1.1 통제 조건

| 구분 | 설정 |
| --- | --- |
| 데이터 | 기존 발행 Seed 42/FixedV1, S100·S1K, V2 C3 |
| 기존 Unity | 6000.3.14f1 Editor Mono, A V1 C2, WorkloadSeed 100 |
| A V1 측정 | 워밍업 5회, 측정 32회. 벌크 적재 워밍업 1회, 측정 3회 |
| B Hot-Path 측정 | 워밍업 16회, 측정 32회, 배치 16 |
| Python 프로토타입 | Python 3.12.2, SQLite 3.43.1, 실제 V2 발행 DB를 읽기 전용으로 열어 메모리 복제 |
| A V2 측정 | SQLite 조회 워밍업 2회·측정 16회, 벌크 적재 1회·3회. LiteDB 조회 워밍업 1회·측정 8회, 벌크 1회·3회 |
| Cold-Path | SQLite 조회 3회/16회, 변경 2회/8회. LiteDB 조회 1회/8회, 변경 1회/5회 |
| Mixed-Path | C3 규정 비율 그대로, 활성 Entity 64, 100개 명령/틱, 워밍업 4틱·측정 12틱, PerTick 트랜잭션 |
| C | SQLite Savepoint 2회/14회, LiteDB 트랜잭션 1회/7회, 10턴 이력과 추가 10회 Undo/Redo 반복 (SQLite) |

통계는 별도 표시가 없으면 밀리초(ms)의 P95다. 짧은 반복에서 P95/P99는 극단값에 민감하다. Python SQLite와 Unity LiteDB의 구현·런타임·검증 경계가 다르므로 수치의 배율을 엔진 우열로 단정하지 않는다. Python 변경 테스트는 독립 논리 상태에서 미리 계산한 행 변경분을 저장소에 수행한다. Unity LiteDB 변경 경로는 행별 사전·사후 검증까지 포함한다. 적재, 해시, 파일 재검증 시간은 일반 Hot-Path 측정 밖에 있다.

## 2. A 연구 — 마스터 데이터

### 2.1 기존 V1 실측 (S1K/C2/Relational)


| 엔진 | PK 단건 | 복합 조건 | 관계 조회 | 부분 추출 |
| --- | --- | --- | --- | --- |
| SQLite_NativeC | 0.216 | 1.103 | 0.318 | 0.110 |
| SQLite_ORM | 0.363 | 1.705 | 0.791 | 0.259 |
| RocksDB | 0.059 | 25.530 | 0.211 | 0.133 |
| LiteDB | 0.539 | 33.961 | 3.282 | 0.451 |

- 96개 조회 사례의 실제 결과가 기존 SQLite Native 기준과 일치했다. 모든 조회가 최소 1행을 반환했다. V1은 기존 QueryResult 비교 규칙을 사용했고 V2 프로토타입에서는 기대 필드와 값을 포함한 전체 결과를 대조했다.
- S1K Relational 벌크 적재 중앙값은 SQLite ORM 20.300ms, RocksDB 72.896ms, LiteDB 209.762ms였다. V1 SQLite Native C2 및 Document/Sparse SQLite ORM 벌크 적재는 레지스트리에 없다.
- S1K Document 조건 검색 P95는 SQLite Native 1.137ms, SQLite ORM 1.522ms, LiteDB 100.412ms, RocksDB 303.684ms였다.
- V1 조회의 현재 스레드 할당량 카운터는 Unity Mono에서 유효하지 않았다. GC 횟수만 확인 가능하며, 96개 조회의 측정 구간에서 SQLite Native·ORM 각각 0회, LiteDB 6회, RocksDB 18회가 기록됐다.

### 2.2 V2 마스터 데이터 A-01~A-10

V2 C3의 Master는 19,800개 논리 행으로 구성된다. 모든 Scale에서 동일한 MasterProfile이므로 Scale에 따른 런타임 수와 Master 행 수는 구분한다. 실제 SQLite의 Relational·Document·Sparse 각각에서 전체 필드 및 정렬/관계/집계 결과를 Python 논리 기준과 대조했다. LiteDB는 실제 발행 파일의 Canonical 복원 검증을 먼저 수행하고, BSON 조회 결과를 동일 기대값과 대조한다.

S1K 측정 P95 (SQLite Python과 LiteDB Unity는 별도 런타임)


| ID/연산 | SQLite R | SQLite D | SQLite S | LiteDB R | LiteDB D | LiteDB S |
| --- | --- | --- | --- | --- | --- | --- |
| A-01 전체 Master 로드 | 24.713 | 47.226 | 24.805 | 572.133 | 537.241 | 560.796 |
| A-02 PK 조회 | 0.005 | 0.007 | 0.005 | 0.682 | 0.651 | 0.982 |
| A-03 범위 | 0.058 | 0.640 | 0.058 | 2.803 | 2.366 | 3.294 |
| A-04 복합 조건 | 0.017 | 0.109 | 0.023 | 5.545 | 4.970 | 23.913 |
| A-05 조건 정렬 | 0.026 | 0.291 | 0.036 | 5.324 | 4.883 | 5.216 |
| A-06 효과 관계 | 0.004 | 2.056 | 0.004 | 49.235 | 48.191 | 50.626 |
| A-07 퀘스트→보상→아이템 효과 | 0.006 | 3.446 | 0.008 | 154.657 | 158.469 | 112.841 |
| A-08 Projection | 0.010 | 0.015 | 0.011 | 0.653 | 0.659 | 2.028 |
| A-09 집계 | 1.976 | 10.602 | 1.389 | 290.542 | 270.746 | 261.943 |
| A-09-empty 빈 집계 | 0.004 | 0.003 | 0.004 | 0.371 | 0.486 | 0.345 |

**A-10**은 V2 Master의 속성 계약이 아직 정해지지 않았으므로 임시 Typed EAV fixture에서 정수 0, Boolean false, 실수 0, 명시적 null, 누락을 서로 구별했다. 실제 `EntityAttribute`는 Runtime 모델이며, 이 검증으로 Master 스키마를 확정하지 않는다. A-09 집계의 빈 결과는 SQL 방식의 Count=0, Sum=null을 적용했다.

V2 SQLite의 Document 테스트는 실제 JSON 저장 구조 위에 임시 읽기 뷰를 만들고 조건/관계를 실행했다. Relational에 비해 JSON 식 읽기 비용이 나타났다. V2의 정식 QuerySpec 연결, 인덱스 정책, RocksDB 저장 파일, Native/ORM 최적화 및 V1 미지원 벌크 로더는 후속 Phase 7 작업으로 남는다.

LiteDB 프로토타입에서는 관계 필드 조회 후 LINQ로 조인·집계 결과를 생성했다. 기존 H05의 복합 키 프리픽스 최적화처럼 별도 인덱스나 조회 최적화를 적용하면 수치가 달라질 수 있다.

## 3. B 연구 — 런타임 상태 관리

### 3.1 기존 구현 Hot-Path (S1K/C3, 실제 Unity)


| 비교군 | H01 HP 조회 | H02 피해 | H07 쿨다운 | H08 배치16 | H09 범위 | H10 트랜잭션 |
| --- | --- | --- | --- | --- | --- | --- |
| Collection | 0.001 | 0.001 | 0.001 | 0.008 | 0.007 | 0.005 |
| OptimizedCollection | 0.001 | 0.001 | 0.001 | 0.004 | 0.001 | 0.002 |
| SQLiteNative | 0.003–0.013 | 0.011–0.041 | 0.008–0.132 | 0.050–0.377 | 0.061–0.230 | 0.021–0.100 |
| SQLiteORM | 0.040–0.050 | 0.087–0.204 | 0.131–0.375 | 0.190–0.788 | 0.079–0.311 | 0.151–0.421 |
| LiteDB | 0.666–1.302 | 1.268–2.360 | 1.541–2.240 | 10.702–27.475 | 2.376–14.161 | 2.014–3.187 |

DB의 범위는 Relational/Document/Sparse 최솟값~최댓값이다. H07·H09는 수정된 I1_Standard 회귀 배치에서 가져왔다. 전체 H01~H10의 기존 Phase 4 S100·S1K 정합성 결과도 존재한다(582/337 통과). 다만 그 전수 측정은 인덱스·H07 수정 전 조건이며, 수정 후에는 집중 재검증했다.

H08은 16개 갱신 배치, H10은 HP+상태이상 트랜잭션이다. 최신 32회 측정에서 두 Scale 모두 H08 롤백 10회/커밋 22회, H10 롤백 8회/커밋 24회가 11개 경로에서 일치했다. Native SQLite의 H01·H02·H08·H10 관리 할당은 Unity ProfilerRecorder에서 0 Bytes/op로 관측했다(프로세스 전체 카운터). LiteDB Document H08은 해당 실험에서 P95 27.475ms였다.

### 3.2 미구현 Cold-Path B-C01~10

실제 V2 Relational의 전체 Runtime 행을 독립 딕셔너리 모델과 대조했다. 조회는 별도 기대식을 사용했고, 갱신 명령은 논리 상태에서 행 변경분을 만든 뒤 실제 DB 트랜잭션에서 실행했다. 갱신 후 정합성과 FK·HP·MP·생존·재고 수량·Status 지속시간·World ID 카운터 조건을 검사했다. 테스트는 실제 게임 코드의 비즈니스 규칙 구현 완료를 의미하지 않는다.


| ID/연산 | SQLite S100 | SQLite S1K | LiteDB S100 | LiteDB S1K |
| --- | --- | --- | --- | --- |
| B-C01 인벤토리 필터 | 0.015 | 0.029 | 48.480 | 388.439 |
| B-C02 아이템 필터/정렬 | 0.809 | 1.035 | 445.627 | 271.122 |
| B-C03 아이템 획득 | 0.023 | 0.036 | 3.362 | 3.568 |
| B-C04 소비/삭제 | 0.024 | 0.021 | 1.677 | 1.825 |
| B-C05 장비 교체 | 0.031 | 0.032 | 4.316 | 6.993 |
| B-C06 상태 추가/제거 | 0.034 | 0.039 | 3.290 | 4.429 |
| B-C07 파티 집계 | 0.005 | 0.005 | 4.224 | 13.663 |
| B-C08 퀘스트 완료/보상 | 0.025 | 0.030 | 3.783 | 4.487 |
| B-C09 Entity 생성/삭제 | 0.065 | 0.249 | 6.143 | 6.041 |
| B-C10 월드 집계 | 0.043 | 0.107 | 5.149 | 53.948 |

- SQLite에서 잘못된 FK를 중간 삽입하여 트랜잭션 전체가 초기 상태로 복원되는 회귀를 두 Scale에서 확인했다.
- C09는 새 Entity 및 Transform을 생성해 실제 중간 상태의 존재 여부를 검증하고 삭제했다. NextEntityId는 증가된 상태이며 롤백 시 원래 값으로 복원됐다.
- C08은 퀘스트 상태를 Rewarded로 전환하고 Master 보상에 따라 인벤토리를 지급했다.
- 추가 경계 검사 8개가 통과했다. 두 Scale에서 실제 소모성 아이템의 2→1 감소, 1→0 소진 삭제, 없는 아이템 소비 재요청의 상태 보존, 보상 중복 지급 차단을 각각 검증했다.
- Cold-Path는 발행 DB의 기본 키·필수 제약을 사용했다. SQLite와 LiteDB의 기존 물리 인덱스 구조 및 관계 조회 전략에는 차이가 있으므로 엔진 간 동일한 인덱스 최적화 조건의 수치로 해석하지 않는다.

### 3.3 Mixed-Path

명세서 비율(30/25/15/10/10/5/3/2%)을 100개 명령으로 정확하게 구성했다. 활성 64개 Entity의 좌표, 조회, HP/MP, 장비 관계, 상태, 스킬, 범위, 인벤토리 변경을 동일 순서로 실행했다. 정해진 4틱 워밍업 후 12틱을 측정하며 실제 60Hz 벽시계 대기는 사용하지 않았다.


| Scale | SQLite Python P95 | SQLite 기한 초과/12 | LiteDB Unity P95 | LiteDB 기한 초과/12 |
| --- | --- | --- | --- | --- |
| S100 | 0.573 | 0 | 193.541 | 12 |
| S1K | 0.616 | 0 | 117.533 | 12 |

SQLite 수치는 사전 계산 변경분 적용과 실제 조회·커밋 비용이다. LiteDB는 실제 BSON을 읽어 변경 전후 값을 대조하는 비용까지 포함한다. 전체 전투·렌더링·Unity 메인 스레드 점유율·네트워크와 함께 실행하는 프레임 벤치마크는 후속 Phase 5에서 필요하다. 이번 틱 수치는 성능 타당성을 탐색하는 값이며 두 구현의 순수 엔진 성능 배율은 계산하지 않았다.

두 Scale에서 SQLite는 12개 측정 틱 모두 기준 예산을 충족했고 LiteDB의 검증 포함 프로토타입은 12개 모두 예산을 초과했다. Mixed 실험은 SQLite의 최종 전체 행 일치와 LiteDB의 모든 변경 행·조회 결과 일치 및 전체 원상태 해시 복원을 검증했으며, 최종 Mixed 상태에서의 엔진 간 Canonical 해시 교차 비교는 별도 실행하지 않았다.

## 4. C 연구 — 게임 상태 저장과 복구

### 4.1 미커밋 복구 C-R01~07

각 복구 사례는 실제 V2 Runtime에 적용한 후 취소했다. SQLite는 Savepoint 생성 → 변경 → Rollback To/Release를 사용했다. LiteDB는 트랜잭션 롤백을 사용했다. SQLite는 Runtime 전부의 행 비교와 참조 검증을 수행했고, LiteDB는 변경 대상 BSON 및 전체 Canonical 역변환 경로를 검증했다.


| ID/시나리오 | SQLite S100 | SQLite S1K | LiteDB S100 | LiteDB S1K |
| --- | --- | --- | --- | --- |
| C-R01 HP 변경 | 0.005 | 0.006 | 0.067 | 0.050 |
| C-R02 좌표 변경 | 0.004 | 0.004 | 0.038 | 0.037 |
| C-R03 아이템 소비 | 0.004 | 0.004 | 0.051 | 0.038 |
| C-R04 상태이상 | 0.006 | 0.009 | 0.048 | 0.050 |
| C-R05 사망 | 0.010 | 0.010 | 0.043 | 0.036 |
| C-R06 광역 전투 16개 | 0.004 | 0.004 | 0.048 | 0.049 |
| C-R07 퀘스트 보상 | 0.007 | 0.006 | 0.242 | 0.060 |

기존 Unity SQLite ORM SAVEPOINT 대표 실험에서 16개 Entity의 HP·생존·X/Y 상태를 수정 후 복구하는 P95는 S100 0.017ms, S1K 0.020ms였다. 이후 새 Savepoint로 롤백해도 이미 커밋된 상태가 과거 값으로 돌아가지 않는 것도 확인했다.

### 4.2 커밋 이력, Undo/Redo, 분기

10턴 동안 변경 전후 행을 기록하고 매 턴 직접 커밋했다. SQLite 이력은 트랜잭션에 포함한 별도 임시 이력 테이블에서 읽어 역/정방향을 적용했다. Python 논리 모델에서도 동일 변경분을 적용하고 모든 턴의 전체 Runtime 행 다이제스트를 대조했다. LiteDB도 BSON 이력으로 저장하고 원상태 및 끝 상태의 Canonical 해시를 비교한다.


| Scale | SQLite 기록+커밋 | SQLite Undo | SQLite Redo | LiteDB 기록+커밋 | LiteDB Undo | LiteDB Redo |
| --- | --- | --- | --- | --- | --- | --- |
| S100 | 0.334 | 0.292 | 0.204 | 19.414 | 23.078 | 20.237 |
| S1K | 0.556 | 0.424 | 0.415 | 16.567 | 20.483 | 20.484 |

| Scale | SQLite 이력 payload(bytes) | Python 전체 스냅샷 10개 직렬화(bytes) | Python Delta Undo P95 | C# Canonical Runtime DeepCopy P95 |
| --- | --- | --- | --- | --- |
| S100 | 6859 | 1730643 | 0.021 | 0.873 |
| S1K | 6897 | 17965089 | 0.022 | 6.565 |

- C-R08은 10턴 전 복구, C-R09는 10회 추가 Undo/Redo 반복을 SQLite에서 검증했다.
- C-R10은 5턴으로 되돌아가 새로운 6턴 변경을 커밋하고 기존 Redo 이력을 제거했다. 기존 6턴과 새 분기의 상태 다이제스트가 달랐다.
- SQLite와 LiteDB에 동일한 10턴 이력 및 5턴 복구 후 새 분기 명령을 재생해 두 Scale에서 커밋 끝 상태와 분기 후 Canonical SHA-256 해시가 각각 일치했다.
- 상태 추적은 HP/MP, 좌표/Zone, 인벤토리, 장비, 바뀐 Status, Skill, Quest, 파티, Relation, Attribute, Entity 생성/삭제, World Tick/Turn/RNG/ID 카운터를 포함했다.
- 이력과 스냅샷 크기는 직렬화된 실험 payload이며 실제 C# 관리 힙, SQLite DB 페이지 또는 LiteDB 파일 메모리와 직접 비교하는 값은 아니다. Python DeepCopy 시간은 C# 실행 비용으로 사용하지 않는다.

### 4.3 실제 저장 파일과 재개방


| Scale | SQLite Snapshot | Snapshot Restore | 디스크 Save | 파일 재개방+메모리 Load | 파일 bytes |
| --- | --- | --- | --- | --- | --- |
| S100 | 0.183 | 0.683 | 7.269 | 4.311 | 774144 |
| S1K | 0.733 | 1.600 | 12.923 | 5.923 | 1863680 |

Snapshot/Save/Load는 각 1회 실측값이다. 별도 임시 파일에서 실제 재개방 후 전체 상태를 대조했다. Runtime 복구 검증은 Master를 변경하지 않지만, 측정한 DB Snapshot 파일에는 기존 Master 및 이력 테이블이 포함된다. 정식 게임 저장 형식의 용량으로 해석하지 않는다.

Python SQLite 저장 파일은 Unity의 기존 V2 Builder로 역변환하고 CanonicalStateValidator를 실행했으며 두 Scale에서 통과했다. LiteDB는 메모리 스트림을 실제 파일로 출력하고 실험 전용 이력 컬렉션·인덱스를 제거한 복사본을 기존 V2 Builder로 재개방했다. 초기 LiteDB 시험의 결과 배열 표현 오류와 임시 이력 컬렉션 이름 정리 오류는 실험 코드에서 수정하고 해당 구간을 재실행했다.

## 5. 성능과 설계 해석

1. A의 V1 비교에서 RocksDB 단건/프로젝션 경로와 SQL 복합 조건 경로의 특성이 드러난다. V2에서도 SQL 관계형 조회와 JSON 표현의 관계 탐색 비용이 구분된다. 같은 Canonical 데이터임에도 물리 Shape가 성능에 영향을 미친다.
2. B의 기존 Unity Hot-Path 결과에서 Collection이 가장 작은 호출 비용을 보이고, SQLite Native는 단건 및 16개 배치 처리에서 실시간 예산 후보로 확인됐다. LiteDB는 문서 갱신/전체 BSON 접근 비용을 고려해야 한다. Mixed 프로토타입에서의 처리 가능성을 정식 게임 루프 및 실제 데이터 변경 로직까지 평가할 필요가 있다.
3. C에서 Savepoint는 미커밋 변경 복구에 효과적이었다. 커밋된 N턴 복구는 기록된 변경분이나 Snapshot이 필요하며, Undo/Redo 및 분기 테스트는 이 구분을 실증했다. 깊은 복제 및 변경 이력은 스냅샷 생성과 역연산, 이력 기록 비용, 저장 공간을 모두 함께 비교해야 한다.

## 6. 완료 기준 및 남은 실제 개발 검증

| 범위 | 이번 결과 | 후속 실제 구현 범위 |
| --- | --- | --- |
| A-01~09 | 실제 V2 SQLite 테스트, LiteDB 보강 및 독립 기대값 비교 | 정식 QuerySpec/QueryResult 연동, Native/ORM 경로·할당 지표 및 RocksDB V2 |
| A-10 | 논리 Typed EAV fixture | Master 가변 속성 정식 계약 |
| B-H01~10 | 기존 Unity 구현 및 최신 대표 측정/회귀 | 수정 후 전 조합·장시간 재측정 |
| B-C01~10 | 실제 DB 변경분 재생/독립 논리 검증 | Cold 명령 생성·실제 게임 비즈니스 규칙/복합 트랜잭션 |
| B-Mixed | 명세 비율에 맞춰 짧은 100명령/틱 추적 | 장시간 프레임/메인 스레드/GC/Peak Memory, C1·C2 독립 프로파일 |
| C-R01~10와 SaveLoad | 실제 미커밋 복구, 커밋 이력/분기, 전체 상태 비교 및 파일 재개방 | C# Command/Delta 정식 구현, SQLite/LiteDB 영구 이력 정책, 저장 format, 다양한 history 깊이/변경률 |
| Phase 3.7 | 기존 검증된 발행물 사용 | 남은 S100K 조합 및 전수 검증 |

S10K·S100K 신규 실행, 3,600틱 반복, 100턴/1,000회 UndoRedo 조합, 모든 분포 및 복잡도 전수 조합, 선택군 NativeArray/ECS 및 RocksDB V2 Snapshot은 시간 제약으로 제외했다. 따라서 결과는 설계 실현 가능성과 우선순위 판단을 위한 중간 검증이며, Phase 5~7 구현 완료 판정은 하지 않는다.

## 7. 검증 증적

- [A V1 실제 측정](../Temp/P37Check-20261218/QuickABC-20261218/A.json)
- [B Hot-Path 실제 Unity 보고서](../Temp/P37Check-20261218/QuickABC-20261218/B-C/20261218T011544Z-56d5fc/phase4-report.md)
- [H07·H09 집중 회귀](../Temp/P37Check-20261218/Phase4Regression-Focused-20261218/S100-S1K/20261218T010335Z-dca40d/phase4-report.json)
- [기존 C SAVEPOINT 실제 Unity 측정](../Temp/P37Check-20261218/QuickABC-20261218/C.json)
- [Python/SQLite 신규 프로토타입 결과](../Temp/ResearchFullProbe/results.json)
- [공통 명령 및 기대 결과 trace](../Temp/ResearchFullProbe/trace.json)
- [격리 Python 실험 코드](../Temp/ResearchFullProbe/full_probe.py)
- [Cold-Path 경계 사례 결과](../Temp/ResearchFullProbe/edge-results.json)
- [Unity LiteDB 보강 결과](../Temp/ResearchFullProbe/lite-results.json)
- [SQLite/LiteDB Canonical 교차 대조](../Temp/ResearchFullProbe/cross-results.json)
- [교차 대조용 이력/분기 생성 코드](../Temp/ResearchFullProbe/cross_engine.py)
- [Unity LiteDB 배치 로그](../Temp/ResearchFullProbe/lite-unity.log)
- [격리 Unity 실험 코드](../Temp/P37Check-20261218/Assets/01.Scripts/Editor/FullResearchLiteProbe.cs)

Temp 증적은 개발 환경의 로컬 파일이며, 보고서 본문에 측정값 및 조건을 기록했다.
