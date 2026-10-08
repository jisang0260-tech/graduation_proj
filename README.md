# 123

TrustLens AWS SAM 인프라. `Documents/cloudh`의 템플릿과 Lambda 진입점을 가져왔다.

## 현재 배포: REST API · Lambda 5개 · GitHub Actions

`template3.yaml`을 서울 리전 `cloudh-dom` 스택에 배포한다.
코드는 `back/lambda/{store,fetch,preprocess,analyze,combine}/lambda.py`로 구분한다.
POST는 store, GET은 fetch에 연결하고 나머지 세 함수는 API에 연결하지 않는다.
다섯 함수 모두 DynamoDB·Bedrock FullAccess 실행 역할을 공유한다.
현재 함수 본문은 501 미구현 응답만 반환한다. 저장·조회·분석 로직은 담당자가 작성한다.

main에 코드나 템플릿을 push하면 `.github/workflows/deploy.yml`이 검증 후 기존 스택을 자동 업데이트한다.
AWS 최초 설정, 새 API 주소, 확장 ZIP 다운로드는 [template3 사용법](docs/template3.md)을 따른다.
기존 HTTP API는 REST API로 교체되므로 이전 `/dom` 주소 대신 배포 Outputs의 새 주소를 사용한다.

아래 콘솔 배포 안내는 이전 `template.yaml`/`cloudh` 구성에 대한 기록이며 현재 CI/CD 대상과 다르다.

## 명령어 없이 AWS 콘솔에서 첫 배포

SAM은 템플릿 형식과 CLI 도구를 함께 제공한다. SAM 템플릿은 CloudFormation 콘솔에서도 배포할 수 있다.
이 프로젝트는 Lambda 코드가 별도 폴더에 있으므로 콘솔용 템플릿과 코드 ZIP을 준비했다.

| 파일 | 용도 |
| --- | --- |
| `template.yaml` | 원본 SAM 템플릿. 코드 폴더를 가리키며 SAM CLI/CloudShell 배포에 사용 |
| `template.console.yaml` | CloudFormation 콘솔용 SAM 템플릿. 코드 위치를 S3 ZIP으로 지정 |
| `tmp/console-deploy/lambda-api-2641c4ef5b12.zip` | 접수/조회 Lambda 배포 코드 |
| `tmp/console-deploy/lambda-worker-27a9c124823b.zip` | 분석 Lambda 배포 코드 |

콘솔용 템플릿도 `AWS::Serverless-2016-10-31`을 사용한다. 원본과 같은 자원을 만든다.
차이는 `LambdaArtifactsBucket` 입력 항목과 두 Lambda의 `CodeUri`뿐이다.
ZIP 파일은 임시 산출물이므로 `.gitignore`의 `/tmp/` 규칙으로 Git에서 제외한다.

### 1. S3에 코드 ZIP 업로드

1. AWS 콘솔에 로그인하고 서울 리전(`ap-northeast-2`)을 선택한다.
2. S3에서 일반 용도 버킷을 만든다. 리전은 서울, 이름은 중복되지 않는 이름으로 지정한다.
3. 퍼블릭 액세스 차단은 기본값을 유지한다. 공개 버킷으로 만들 필요가 없다.
4. 위 ZIP 파일 두 개를 **이름 그대로 버킷 최상위**에 업로드한다. ZIP을 풀거나 하위 폴더를 만들지 않는다.
5. 만든 버킷 이름을 메모한다. 이 버킷은 Lambda 배포 코드 보관용이다.

### 2. CloudFormation에서 SAM 템플릿 배포

1. 서울 리전의 CloudFormation을 연다.
2. **스택 생성 → 새 리소스 사용(표준)**을 선택한다.
3. **기존 템플릿 선택 → 템플릿 파일 업로드**에서 `template.console.yaml`을 선택한다.
4. 스택 이름은 `cloudh`로 입력한다.
5. `LambdaArtifactsBucket`에는 ZIP을 올린 버킷 이름만 입력한다. `s3://`나 URL을 넣지 않는다.
6. `BedrockModelId`는 현재 기본값을 유지한다.
7. 나머지 옵션은 기본값으로 진행하고, IAM 리소스 생성 확인에 동의한다. SAM 변환 관련 확인 항목도 표시되면 동의한다.
8. 내용을 검토하고 스택 생성을 실행한다.
9. Events에서 진행 상황을 보고 스택 상태가 `CREATE_COMPLETE`가 되는지 확인한다.

콘솔은 `samconfig.toml`을 읽지 않는다. 스택 이름과 리전은 위에서 직접 지정해야 한다.
배포 계정에는 S3 코드 읽기, CloudFormation과 해당 AWS 자원 생성 권한이 필요하다.

### 3. 배포 후 확인

- CloudFormation의 Outputs에서 `AnalyzeUrl`, `ApiKeyId`, Lambda 이름, 테이블 이름을 확인한다.
- POST용 실제 API key 값은 API Gateway 콘솔의 API Keys에서 `ApiKeyId`에 해당하는 키를 찾아 확인한다.
- 두 Lambda의 환경변수와 DB 접근 권한이 생성되었는지 확인한다.
- 현재 접수/조회 코드는 HTTP 501 `NOT_IMPLEMENTED`를 반환한다. worker는 미구현 오류를 발생시킨다.
- DB 저장/조회, 분석, 확장 프로그램 화면 표시는 담당자가 코드를 구현한 뒤 확인한다.

### 코드가 바뀌었을 때

새 코드의 ZIP을 **새 이름**으로 업로드하고 콘솔용 템플릿의 해당 `CodeUri.Key`도 수정한 뒤 스택을 업데이트한다.
동일한 S3 파일 이름의 내용만 덮어쓰면 CloudFormation이 코드 변경을 감지하지 못할 수 있다.
ZIP 안에는 `work1.py` 또는 `work2.py`가 바로 있어야 하며, `backend/lambda/...` 폴더를 통째로 감싸 넣지 않는다.
현재 ZIP은 외부 라이브러리가 없는 진입점용이다. 실제 코드가 외부 라이브러리를 사용하면 담당자가 필요한 패키지까지 포함한 배포 ZIP을 만들어야 한다. `requirements.txt`만 넣는다고 Lambda가 설치해 주지는 않는다.

## AWS 안에서 명령어를 쓰고 싶다면

AWS 콘솔의 **CloudShell**에서도 원본 `template.yaml`을 SAM CLI로 배포할 수 있다.
CloudShell에는 AWS CLI와 SAM CLI가 준비되어 있고, 콘솔 로그인 계정의 권한을 사용한다.
원본 템플릿과 backend 폴더를 업로드하고 Python 3.12 실행 환경을 확인한 뒤 검사·빌드·배포한다.
CloudShell도 터미널이므로 명령어를 사용한다. 위 CloudFormation 방식은 로컬 PowerShell과 CloudShell 명령어 없이 진행할 수 있다.

공식 참고: [CloudFormation 콘솔의 스택 생성](https://docs.aws.amazon.com/AWSCloudFormation/latest/UserGuide/cfn-console-create-stack.html), [SAM 변환](https://docs.aws.amazon.com/AWSCloudFormation/latest/TemplateReference/transform-aws-serverless.html), [SAM 코드 위치](https://docs.aws.amazon.com/serverless-application-model/latest/developerguide/sam-resource-function.html#sam-function-codeuri), [CloudShell 기본 도구](https://docs.aws.amazon.com/cloudshell/latest/userguide/vm-specs.html).
