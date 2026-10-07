"""분석 담당자가 구현할 고정 진입점. 현재 실제 분석은 하지 않는다."""


def lambda_handler(event, context):
    # event = {"analysisId": "..."}
    # DB 입력 읽기 → RUNNING → 분석 → DONE/PARTIAL/FAILED와 결과 저장.
    # 실제 구현을 별도 파일에 작성하고 여기에서 호출해도 된다.
    raise NotImplementedError("분석 코드를 담당자가 구현해야 합니다.")
