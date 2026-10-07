# Lambda 담당자에게 전달할 규칙

아래는 구현할 계약이다. 현재 `work1.py`, `work2.py`에는 이 기능이 구현되어 있지 않다.

## 파일과 역할

| 파일 | 구현할 기능 | YAML의 Handler |
| --- | --- | --- |
| `backend/lambda/api/work1.py` | POST 접수 + GET 조회 | `work1.lambda_handler` |
| `backend/lambda/worker/work2.py` | 저장된 리뷰 분석 + 결과 저장 | `work2.lambda_handler` |

두 파일 모두 `def lambda_handler(event, context):`가 진입점이다.
담당자가 `select.py` 등 다른 파일에 로직을 작성해도 된다. 고정된 진입점에서 그 함수를 호출하면 YAML을 바꿀 필요가 없다.
파일마다 별도 Lambda를 만드는 구조가 아니다. 각 `CodeUri` 폴더 전체가 해당 Lambda의 코드 묶음이다.
외부 라이브러리는 각 폴더의 `requirements.txt`에 버전을 지정한다.

## 환경변수

| 변수 | 전달되는 Lambda | 용도 |
| --- | --- | --- |
| `TABLE_NAME` | 둘 다 | DynamoDB 테이블 이름 |
| `JOB_TTL_SECONDS` | 둘 다 | 보관 시간, 86400초 |
| `WORKER_FUNCTION_NAME` | 접수/조회 | 비동기로 호출할 분석 Lambda 이름 |
| `POLL_AFTER_SECONDS` | 접수/조회 | 조회 간격, 30초 |
| `ANALYSIS_TIMEOUT_SECONDS` | 접수/조회 | 작업 대기 한도, 540초 |
| `BEDROCK_MODEL_ID` | 분석 | Bedrock Converse에 전달할 global 추론 프로필 ID |

`AWS_REGION`은 Lambda가 제공한다. 테이블 이름이나 AWS 접근 키를 코드에 직접 적지 않는다.
`boto3`는 Lambda의 IAM 역할로 AWS 서비스에 접근한다.

## POST /api/v1/reviews/analyze

헤더: `Content-Type: application/json`, `x-api-key: 배포 후 발급된 값`.
입력 예시는 `../examples/analyze-request.json`이다. 원본 HTML 전체가 아니라 DOM에서 추출한 리뷰 JSON을 보낸다.

접수 담당자가 구현할 순서:

1. API Gateway의 `event["body"]`를 JSON으로 읽고 입력을 검증한다. `isBase64Encoded`가 true이면 먼저 디코딩한다.
2. 추측하기 어려운 UUID `analysisId`를 만들고 입력과 `PENDING` 상태를 DB에 저장한다.
3. `WORKER_FUNCTION_NAME`을 `InvocationType="Event"`로 호출한다. 전달 값은 `{"analysisId": "생성한 ID"}`만 보낸다.
4. DB 저장과 비동기 호출 접수가 성공했을 때만 HTTP 202로 다음 body를 반환한다.

```json
{"analysisId":"생성한 ID","status":"PENDING","pollAfterSeconds":30}
```

저장 실패 시 5xx를 반환하고 worker를 호출하지 않는다. 호출 실패 시 DB 상태를 `FAILED`로 바꾸고 5xx를 반환한다.
API Gateway의 POST 호출과 worker 호출은 서로 다른 호출이다. worker가 끝날 때까지 POST를 기다리게 하지 않는다.

## 분석 Lambda

1. `event["analysisId"]`로 DB에서 입력을 읽는다. 직전 저장을 바로 읽으므로 `ConsistentRead=True`를 사용한다.
2. 조건부 갱신으로 `PENDING → RUNNING`을 처리한다. 이미 시작되었거나 만료된 작업은 다시 분석하지 않는다.
3. 담당자가 구현한 분석을 수행한다. 보고서의 Bedrock 분석을 사용한다면 `BEDROCK_MODEL_ID`로 Converse를 호출한다.
4. 결과와 `DONE` 상태를 저장한다. 일부 분석만 성공했으면 `PARTIAL`, 처리 실패면 `FAILED`와 오류를 저장한다.

worker의 반환 값은 확장 프로그램에 직접 전달되지 않는다. **결과를 DB에 저장해야 GET으로 받을 수 있다.**
worker의 함수 오류 자동 재시도는 0회, 실행 제한은 180초, 비동기 이벤트 최대 대기는 540초다.
Bedrock 실패 후 한 번 더 시도할지, 어떤 부분 결과를 돌려줄지는 분석 코드에서 구현한다.
Lambda가 강제 종료되면 실패 저장 코드도 실행되지 않을 수 있으므로 GET에서 대기 한도를 확인한다.

## GET /api/v1/reviews/analyze/{analysisId}

API key는 필요 없다. `event["pathParameters"]["analysisId"]`로 DB를 조회한다.

| 상황 | HTTP | body |
| --- | --- | --- |
| PENDING 또는 RUNNING | 200 | `analysisId`, `status`, `pollAfterSeconds` |
| DONE 또는 PARTIAL | 200 | `analysisId`, `status`, `result` |
| FAILED | 200 | `analysisId`, `status`, `error` |
| 없는 ID | 404 | `error.code = NOT_FOUND` |
| expiresAt이 지남 | 410 | `error.code = EXPIRED` |
| 시작 후 540초가 지나도 완료되지 않음 | 200 | `status = FAILED`, `error.code = TIMEOUT` |

TIMEOUT은 DB 상태도 조건부 갱신한다. worker는 이미 종료 상태인 작업을 늦게 덮어쓰지 않도록 조건을 확인한다.
모든 Lambda HTTP 응답에 `Content-Type`과 `Access-Control-Allow-Origin: *` 헤더를 넣는다. OPTIONS 응답은 SAM이 구성한다.

## DynamoDB 변수명

테이블 이름은 기본 배포 시 `cloudh-analyses`, 기본키는 문자열 `analysisId`다.

| 속성 | DynamoDB 타입 | 저장할 내용 |
| --- | --- | --- |
| `analysisId` | S | 작업 ID, 기본키 |
| `status` | S | PENDING / RUNNING / DONE / PARTIAL / FAILED |
| `input` | M | 확장 프로그램에서 받은 추출 값 |
| `result` | M | 분석 결과. 구체적인 내부 항목은 분석/확장 담당자가 합의 |
| `error` | M | 오류의 code, message |
| `createdAt` | N | 접수 Unix 시간, 초 |
| `updatedAt` | N | 마지막 갱신 Unix 시간, 초 |
| `expiresAt` | N | createdAt + 86400, TTL에 사용할 Unix 시간, 초 |

**DynamoDB는 일반 SQL 테이블처럼 모든 컬럼을 미리 만들지 않는다.** YAML은 기본키와 TTL 설정을 만들고, 나머지 항목은 담당자가 데이터를 저장할 때 추가한다.
현재 보고서의 상태/결과 보관에 사용자 요청의 `input` 보관을 추가했다. 분석 완료 시 `input`을 제거하고 결과/상태만 남겨도 된다.
TTL은 물리 삭제가 즉시 이루어지지 않으므로 조회 코드에서 `expiresAt`을 직접 확인한다.

## 입력 크기와 요청 제한

검증은 Lambda 담당자가 구현한다. 인프라 생성만으로 아래 조건이 자동 적용되지는 않는다.

- 보고서 기준: 리뷰 최대 500개, 별점당 100개, 본문당 2000자, 전체 본문 100000자.
- DB 항목은 최대 400KiB다. 한국어는 글자 수와 UTF-8 바이트 수가 다르다. 이 구성에서는 요청 전체 UTF-8 크기 300KiB, 결과 32KiB를 상한으로 정하고, 속성 이름까지 포함한 실제 DB 항목 크기도 확인한다. 초과 요청은 413으로 거절한다.
- 사용자 이름, 쿠키, 원본 HTML은 입력 예시에 포함하지 않는다. 필요한 리뷰 값만 받는다.
- API Gateway 사용량 계획은 API key당 하루 10회로 설정되어 있다. 이는 공유 키 전체에 대한 best-effort 제한이다. 사용자별 정확한 10회 제한이 필요하면 별도 사용자 식별과 카운터를 구현해야 한다.

## 확장 프로그램 담당자

service worker에서 배포 후 받은 `AnalyzeUrl`로 POST한다. Manifest의 `host_permissions`에 해당 `https://...execute-api.ap-northeast-2.amazonaws.com/*` 호스트를 허용한다.
202 응답의 ID를 보관하고 같은 URL 뒤에 `/{analysisId}`를 붙여 30초마다 GET한다.
DONE/PARTIAL이면 결과를 페이지에 표시하고, FAILED/404/410이면 오류를 표시하고 조회를 중단한다. 9분을 넘기면 조회를 종료한다.
API key는 확장 프로그램의 사용자 인증 수단이 아니라 호출량 관리 값이다.

AWS 규칙 참고: [DynamoDB 크기 제한](https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/Constraints.html), [TTL 동작](https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/TTL.html), [API Gateway 사용량 계획](https://docs.aws.amazon.com/apigateway/latest/developerguide/api-gateway-api-usage-plans.html).
