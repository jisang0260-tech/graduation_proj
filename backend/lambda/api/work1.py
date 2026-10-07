"""접수/조회 담당자가 구현할 고정 진입점. 현재 실제 DB 작업은 하지 않는다."""

import json


def lambda_handler(event, context):
    # POST: 입력 검증 → PENDING 저장 → worker 비동기 호출 → 202 반환.
    # GET: analysisId로 조회 → 만료 확인 → 상태/결과 반환.
    # 구체적인 요청/응답과 환경변수는 docs/handoff.md에 정의한다.
    return {
        "statusCode": 501,
        "headers": {
            "Content-Type": "application/json; charset=utf-8",
            "Access-Control-Allow-Origin": "*",
        },
        "body": json.dumps(
            {"error": {"code": "NOT_IMPLEMENTED", "message": "접수/조회 코드를 담당자가 구현해야 합니다."}},
            ensure_ascii=False,
        ),
    }
