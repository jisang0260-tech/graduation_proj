"""배포 Outputs의 새 API 주소를 넣은 확장 ZIP을 만든다. 저장소 원본은 바꾸지 않는다."""

import argparse
import json
from pathlib import Path
from urllib.parse import urlsplit
from zipfile import ZipFile, ZIP_DEFLATED


def make_extension(outputs, destination):
    values = {item["OutputKey"]: item["OutputValue"] for item in outputs}
    url = values["StoreUrl"]
    parsed = urlsplit(url)
    if (parsed.scheme != "https" or not parsed.hostname
            or not parsed.hostname.endswith(".execute-api.ap-northeast-2.amazonaws.com")
            or parsed.username or parsed.password or parsed.port
            or parsed.query or parsed.fragment or parsed.path != "/api/v1/reviews/analyze"):
        raise ValueError("서울 REST API의 StoreUrl 형식이 아닙니다.")
    source = Path(__file__).resolve().parents[1] / "extension"
    manifest = json.loads((source / "manifest.json").read_text(encoding="utf-8"))
    manifest["host_permissions"] = [host for host in manifest["host_permissions"] if ".execute-api." not in host]
    manifest["host_permissions"].append(f"https://{parsed.hostname}/*")
    destination = Path(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(destination, "w", ZIP_DEFLATED) as archive:
        for path in sorted(source.iterdir()):
            if path.is_file() and path.name not in {"manifest.json", "config.js"}:
                archive.write(path, path.name)
        archive.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")
        archive.writestr("config.js", "// GitHub Actions가 실제 배포 주소를 넣었습니다.\nconst STORE_URL = " + json.dumps(url) + ";\n")
    return url


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--outputs", required=True)
    parser.add_argument("--output", required=True)
    args = parser.parse_args()
    print("StoreUrl:", make_extension(json.loads(Path(args.outputs).read_text(encoding="utf-8")), args.output))
