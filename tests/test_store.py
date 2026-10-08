"""저장 경계 테스트. 실제 AWS를 호출하지 않는다."""
import base64
import json
import os
import runpy
import unittest
from decimal import Decimal
from pathlib import Path
from unittest.mock import MagicMock, patch

from boto3.dynamodb.types import TypeSerializer
from botocore.exceptions import ClientError


class StoreTests(unittest.TestCase):
    def setUp(self):
        self.table = MagicMock()
        # boto3의 실제 직렬화로 DynamoDB가 받을 수 있는 데이터인지도 확인한다.
        self.table.put_item.side_effect = lambda **kwargs: TypeSerializer().serialize(kwargs["Item"])
        with patch.dict(os.environ, {"TABLE_NAME": "test-reviews"}), patch("boto3.resource") as resource:
            resource.return_value.Table.return_value = self.table
            self.handler = runpy.run_path(str(Path(__file__).resolve().parents[1] / "backend/lambda/store/app.py"))["lambda_handler"]
        self.payload = {"site": "coupang", "productId": "123", "reviews": [{"body": "실제 사용 경험 예시"}]}

    def call(self, payload):
        return self.handler({"body": json.dumps(payload, ensure_ascii=False)}, None)

    def test_success_preserves_input_and_returns_saved_id(self):
        result = self.call(self.payload)
        item = self.table.put_item.call_args.kwargs["Item"]
        self.assertEqual(result["statusCode"], 201)
        self.assertEqual(item["input"], self.payload)
        self.assertIsInstance(item["createdAt"], int)
        self.assertEqual(json.loads(result["body"]), {"recordId": item["recordId"], "reviewCount": 1})

    def test_each_request_has_a_separate_id(self):
        first = json.loads(self.call(self.payload)["body"])["recordId"]
        second = json.loads(self.call(self.payload)["body"])["recordId"]
        self.assertNotEqual(first, second)

    def test_base64_body(self):
        encoded = base64.b64encode(json.dumps(self.payload, ensure_ascii=False).encode()).decode()
        result = self.handler({"body": encoded, "isBase64Encoded": True}, None)
        self.assertEqual(result["statusCode"], 201)
        self.assertEqual(self.table.put_item.call_args.kwargs["Item"]["input"], self.payload)

    def test_fractional_metadata_can_be_stored(self):
        self.payload["score"] = 4.5
        self.assertEqual(self.call(self.payload)["statusCode"], 201)
        self.assertEqual(self.table.put_item.call_args.kwargs["Item"]["input"]["score"], Decimal("4.5"))

    def test_invalid_payloads_do_not_write(self):
        for payload in [None, [], {}, {"reviews": []}, {"reviews": "text"},
                        {"reviews": ["text"]}, {"reviews": [{"body": " "}]}, {"reviews": [{"body": 1}]}]:
            with self.subTest(payload=payload):
                self.assertEqual(self.call(payload)["statusCode"], 400)
        self.table.put_item.assert_not_called()

    def test_malformed_and_nonfinite_json_do_not_write(self):
        for body in ["{", "", '{"reviews":[{"body":"sample"}],"score":NaN}']:
            self.assertEqual(self.handler({"body": body}, None)["statusCode"], 400)
        self.table.put_item.assert_not_called()

    def test_invalid_base64_does_not_write(self):
        self.assertEqual(self.handler({"body": "!!!", "isBase64Encoded": True}, None)["statusCode"], 400)
        self.table.put_item.assert_not_called()

    def test_large_korean_input_is_rejected_by_bytes(self):
        self.assertEqual(self.call({"reviews": [{"body": "가" * 110000}]})["statusCode"], 413)
        self.table.put_item.assert_not_called()

    def test_database_failure_does_not_report_success(self):
        self.table.put_item.side_effect = ClientError({"Error": {"Code": "AccessDeniedException", "Message": "internal"}}, "PutItem")
        result = self.call(self.payload)
        self.assertEqual(result["statusCode"], 500)
        self.assertNotIn("internal", result["body"])
        self.assertNotIn("recordId", json.loads(result["body"]))

    def test_unsupported_numeric_precision_does_not_report_success(self):
        self.payload["value"] = 10 ** 50
        self.assertEqual(self.call(self.payload)["statusCode"], 500)

    def test_excessive_json_nesting_does_not_report_success(self):
        body = '{"reviews":[{"body":"sample"}],"nested":' + '[' * 2000 + '0' + ']' * 2000 + '}'
        # Python의 JSON 파서 또는 DynamoDB 직렬화 단계에서 실패할 수 있다.
        result = self.handler({"body": body}, None)
        self.assertIn(result["statusCode"], (400, 500))
        self.assertNotIn("recordId", json.loads(result["body"]))


if __name__ == "__main__":
    unittest.main()
