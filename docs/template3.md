# template3: REST API · Lambda 5개 · GitHub Actions

현재 배포 대상은 서울 리전의 `cloudh-dom` 스택이다. `template3.yaml`만 이 워크플로의 배포 대상이다.
`template.yaml`, `template2.yaml`, `backend/lambda`는 이전 버전이며 이번 배포에서 사용하지 않는다.

## 생성 구조

| 폴더 / 파일 | AWS 함수 | API 연결 |
| --- | --- | --- |
| `back/lambda/store/lambda.py` | `cloudh-dom-submit` | POST `/api/v1/reviews/analyze` |
| `back/lambda/fetch/lambda.py` | `cloudh-dom-fetch` | GET `/api/v1/reviews/analyze/{analysisId}` |
| `back/lambda/preprocess/lambda.py` | `cloudh-dom-preprocess` | 없음 |
| `back/lambda/analyze/lambda.py` | `cloudh-dom-analyze` | 없음 |
| `back/lambda/combine/lambda.py` | `cloudh-dom-combine` | 없음 |

모든 파일의 진입점은 `def lambda_handler(event, context)`이고 Handler는 `lambda.lambda_handler`다.
SAM은 CodeUri 폴더마다 별도 패키지를 만든다. 파일명이 같아도 함수 간에 충돌하지 않는다.
현재 다섯 함수는 HTTP 501 `NOT_IMPLEMENTED`를 반환하는 빈 진입점이다.
리뷰 저장·조회·전처리·Bedrock 분석·함수 간 비동기 호출은 담당자가 구현한다.
폴더 이름은 역할을 구분하기 위한 준비이며 PDF의 분석 Lambda 내부 모듈을 자동으로 연결한 것이 아니다.

다섯 함수 모두 하나의 `LambdaExecutionRole`을 공유하고 다음 AWS 관리형 정책을 가진다.

- `AWSLambdaBasicExecutionRole`: CloudWatch 실행 로그.
- `AmazonDynamoDBFullAccess`: 특정 테이블에 한정하지 않는 DynamoDB 전체 접근.
- `AmazonBedrockFullAccess`: 모델 미정 상태의 Bedrock 전체 접근.

모델 ID를 YAML에 임시로 넣을 필요 없다. 호출 코드에서 모델·리전을 정해야 실제 분석이 실행된다.
`TABLE_NAME` 환경변수는 기존 `cloudh-dom-reviews`를 가리킨다.
기존 `DomTable`의 이름·recordId 파티션 키·Retain 설정을 유지한다. 기존 저장 항목을 지우거나 테이블을 교체하지 않는다.
TTL이나 실제 결과 스키마는 이번 구성 변경에서 추가하지 않았다.

## REST API 주소

API 유형 변경은 기존 HTTP API의 단순 경로 추가와 다르다. 새 REST API가 만들어지고 기존 HTTP API는 스택 업데이트로 제거된다.
기존 `https://qlt6om8zyl.execute-api.ap-northeast-2.amazonaws.com/dom`은 더 이상 사용하지 않는다.
배포한 새 주소는 CloudFormation Outputs와 Actions 실행 Summary에서 확인한다.

```text
POST https://새API아이디.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze
GET  https://새API아이디.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze/{analysisId}
```

`api`는 스테이지 이름, `/v1/reviews/analyze`는 REST 리소스 경로다. 환경을 dev/prod로 나누지 않는다.
GET의 `{analysisId}`는 요청마다 실제 ID로 바꿔 호출한다. 접수 응답의 ID 발급은 아직 구현되지 않았다.
확장 service worker가 host_permissions로 호출하므로 CORS와 OPTIONS는 설정하지 않았다.
API 인증·사용량 제한은 이번 변경에 포함하지 않는다.

## AWS 최초 설정: CloudShell에서 한 번

`scripts/bootstrap-github-aws.sh`를 CloudShell의 Actions → Upload file로 올린 뒤 실행한다.

```bash
bash ~/bootstrap-github-aws.sh
```

GitHub OIDC 공급자를 재사용하거나 생성하고, `cloudh-dom-github-deploy` 역할과 비공개 배포용 S3 버킷을 준비한다.
이 역할의 신뢰 정책은 `jisang0260-tech/123`의 main 브랜치만 허용한다.
GitHub의 기존 subject와 저장소·소유자 ID가 포함된 subject 형식을 모두 지원한다.
Lambda 실행 역할의 FullAccess 정책과 GitHub 배포 역할은 별개다.
GitHub 역할은 해당 스택·함수·테이블·배포 버킷·실행 역할을 배포하는 데 사용한다.
API Gateway 생성·교체 권한은 API ID가 생성 후 정해지므로 서울 리전의 API 리소스 범위에 둔다.
AWS 장기 access key는 GitHub에 저장하지 않는다.

스크립트 마지막 출력 두 줄을 GitHub Settings → Secrets and variables → Actions → Variables에 등록한다.
이번 계정의 등록 값은 다음과 같다. 계정을 바꾸면 새 계정에서 스크립트를 실행하고 두 값을 교체한다.

```text
AWS_ROLE_ARN=arn:aws:iam::609898225725:role/cloudh-dom-github-deploy
AWS_ARTIFACTS_BUCKET=609898225725-cloudh-dom-sam-ap-northeast-2
```

## 이번 전환에서 삭제된 기존 Lambda 처리

`cloudh-dom-store`가 실제로는 없는데 CloudFormation에 남아 있으면 업데이트와 롤백이 모두 실패할 수 있다.
이번 전환에서는 삭제된 함수를 복원하지 않고 새 논리 ID `SubmitFunction`, 새 이름 `cloudh-dom-submit`으로 생성한다.
CloudShell에서 아래 명령으로 삭제된 기존 함수의 롤백만 건너뛰는 처리를 완료했다. 재실행할 필요 없다.

```bash
aws cloudformation continue-update-rollback --stack-name cloudh-dom --resources-to-skip StoreFunction --region ap-northeast-2
aws cloudformation wait stack-rollback-complete --stack-name cloudh-dom --region ap-northeast-2
```

`UPDATE_ROLLBACK_COMPLETE` 이후 Actions를 실행하면 새 함수 5개를 생성하고 이전 함수의 스택 기록을 제거한다.
테이블은 그대로 유지한다. 이 건너뛰기 명령은 이번에 확인된 삭제 상태에만 사용한다.
GitHub 배포 역할에는 롤백 재개 권한이 없으므로 이 일회성 복구는 CloudShell에서 수행한다.
[AWS의 롤백 재개 안내](https://docs.aws.amazon.com/AWSCloudFormation/latest/UserGuide/using-cfn-updating-stacks-continueupdaterollback.html)를 따른다.

## 이후 자동 배포

1. 담당자가 `back/lambda/해당폴더/lambda.py`를 수정한다.
2. main에 commit/push한다. PR을 쓰면 main에 merge된 후 배포한다.
3. GitHub Actions의 `Deploy TrustLens`가 테스트, SAM lint, Python 3.12 빌드를 수행한다.
4. 검증이 통과하면 OIDC 임시 권한으로 같은 `cloudh-dom` 스택을 업데이트한다.
5. 실제 함수 다섯 개의 설정·FullAccess 정책, API의 POST/GET 연결, 기존 DB 키를 검사한다.
6. POST에는 빈 JSON만, GET에는 임의의 미존재 ID만 보내 API 연결을 확인한다. 실제 리뷰 저장이나 AI 호출은 시험하지 않는다.

PR은 검증만 하고 AWS 배포 역할을 받지 않는다. 문서만 변경한 push는 배포를 실행하지 않는다.
수동 시험은 Actions → Deploy TrustLens → Run workflow에서 main을 선택한다.
진행 중인 스택 업데이트는 새 push로 취소하지 않고 순서대로 처리한다.
현재 코드는 추가 라이브러리가 없어 Docker 없이 빌드한다. 담당자가 패키지를 추가하면 각 코드 폴더에 requirements.txt를 둔다.

같은 스택과 리소스 논리 ID를 유지하므로 일반적인 코드 수정은 기존 Lambda 코드를 갱신한다.
함수를 YAML에 추가하면 새 함수가 생긴다. 리소스를 제거하거나 교체가 필요한 속성을 바꾸면 해당 자원이 제거·교체될 수 있다.
AWS 콘솔에서 직접 코드를 수정해도 이 워크플로는 시작되지 않는다. 다음 코드 배포 시 저장소의 코드로 갱신될 수 있으므로 코드 수정은 저장소에서 한다.

## 배포 결과와 확장 프로그램

2026-10-08 서울 리전에서 실제 배포와 코드 변경 후 자동 재배포를 확인했다.

- [REST API·Lambda 5개 생성 및 검증 성공](https://github.com/jisang0260-tech/123/actions/runs/37724435430).
- [접수 Lambda 코드 수정 push 후 자동 재배포 성공](https://github.com/jisang0260-tech/123/actions/runs/37724763082).
- 재배포 변경 집합에는 `SubmitFunction`과 `DomRestApi`가 교체 없이 표시됐다. 실제 리소스 업데이트 이벤트는 `SubmitFunction`에 발생했다.
- 변경된 POST 응답 문구를 실제 호출로 확인했다. API ID·주소, 함수 이름 5개, 테이블 이름은 이전 배포와 동일했다.
- GET/POST 연결, 함수 5개의 실행 설정, FullAccess 정책 3개, 기존 DB 키 검증이 통과했다. 저장·분석 기능은 아직 구현하지 않았다.

```text
POST https://li3n34nce1.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze
GET  https://li3n34nce1.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze/{analysisId}
```

Actions 실행 화면의 Artifacts → `trustlens-deployment`를 받으면 다음 파일이 있다.

- `stack-outputs.json`: 실제 API 주소·함수 이름·테이블 이름.
- `trustlens-extension.zip`: 새 StoreUrl과 API host_permissions가 자동 반영된 확장 프로그램.

ZIP을 풀어 Chrome 확장을 다시 로드하고 상품 페이지도 새로고침한다.
저장소의 `extension/config.js`는 이전 주소를 가진 원본이다. 새 API에는 배포 산출물 ZIP을 사용한다.
현재 새 POST Lambda는 빈 진입점이므로 확장은 `NOT_IMPLEMENTED` 오류를 표시한다. 담당자가 기존 응답 계약에 맞는 저장 로직을 구현해야 저장 건수·ID 표시가 동작한다.
현재 확장의 저장 응답 계약은 `{recordId, reviewCount}`다. PDF의 비동기 `{analysisId, status}`로 바꾸면 확장도 접수 응답 처리와 GET 폴링을 구현해야 한다.

## 로컬 검증과 수동 배포

```bash
python -m pip install -r requirements-ci.txt
python -m unittest discover -s tests -p 'test_*.py' -v
node --test tests/test_extension.cjs
sam validate --lint --region ap-northeast-2 --template-file template3.yaml
sam build --template-file template3.yaml --build-dir .aws-sam/template3
sam deploy --template-file .aws-sam/template3/template.yaml \
  --config-file "$PWD/samconfig.template3.toml" \
  --s3-bucket 609898225725-cloudh-dom-sam-ap-northeast-2 --s3-prefix cloudh-dom \
  --no-confirm-changeset --no-fail-on-empty-changeset
```

Python 테스트 중 `test_store.py`는 보관된 이전 저장 코드의 경계 테스트다. 현재 빈 Lambda가 저장을 구현했다는 뜻은 아니다.
배포 후 검증은 `scripts/smoke_deploy.py`가 담당한다. HTTP 501은 현재 진입점 연결 성공을 뜻하며 분석 성공을 뜻하지 않는다.

공식 참고: [SAM GitHub Actions](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/deploying-using-github.html), [GitHub OIDC](https://docs.github.com/en/actions/how-tos/secure-your-work/security-harden-deployments/oidc-in-aws), [REST API SAM 설정](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/sam-resource-api.html).
