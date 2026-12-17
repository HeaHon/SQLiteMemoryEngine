# Claude Code 프롬프트 — Phase 3.3 Sparse Mapper

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine의 Phase 3.3(Sparse Mapper)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, CLAUDE.md와 Git 상태를 확인해. Docs/RESEARCH_DATA_DESIGN.md의 §6~§9, §16.3, §19 및 Docs/RESEARCH_DATA_PHASE_3_3_HANDOFF.md의 메모리 표현·타입·검증 기준을 따라 줘.

- 저장 엔진과 독립적인 CanonicalDataSet ↔ SparseDataSet 메모리 변환을 추가해. RelationalMapper를 사용해 Entity·Transform·WorldState를 포함한 기존 22개 기본 모델의 행을 보존하고, C3 EntityAttribute만 EntityId와 AttributeId로 묶어 타입 태그와 활성 값을 저장해. 원본 객체를 보관해 반환하는 방법은 사용하지 마.
- 필수 상태의 누락·null·잘못된 타입을 거부해. 가변 키의 부재는 행 없음으로 처리하고, 키가 있는데 활성 값이 null이면 거부해. Integer(0L), Real(0d), Boolean(false), Text(빈 문자열)를 그대로 복원해. 비활성 슬롯은 원본에서 먼저 검증하고 역변환 때 Canonical 규칙대로 0 또는 null로 채워. 일반 속성 키를 생성기 목록에 제한하지 않고, 예약 키 5의 그룹 참조는 기존 검증기로 확인해.
- Int64 경계, 유한 Double과 정확한 Single, Boolean, 문자열, little-endian 8바이트 RandomState를 보존해. 비연속 ID, 중복 키, 고아 참조, C1/C2 가변 속성과 타입 불일치를 검증해. JSON이나 BSON을 경유하는 숫자 변환은 도입하지 마.
- 새 ResearchDataPhase33Validation.RunPhase33에서 C1~C3 수동 fixture와 경계 fixture, 동일 키의 부재·0L·0d·false·빈 문자열, 잘못된 null·타입·키를 검증해. Seed 42 S100 여섯 요청을 메모리에서만 왕복하고 실제 복원 Canonical의 해시·모델별 건수를 원본과 Phase 3.2 기준에 대조해. 신규 배치에는 DB 파일 발행이나 재개방을 추가하지 마. 기존 Phase 3.2·3.1·3·2·1 회귀 배치는 격리 프로젝트와 기존 임시 출력 루트에서 실행해.

기존 A안, V1 메뉴·소스·데이터, 기존 V2 저장 계약과 StreamingAssets의 발행 파일을 보존해. 기존 사용자 변경과 staging 상태를 유지해. Phase 3.4 SQLite Sparse Builder, Phase 3.5 LiteDB Sparse Builder, V2 Builder·메뉴의 Sparse 등록, 144개 전수 발행, 연구 기능과 병합은 진행하지 마. 작업 후 변경 파일, 해시·건수·실패 검증 및 배치 결과, 기존 파일 보존 여부를 보고하고 중단해.
```
