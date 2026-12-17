# Claude Code에 전달할 프롬프트

```text
SQLiteMemoryEngine의 연구 데이터 재설계에서 Phase 2만 구현하고 검증해 줘.

AGENTS.md, CLAUDE.md, README.md를 먼저 읽고, Docs/RESEARCH_DATA_DESIGN.md,
Docs/RESEARCH_DATA_PHASE_0.md, Docs/RESEARCH_DATA_PHASE_1_HANDOFF.md,
Docs/RESEARCH_DATA_PHASE_2_HANDOFF.md와 현재 Canonical 모델을 대조해 줘.
이번 구현의 세부 범위와 통과 기준은 Phase 2 지시서를 따라 줘.

Phase 1 기준선은 Unity 6000.3.14f1 배치 133건 통과, 실패 0건, 종료 코드 0이야.
C1~C3 수동 fixture와 모델별 기대 키 검사를 그대로 유지하고, 기존
CanonicalStateValidator를 생성 결과 검증에 재사용해 줘.

1. 전용 CanonicalDataSpec과 CanonicalDataGenerator를 구현해 줘. 기존 Scale
   S100/S1K/S10K/S100K와 C1/C2/C3를 사용하고, 기본 DataSeed는 42로 둬.
   고정 SplitMix64와 계층별 스트림을 사용해 같은 입력의 결과가 재현돼야 해.
   생성 입력은 Shape, Format, WorkloadSeed와 독립적이어야 해.
2. 같은 Scale·Seed·프로파일에서 C2는 C1의 값을, C3는 C2의 값을 보존해 줘.
   활성화된 키 공간의 다음 ID와 하위 단계 투영 규칙은 지시서를 따라 줘.
   FixedV1·WeightedV1을 구현하고 MainHand·Body의 두 슬롯을 유지해 줘.
   Manifest에는 실제 모델별 건수와 생성 분포를 기록해 줘.
3. 검증을 통과한 데이터셋과 논리 Manifest를 함께 반환해 줘. 입력 기반
   DatasetId와 내용 기반 CanonicalStateHash를 각각 구현하고, JSON 왕복과
   해시 회귀를 검증해 줘. Shape, Format 및 물리 건수·크기는 Phase 2에서 null이야.
4. ResearchDataPhase2Validation.RunPhase2를 추가해 Unity 배치로 실행해 줘.
   S100의 세 복잡도와 두 프로파일, S10K/C2 반복 재현성, S100K/C1 경계,
   부정 입력, 하위 데이터 보존, Manifest JSON 왕복, 해시 변경 및 정규화를 검증해 줘.
   기존 ResearchDataValidation.RunPhase1도 재실행해서 133건 기준과 대조해 줘.

기존 A안 코드, V1 모델·생성 경로, Assets/StreamingAssets 전체, 기존 .meta는
그대로 둬. 기존 생성 메뉴·벤치마크를 실행하지 말고, Phase 2 검증은 V1 데이터가
빠진 임시 프로젝트에서 실행해 줘. Shape Mapper, Format Builder, DB 파일 생성,
Workload, 벤치마크, 복구 및 A안 연동은 후속 Phase의 범위야. Phase 3은 시작하지 마.

끝나면 변경 파일, 생성기·해시 버전, 대표 데이터셋의 실제 건수와 해시,
Unity 실행 명령·종료 코드·통과/실패·미실행 항목, A안 및 V1 보존 확인, 명세와
달라진 결정을 보고해 줘. 권장 파일 목록과 완료 기준은 Phase 2 지시서를 참조해 줘.
```

[Phase 2 구현 지시서](RESEARCH_DATA_PHASE_2_HANDOFF.md)
