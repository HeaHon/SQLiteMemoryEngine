@AGENTS.md

# Claude Code 개발 지침

## Headroom

- Claude Code 세션에서 모델에 전달되는 도구 출력, 파일 내용, 로그 등의 **입력 토큰을 줄이는 프록시**로만 사용한다.
- 프록시의 입력 압축만 사용한다. SDK·라이브러리, MCP 서버, 공유 메모리, `headroom learn`, 출력 토큰 압축은 사용 범위에서 제외한다. [Headroom 공식 저장소](https://github.com/headroomlabs-ai/headroom)
- 압축된 출력에서 SQL, 오류 메시지, 벤치마크 수치 등의 정확한 값이 필요하면 원본 파일이나 로그의 해당 구간을 직접 확인한다.

## Ponytail

- 기존 구현과 호출 흐름을 먼저 확인한다. 재사용할 수 있는 코드와 인터페이스를 활용해 요구사항을 충족하는 최소한의 변경을 적용한다. [Ponytail 공식 저장소](https://github.com/DietrichGebert/ponytail)
- 입력 검증, 오류 처리, 트랜잭션 정합성, 벤치마크의 공정성과 변경된 실행 경로의 검증을 지킨다.

@docs/VERSIONING.md
@docs/DEPLOYMENT.md
@docs/UNITY-CICD.md
