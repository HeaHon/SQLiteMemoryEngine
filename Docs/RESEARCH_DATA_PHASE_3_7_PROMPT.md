# Claude Code 프롬프트 — Phase 3.7 V2 실파일 전수 검증

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine에서 Phase 3.7(V2 데이터셋 전수 검증과 스키마 확정 준비)만 진행해 줘.

AGENTS.md, README.md, CLAUDE.md와 Git 작업 트리·인덱스를 확인하고, Docs/RESEARCH_DATA_DESIGN.md의 §16.3~16.5, §17.3~17.4, §19와 Docs/RESEARCH_DATA_PHASE_3_7_HANDOFF.md를 따라 줘. Phase 3.6의 V2DatasetPlanner·V2DatasetRunner·Build·VerifyPublished 및 여섯 저장소를 재사용해.

§19의 최근 발행·검증 기록에서 미완료 조합과 빠진 메모리 증적을 먼저 확인해. 프로젝트의 기존 발행물은 읽기 전용으로 확인한 뒤 재사용 후보로 쓰고, 별도 출력 루트에서 발행을 재개해.

1. Seed 42, RuntimeDefaultV1에서 S100/S1K/S10K/S100K × C1~C3 × FixedV1/WeightedV1 × SQLite/LiteDB × Relational/Document/Sparse를 24개 논리 요청·144개 실제 DB/Manifest 묶음으로 검증해. 짧은 작업 출력 루트와 별도 보고 경로를 사용하고 기존 StreamingAssets는 읽기 전용으로 유지해. 논리 요청별 Canonical을 한 번 만들어 저장 조합에 공유하고, 조합은 순차적으로 처리해.
2. 현재 버전과 요청에 맞는 기존 후보는 실제 읽기 전용 재개방 후 새 Canonical과 DatasetId·해시·모델별 건수 및 분포를 대조해 재사용해. 다른 루트에서 가져오면 원본 SHA-256을 보존하고 복사한 최종본도 검증해. 누락은 기존 Build로 발행하고, 최종 DB와 Manifest를 VerifyPublished로 확인해. 손상 파일과 충돌한 경로는 그대로 두고 상태·실패 단계·로그를 남겨. 조합별 결과를 작업 중에도 기록해 중단 후 동일 계획에서 재개할 수 있게 해.
3. S100K 36개 모두에서 Write와 최종 재개방 구간의 Unity 프로세스 WorkingSet64·PrivateMemorySize64를 지시서 방식으로 샘플링해. 시작·최대 관측·종료 바이트, 간격·샘플 수·실행 환경·PID를 기록해. 재사용 항목에 이번 검증의 쓰기 증적이 없으면 별도의 빈 측정 루트에서 같은 요청을 발행해 측정하고, 144개에 중복 집계하지 마.
4. S100/C2/FixedV1 여섯 저장 조합의 복제본에서 HP·좌표·인벤토리 수량 변경과 복합 트랜잭션 강제 실패 후 롤백을 검증해. 실제 재개방해 복원 값·해시를 대조하고 원본 DB와 Manifest SHA-256을 보존해. Unity 6000.3.14f1 격리 프로젝트에서 Phase 3.7 검증과 Phase 3.6·3.5·3.4·3.3·3.2·3.1·3·2·1 회귀를 실행해.

144개 모두 최종 재개방 통과, DatasetId별 여섯 조합의 Canonical 해시·논리 결과 일치, S100K 36개 메모리 증적, 대표 변경·롤백·회귀·기존 파일 보존을 각각 확인해. 자원 한계나 실패가 있으면 부분 결과, 실패·미실행 목록, 재개 조건을 남기고 미완료로 보고해. A안과 V1·V2 기존 파일, 사용자 스테이징과 기존 스키마·경로·버전을 유지해.

조합별 보고 경로와 검증 로그, 새 발행·재사용 수, 메모리·검증 상태 및 남은 항목을 RESEARCH_DATA_DESIGN.md와 결과 보고에 반영하고 스키마 확정은 개발자 확인을 받아. Phase 4, 벤치마크 구현과 병합은 진행하지 마.
```
