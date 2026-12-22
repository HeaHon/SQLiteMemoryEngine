# Claude Code 전달 프롬프트 — Phase 6

```text
SQLiteMemoryEngine에서 Phase 6 (연구 C — 게임 상태 저장 및 롤백)만 구현하고 검증해 줘.

먼저 AGENTS.md, CLAUDE.md, README.md, Docs/RESEARCH_DATA_DESIGN.md §7.12~7.13·§12~13·§15~17·§19 Phase 5~6, Docs/RESEARCH_C_PHASE_6_HANDOFF.md를 읽어. Docs/RESEARCH_ABC_EXPERIMENT_REPORT.md §4는 설계 참고용이야. Phase 5 보완 후 Unity S100·S1K 98개 검증 통과 결과를 착수 기준으로 삼고, 실제 ResearchB 코드와 배치 진입점을 확인해서 최대한 재사용해.

구현 요구사항:

1. 미커밋 트랜잭션 복구(C-Transaction), 커밋된 과거 상태 복구(C-History), Undo/Redo, 복구 후 분기(C-Branch), 실제 파일 저장·재개방(C-SaveLoad)을 구분해서 구현해. CheckpointId·부모 ID·Turn·Tick·CommandCount·TraceHash·Canonical SHA-256·HistoryDepth·Cursor 계약은 인계서 §3을 따르고, 깊이 제한·경계 이동·분기 시 Redo 제거를 검증해. 실패·취소 시 이전 상태·이력·커서·ID를 보존해.

2. 기존 HotPathSession, IColdStore, TraceCommand/TraceRunner, Hot/Cold/Mixed 명령, CanonicalClone, ExportState, CanonicalStateValidator/Hash와 실제 DB·Collection 세션을 재사용해. C 전용 성공 턴에서 실제 WorldState의 Turn을 checked +1, SplitMix64 난수 상태를 한 번 진행하고 기존 CommitTick에서만 Tick을 +1 해. Phase 5의 틱 의미와 기존 호출은 유지해. RandomState UInt64는 SQLite BLOB/LiteDB BSON Binary의 기존 8바이트 계약을 보존해. Undo/Redo·재실행 시 실제 Tick/Turn/PRNG/세 ID counter까지 복원해.

3. SQLite Native·ORM × 3 Shape의 실제 SAVEPOINT/ROLLBACK TO/RELEASE, LiteDB × 3 Shape의 실제 Transaction, Collection·Optimized Collection의 기존 미커밋 Journal을 검증해. 중첩 Savepoint는 SQLite에서 실제 연결로 검증하고 커밋된 과거 복구와 구분해. 열린 틱 내 H08/H10 중복 트랜잭션을 만들지 말고 C-R06은 16개 실제 피해 명령을 공통 틱에서 실행해.

4. 실제 SQLite change log와 SQLite in-memory backup snapshot, LiteDB BSON 변경 이력, C# Deep Copy·Command Pattern·Delta Snapshot을 구현해. 이력은 실제 변경 키/행/문서의 before/after와 존재·타입을 보존하고 FK·트랜잭션·커서 일관성을 유지해. C# Command는 명령별 불변 역연산 payload와 동일 명령 Redo, Delta는 변경 모델 키의 양방향 state patch를 사용해. 전체 상태 미러에서 미리 계산한 변경분을 DB에 삽입하지 말고, DB 연산은 현재 실제 저장 구조에서 수행해. 기록·스냅샷 생성을 실제 측정 비용에 포함해. 기존 B 일반 실행에는 불필요한 이력 기록 비용을 추가하지 마.

5. C-R01~10을 인계서 §6의 기대 결과대로 구현 및 검증해. HP/MP·좌표·소비/장비·상태/쿨다운·사망·광역 전투·다중 퀘스트 보상·N턴 복구·Undo/Redo·분기를 포함해. C09로 참조가 많은 Entity를 삭제/복구해 관계·파티·속성·인벤토리·장비·상태·스킬·퀘스트·Transform과 모든 World counter를 대조해. 높은 Int64 Tick, Turn>0, UInt64 상위 비트 RandomState와 모든 ID counter가 변하는 fixture를 사용해. 성공 변경이 실제로 있었는지 중간 조회로 확인하고 복구 후 실제 전체 Canonical 해시/Validator/건수/대표 Hot·Cold 조회 및 다음 명령을 기준 Collection과 독립 replay에 대조해. 기록·복구 실패 및 분기 실패에도 partial state가 남지 않아야 해.

6. C 전용 Save Manifest와 StateOnly/WithHistory 저장을 인계서 §5대로 구현해. 저장된 Runtime은 원래 Entity 수·초기 RandomState와 달라질 수 있어. 기존 CanonicalDataGenerator.CreateResult나 V2DatasetBuilder.VerifyPublished를 변형된 세이브 상태에 강제로 사용하지 마. 원본 DatasetId/초기 해시/버전/현재 논리 해시/실제 파일 해시·크기/건수/Checkpoint 및 Cursor를 기록해. Portable Runtime 저장과 SQLite 실제 native backup 저장의 비용을 구분하고, 실제 파일을 닫은 후 새 세션에서 재개방·검증·실행해. WithHistory는 중간 Cursor 저장 후 Undo/Redo와 새 분기를 검증해. 파일 손상·절단·Manifest 불일치·이력 불일치·열린 트랜잭션 저장 거부 및 로드 실패 시 활성 상태 보존을 확인해. 출력은 격리 실험 경로에만 써.

7. 초기 적재/준비, Checkpoint 및 이력 기록·커밋, Rollback/Undo/Redo/Restore, Save/Load 비용을 별도 기록해. 실제 전략이 수행하는 복제·DB 재구성·직렬화·디스크 I/O는 측정에 포함하고 검증용 Export/해시/Trace 생성은 측정 밖으로 분리해. Average/Median/P95/P99/Max, 실제 표본 수, 처리량, 관리 할당·GC·Heap/Process/Peak 메모리, 이력 bytes 및 저장 파일 bytes, 실제 변경 Entity·레코드·필드 수를 기록해. 미지원 카운터는 Unavailable 및 사유를 기록해.

검증은 짧게 진행해.

- 먼저 발행된 Seed 42, RuntimeDefaultV1, FixedV1의 S100/C3에서 Collection·SQLite Native Relational·LiteDB Document의 스모크를 실행해. 통과하면 S100/C3의 기존 11개 엔진/Shape 경로와 인계서 §4의 지원 복구 방식으로 정합성 검증을 확대해. S100/C1·C2는 복잡도 경계와 대표 미지원 요청만 확인해.
- S1K/C3에서는 Collection·Optimized Collection, SQLite Native/ORM Relational, LiteDB Document를 중심으로 대표 복구 및 저장·재개방을 검증해. 빠른 측정은 워밍업 1회·측정 3회, HistoryDepth=1/10, CommandsPerTurn=10, MutationRate=1%, 대표 UndoRedoCycles=10을 사용해. 실제 반복 수와 목표/실제 변경 고유 Entity 수를 기록해.
- 정확도 검증을 우선하고 무거운 반복은 줄여. 배치별 권장 예산 5~10분, 시간이 길어지면 안전한 조합/턴 경계에서 중단하고 미실행·생략·취소 사유를 남겨. 전체 S10K/S100K, 30/100턴 이력 및 100/1000회 UndoRedo, 100/1000명령/턴, 전체 Scale×Complexity×Distribution 행렬, Phase 3.7 전수 검증과 기존 장시간 전수 배치는 실행하지 마.
- 변경이 B안에 영향을 주는 부분은 S100·S1K에서 기존 Phase 5 Regression 및 필요한 H02/H03/H07·C03/C04/C08/C09·Mixed rollback을 짧게 재검증해. Phase 5 일반 턴의 동작과 I1_Standard 인덱스/Native statement 준비 조건 유지 여부도 확인해.
- Unity 6000.3.14f1 격리 Editor 배치 ResearchCPhase6Validation.RunPhase6을 추가해. Verify/Measure/Both/Regression, 선택 필터 및 시간 예산을 지원하고 JSON·Markdown·로그를 실행별로 저장해. 실패/미지원/누락/시간 초과·취소·미실행과 종료 코드를 구분해. 정의된 필수 검증이 미완료인 상태의 종료 코드를 성공으로 기록하지 마.

보존 조건:
기존 A안 소스, V1/V2 발행 DB/Manifest/meta, V2 데이터 생성기·Mapper·Format Builder·스키마는 그대로 둬. 기존 발행 루트는 읽기 전용 입력으로 사용해. 신규 실험 저장과 수동 fixture는 별도 격리 경로에만 기록해. 착수/완료 후 Git 차이와 전체 발행 파일 목록·크기·시각을 대조하고 실제 읽은 S100/S1K 파일·영향받은 경로의 SHA-256을 대조해. 대용량 전수 해시 계산은 이전 증적 활용 여부와 실제 확인 범위를 보고해. 기존 GUID는 유지해.

완료 시 인계서 §10의 체크리스트를 기준으로 구현·재사용·변경 파일, C-R01~10 및 SaveLoad의 방식별 정합성, 실제 해시·World/ID/난수 복구, 측정 및 미검증 항목, 원본 보존, Unity 종료 코드·재현 명령·보고서 경로를 보고해. Docs/RESEARCH_DATA_DESIGN.md에 검증된 Phase 6 구현 상태와 증적을 반영해. Phase 3.7 미완료 상태와 Phase 8 계획은 유지해.

Phase 7(A안 연동), Phase 8(정식 게임 샌드박스/통합 벤치마크), RocksDB V2, 데이터셋 대량 생성 및 병합은 진행하지 마.
```
