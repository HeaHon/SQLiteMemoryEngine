# Claude Code 프롬프트 — Phase 3.6 데이터셋 생성 도구 확장

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine에서 Phase 3.6(V2 데이터셋 생성 도구 확장)만 구현하고 검증해 줘.

AGENTS.md, README.md, CLAUDE.md, Git 작업 트리·인덱스를 먼저 확인해. Docs/RESEARCH_DATA_DESIGN.md의 §17.3~17.4와 §19, Docs/RESEARCH_DATA_PHASE_3_6_HANDOFF.md의 선택·발행·검증 계약을 따라 줘.

1. 기존 Tools → Benchmark Data Generator V2 메뉴에 FixedV1·WeightedV1 다중 선택, 조합 수, Generate Selected, Generate All, Verify Existing을 추가해. 전체는 시드 하나 기준 24개 논리 요청 × 6개 저장 쌍 = 144개야. Generate All은 현재 시드에서 모든 축을 사용하고 선택 상태는 보존해. 공통 계획기는 지원 조합·DatasetId·최종 경로를 중복 없이 계산하고 배치에서도 호출할 수 있게 해.
2. Canonical은 논리 요청별 한 번만 생성해 저장 쌍에 공유해. 누락 항목은 기존 Build로 발행하고, 존재하는 항목은 VerifyPublished로 실제 파일을 읽기 전용 재개방한 뒤 요청·버전과 새 Canonical 해시를 대조해 재사용해. Verify Existing은 같은 기준으로 검증하되 디렉터리·DB·Manifest를 만들거나 바꾸지 마. 누락, 손상, 해시 불일치와 경로 점유는 지시서의 상태로 기록해. 다른 실행이 같은 목적지를 먼저 발행하면 최대 한 번 재검증하고, 검증된 묶음만 재사용해.
3. 순차 실행하면서 완료/전체, 현재 조합과 단계를 표시해. 긴 작업 중에도 Editor에서 취소를 받을 수 있게 하고, 배치·재개방·발행 경계에서 CancellationToken을 확인해. 자기 staging만 정리하고, 이미 발행한 결과와 기존 묶음을 보존해. 취소된 항목과 미시작 항목을 구분해 집계하고 재실행 시 정상 기존 파일을 재사용해. Editor API는 메인 스레드에서 호출해.
4. ResearchDataPhase36Validation.RunPhase36으로 144개 고유 경로·24개 DatasetId의 계획을 파일 생성 없이 검증해. 실제 테스트는 격리 Unity 프로젝트와 임시 루트에서 S100/C2 두 분포 × 여섯 저장 쌍의 12개 및 실패 fixture만 사용해. 재개방 해시·건수, 읽기 전용 검증, 재사용·충돌·취소·재시도와 기존 파일 SHA-256을 확인해. Unity 6000.3.14f1에서 새 배치와 Phase 3.5·3.4·3.3·3.2·3.1·3·2·1 회귀를 실행해.

기존 A안, V1 메뉴·소스·데이터, Assets/StreamingAssets의 기존 V1·V2 발행 파일, 기존 여섯 저장 조합의 스키마·경로·버전과 사용자 스테이징을 보존해. 144개 전수 실파일 발행·재개방과 S100K 부하 검증은 Phase 3.7에 남겨. 연구 기능과 병합도 진행하지 마.

변경 파일, 계획 검증과 실제로 실행한 부분 조합, 조합별 결과·해시·건수, 취소·충돌·재시도, Unity 배치별 통과·실패·종료 코드·로그 경로, 기존 파일 보존 여부를 보고하고 중단해.
```
