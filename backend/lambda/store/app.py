"""받은 리뷰 JSON을 DynamoDB에 저장하고 저장 ID를 반환한다."""

import base64
import json
import os
import time
from decimal import Decimal, DecimalException
from uuid import uuid4

import boto3
from botocore.exceptions import BotoCoreError, ClientError

table = boto3.resource("dynamodb").Table(os.environ["TABLE_NAME"])


def response(status, body):
    # CORS는 template3의 HTTP API가 처리한다.
    return {"statusCode": status, "headers": {"Content-Type": "application/json"},
            "body": json.dumps(body, ensure_ascii=False)}


def reject_constant(value):
    # NaN/Infinity는 정상 JSON 숫자가 아니므로 받지 않는다.
    raise ValueError(value)


def lambda_handler(event, context):
    try:
        body = event.get("body") or ""
        if event.get("isBase64Encoded"):
            body = base64.b64decode(body, validate=True).decode("utf-8")
        # DynamoDB 항목 크기 한도에 여유를 두고 JSON 본문을 제한한다.
        if len(body.encode("utf-8")) > 300 * 1024:
            return response(413, {"error": "데이터가 너무 큽니다. 리뷰 수를 줄여주세요."})
        data = json.loads(body, parse_float=Decimal, parse_constant=reject_constant)
        reviews = data.get("reviews") if isinstance(data, dict) else None
        if not isinstance(reviews, list) or not reviews or any(
            not isinstance(review, dict) or not isinstance(review.get("body"), str)
            or not review["body"].strip() for review in reviews
        ):
            return response(400, {"error": "reviews에 본문이 있는 리뷰를 넣어주세요."})
    except (ValueError, TypeError, AttributeError, RecursionError):
        return response(400, {"error": "올바른 JSON 요청이 아닙니다."})

    record_id = str(uuid4())
    try:
        # JSON의 소수는 Decimal로 읽어 DynamoDB 숫자 타입으로 저장한다.
        table.put_item(Item={"recordId": record_id, "createdAt": int(time.time()), "input": data})
    except (BotoCoreError, ClientError, ValueError, TypeError, DecimalException, RecursionError):
        return response(500, {"error": "DB 저장에 실패했습니다."})
    return response(201, {"recordId": record_id, "reviewCount": len(reviews)})
