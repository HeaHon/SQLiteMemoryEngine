# Claude Code 전달 프롬프트 — Phase 5

```text
SQLiteMemoryEngine에서 Phase 5 (연구 B Cold-Path 및 Mixed-Path)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, Docs/RESEARCH_DATA_DESIGN.md §12.4~12.6·§15~16·§19, Docs/RESEARCH_B_PHASE_5_HANDOFF.md를 읽어. Docs/RESEARCH_ABC_EXPERIMENT_REPORT.md §3~4의 실험 결과는 설계와 빠른 검증에 참고해. 기존 Phase 4의 실제 ResearchB 코드와 ResearchBPhase4Validation을 확인하고 최대한 재사용해 줘.

구현 요구사항:
1. B-C01~C10의 실제 조회, 필터, 정렬, 집계, 획득/소비, 장비 교체, 상태 추가/제거, 퀘스트 보상, Entity 생성/삭제를 인계서의 입력·결과·불변 조건대로 구현해. C1~C3 지원 범위를 지키고 미지원은 Unsupported로 기록해. Collection·Optimized Collection, SQLite Native·ORM의 3 Shape, LiteDB의 3 Shape로 기존 11개 비교 경로를 유지해.
2. 기존 Hot-Path의 세션 적재, 준비, ExportState, CanonicalStateHash, Validator를 재사용해. Cold로 객체·아이템·상태를 생성/삭제/교체한 뒤 같은 세션의 Hot-Path에서도 실제 결과가 즉시 반영돼야 해. Optimized Collection의 고정 배열 및 ID/Zone/장비·상태 인덱스를 필요한 범위만 확장하고 H01~H10의 기존 호출 계약을 보존해.
3. 실제 저장 구조에서 연산하고 실제 결과를 만들어. 행 변경분을 미리 계산해 DB에 넣는 실험 코드나 Canonical 미러에 실행을 위임하지 마. SQLite Native는 Prepared Statement, ORM은 sqlite-net Query/Execute, LiteDB는 MemoryStream 및 실제 BSON을 사용해. Document/Sparse의 타입·누락·참조 및 물리 구조를 보존해.
4. 단일 Cold 명령의 원자성과 Mixed PerTick 트랜잭션을 구현해. C04 소진 삭제, C08 중복 보상 차단·보상 부분 지급 실패, C09 연관 행 및 다른 Entity에서 들어오는 참조 제거, ID 카운터 복원, 장비·상태 불변 조건을 검증해. 열린 Tick 트랜잭션 안에서 중복 Begin/Commit을 하지 말고 실제 실패 시 전체 틱을 복구해. 복구 뒤 같은 세션에서 재시도 가능해야 해. 영구 체크포인트·Undo/Redo는 Phase 6 범위야.
5. WorkloadSeed 100의 동일 typed command trace를 생성해 모든 엔진에서 재생하고 TraceHash를 기록해. 인계서의 C1/C2/C3 100명령 비율, 활성 Entity 64개, PerTick, I1_Standard를 적용해. C3 비율은 30/25/15/10/10/5/3/2%야. 성공 틱만 CurrentTick을 1 증가시키고 실패 틱·ID·WorldState를 정확히 복원해. 웜업 후에는 원본 초기 상태를 복원하고 측정 틱은 연속 상태로 실행해.
6. 실제 반환 타입·필드·순서 및 최종 Canonical 해시를 기준 Collection과 대조해. 실패 케이스는 원상태 및 이후 조회까지 검증해. 적재·준비·Trace 생성·정합성 검증은 측정 밖에 두고 실제 쿼리/갱신/결과 생성/트랜잭션은 측정 안에 포함해. 평균·P95/P99·Max·처리량·관리 바이트/op·tick·GC·메모리·적재/준비·프레임 예산 점유율·기한 초과율을 기록해. 카운터 미지원은 Unavailable, 성능 초과는 관측된 결과로 보고해. 운영체제/Unity/실제 반복 수/인덱스 정의를 남겨.

검증은 빠른 프로파일만 진행해.
- Seed 42, RuntimeDefaultV1, FixedV1의 기존 S100/C1·C2·C3로 각 지원 Cold 연산, 정상 및 실패 Mixed 틱, boundary/rollback 정합성을 확인해.
- S100/C3 및 S1K/C3에서 Cold 워밍업 2회·측정 8회, Mixed 워밍업 4틱·측정 12틱, 100명령/틱으로 짧게 측정해. 처음에는 작은 스모크부터 연결한 뒤 나머지 비교군으로 넓혀.
- S100의 영향받은 Phase 4 Hot 회귀만 짧게 실행해. 동적 데이터 추가/삭제 후 Hot 조회 및 기존 트랜잭션·H07 쿨다운 0 무갱신을 확인해.
- 무거운 전체 export/재적재를 연산마다 반복하지 말고 데이터셋·비교군·측정 블록 단위로 검증을 재사용해. 전체 S10K/S100K, 300/3,600틱, Phase 3.7의 144개 전수 검증은 실행하지 마. 오래 걸리는 케이스가 있으면 부분 결과와 명시적인 Skipped 사유를 기록하고 정합성 및 대표 측정을 우선해. 미실행을 통과로 집계하지 마.
- Unity 6000.3.14f1의 격리 배치 진입점 ResearchBPhase5Validation.RunPhase5 및 실행 인자를 추가하고 JSON, Markdown, 로그를 남겨. VerifyOnly/집중 실행 인자를 지원해 실패 조합만 재실행할 수 있도록 해.

기존 A안 소스, V1·V2 발행 DB/Manifest·meta 파일, V2 스키마/생성기/Builder는 보존해. 시작/완료 후 파일 트리 및 SHA-256을 대조해. 보고서는 발행 경로 밖에 쓰고 임시 fixture도 별도 경로에서 검증해.

완료 후 변경 파일, 연산별 정합성·롤백·측정 결과, 생략 항목, Unity 종료 코드·로그 경로, 재현 명령을 알려 주고 검증된 실제 구현 상태를 Docs/RESEARCH_DATA_DESIGN.md에 반영해. Phase 3.7 전수 검증 미완료 상태는 그대로 둬. Phase 6, RocksDB V2, A안 확장 및 브랜치 병합은 진행하지 마.
```
