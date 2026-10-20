import json
import os
from pathlib import Path
import tempfile

from .schema import recording_from_dict, recording_to_dict


def read_manifest(path):
    path = Path(path)
    raw = json.loads(path.read_text(encoding='utf-8-sig'))
    if raw.get('schema_version') != 1:
        raise ValueError('지원하지 않는 라벨 manifest 버전입니다.')
    records = [recording_from_dict(record) for record in raw.get('recordings', [])]
    ids, sessions = set(), {}
    for record in records:
        if record.recording_id in ids:
            raise ValueError('기록 ID가 중복됩니다.')
        ids.add(record.recording_id)
        previous = sessions.setdefault(record.session_id, record.split)
        if previous != record.split:
            raise ValueError('같은 주행 세션을 학습/평가에 나눌 수 없습니다.')
    return records


def write_manifest(path, records):
    path = Path(path).resolve()
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = {'schema_version': 1, 'recordings': [recording_to_dict(record) for record in records]}
    # Serialize to a sibling file before replacement, keeping prior labels intact on failure.
    with tempfile.NamedTemporaryFile('w', encoding='utf-8', dir=path.parent, delete=False) as output:
        temporary = Path(output.name)
        json.dump(raw, output, ensure_ascii=False, indent=2, allow_nan=False)
        output.write('\n')
    try:
        read_manifest(temporary)
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def append_recording(path, record):
    records = read_manifest(path) if Path(path).exists() else []
    records.append(record)
    write_manifest(path, records)
