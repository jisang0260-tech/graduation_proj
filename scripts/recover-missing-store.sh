#!/usr/bin/env bash
# 기존 Lambda가 스택 밖에서 사라져 UPDATE_ROLLBACK_FAILED가 된 경우에만 사용한다.
# 스택의 배포 패키지로 같은 Lambda를 복원한 뒤 롤백을 마친다. 테이블은 수정하지 않는다.
set -euo pipefail
export AWS_PAGER=""
REGION="ap-northeast-2"
STACK="cloudh-dom"
TASK_DIR="$(mktemp -d)"
trap 'rm -rf -- "$TASK_DIR"' EXIT

ACCOUNT_ID="$(aws sts get-caller-identity --query Account --output text)"
test "$ACCOUNT_ID" = "609898225725" || { echo '다른 AWS 계정입니다. 중단합니다.' >&2; exit 1; }
STATUS="$(aws cloudformation describe-stacks --stack-name "$STACK" --region "$REGION" --query 'Stacks[0].StackStatus' --output text)"
if [ "$STATUS" = UPDATE_ROLLBACK_COMPLETE ]; then
  echo '롤백이 이미 완료됐습니다. GitHub Actions를 재실행하세요.'
  exit 0
fi
test "$STATUS" = UPDATE_ROLLBACK_FAILED || { echo "복구 대상 상태가 아닙니다: $STATUS" >&2; exit 1; }

if aws lambda get-function --function-name cloudh-dom-store --region "$REGION" > /dev/null 2> "$TASK_DIR/function.err"; then
  echo '기존 Lambda가 있습니다. 롤백을 다시 진행합니다.'
elif grep -q ResourceNotFoundException "$TASK_DIR/function.err"; then
  aws cloudformation describe-stack-resources --stack-name "$STACK" --region "$REGION" > "$TASK_DIR/resources.json"
  aws cloudformation get-template --stack-name "$STACK" --template-stage Processed --region "$REGION" > "$TASK_DIR/template.json"
  python3 - "$TASK_DIR" "$ACCOUNT_ID" <<'PY'
import json, pathlib, sys

root = pathlib.Path(sys.argv[1])
account = sys.argv[2]
resources = {r['LogicalResourceId']: r['PhysicalResourceId']
             for r in json.loads((root / 'resources.json').read_text())['StackResources']
             if r.get('PhysicalResourceId')}
template = json.loads((root / 'template.json').read_text())['TemplateBody']
if isinstance(template, str):
    template = json.loads(template)
properties = template['Resources']['StoreFunction']['Properties']
assert resources['StoreFunction'] == 'cloudh-dom-store', '예상과 다른 Lambda 이름'
role = resources['StoreFunctionRole']
assert role.startswith('cloudh-dom-StoreFunctionRole-'), '예상과 다른 실행 역할'

def resolve(value):
    if isinstance(value, dict):
        if set(value) == {'Ref'}:
            return resources[value['Ref']]
        return {key: resolve(item) for key, item in value.items()}
    if isinstance(value, list):
        return [resolve(item) for item in value]
    return value

config = {key: resolve(properties[key]) for key in (
    'Code', 'Runtime', 'Handler', 'MemorySize', 'Timeout', 'Architectures',
    'Environment', 'Description', 'EphemeralStorage') if key in properties}
assert config['Code'].get('S3Bucket') and config['Code'].get('S3Key'), '원래 배포 패키지가 필요합니다'
config.update(FunctionName='cloudh-dom-store', Role=f'arn:aws:iam::{account}:role/{role}')
(root / 'restore.json').write_text(json.dumps(config))
PY
  aws lambda create-function --cli-input-json "file://$TASK_DIR/restore.json" --region "$REGION" > /dev/null
  aws lambda wait function-active-v2 --function-name cloudh-dom-store --region "$REGION"
  echo 'cloudh-dom-store 복원 완료'
else
  cat "$TASK_DIR/function.err" >&2
  exit 1
fi

# 리소스를 건너뛰지 않고 원래 스택 상태로 되돌린다.
aws cloudformation continue-update-rollback --stack-name "$STACK" --region "$REGION"
aws cloudformation wait stack-rollback-complete --stack-name "$STACK" --region "$REGION"
aws cloudformation describe-stacks --stack-name "$STACK" --region "$REGION" --query 'Stacks[0].StackStatus' --output text
