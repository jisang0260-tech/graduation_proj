# Windows 파형·기록 프로그램 구조

`OpenRecorder.cmd`가 필요한 소스를 하나의 .NET Framework Windows 실행 파일로 컴파일합니다. 완성한 EXE는 Python이나 별도 센서 라이브러리 없이 실행합니다. [사용 순서](../docs/recording.md)를 참고하세요.

`LiveSession`의 전용 스레드가 포트를 소유하고 센서 프레임을 연속 수신합니다. Record·기록 종료 요청은 큐로 전달하므로 UI 스레드에서 포트나 CSV를 동시에 조작하지 않습니다. UI는 50ms 타이머로 스냅샷을 받아 센서별 XYZ 파형을 그립니다.

`WaveformBuffer`는 최근 65,536프레임을 보관합니다. 플롯은 표시 범위 안의 데이터에 대해 화면 열별 최솟값·최댓값을 그립니다. 미리보기 메모리는 제한되며 CSV 기록량은 이 버퍼 크기에 제한되지 않습니다.

`RecordingFile`은 Record 요청을 처리할 때만 생성하고 `.csv.partial`에 기록합니다. 종료 시 파일을 닫고 최종 CSV로 이동합니다. 최종 파일이 이미 있으면 덮어쓰지 않고 복구 파일을 보존합니다. USB 오류나 연결 해제 시에도 활성 기록을 마무리합니다.

`DemoConnection`은 실제 센서와 같은 프로토콜의 가상 프레임을 생성합니다. 화면과 CSV에 데모를 명시합니다. `--preview`는 화면 렌더링 검사, `--self-test`는 실제 창의 데모 연결·Record·종료·재기록 검사에 사용하는 개발용 진입점입니다.

`tests/run_recorder_tests.cmd`는 파일 보존·연결 오류·수신 누락·Record 경계·반복 기록·파형 이력 상한을 하드웨어 없이 검사합니다. 기존 시간 제한 `CaptureEngine`은 호환용입니다.
