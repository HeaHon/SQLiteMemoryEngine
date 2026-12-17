# Claude Code 프롬프트 — Phase 3.1 SQLite Document

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine의 Phase 3.1(SQLite × Document)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, CLAUDE.md와 Git 상태를 확인해. Docs/RESEARCH_DATA_DESIGN.md의 §9.2·§9.4, §16, §17, §19를 기준으로 삼고, Docs/RESEARCH_DATA_PHASE_3_1_HANDOFF.md의 물리 스키마·타입·완료 기준을 따라 줘.

- 기존 Canonical 생성기, DocumentMapper, IV2FormatBuilder, V2DatasetBuilder.Build와 VerifyPublished를 재사용해. SQLite Document v1 Builder와 전용 JSON 변환을 추가하고, 기존 V2 Editor의 지원 조합에 SQLite Document만 등록해.
- Entity는 v2_entities에 entity_id PK와 JSON TEXT payload로 저장해. Master 12종은 모델별 독립 테이블에 문서 한 행씩 저장하고 단일·복합 PK와 payload의 _id를 대조해. WorldState와 내부 헤더는 별도 단일 행으로 유지하고 RandomState는 정확히 8바이트 little-endian BLOB으로 보존해. 실제 물리 행과 복원한 모델별 논리 건수를 구별해.
- JSON 필드와 소유권은 기존 DocumentMapper와 일치시켜. Int32·Int64 범위, Single 좌표의 정확한 복원, 유한 Double, Boolean 토큰, 명시적 null·누락·빈 문자열·공백·유니코드를 구별해. 중복 키, 잘못된 타입, 고립 surrogate는 거부해. SQLite의 JSON 유효성·키 제약과 읽기 경로의 타입 검증을 적용해.
- 쓰기 연결을 닫고 staging DB와 최종 발행 DB를 각각 새 읽기 전용 연결로 열어. 실제 JSON·SQL 값을 Canonical로 복원하고 헤더·Manifest·건수·참조·해시를 원본과 대조해. Unity가 로드한 SQLite의 JSON 함수와 Native·sqlite-net 읽기 양쪽을 확인해.
- 격리 Unity 프로젝트와 시스템 임시 출력 루트에서 Seed 42 S100의 C1~C3 × FixedV1/WeightedV1 6개 신규 파일 묶음을 만들고, 같은 Canonical 입력의 기존 두 조합과 실제 재개방 해시를 대조해. 수동 경계 fixture, 제약·JSON·Manifest·해시 변조, 실패·취소·충돌, 기존 조합 회귀를 지시서대로 검증해. Phase 3.1·3·2·1 배치의 로그 경로, 종료 코드, 통과/실패 수, 미실행 범위를 보고해.

기존 A안, V1 메뉴·소스·데이터, 기존 두 V2 저장 스키마·버전과 StreamingAssets의 발행 파일을 보존해. 기존 사용자 변경을 덮어쓰지 마. Phase 3.2 이후 기능, 144개 전수 데이터 생성, 연구 기능 구현과 병합은 진행하지 마. 작업 후 실제 변경 파일, S100 검증 결과, 다음 단계 전에 확인할 사항을 정리하고 중단해.
```
