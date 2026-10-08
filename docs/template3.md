# template3: 리뷰 추출 → 저장

```text
쿠팡 상품 페이지의 분석 요청 버튼 또는 확장 아이콘 클릭
→ 현재 DOM에서 리뷰 JSON 추출
→ 확장 프로그램 service worker가 POST /dom 호출
→ Lambda 하나가 DynamoDB에 저장
→ 201 응답의 저장 ID와 저장 건수를 상품 페이지에 표시
```

현재 로드된 리뷰 최대 10개, 본문당 최대 2,000자를 수집한다.
빈 본문과 완전히 같은 본문은 제외한다. 다른 리뷰 페이지를 넘기거나 별점별로 수집하지 않는다.
이전 확인 기록의 `#sdpReview article` 안 `span[translate="no"]` 구조를 사용한다.
현재 쿠팡 실페이지에서 선택자가 계속 맞는지는 아직 확인하지 않았다. DOM이 바뀌면 `extension/collector.js`를 수정한다.
버튼 이름은 분석 요청이지만 현재 기능은 리뷰 저장이다. 규칙 평가, AI 분석, 결과 조회는 아직 포함하지 않는다.

## 1. CloudShell에서 배포

`template3.yaml`, `samconfig.template3.toml`, `backend`를 함께 선택해 **ZIP 내부 최상위에 놓이도록** 압축한다.
CloudShell의 **Actions → Upload file**로 업로드한다. 아래 예시는 파일명이 `template3-upload.zip`인 경우다.

```bash
unzip ~/template3-upload.zip -d ~/cloudh-dom
cd ~/cloudh-dom
sudo dnf install -y python3.12 python3.12-pip
sam validate --lint --region ap-northeast-2 --template-file template3.yaml
sam build --template-file template3.yaml --build-dir .aws-sam/template3
sam deploy --template-file .aws-sam/template3/template.yaml --guided --config-file "$PWD/samconfig.template3.toml"
```

- Stack Name: `cloudh-dom` / Region: `ap-northeast-2`.
- IAM role creation: `Y` / Disable rollback: `N`.
- 인증 없는 API 확인 질문: `Y`. 이 버전은 API key와 호출량 제한을 두지 않는다.
- Confirm changes: `Y` / Save arguments: `Y` / 마지막 Deploy 확인: `Y`.
- 배포 완료 후 Outputs의 **StoreUrl**을 확인한다. 현재 배포 주소는 확장 프로그램에 이미 설정되어 있다.

기존 `cloudh` 스택과 다른 이름으로 배포한다. template3는 API 하나, 저장 Lambda 하나, DB 하나를 만든다.
SAM이 API 경로와 실행 역할도 생성한다. 저장 역할에는 해당 테이블의 `PutItem` 권한만 준다.
Lambda의 boto3/botocore는 Python 런타임 제공 패키지를 사용한다.

## 2. Chrome 확장 프로그램 설치

1. Chrome 주소창에 `chrome://extensions`를 입력한다.
2. **개발자 모드 → 압축해제된 확장 프로그램을 로드합니다**에서 저장소의 `extension` 폴더를 선택한다.
3. 이미 설치했다면 해당 확장 프로그램의 **새로고침(다시 로드)**을 누른다.
4. 쿠팡 상품 페이지도 새로고침한다. 오른쪽 아래에 **분석 요청** 버튼이 나타난다.
5. **분석 요청** 또는 확장 프로그램 아이콘을 한 번 누른다. 주소 입력과 팝업은 없다.
6. 리뷰 링크가 있으면 자동으로 열고 리뷰 영역으로 이동한다. 늦게 로딩되는 리뷰는 최대 8초 기다린다.
7. 성공하면 상품 페이지에 저장 건수와 `recordId`가 표시된다. 처리 중 재클릭은 중복 저장하지 않는다.

`extension/config.js`에는 `https://qlt6om8zyl.execute-api.ap-northeast-2.amazonaws.com/dom`이 설정되어 있다.
다른 API로 재배포할 때는 이 값과 `extension/manifest.json`의 API 호스트를 함께 바꾼다.
페이지를 여는 것만으로 전송하지 않으며 버튼/아이콘을 눌렀을 때만 실행한다.
리뷰 DOM 구조가 달라 수집하지 못하면 상품 페이지에 오류를 표시한다.

페이지 HTML 전체 대신 리뷰 본문, 상품 ID, 사이트 이름을 보낸다. 작성자 이름이나 쿠키를 수집하지 않는다.
서버 호출은 service worker에서 수행하며 서울 리전 API Gateway 호스트를 manifest에 허용했다.

## 3. DynamoDB에서 확인

AWS 콘솔 → DynamoDB → Tables → Outputs의 TableName → Explore table items.
상품 페이지에 표시된 `recordId`로 찾으면 아래 속성을 확인할 수 있다.

| 속성 | 내용 |
| --- | --- |
| recordId | Lambda가 새로 만든 저장 ID |
| createdAt | 저장 시각의 Unix 시간(초) |
| input | 확장 프로그램에서 받은 JSON 전체. reviews에 본문 목록 저장 |

버튼을 다시 누르면 새 ID로 별도 저장된다. 자동 만료는 없고 스택 삭제 시에도 테이블은 남는다.
Lambda는 본문이 있는 reviews 배열을 확인하고 JSON 전체를 최대 300KiB까지 받는다.
이 버전은 데이터를 저장만 하므로 성공 응답은 분석 접수 202가 아니라 **저장 완료 201**이다.

```json
{"recordId":"저장된 UUID","reviewCount":2}
```

`examples/store-dom-request.json`으로 서버만 시험할 수도 있다.

```bash
curl -i '여기에 StoreUrl' -H 'Content-Type: application/json' --data-binary @examples/store-dom-request.json
```

## 검증 범위

SAM lint와 Python 3.12 빌드를 확인했다. Python/Node 테스트는 모의 DB·Chrome API로 실행한다.
브라우저 샘플 DOM → 실제 확장 프로그램 소스 → 로컬 HTTP → Lambda → 모의 DB 저장도 확인했다.
버튼/아이콘 실행, 지연 로딩, 처리 중 재클릭, 버튼 재주입, 오류 후 재실행을 샘플 브라우저로 확인했다.
사용자가 전달한 실제 API 주소는 OPTIONS 204와 잘못된 JSON 요청 400 응답을 확인했다.
실제 Chrome 확장 설치, 현재 쿠팡 DOM 수집, 실제 DynamoDB 저장은 위 순서로 확인해야 한다.

로컬 재검증에는 boto3가 설치된 Python과 Node.js가 필요하다.

```bash
python -m unittest discover -s tests -p 'test_store.py' -v
node --test tests/test_extension.cjs
```

공식 참고: [확장 프로그램의 서버 요청](https://developer.chrome.com/docs/extensions/develop/concepts/network-requests), [팝업 없는 아이콘 클릭 실행](https://developer.chrome.com/docs/extensions/reference/api/action), [클릭한 탭에 스크립트 실행](https://developer.chrome.com/docs/extensions/reference/api/scripting), [DynamoDB 항목 크기](https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/Constraints.html).
