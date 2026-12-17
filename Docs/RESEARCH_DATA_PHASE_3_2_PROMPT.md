# Claude Code 프롬프트 — Phase 3.2 LiteDB Relational

아래 블록을 Claude Code에 붙여 넣는다.

```text
SQLiteMemoryEngine의 Phase 3.2(LiteDB × Relational)만 구현하고 검증해 줘.

먼저 AGENTS.md, README.md, CLAUDE.md와 Git 상태를 확인해. Docs/RESEARCH_DATA_DESIGN.md의 §7.13, §9.1·§9.4, §16, §17, §19를 기준으로 삼고 Docs/RESEARCH_DATA_PHASE_3_2_HANDOFF.md의 컬렉션·키·타입·완료 기준을 따라 줘.

- RelationalMapper의 테이블·컬럼·ToRows/FromRows를 재사용해. Master 12종과 Runtime 11종을 모델별 BSON 컬렉션으로 만들고 헤더를 독립 컬렉션에 둬. 레코드 한 건을 평면 BSON 문서 한 건으로 유지해. 새 IV2FormatBuilder를 V2DatasetBuilder와 기존 V2 Editor 선택 목록에 연결해.
- 단일 키는 BSON Int32 _id, 복합 키는 기존 CompositeId 규칙으로 만든 BSON String _id로 저장해. PK 구성 필드는 명시적으로 보존하고 재개방에서 _id를 다시 계산해 대조해. 장비 instance_id의 유니크 인덱스를 확인하고, BSON 타입이나 키를 암시적으로 바꾸는 경로를 피해서 검증해.
- CanonicalStateValidator로 모델 간 참조를 검증해. 특히 장착자와 인벤토리 소유자의 일치, 장착 인스턴스 유일성, 비연속 ID, 관계 양쪽과 WorldState 카운터를 확인해. 기존 Canonical 검증과 V2 발행 흐름을 재사용해.
- LiteDB Direct 연결에서 트랜잭션·체크포인트·종료 후 staging 및 최종 파일을 새 읽기 전용 연결로 열어. 실제 BSON으로 Canonical을 복원하고 Manifest·키·건수·DB 크기·원본 상태 해시를 대조해. JSON 변환이나 원본 객체 반환으로 복원 검증을 대체하지 마.
- 격리 Unity 프로젝트와 별도 임시 출력 루트에서 Seed 42의 S100 C1~C3 × FixedV1/WeightedV1 여섯 새 파일 묶음을 생성해. 같은 Canonical을 사용한 기존 세 조합과 재개방 해시·논리 건수를 비교하고 SQLite Relational과 물리 건수를 대조해. 수동 fixture, 키·타입·인덱스·참조·해시 변조와 실패·취소·충돌을 지시서대로 검증해. Phase 3.2·3.1·3·2·1 배치의 로그, 통과/실패 수, 종료 코드를 보고해.

기존 A안, V1 메뉴·소스·데이터, 기존 세 V2 저장 스키마·버전과 StreamingAssets의 발행 파일을 보존해. 기존 사용자 변경과 staging 상태를 유지해. Phase 3.3 이후 기능, 144개 전수 생성, 연구 기능 구현과 병합은 진행하지 마. 변경 파일과 검증 결과, 보존 확인, 미실행 범위를 보고하고 중단해.
```
