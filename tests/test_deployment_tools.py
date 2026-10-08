"""새 주소가 확장 ZIP에 반영되고 HTTP 연결 실패를 숨기지 않는지 검사한다."""

import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from urllib.error import HTTPError
from zipfile import ZipFile


def load(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).resolve().parents[1] / "scripts" / f"{name}.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


packager = load("make_extension")
smoke = load("smoke_deploy")


class DeploymentToolsTests(unittest.TestCase):
    def test_new_endpoint_replaces_old_host_without_mutating_source(self):
        root = Path(__file__).resolve().parents[1] / "extension"
        before = (root / "manifest.json").read_bytes(), (root / "config.js").read_bytes()
        url = "https://newapi123.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze"
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory) / "extension.zip"
            self.assertEqual(packager.make_extension([{"OutputKey": "StoreUrl", "OutputValue": url}], destination), url)
            with ZipFile(destination) as archive:
                self.assertIsNone(archive.testzip())
                manifest = json.loads(archive.read("manifest.json"))
                self.assertEqual(manifest["host_permissions"], ["https://*.coupang.com/vp/products/*", "https://newapi123.execute-api.ap-northeast-2.amazonaws.com/*"])
                self.assertIn(json.dumps(url), archive.read("config.js").decode())
                self.assertIn(manifest["background"]["service_worker"], archive.namelist())
        self.assertEqual(before, ((root / "manifest.json").read_bytes(), (root / "config.js").read_bytes()))

    def test_invalid_endpoint_does_not_create_archive(self):
        for url in ["https://evil.test/api/v1/reviews/analyze", "http://api.execute-api.ap-northeast-2.amazonaws.com/api/v1/reviews/analyze",
                    "https://api.execute-api.ap-northeast-2.amazonaws.com/dom"]:
            with self.subTest(url=url), tempfile.TemporaryDirectory() as directory:
                destination = Path(directory) / "extension.zip"
                with self.assertRaises(ValueError):
                    packager.make_extension([{"OutputKey": "StoreUrl", "OutputValue": url}], destination)
                self.assertFalse(destination.exists())

    def test_placeholder_http_response_is_an_expected_connection_result(self):
        error = HTTPError("https://example.test", 501, "Not implemented", {}, None)
        with patch.object(smoke, "urlopen", side_effect=error):
            smoke.check_http("https://example.test", "POST", {400, 501}, b"{}")

    def test_gateway_failure_does_not_pass_smoke_check(self):
        error = HTTPError("https://example.test", 502, "Bad gateway", {}, None)
        with patch.object(smoke, "urlopen", side_effect=error), self.assertRaises(RuntimeError):
            smoke.check_http("https://example.test", "POST", {400, 501}, b"{}")

    def test_network_failure_does_not_pass_smoke_check(self):
        with patch.object(smoke, "urlopen", side_effect=TimeoutError), self.assertRaises(TimeoutError):
            smoke.check_http("https://example.test", "GET", {404, 501})


if __name__ == "__main__":
    unittest.main()
